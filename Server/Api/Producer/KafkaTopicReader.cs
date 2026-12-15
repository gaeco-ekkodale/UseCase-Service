// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Gaeco.UseCase.Api.Options;

namespace Gaeco.UseCase.Api.Producer;

/// <summary>A message read back, without its value.</summary>
/// <param name="Offset">Its offset.</param>
/// <param name="Key">Its key.</param>
/// <param name="Tombstone">True if its value is null.</param>
public sealed record TopicRecord(long Offset, string? Key, bool Tombstone);

public interface ITopicReader
{
    /// <summary>
    /// Passes every committed message of partition 0 of <paramref name="topic"/> to
    /// <paramref name="onMessage"/>, in order, from its first offset to the end of the committed data.
    /// </summary>
    /// <param name="topic">The topic.</param>
    /// <param name="onMessage">Called for every message.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The offset the read ended at.</returns>
    Task<long> ReadAsync(string topic, Action<TopicRecord> onMessage, CancellationToken ct = default);
}

public sealed class KafkaTopicReader : ITopicReader
{
    /// <summary>The longest wait for the next message or the end before the read fails.</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    private readonly KafkaOptions _options;
    private readonly KeycloakOptions _client;

    /// <summary>The connection state of the consumers of all reads.</summary>
    private readonly KafkaConnectionLog _connection;

    /// <summary>Initializes a new instance of the <see cref="KafkaTopicReader"/> class.</summary>
    /// <param name="options">The Kafka options.</param>
    /// <param name="client">The service's Keycloak client, its login to the broker.</param>
    /// <param name="logger">The logger.</param>
    public KafkaTopicReader(IOptions<KafkaOptions> options, IOptions<KeycloakOptions> client, ILogger<KafkaTopicReader> logger)
    {
        _options = options.Value;
        _client = client.Value;
        _connection = new KafkaConnectionLog(logger, $"{KafkaOptions.Source(_client)} topic reader");
    }

    /// <inheritdoc />
    public Task<long> ReadAsync(string topic, Action<TopicRecord> onMessage, CancellationToken ct = default) => Task.Run(() =>
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = _options.Address,
            GroupId = KafkaOptions.ConsumerGroup(_client, "topic-reader"),
            IsolationLevel = IsolationLevel.ReadCommitted,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            EnablePartitionEof = true,
            // A topic that changes while it is read fails the read rather than skipping.
            AutoOffsetReset = AutoOffsetReset.Error,
        };
        KafkaOptions.LimitBuffers(config);
        _options.ApplyLogin(config, _client);
        using var consumer = new ConsumerBuilder<string?, byte[]?>(config)
            .SetLogHandler(_connection.OnLog)
            .SetErrorHandler(_connection.OnError)
            .Build();
        consumer.Assign(new TopicPartitionOffset(topic, 0, Offset.Beginning));
        try
        {
            var lastProgress = DateTime.UtcNow;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var result = consumer.Consume(TimeSpan.FromSeconds(1));
                if (result is null)
                {
                    if (DateTime.UtcNow - lastProgress > StallTimeout)
                        throw new InvalidOperationException($"Reading {topic} stalled.");
                    continue;
                }
                _connection.Reachable();
                if (result.IsPartitionEOF)
                    return result.Offset.Value;
                onMessage(new TopicRecord(result.Offset.Value, result.Message.Key, result.Message.Value is null));
                lastProgress = DateTime.UtcNow;
            }
        }
        finally
        {
            consumer.Close();
        }
    }, ct);
}
