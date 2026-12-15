// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Threading.Channels;
using Gaeco.UseCase.Api.Producer;

namespace Gaeco.UseCase.Api.Services.Publishing;

/// <summary>
/// Wakes the publication up after a use case changed, so its event goes out right away instead of at
/// the next periodic check.
/// </summary>
public sealed class UseCasePublicationSignal
{
    // One pending wake-up is enough: the publication handles everything that is behind.
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>Requests a publication cycle.</summary>
    public void Notify() => _channel.Writer.TryWrite(true);

    /// <summary>Waits for a request or until <paramref name="timeout"/> has passed.</summary>
    /// <param name="timeout">The longest time to wait.</param>
    /// <param name="ct">A cancellation token to stop waiting.</param>
    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await _channel.Reader.ReadAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The timeout passed: time for the periodic check.
        }
    }
}

/// <summary>
/// Publishes the use cases on the Gaeco.UseCase.Contracts topic: right after a change
/// (<see cref="UseCasePublicationSignal"/>) and every <see cref="Interval"/> for anything still behind,
/// e.g. after a failed send or a restored broker. Each cycle is one <see cref="UseCasesPublisher.PublishAsync"/>.
/// </summary>
/// <remarks>
/// <para>
/// The transactional producer is initialized first, which aborts a transaction a crashed instance left
/// open; until then, <c>read_committed</c> readers cannot read past it.
/// </para>
/// <para>
/// The first cycle checks the topic against the record and republishes if they disagree. Later cycles
/// do not; a topic that changed shows in the offsets of the next transaction. After a failed cycle,
/// the next one checks again.
/// </para>
/// <para>
/// With several instances of the service, only one publishes at a time (the publishing lock); the
/// others retry after <see cref="LockedRetryDelay"/>, so that a change they saved is not left to the
/// next periodic cycle.
/// </para>
/// </remarks>
public class UseCasePublicationHostedService : BackgroundService
{
    /// <summary>The time between two checks for use cases that are behind.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    /// <summary>The wait before trying again while another instance publishes.</summary>
    public static readonly TimeSpan LockedRetryDelay = TimeSpan.FromSeconds(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IKafkaProducer _producer;
    private readonly UseCasePublicationSignal _signal;
    private readonly UseCasePublicationProgress _progress;
    private readonly ILogger<UseCasePublicationHostedService> _logger;

    // Whether a cycle succeeded since the start or the last failed cycle.
    private bool _topicChecked;

    /// <summary>Initializes a new instance of the <see cref="UseCasePublicationHostedService"/> class.</summary>
    /// <param name="scopeFactory">The factory for creating service scopes.</param>
    /// <param name="producer">The transactional producer, initialized at start.</param>
    /// <param name="signal">The signal raised after a change.</param>
    /// <param name="progress">Told whether a cycle published everything or failed.</param>
    /// <param name="logger">The logger.</param>
    public UseCasePublicationHostedService(
        IServiceScopeFactory scopeFactory,
        IKafkaProducer producer,
        UseCasePublicationSignal signal,
        UseCasePublicationProgress progress,
        ILogger<UseCasePublicationHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _producer = producer;
        _signal = signal;
        _progress = progress;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Use case publication started");
        await InitializeProducerAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await RunCycleAsync(stoppingToken))
                {
                    await Task.Delay(LockedRetryDelay, stoppingToken);
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            await _signal.WaitAsync(Interval, stoppingToken);
        }
        _logger.LogInformation("Use case publication stopped");
    }

    /// <summary>Initializes the producer; on failure, the first cycle that sends tries again.</summary>
    /// <param name="ct">A cancellation token to stop waiting.</param>
    private async Task InitializeProducerAsync(CancellationToken ct)
    {
        try
        {
            // Off the start-up path: InitTransactions blocks until the broker answers.
            await Task.Run(_producer.EnsureInitialized, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Initializing the transactional producer failed; the next cycle tries again.");
        }
    }

    /// <summary>One cycle of <see cref="UseCasesPublisher.PublishAsync"/>; failures are logged.</summary>
    /// <param name="ct">A cancellation token to stop the cycle.</param>
    /// <returns>False if another instance was publishing.</returns>
    public async Task<bool> RunCycleAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            if (!await scope.ServiceProvider.GetRequiredService<UseCasesPublisher>().PublishAsync(checkTopic: !_topicChecked, ct))
                return false;
            _topicChecked = true;
            _progress.Succeeded();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _topicChecked = false;
            _progress.Failed();
            _logger.LogError(ex, "Publishing the use cases failed; trying again next cycle.");
            return true;
        }
    }
}
