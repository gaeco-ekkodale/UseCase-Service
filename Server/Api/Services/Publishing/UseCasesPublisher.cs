// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Collections.Concurrent;
using System.Security.Cryptography;
using Gaeco.UseCase.Contracts;
using Microsoft.Extensions.Options;
using Gaeco.UseCase.Api.Options;
using Gaeco.UseCase.Api.Producer;
using Gaeco.UseCase.Domain.Repositories;

namespace Gaeco.UseCase.Api.Services.Publishing;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

/// <summary>
/// Brings the compacted use case topic up to date with the stored use cases: an upsert per new or
/// changed use case and a tombstone per use case no longer stored, all of one cycle in one Kafka
/// transaction, recorded after the commit.
/// </summary>
/// <remarks>
/// <para>One cycle, under the publishing lock:</para>
/// <list type="number">
/// <item>
/// Only when asked to check the topic (at start), or when nothing is recorded yet: create the topic if
/// it is missing, set its configs back if they drifted, and compare it (id, end of the committed data)
/// with the <see cref="TopicPosition"/>. If they disagree, or nothing was recorded yet, republish: read
/// the keys on the topic, then send an upsert for every stored use case and a tombstone for every key
/// the database does not have.
/// </item>
/// <item>Send what differs from the publication state. A cycle with nothing to send asks the broker nothing.</item>
/// </list>
/// <para>
/// The offsets of a transaction must continue the recorded end; if they do not, it is aborted and
/// the cycle republishes. This is how a topic that changed while the service runs shows.
/// </para>
/// <para>
/// A transaction Kafka required to abort is sent again in a new one; its messages and the abort
/// marker took offsets, which the record skips. Any other failed send leaves the record as it is:
/// whether the transaction is on the topic may be unknown, so the cycle fails and the next one
/// checks the topic.
/// </para>
/// <para>
/// The contract identifies a use case by its GUID, as the database does. A use case without a name is
/// skipped with a warning.
/// </para>
/// </remarks>
public class UseCasesPublisher
{
    /// <summary>The republishes one cycle does at most when the topic keeps changing under it.</summary>
    private const int MaxRepublishesPerCycle = 3;

    /// <summary>The transactions one cycle sends again after Kafka required them to be aborted.</summary>
    private const int MaxAbortsPerCycle = 3;

    // Warned once per process: the publisher runs every few seconds and the use case stays unpublishable.
    private static readonly ConcurrentDictionary<Guid, bool> Warned = new();

    private readonly IUseCasePublicationRepository _publications;
    private readonly IKafkaProducer _producer;
    private readonly ITopicAdmin _topics;
    private readonly ITopicReader _reader;
    private readonly UseCasePublicationProgress _progress;
    private readonly string _source;
    private readonly TimeProvider _time;
    private readonly ILogger<UseCasesPublisher> _logger;

    /// <summary>Initializes a new instance of the <see cref="UseCasesPublisher"/> class.</summary>
    public UseCasesPublisher(
        IUseCasePublicationRepository publications,
        IKafkaProducer producer,
        ITopicAdmin topics,
        ITopicReader reader,
        UseCasePublicationProgress progress,
        IOptions<KeycloakOptions> client,
        TimeProvider time,
        ILogger<UseCasesPublisher> logger)
    {
        _publications = publications;
        _producer = producer;
        _topics = topics;
        _reader = reader;
        _progress = progress;
        _source = KafkaOptions.Source(client.Value);
        _time = time;
        _logger = logger;
    }

    /// <summary>Publishes what changed of the use cases since they were last published.</summary>
    /// <param name="checkTopic">
    /// Whether to compare the topic with the record first, as at start; otherwise a diverged topic only
    /// shows in the offsets of the next transaction.
    /// </param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>False, with nothing done, if another publication holds the publishing lock.</returns>
    public async Task<bool> PublishAsync(bool checkTopic, CancellationToken ct = default)
    {
        await using var publishingLock = await _publications.TryLockPublishingAsync(ct);
        if (publishingLock is null)
        {
            _logger.LogDebug("Another publication is running; skipping this one.");
            return false;
        }

        var position = await _publications.GetPositionAsync(UseCaseTopics.UseCases, ct);
        var publications = await _publications.GetPublicationsAsync(ct);
        TopicState? topic = null;
        string? reason = null;
        if (checkTopic || position is null)
        {
            // Aborts a transaction a crashed instance left open, before the end of the topic is read.
            _producer.EnsureInitialized();
            topic = await _topics.EnsureTopicAsync(UseCaseTopics.UseCases, UseCaseTopics.Configs, ct);
            reason = position is null ? "nothing is recorded of it yet" : position.Disagreement(topic.TopicId, topic.EndOffset);
        }

        for (int republishes = 0, aborts = 0; ; )
        {
            if (reason is not null)
            {
                if (++republishes > MaxRepublishesPerCycle)
                    throw new InvalidOperationException($"Topic {UseCaseTopics.UseCases} keeps changing while it is written: {reason}.");
                position = await ReadBackAsync(position, topic!, publications, reason, ct);
            }

            try
            {
                await SendChangesAsync(position!, publications, ct);
                return true;
            }
            catch (TopicDivergedException ex)
            {
                reason = ex.Message;
                topic = await _topics.EnsureTopicAsync(UseCaseTopics.UseCases, UseCaseTopics.Configs, ct);
            }
            catch (TransactionAbortedException ex) when (++aborts <= MaxAbortsPerCycle)
            {
                _logger.LogWarning(ex, "The transaction to {Topic} was aborted; sending again in a new one.", UseCaseTopics.UseCases);
                if (ex.Offsets is { } offsets && position!.Continues(offsets))
                {
                    position.Aborted(offsets.Count);
                }
                else
                {
                    // Messages of it may have taken offsets: the end of the topic tells.
                    topic = await _topics.EnsureTopicAsync(UseCaseTopics.UseCases, UseCaseTopics.Configs, ct);
                    reason = position!.Disagreement(topic.TopicId, topic.EndOffset);
                }
            }
        }
    }

    /// <summary>
    /// Reads the keys on the topic and records them as published with unknown content, so that the
    /// next send republishes every stored use case and a tombstone for every other key; saves that
    /// with the topic's id and end in one transaction.
    /// </summary>
    private async Task<TopicPosition> ReadBackAsync(
        TopicPosition? position, TopicState topic, Dictionary<Guid, UseCasePublication> publications, string reason, CancellationToken ct)
    {
        if (position is null)
            _logger.LogInformation("Republishing the use cases to {Topic}: {Reason}.", UseCaseTopics.UseCases, reason);
        else
            _logger.LogWarning("Republishing the use cases to {Topic}, as {Reason}.", UseCaseTopics.UseCases, reason);

        var onTopic = new HashSet<Guid>();
        long end;
        _progress.ReadingBack(topic.EndOffset);
        try
        {
            end = await _reader.ReadAsync(UseCaseTopics.UseCases, record =>
            {
                // A key the service does not write gets no tombstone; it is no use case of this contract.
                if (UseCaseEventKeys.TryParseUseCase(record.Key, out var useCaseId) && record.Key == UseCaseEventKeys.UseCase(useCaseId))
                {
                    if (record.Tombstone)
                        onTopic.Remove(useCaseId);
                    else
                        onTopic.Add(useCaseId);
                }
                _progress.Read(record.Offset);
            }, ct);
        }
        finally
        {
            _progress.ReadBackEnded();
        }

        foreach (var (useCaseId, publication) in publications.Where(p => !onTopic.Contains(p.Key)).ToList())
        {
            publications.Remove(useCaseId);
            _publications.Remove(publication);
        }
        foreach (var useCaseId in onTopic)
        {
            if (!publications.TryGetValue(useCaseId, out var publication))
            {
                publications.Add(useCaseId, publication = new UseCasePublication(useCaseId));
                _publications.Add(publication);
            }
            // No hash matches it: the use case is sent again, or gets a tombstone.
            publication.Published(string.Empty);
        }
        if (position is null)
        {
            position = new TopicPosition(UseCaseTopics.UseCases);
            _publications.Add(position);
        }
        position.ReadBack(topic.TopicId, end);
        await _publications.SaveChangesAsync(CancellationToken.None);

        _logger.LogInformation("{Topic} has {Count} use cases up to offset {End}.", UseCaseTopics.UseCases, onTopic.Count, end);
        return position;
    }

    /// <summary>Sends what differs from <paramref name="publications"/> in one transaction and records it.</summary>
    /// <exception cref="TopicDivergedException">The offsets did not continue the recorded end; the transaction was aborted.</exception>
    private async Task SendChangesAsync(TopicPosition position, Dictionary<Guid, UseCasePublication> publications, CancellationToken ct)
    {
        var (useCases, stored) = Publishable(await _publications.GetUseCasesAsync(ct));
        var now = _time.GetUtcNow();

        var changes = new List<Change>();
        foreach (var (useCaseId, useCase) in useCases.OrderBy(u => u.Key))
        {
            var body = UseCaseEventJson.SerializeToUtf8Bytes(new UseCaseUpserted
            {
                UseCaseId = useCaseId,
                Name = useCase.Name,
                Description = string.IsNullOrEmpty(useCase.Description) ? null : useCase.Description,
            });
            var hash = Convert.ToHexStringLower(SHA256.HashData(body));
            if (!publications.TryGetValue(useCaseId, out var publication) || publication.Hash != hash)
                changes.Add(new Change(useCaseId, hash, new OutgoingMessage(UseCaseEventKeys.UseCase(useCaseId), body,
                    UseCaseEventHeaders.Create(UseCaseEventTypes.UseCaseUpserted, _source, now, tombstone: false))));
        }
        foreach (var useCaseId in publications.Keys.Where(id => !stored.Contains(id)).Order())
            changes.Add(new Change(useCaseId, Hash: null, new OutgoingMessage(UseCaseEventKeys.UseCase(useCaseId), null,
                UseCaseEventHeaders.Create(UseCaseEventTypes.UseCaseDeleted, _source, now, tombstone: true))));
        _progress.ChangesKnown(changes.Count);
        if (changes.Count == 0)
            return;

        await _producer.SendTransactionAsync(UseCaseTopics.UseCases, changes.Select(c => c.Message).ToList(), offsets =>
        {
            if (!position.Continues(offsets))
                throw new TopicDivergedException(
                    $"the broker assigned offset {offsets[0]} where {position.NextOffset} was next: the topic got other messages meanwhile");
        }, ct);
        position.Committed(changes.Count);

        foreach (var change in changes)
        {
            publications.TryGetValue(change.UseCaseId, out var publication);
            if (change.Hash is null)
            {
                publications.Remove(change.UseCaseId);
                _publications.Remove(publication!);
            }
            else
            {
                if (publication is null)
                {
                    publications.Add(change.UseCaseId, publication = new UseCasePublication(change.UseCaseId));
                    _publications.Add(publication);
                }
                publication.Published(change.Hash);
            }
            _progress.Sent(change.UseCaseId);
        }
        await _publications.SaveChangesAsync(CancellationToken.None);
        _logger.LogInformation("Published {Count} use case messages in one transaction.", changes.Count);
    }

    /// <summary>
    /// The use cases the contract can carry, by their id, and the ids of all stored use cases. A stored
    /// use case without a name is not published, but gets no tombstone either.
    /// </summary>
    private (Dictionary<Guid, UseCase> Publishable, HashSet<Guid> Stored) Publishable(IEnumerable<UseCase> useCases)
    {
        var publishable = new Dictionary<Guid, UseCase>();
        var stored = new HashSet<Guid>();
        foreach (var useCase in useCases)
        {
            stored.Add(useCase.Id);
            if (!string.IsNullOrWhiteSpace(useCase.Name))
                publishable.Add(useCase.Id, useCase);
            else if (Warned.TryAdd(useCase.Id, true))
                _logger.LogWarning("Use case {UseCaseId} is not published: it has no name.", useCase.Id);
        }
        return (publishable, stored);
    }

    /// <summary>A message to send: an upsert with the hash of its body, or a tombstone without one.</summary>
    private sealed record Change(Guid UseCaseId, string? Hash, OutgoingMessage Message);

    /// <summary>The topic does not continue where the record says; the cycle republishes.</summary>
    private sealed class TopicDivergedException(string reason) : Exception(reason);
}
