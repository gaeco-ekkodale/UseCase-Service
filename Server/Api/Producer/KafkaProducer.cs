// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Gaeco.UseCase.Api.Options;

namespace Gaeco.UseCase.Api.Producer;

//// <summary>
/// A transactional producer with the fixed transactional id <see cref="KafkaOptions.TransactionalId"/>:
/// Kafka fences an older producer with the same id, so only one instance writes at a time.
/// </summary>
/// <remarks>
/// <para>Kafka errors in a transaction:</para>
/// <list type="bullet">
/// <item>
/// A retriable commit error: the commit is retried with the same transaction, up to
/// <see cref="MaxCommitAttempts"/> times. It is not aborted, as the commit may be under way.
/// </item>
/// <item>An error that requires an abort: the transaction is aborted, <see cref="TransactionAbortedException"/>.</item>
/// <item>
/// A fatal error, a failed abort, or a commit that keeps failing: the producer is dropped and rebuilt
/// on the next use, whose <c>InitTransactions</c> ends the open transaction. A failed commit throws
/// <see cref="TransactionOutcomeUnknownException"/>.
/// </item>
/// </list>
/// </remarks>
public sealed class KafkaProducer : IKafkaProducer, IDisposable
{
    /// <summary>The commit attempts of one transaction; together they stay below the transaction timeout.</summary>
    internal const int MaxCommitAttempts = 5;

    private static readonly TimeSpan InitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CommitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AbortTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The time after which the broker aborts a transaction that is still open.</summary>
    private static readonly TimeSpan TransactionTimeout = TimeSpan.FromSeconds(60);

    private readonly KafkaOptions _options;
    private readonly KeycloakOptions _client;
    private readonly ILogger<KafkaProducer> _logger;
    private readonly Func<ProducerConfig, IProducer<string, byte[]?>>? _build;

    /// <summary>The connection state of the producers, kept while they are created anew.</summary>
    private readonly KafkaConnectionLog _connection;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private IProducer<string, byte[]?>? _producer;

    /// <summary>Initializes a new instance of the <see cref="KafkaProducer"/> class.</summary>
    /// <param name="options">The Kafka options.</param>
    /// <param name="client">The service's Keycloak client, its login to the broker.</param>
    /// <param name="logger">The logger.</param>
    public KafkaProducer(IOptions<KafkaOptions> options, IOptions<KeycloakOptions> client, ILogger<KafkaProducer> logger)
        : this(options, client, logger, null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="KafkaProducer"/> class with its own producers.</summary>
    /// <param name="options">The Kafka options.</param>
    /// <param name="client">The service's Keycloak client, its login to the broker.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="build">Builds a producer from its config; null for a Kafka producer.</param>
    internal KafkaProducer(IOptions<KafkaOptions> options, IOptions<KeycloakOptions> client, ILogger<KafkaProducer> logger, Func<ProducerConfig, IProducer<string, byte[]?>>? build)
    {
        _options = options.Value;
        _client = client.Value;
        _logger = logger;
        _build = build;
        _connection = new KafkaConnectionLog(logger, KafkaOptions.TransactionalId(_client));
    }

    /// <inheritdoc />
    public void EnsureInitialized()
    {
        _gate.Wait();
        try
        {
            Producer();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<long>> SendTransactionAsync(
        string topic, IReadOnlyList<OutgoingMessage> messages, Action<IReadOnlyList<long>> beforeCommit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(messages.Count);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var producer = Producer();
            IReadOnlyList<long> offsets;
            try
            {
                producer.BeginTransaction();
                // Queued at once; the idempotent producer keeps their order.
                var delivered = await Task.WhenAll(messages.Select(m => producer.ProduceAsync(topic, ToKafka(m), cancellationToken)));
                _connection.Reachable();
                offsets = delivered.Select(d => d.Offset.Value).ToList();
                beforeCommit(offsets);
            }
            catch (Exception ex)
            {
                if (Abort(producer, ex) && ex is KafkaTxnRequiresAbortException)
                    throw new TransactionAbortedException(null, ex);
                throw;
            }

            Commit(producer, offsets);
            _logger.LogInformation("Committed {Count} messages to {Topic} at offsets {First}..{Last}.", offsets.Count, topic, offsets[0], offsets[^1]);
            return offsets;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Disposes the producer.</summary>
    public void Dispose()
    {
        _producer?.Dispose();
        _gate.Dispose();
    }

    private IProducer<string, byte[]?> Producer()
    {
        if (_producer is not null)
            return _producer;

        var config = new ProducerConfig
        {
            BootstrapServers = _options.Address,
            TransactionalId = KafkaOptions.TransactionalId(_client),
            TransactionTimeoutMs = (int)TransactionTimeout.TotalMilliseconds,
            EnableIdempotence = true,
            Acks = Acks.All,
            CompressionType = CompressionType.Zstd,
            // Aligned with the broker's message.max.bytes.
            MessageMaxBytes = 10485760,
            // Only KafkaTopicAdmin creates the topic, with its configs.
            AllowAutoCreateTopics = false,
        };
        KafkaOptions.LimitBuffers(config);
        _options.ApplyLogin(config, _client);
        var producer = _build?.Invoke(config) ?? new ProducerBuilder<string, byte[]?>(config)
            .SetLogHandler(_connection.OnLog)
            .SetErrorHandler(_connection.OnError)
            .Build();
        try
        {
            producer.InitTransactions(InitTimeout);
            _connection.Reachable();
        }
        catch
        {
            producer.Dispose();
            throw;
        }
        _logger.LogInformation("Transactional producer {TransactionalId} initialized.", config.TransactionalId);
        return _producer = producer;
    }

    /// <summary>Commits the open transaction; a retriable error is retried with the same transaction.</summary>
    /// <exception cref="TransactionAbortedException">Kafka required an abort, and it was aborted.</exception>
    /// <exception cref="TransactionOutcomeUnknownException">The commit failed for good; the producer was dropped.</exception>
    private void Commit(IProducer<string, byte[]?> producer, IReadOnlyList<long> offsets)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                producer.CommitTransaction(CommitTimeout);
                _connection.Reachable();
                return;
            }
            catch (KafkaRetriableException ex) when (attempt < MaxCommitAttempts)
            {
                _logger.LogWarning("Committing the transaction failed ({Reason}); trying again, attempt {Attempt} of {Max}.",
                    ex.Error.Reason, attempt + 1, MaxCommitAttempts);
            }
            catch (KafkaTxnRequiresAbortException ex)
            {
                if (Abort(producer, ex))
                    throw new TransactionAbortedException(offsets, ex);
                throw new TransactionOutcomeUnknownException(ex);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Committing the transaction failed ({Reason}); rebuilding the producer.", ex.Message);
                Drop(producer);
                throw new TransactionOutcomeUnknownException(ex);
            }
        }
    }

    /// <summary>Aborts the open transaction; a producer that cannot go on is dropped.</summary>
    /// <returns>Whether the transaction was aborted.</returns>
    private bool Abort(IProducer<string, byte[]?> producer, Exception cause)
    {
        if (cause is KafkaException { Error.IsFatal: true })
        {
            _logger.LogWarning("The transactional producer failed fatally ({Reason}); rebuilding it.", cause.Message);
        }
        else
        {
            try
            {
                producer.AbortTransaction(AbortTimeout);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Aborting the transaction failed; rebuilding the producer.");
            }
        }
        Drop(producer);
        return false;
    }

    /// <summary>Drops the producer; the next use builds a new one, whose <c>InitTransactions</c> ends the open transaction.</summary>
    private void Drop(IProducer<string, byte[]?> producer)
    {
        _producer = null;
        producer.Dispose();
    }

    private static Message<string, byte[]?> ToKafka(OutgoingMessage message)
    {
        var headers = new Headers();
        foreach (var (name, value) in message.Headers)
            headers.Add(name, Encoding.UTF8.GetBytes(value));
        return new Message<string, byte[]?> { Key = message.Key, Value = message.Value, Headers = headers };
    }
}
