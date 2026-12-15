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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Gaeco.UseCase.Api.Options;
using Gaeco.UseCase.Api.Producer;
using Gaeco.UseCase.Api.Services.Publishing;
using Gaeco.UseCase.Domain.Repositories;

namespace Gaeco.UseCase.Api.Tests.Producer;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

/// <summary>Kafka errors in the publisher's transactions, against an in-memory broker and database.</summary>
public sealed class TransactionErrorTests : IDisposable
{
    private const string Id1 = "11111111-1111-1111-1111-111111111111";
    private const string Id2 = "22222222-2222-2222-2222-222222222222";

    private static readonly KafkaRetriableException Retriable = new(new Error(ErrorCode.RequestTimedOut, "timed out", false));
    private static readonly KafkaTxnRequiresAbortException RequiresAbort = new(new Error(ErrorCode.InvalidProducerEpoch, "abortable", false));
    private static readonly KafkaException Fatal = new(new Error(ErrorCode.ProducerFenced, "fenced", true));

    private readonly FakeBroker _broker = new();
    private readonly FakeDatabase _db = new();
    private readonly ServiceProvider _services;
    private readonly KafkaProducer _producer;
    private readonly UseCasePublicationProgress _progress = new();
    private readonly UseCasePublicationHostedService _publication;

    public TransactionErrorTests()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new KafkaOptions { Address = "broker:9092" });
        var client = Microsoft.Extensions.Options.Options.Create(new KeycloakOptions { ServerUrl = "http://keycloak", Realm = "gaeco" });
        _producer = new KafkaProducer(options, client, NullLogger<KafkaProducer>.Instance, _broker.Build);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(options);
        services.AddSingleton(client);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(_db);
        services.AddScoped<IUseCasePublicationRepository, FakePublicationRepository>();
        services.AddSingleton<IKafkaProducer>(_producer);
        services.AddSingleton<ITopicAdmin>(_broker);
        services.AddSingleton<ITopicReader>(_broker);
        services.AddSingleton(_progress);
        services.AddScoped<UseCasesPublisher>();
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _publication = new UseCasePublicationHostedService(
            _services.GetRequiredService<IServiceScopeFactory>(), _producer, new UseCasePublicationSignal(), _progress,
            NullLogger<UseCasePublicationHostedService>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _publication.Dispose();
        _producer.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task RetriableCommitError_CommitsTheSameTransactionAgain_AndRecordsItOnce()
    {
        await PublishedAsync(Id1);
        _db.UseCases.Add(new UseCase(Guid.Parse(Id2), "Facility", ""));
        _broker.CommitErrors.Enqueue(Retriable);
        var saves = _db.Saves;

        (await _publication.RunCycleAsync(Ct)).ShouldBeTrue();

        (_broker.CommitAttempts, _broker.Aborts, _broker.Builds).ShouldBe((3, 0, 1));
        _broker.CommittedKeys.ShouldBe([Id1, Id2]);
        _db.Saves.ShouldBe(saves + 1);
        _db.Publications.Keys.ShouldBe([Guid.Parse(Id1), Guid.Parse(Id2)], ignoreOrder: true);
        _db.Position!.Value.NextOffset.ShouldBe(_broker.LastStableOffset);
        _progress.Current.Retrying.ShouldBeFalse();
    }

    [Fact]
    public async Task RetriableCommitError_ThatKeepsComing_LeavesTheOutcomeUnknown_AndRebuildsTheProducer()
    {
        for (var i = 0; i < KafkaProducer.MaxCommitAttempts; i++)
            _broker.CommitErrors.Enqueue(Retriable);

        await Should.ThrowAsync<TransactionOutcomeUnknownException>(() => SendAsync(Id1));
        _broker.CommitAttempts.ShouldBe(KafkaProducer.MaxCommitAttempts);
        _broker.Aborts.ShouldBe(0);

        await SendAsync(Id1);
        _broker.Builds.ShouldBe(2);
    }

    [Fact]
    public async Task RequiresAbort_AbortsAndSendsAgainInANewTransaction()
    {
        await PublishedAsync(Id1);
        _db.UseCases.Add(new UseCase(Guid.Parse(Id2), "Facility", ""));
        _broker.CommitErrors.Enqueue(RequiresAbort);
        var (topicChecks, readBacks) = (_broker.TopicChecks, _broker.ReadBacks);

        (await _publication.RunCycleAsync(Ct)).ShouldBeTrue();

        (_broker.Aborts, _broker.Builds).ShouldBe((1, 1));
        // The aborted message took offset 2, the abort marker 3; the second transaction continues at 4.
        _broker.CommittedKeys.ShouldBe([Id1, Id2]);
        _broker.CommittedOffsets.ShouldBe([0L, 4L]);
        _db.Position!.Value.NextOffset.ShouldBe(_broker.LastStableOffset);
        _db.Publications.Keys.ShouldBe([Guid.Parse(Id1), Guid.Parse(Id2)], ignoreOrder: true);
        // Sent again without a republish.
        (_broker.TopicChecks, _broker.ReadBacks).ShouldBe((topicChecks, readBacks));
        _progress.Current.Retrying.ShouldBeFalse();
    }

    [Fact]
    public async Task RequiresAbort_WhenTheAbortFails_RebuildsTheProducer()
    {
        _broker.CommitErrors.Enqueue(RequiresAbort);
        _broker.AbortErrors.Enqueue(Retriable);

        await Should.ThrowAsync<TransactionOutcomeUnknownException>(() => SendAsync(Id1));

        await SendAsync(Id1);
        _broker.Builds.ShouldBe(2);
    }

    [Fact]
    public async Task FatalCommitError_RebuildsTheProducer_RecordsNothing_AndTheNextCycleChecksTheTopic()
    {
        await PublishedAsync(Id1);
        _db.UseCases.Add(new UseCase(Guid.Parse(Id2), "Facility", ""));
        _broker.CommitErrors.Enqueue(Fatal);
        var recorded = (_db.Position, _db.Saves);
        var topicChecks = _broker.TopicChecks;

        (await _publication.RunCycleAsync(Ct)).ShouldBeTrue();

        _progress.Current.Retrying.ShouldBeTrue();
        (_db.Position, _db.Saves).ShouldBe(recorded);
        _db.Publications.Keys.ShouldBe([Guid.Parse(Id1)]);
        _broker.Producers[0].Received(1).Dispose();
        _broker.Aborts.ShouldBe(0);
        _broker.TopicChecks.ShouldBe(topicChecks);

        (await _publication.RunCycleAsync(Ct)).ShouldBeTrue();

        // The new producer ended the open transaction; the topic check found the end moved and republished.
        _broker.Builds.ShouldBe(2);
        _broker.TopicChecks.ShouldBe(topicChecks + 1);
        _broker.CommittedKeys.ShouldBe([Id1, Id1, Id2]);
        _db.Position!.Value.NextOffset.ShouldBe(_broker.LastStableOffset);
        _db.Publications.Keys.ShouldBe([Guid.Parse(Id1), Guid.Parse(Id2)], ignoreOrder: true);
        _progress.Current.Retrying.ShouldBeFalse();
    }

    /// <summary>A first cycle that publishes <paramref name="useCaseId"/>.</summary>
    private async Task PublishedAsync(string useCaseId)
    {
        _db.UseCases.Add(new UseCase(Guid.Parse(useCaseId), "Fire protection", ""));
        (await _publication.RunCycleAsync(Ct)).ShouldBeTrue();
        _broker.CommittedKeys.ShouldBe([useCaseId]);
        _progress.Current.Retrying.ShouldBeFalse();
    }

    private Task<IReadOnlyList<long>> SendAsync(string key) =>
        _producer.SendTransactionAsync("topic", [new OutgoingMessage(key, Array.Empty<byte>(), [])], _ => { }, Ct);

    /// <summary>One partition behind substitute producers: offsets, commit and abort markers, the end <c>read_committed</c> sees.</summary>
    private sealed class FakeBroker : ITopicAdmin, ITopicReader
    {
        private readonly List<TopicRecord> _committed = [];
        private readonly List<TopicRecord> _open = [];
        private long _end;

        public string TopicId { get; } = Guid.NewGuid().ToString();

        /// <summary>Thrown by the next commits, in order, before they commit.</summary>
        public Queue<Exception> CommitErrors { get; } = new();

        /// <summary>Thrown by the next aborts, in order, before they abort.</summary>
        public Queue<Exception> AbortErrors { get; } = new();

        public List<IProducer<string, byte[]?>> Producers { get; } = [];

        public int Builds => Producers.Count;

        public int CommitAttempts { get; private set; }

        public int Aborts { get; private set; }

        public int TopicChecks { get; private set; }

        public int ReadBacks { get; private set; }

        public long LastStableOffset => _open.Count == 0 ? _end : _open[0].Offset;

        public List<string?> CommittedKeys => _committed.Select(r => r.Key).ToList();

        public List<long> CommittedOffsets => _committed.Select(r => r.Offset).ToList();

        public IProducer<string, byte[]?> Build(ProducerConfig config)
        {
            var producer = Substitute.For<IProducer<string, byte[]?>>();
            // A new producer with the transactional id ends what an older one left open.
            producer.When(p => p.InitTransactions(Arg.Any<TimeSpan>())).Do(_ => End(commit: false));
            producer.ProduceAsync(Arg.Any<string>(), Arg.Any<Message<string, byte[]?>>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                var message = call.Arg<Message<string, byte[]?>>();
                var offset = _end++;
                _open.Add(new TopicRecord(offset, message.Key, message.Value is null));
                return Task.FromResult(new DeliveryResult<string, byte[]?> { Message = message, Offset = offset });
            });
            producer.When(p => p.CommitTransaction(Arg.Any<TimeSpan>())).Do(_ =>
            {
                CommitAttempts++;
                if (CommitErrors.TryDequeue(out var error))
                    throw error;
                End(commit: true);
            });
            producer.When(p => p.AbortTransaction(Arg.Any<TimeSpan>())).Do(_ =>
            {
                if (AbortErrors.TryDequeue(out var error))
                    throw error;
                Aborts++;
                End(commit: false);
            });
            Producers.Add(producer);
            return producer;
        }

        public Task<TopicState> EnsureTopicAsync(string topic, IReadOnlyDictionary<string, string> configs, CancellationToken ct = default)
        {
            TopicChecks++;
            return Task.FromResult(new TopicState(TopicId, LastStableOffset));
        }

        public Task<long> ReadAsync(string topic, Action<TopicRecord> onMessage, CancellationToken ct = default)
        {
            ReadBacks++;
            foreach (var record in _committed)
                onMessage(record);
            return Task.FromResult(LastStableOffset);
        }

        /// <summary>Ends the open transaction with its marker.</summary>
        private void End(bool commit)
        {
            if (_open.Count == 0)
                return;
            if (commit)
                _committed.AddRange(_open);
            _open.Clear();
            _end++;
        }
    }

    /// <summary>What is saved: the use cases, the publications by hash, the topic record.</summary>
    private sealed class FakeDatabase
    {
        public List<UseCase> UseCases { get; } = [];

        public Dictionary<Guid, string> Publications { get; private set; } = [];

        public (string? TopicId, long NextOffset)? Position { get; private set; }

        public int Saves { get; private set; }

        public void Save(IEnumerable<UseCasePublication> publications, TopicPosition? position)
        {
            Publications = publications.ToDictionary(p => p.UseCaseId, p => p.Hash);
            if (position is not null)
                Position = (position.TopicId, position.NextOffset);
            Saves++;
        }
    }

    /// <summary>A unit of work over <see cref="FakeDatabase"/>, one per scope, like the database context.</summary>
    private sealed class FakePublicationRepository(FakeDatabase db) : IUseCasePublicationRepository
    {
        private readonly Dictionary<Guid, UseCasePublication> _tracked = [];
        private TopicPosition? _position;

        public Task<IAsyncDisposable?> TryLockPublishingAsync(CancellationToken ct = default) =>
            Task.FromResult<IAsyncDisposable?>(new NoLock());

        public Task<IReadOnlyList<UseCase>> GetUseCasesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UseCase>>(db.UseCases.ToList());

        public Task<Dictionary<Guid, UseCasePublication>> GetPublicationsAsync(CancellationToken ct = default)
        {
            foreach (var (useCaseId, hash) in db.Publications)
            {
                var publication = new UseCasePublication(useCaseId);
                publication.Published(hash);
                _tracked[useCaseId] = publication;
            }
            return Task.FromResult(_tracked.ToDictionary());
        }

        public Task<TopicPosition?> GetPositionAsync(string topic, CancellationToken ct = default)
        {
            if (db.Position is { } saved)
            {
                _position = new TopicPosition(topic);
                _position.ReadBack(saved.TopicId, saved.NextOffset);
            }
            return Task.FromResult(_position);
        }

        public void Add(UseCasePublication publication) => _tracked.Add(publication.UseCaseId, publication);

        public void Add(TopicPosition position) => _position = position;

        public void Remove(UseCasePublication publication) => _tracked.Remove(publication.UseCaseId);

        public Task SaveChangesAsync(CancellationToken ct = default)
        {
            db.Save(_tracked.Values, _position);
            return Task.CompletedTask;
        }

        private sealed class NoLock : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
