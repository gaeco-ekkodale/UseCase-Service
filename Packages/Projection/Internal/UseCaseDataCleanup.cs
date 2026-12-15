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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Gaeco.UseCase.Projection.Internal;

/// <summary>Holds at most one request for a cleanup round.</summary>
internal sealed class UseCaseCleanupSignal : IUseCaseCleanupSignal
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Wake() => _channel.Writer.TryWrite(true);

    /// <summary>Waits for a request or until <paramref name="timeout"/> has passed (<see cref="Timeout.InfiniteTimeSpan"/>: a request only).</summary>
    public async Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            await _channel.Reader.ReadAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Timed out.
        }
    }
}

/// <summary>
/// Deletes the data of use cases that no longer exist through every <see cref="IUseCaseDataOwner"/>.
/// A use case counts as deleted when an owner holds it and the projection has lacked it for
/// <see cref="Grace"/>, checked only while the projection is caught up and not rebuilding.
/// </summary>
/// <remarks>
/// A round runs at the start, on <see cref="IUseCaseProjectionProgress.Changed"/> while caught up, on
/// <see cref="IUseCaseCleanupSignal.Wake"/>, and at the earliest grace deadline; an idle service does
/// not poll. Before an owner forgets a use case, a new scope checks again that the projection is caught
/// up and lacks it. A failed round is tried again after <see cref="FirstRetryDelay"/>, doubled up to
/// <see cref="MaxRetryDelay"/>.
/// </remarks>
internal sealed class UseCaseDataCleanup(
    IServiceProvider services,
    IServiceScopeFactory scopes,
    UseCaseCleanupSignal signal,
    ILogger<UseCaseDataCleanup> logger) : BackgroundService
{
    public static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    /// <summary>How long a held use case may be missing from the caught-up projection before it counts as deleted.</summary>
    internal TimeSpan Grace { get; set; } = TimeSpan.FromMinutes(5);

    internal TimeProvider Time { get; set; } = TimeProvider.System;

    // Held use cases the caught-up projection lacks, with the time it was first seen lacking them.
    private readonly Dictionary<Guid, DateTimeOffset> _missingSince = [];

    private IUseCaseProjectionProgress? _progress;

    private IUseCaseProjectionProgress Progress =>
        _progress ??= services.GetService<IUseCaseProjectionProgress>()
            ?? throw new InvalidOperationException(
                $"{nameof(UseCaseProjectionServiceCollectionExtensions.AddUseCaseDataOwner)} needs the use case projection: " +
                $"call {nameof(UseCaseProjectionServiceCollectionExtensions.AddUseCaseProjection)} as well.");

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Progress; // Fails the start without the projection.
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Progress.Changed += OnProgressChanged;
        try
        {
            var failures = 0;
            while (!stoppingToken.IsCancellationRequested)
            {
                TimeSpan wait;
                try
                {
                    var round = await RunRoundAsync(stoppingToken);
                    failures = round.Failed ? failures + 1 : 0;
                    wait = round.Failed ? RetryDelay(failures)
                        : round.NextDeadline is { } deadline ? (deadline > TimeSpan.Zero ? deadline : TimeSpan.Zero)
                        : Timeout.InfiniteTimeSpan;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    failures++;
                    wait = RetryDelay(failures);
                    logger.LogWarning(ex, "Cleaning up the data of deleted use cases failed ({Failures}x); trying again in {Delay}.", failures, wait);
                }
                await signal.WaitAsync(wait, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
        finally
        {
            Progress.Changed -= OnProgressChanged;
        }
    }

    private static TimeSpan RetryDelay(int failures) =>
        TimeSpan.FromTicks(Math.Min(MaxRetryDelay.Ticks, FirstRetryDelay.Ticks << Math.Min(failures - 1, 10)));

    private void OnProgressChanged(object? sender, EventArgs e)
    {
        if (IsCaughtUp())
            signal.Wake();
    }

    private bool IsCaughtUp()
    {
        var progress = Progress.Current;
        return progress.CaughtUp && !progress.Rebuilding;
    }

    /// <summary>
    /// One round: tracks the held use cases the projection lacks and lets the owners forget those past
    /// <see cref="Grace"/>. Does nothing unless the projection is caught up and not rebuilding.
    /// </summary>
    internal async Task<CleanupRound> RunRoundAsync(CancellationToken cancellationToken)
    {
        if (!IsCaughtUp())
            return new CleanupRound(false, null);

        var failed = false;
        var heldBy = new Dictionary<Type, IReadOnlyCollection<Guid>>();
        HashSet<Guid> known;
        await using (var scope = scopes.CreateAsyncScope())
        {
            foreach (var owner in scope.ServiceProvider.GetServices<IUseCaseDataOwner>())
            {
                try
                {
                    heldBy[owner.GetType()] = await owner.HeldUseCasesAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    failed = true;
                    logger.LogWarning(ex, "{Owner} could not list the use cases it holds data of.", owner.GetType().FullName);
                }
            }

            var held = heldBy.Values.SelectMany(ids => ids).ToHashSet();
            var catalog = scope.ServiceProvider.GetRequiredService<IUseCaseCatalog>();
            known = (await catalog.GetUseCasesAsync(held.Union(_missingSince.Keys), cancellationToken))
                .Select(u => u.UseCaseId).ToHashSet();
            if (!IsCaughtUp())
                return new CleanupRound(failed, null);

            var now = Time.GetUtcNow();
            foreach (var useCaseId in held.Where(id => !known.Contains(id)))
                _missingSince.TryAdd(useCaseId, now);
            // A use case is dropped once the projection holds it, or no owner holds it, as far as every owner answered.
            foreach (var useCaseId in _missingSince.Keys.Where(id => known.Contains(id) || (!failed && !held.Contains(id))).ToList())
                _missingSince.Remove(useCaseId);
        }

        var due = _missingSince.Where(m => Time.GetUtcNow() - m.Value >= Grace).Select(m => m.Key).Order().ToList();
        foreach (var useCaseId in due)
        {
            var owners = heldBy.Where(h => h.Value.Contains(useCaseId)).Select(h => h.Key).ToHashSet();
            if (owners.Count == 0)
                continue;
            var forgot = await ForgetAsync(useCaseId, owners, cancellationToken);
            if (forgot is null)
                return new CleanupRound(failed, NextDeadline());
            if (forgot.Value)
                _missingSince.Remove(useCaseId);
            else
                failed = true;
        }
        return new CleanupRound(failed, NextDeadline());
    }

    /// <summary>
    /// Lets the <paramref name="owners"/> forget a use case in a new scope, after checking again that the
    /// projection is caught up and lacks it. Null if the projection is no longer caught up; false if an
    /// owner failed.
    /// </summary>
    private async Task<bool?> ForgetAsync(Guid useCaseId, IReadOnlySet<Type> owners, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IUseCaseCatalog>();
        var found = await catalog.FindUseCaseAsync(useCaseId, cancellationToken);
        if (!IsCaughtUp())
            return null;
        if (found is not null)
            return true;

        var forgotAll = true;
        foreach (var owner in scope.ServiceProvider.GetServices<IUseCaseDataOwner>().Where(o => owners.Contains(o.GetType())))
        {
            try
            {
                await owner.ForgetAsync(useCaseId, cancellationToken);
                logger.LogInformation("{Owner} forgot the data of deleted use case {UseCaseId}.", owner.GetType().FullName, useCaseId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                forgotAll = false;
                logger.LogWarning(ex, "{Owner} could not forget the data of deleted use case {UseCaseId}.", owner.GetType().FullName, useCaseId);
            }
        }
        return forgotAll;
    }

    /// <summary>The time until the next tracked use case is past <see cref="Grace"/>; null if none is waiting for it.</summary>
    private TimeSpan? NextDeadline()
    {
        var now = Time.GetUtcNow();
        var waiting = _missingSince.Values.Select(since => since + Grace - now).Where(left => left > TimeSpan.Zero).ToList();
        return waiting.Count == 0 ? null : waiting.Min();
    }
}

/// <summary>What a cleanup round did.</summary>
/// <param name="Failed">True if an owner or the round failed; the round is tried again after a delay.</param>
/// <param name="NextDeadline">The time until the next tracked use case is past the grace; null if none.</param>
internal sealed record CleanupRound(bool Failed, TimeSpan? NextDeadline);
