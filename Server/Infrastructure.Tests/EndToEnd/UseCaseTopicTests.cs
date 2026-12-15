// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using DotNet.Testcontainers.Builders;
using Gaeco.UseCase.Contracts;
using Gaeco.UseCase.Projection;
using Gaeco.UseCase.Projection.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.Kafka;
using Testcontainers.PostgreSql;
using Gaeco.UseCase.Api.Options;
using Gaeco.UseCase.Api.Producer;
using Gaeco.UseCase.Api.Services.Publishing;
using Gaeco.UseCase.Domain.Repositories;
using Gaeco.UseCase.Infrastructure.Repositories;

namespace Gaeco.UseCase.Infrastructure.Tests.EndToEnd;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

public sealed class KafkaPostgresFixture : IAsyncLifetime
{
    public KafkaContainer? Kafka { get; private set; }

    public PostgreSqlContainer? Postgres { get; private set; }

    /// <summary>Why the tests are skipped, or null.</summary>
    public string? SkipReason { get; private set; }

    public async ValueTask InitializeAsync()
    {
        try
        {
            // The platform runs apache/kafka 4.3, whose listeners Testcontainers 4.15 cannot configure;
            // transactions and compaction work the same.
            Kafka = new KafkaBuilder("apache/kafka:3.7.2").Build();
            Postgres = new PostgreSqlBuilder("postgres:18").Build();
            await Task.WhenAll(Kafka.StartAsync(), Postgres.StartAsync());
        }
        catch (DockerUnavailableException ex)
        {
            SkipReason = $"Docker is not available: {ex.Message}";
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Kafka is not null)
            await Kafka.DisposeAsync();
        if (Postgres is not null)
            await Postgres.DisposeAsync();
    }
}

/// <summary>The publisher against a real broker and PostgreSQL, and the projection package reading what it wrote.</summary>
public sealed class UseCaseTopicTests(KafkaPostgresFixture fixture) : IClassFixture<KafkaPostgresFixture>, IAsyncLifetime
{
    private const string Id1 = "11111111-1111-1111-1111-111111111111";
    private const string Id2 = "22222222-2222-2222-2222-222222222222";
    private const string Id3 = "33333333-3333-3333-3333-333333333333";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private ServiceProvider? _service;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string BootstrapServers => fixture.Kafka!.GetBootstrapAddress();

    /// <summary>Wraps the producer; a test can slip a foreign message onto the topic before the next transaction.</summary>
    private InterferingProducer Producer => _service!.GetRequiredService<InterferingProducer>();

    /// <summary>The calls to the broker the publication made: topic checks, read backs, transactions.</summary>
    private BrokerCalls Calls => _service!.GetRequiredService<BrokerCalls>();

    public async ValueTask InitializeAsync()
    {
        if (fixture.SkipReason is not null)
            return;
        await DeleteTopicAsync();
        await using (var db = ServiceDb())
            await db.Database.MigrateAsync(Ct);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<UseCaseDbContext>(o => o.UseNpgsql(ConnectionString($"service_{_suffix}")));
        services.AddScoped<IUseCasesRepository, UseCasesRepository>();
        services.AddScoped<IUseCasePublicationRepository, UseCasePublicationRepository>();
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new KafkaOptions { Address = BootstrapServers }));
        // No client id: the test broker has no login.
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new KeycloakOptions { ServerUrl = "http://keycloak", Realm = "gaeco" }));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<BrokerCalls>();
        services.AddSingleton<KafkaProducer>();
        services.AddSingleton<InterferingProducer>();
        services.AddSingleton<IKafkaProducer>(p => p.GetRequiredService<InterferingProducer>());
        services.AddSingleton<KafkaTopicAdmin>();
        services.AddSingleton<ITopicAdmin, CountingTopicAdmin>();
        services.AddSingleton<KafkaTopicReader>();
        services.AddSingleton<ITopicReader, CountingTopicReader>();
        services.AddSingleton<UseCasePublicationProgress>();
        services.AddScoped<UseCasesPublisher>();
        _service = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public async ValueTask DisposeAsync()
    {
        if (_service is not null)
            await _service.DisposeAsync();
    }

    [Fact]
    public async Task Publish_CompactedTopic_OneTransactionWithCloudEventsHeaders_AndTombstones()
    {
        SkipWithoutDocker();
        await CreateAsync(new UseCase(Guid.Parse(Id1), "Fire protection", "Fire ratings"), new UseCase(Guid.Parse(Id2), "Facility", ""));

        await PublishAsync();

        var (partitions, configs) = await DescribeTopicAsync();
        Assert.Equal(1, partitions);
        foreach (var (name, value) in UseCaseTopics.Configs)
            Assert.Equal(value, configs[name]);
        var messages = await ReadTopicAsync();
        Assert.Equal([0L, 1L], messages.Select(m => m.Offset));
        Assert.Equal([Id1, Id2], messages.Select(m => m.Key));
        var first = messages[0];
        Assert.Equal(["ce_specversion", "ce_type", "ce_id", "ce_source", "ce_time", "content-type"], first.Headers.Select(h => h.Key));
        Assert.Equal(("1.0", "UseCaseUpserted", "core-use-case", "application/json"),
            (first.Header("ce_specversion"), first.Header("ce_type"), first.Header("ce_source"), first.Header("content-type")));
        Assert.True(Guid.TryParse(first.Header("ce_id"), out _));
        Assert.True(DateTimeOffset.TryParse(first.Header("ce_time"), out _));
        Assert.EndsWith("Z", first.Header("ce_time"));
        Assert.Equal("{\"UseCaseId\":\"" + Id1 + "\",\"Name\":\"Fire protection\",\"Description\":\"Fire ratings\"}", first.Body);
        Assert.Equal("{\"UseCaseId\":\"" + Id2 + "\",\"Name\":\"Facility\"}", messages[1].Body);
        // The commit marker takes offset 2.
        Assert.Equal(3, (await PositionAsync()).NextOffset);

        await DeleteAsync(Id2);
        await UpdateAsync(new UseCase(Guid.Parse(Id1), "Fire safety", "Fire ratings"));
        await PublishAsync();

        messages = await ReadTopicAsync();
        Assert.Equal([3L, 4L], messages.Skip(2).Select(m => m.Offset));
        Assert.Equal((Id1, "UseCaseUpserted"), (messages[2].Key, messages[2].Header("ce_type")));
        var tombstone = messages[3];
        Assert.Equal((Id2, "UseCaseDeleted", (string?)null), (tombstone.Key, tombstone.Header("ce_type"), tombstone.Body));
        Assert.Equal(["ce_specversion", "ce_type", "ce_id", "ce_source", "ce_time"], tombstone.Headers.Select(h => h.Key));
        Assert.Equal(6, (await PositionAsync()).NextOffset);

        // Nothing changed: nothing is sent, nothing republished.
        await PublishAsync();
        Assert.Equal(4, (await ReadTopicAsync()).Count);
        Assert.Equal(6, (await PositionAsync()).NextOffset);
    }

    [Fact]
    public async Task Publish_TwiceInARow_SendsOnlyTheChanges_WithoutRepublishing()
    {
        SkipWithoutDocker();
        await CreateAsync(new UseCase(Guid.Parse(Id1), "Fire protection", ""));
        await PublishAsync(atStart: true);
        var afterStart = Calls.Snapshot();

        await CreateAsync(new UseCase(Guid.Parse(Id2), "Facility", ""));
        await PublishAsync();
        await CreateAsync(new UseCase(Guid.Parse(Id3), "Acoustics", ""));
        await PublishAsync();

        Assert.Equal(afterStart with { Transactions = afterStart.Transactions + 2 }, Calls.Snapshot());
        var messages = await ReadTopicAsync();
        Assert.Equal([(0L, Id1), (2L, Id2), (4L, Id3)], messages.Select(m => (m.Offset, m.Key)));
        Assert.Equal(6, (await PositionAsync()).NextOffset);
    }

    [Fact]
    public async Task Cycle_WithNothingToSend_AsksTheBrokerNothing()
    {
        SkipWithoutDocker();
        await CreateAsync(new UseCase(Guid.Parse(Id1), "Fire protection", ""));
        using var publication = HostedService();
        Assert.True(await publication.RunCycleAsync(Ct));
        var afterStart = Calls.Snapshot();
        Assert.Equal(new BrokerCalls.Counts(TopicChecks: 1, ReadBacks: 1, Transactions: 1), afterStart);

        Assert.True(await publication.RunCycleAsync(Ct));
        Assert.True(await publication.RunCycleAsync(Ct));

        Assert.Equal(afterStart, Calls.Snapshot());
    }

    [Fact]
    public async Task Start_RecreatedTopic_SendsTheDatabaseStateAgain()
    {
        SkipWithoutDocker();
        await CreateAsync(new UseCase(Guid.Parse(Id1), "Fire protection", ""), new UseCase(Guid.Parse(Id2), "Facility", ""));
        await PublishAsync(atStart: true);
        var oldTopicId = (await PositionAsync()).TopicId;

        await DeleteTopicAsync();
        await PublishAsync(atStart: true);

        var messages = await ReadTopicAsync();
        Assert.Equal([(Id1, "UseCaseUpserted"), (Id2, "UseCaseUpserted")], messages.Select(m => (m.Key, m.Header("ce_type"))));
        var position = await PositionAsync();
        Assert.NotEqual(oldTopicId, position.TopicId);
        Assert.Equal(3, position.NextOffset);
    }

    [Fact]
    public async Task Publish_TopicRecreatedWhileRunning_IsDetectedAtTheNextSend()
    {
        SkipWithoutDocker();
        await CreateAsync(new UseCase(Guid.Parse(Id1), "Fire protection", ""), new UseCase(Guid.Parse(Id2), "Facility", ""));
        await PublishAsync(atStart: true);
        var oldTopicId = (await PositionAsync()).TopicId;
        await DeleteTopicAsync();
        await _service!.GetRequiredService<KafkaTopicAdmin>().EnsureTopicAsync(UseCaseTopics.UseCases, UseCaseTopics.Configs, Ct);

        // Nothing to send: the recreated topic goes unnoticed.
        await PublishAsync();
        Assert.Empty(await ReadTopicAsync());

        await CreateAsync(new UseCase(Guid.Parse(Id3), "Acoustics", ""));
        await PublishAsync();

        // The transaction got offset 0 instead of 3 and was aborted; the republish sends all three.
        var messages = await ReadTopicAsync();
        Assert.Equal([(Id1, "UseCaseUpserted"), (Id2, "UseCaseUpserted"), (Id3, "UseCaseUpserted")],
            messages.Select(m => (m.Key, m.Header("ce_type"))));
        var position = await PositionAsync();
        Assert.NotEqual(oldTopicId, position.TopicId);
        Assert.Equal(await EndOffsetAsync(), position.NextOffset);
    }

    [Fact]
    public async Task Republish_DatabaseRestoredFromABackup_UpsertsEveryUseCaseAndTombstonesTheRest()
    {
        SkipWithoutDocker();
        await CreateAsync(new UseCase(Guid.Parse(Id1), "Fire protection", ""));
        await PublishAsync();
        await ServiceSqlAsync(t => $"DROP TABLE IF EXISTS backup_{t}; CREATE TABLE backup_{t} AS SELECT * FROM {t};");
        await CreateAsync(new UseCase(Guid.Parse(Id2), "Facility", ""));
        await PublishAsync();

        await ServiceSqlAsync(t => $"DELETE FROM {t}; INSERT INTO {t} SELECT * FROM backup_{t};");
        await PublishAsync(atStart: true);

        var republished = (await ReadTopicAsync()).Skip(2).ToList();
        Assert.Equal([(Id1, "UseCaseUpserted", true), (Id2, "UseCaseDeleted", false)],
            republished.Select(m => (m.Key, m.Header("ce_type"), m.Body is not null)));
        Assert.Equal(7, (await PositionAsync()).NextOffset);
    }

    [Fact]
    public async Task Republish_TopicGotAForeignMessageWhileSending_AbortsAndRepublishes()
    {
        SkipWithoutDocker();
        await CreateAsync(new UseCase(Guid.Parse(Id1), "Fire protection", ""));
        await PublishAsync();
        await CreateAsync(new UseCase(Guid.Parse(Id2), "Facility", ""));
        Producer.InterfereWith = async () => await SendForeignAsync(Id3, "{\"UseCaseId\":\"" + Id3 + "\",\"Name\":\"Foreign\"}");

        await PublishAsync();

        // Committed: the first upsert, the foreign message; then the republish with a tombstone for the foreign key.
        var messages = await ReadTopicAsync();
        Assert.Equal([(Id1, "UseCaseUpserted"), (Id3, null), (Id1, "UseCaseUpserted"), (Id2, "UseCaseUpserted"), (Id3, "UseCaseDeleted")],
            messages.Select(m => (m.Key, m.Header("ce_type"))));
        var position = await PositionAsync();
        Assert.Equal(await EndOffsetAsync(), position.NextOffset);
    }

    [Fact]
    public async Task Start_DriftedTopicConfig_IsSetBack()
    {
        SkipWithoutDocker();
        await CreateAsync(new UseCase(Guid.Parse(Id1), "Fire protection", ""));
        await PublishAsync();
        await SetTopicConfigAsync("cleanup.policy", "delete");

        await PublishAsync(atStart: true);

        Assert.Equal("compact", (await DescribeTopicAsync()).Configs["cleanup.policy"]);
    }

    [Fact]
    public async Task Publish_RecordsTheEndAfterTheCommit_FromTheOffsets_WithoutWaiting()
    {
        SkipWithoutDocker();
        await CreateAsync(new UseCase(Guid.Parse(Id1), "Fire protection", ""));
        await PublishAsync();
        await CreateAsync(new UseCase(Guid.Parse(Id2), "Facility", ""), new UseCase(Guid.Parse(Id3), "Acoustics", ""));

        var watch = Stopwatch.StartNew();
        await PublishAsync();
        watch.Stop();

        // Offsets 2 and 3, the commit marker at 4: the last offset + 2.
        var position = await PositionAsync();
        Assert.Equal(5, position.NextOffset);
        Assert.Equal(await EndOffsetAsync(), position.NextOffset);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"The cycle took {watch.Elapsed}.");
    }

    [Fact]
    public async Task Start_InitializesTheProducer_AbortingATransactionACrashedInstanceLeftOpen()
    {
        SkipWithoutDocker();
        var service = _service!;
        await service.GetRequiredService<ITopicAdmin>().EnsureTopicAsync(UseCaseTopics.UseCases, UseCaseTopics.Configs, Ct);
        var transactionalId = KafkaOptions.TransactionalId(service.GetRequiredService<IOptions<KeycloakOptions>>().Value);
        using var crashed = new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = BootstrapServers, TransactionalId = transactionalId }).Build();
        crashed.InitTransactions(TimeSpan.FromSeconds(30));
        crashed.BeginTransaction();
        await crashed.ProduceAsync(UseCaseTopics.UseCases, new Message<string, string> { Key = Id1, Value = "{}" }, Ct);
        // read_committed readers stop before the open transaction.
        Assert.Equal(0, await EndOffsetAsync());

        // Another instance holds the publishing lock, so no cycle runs.
        await using var other = service.CreateAsyncScope();
        await using var publishingLock = await other.ServiceProvider.GetRequiredService<IUseCasePublicationRepository>().TryLockPublishingAsync(Ct);
        Assert.NotNull(publishingLock);
        using var publication = HostedService();
        await publication.StartAsync(Ct);
        try
        {
            // The aborted message at 0, the abort marker at 1. The broker itself would abort only after
            // the transaction timeout (60 s).
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (await EndOffsetAsync() != 2)
            {
                Assert.True(DateTime.UtcNow < deadline, "The open transaction was not aborted.");
                await Task.Delay(200, Ct);
            }
        }
        finally
        {
            await publication.StopAsync(CancellationToken.None);
        }
        Assert.Empty(await ReadTopicAsync());
    }

    [Fact]
    public async Task Projection_FollowsThePublishedUseCases_AndFiresTheDeletionHookOnATombstone()
    {
        SkipWithoutDocker();
        var deleted = new DeletedUseCases();
        using var consumer = await StartProjectionAsync(deleted);
        await CreateAsync(new UseCase(Guid.Parse(Id1), "Fire protection", "Fire ratings"), new UseCase(Guid.Parse(Id2), "Facility", ""));
        await PublishAsync();
        await WaitUntilProjectedAsync(consumer, [new UseCaseInfo(Guid.Parse(Id2), "Facility", null), new UseCaseInfo(Guid.Parse(Id1), "Fire protection", "Fire ratings")]);

        await DeleteAsync(Id1);
        await UpdateAsync(new UseCase(Guid.Parse(Id2), "Facility management", ""));
        await PublishAsync();

        await WaitUntilProjectedAsync(consumer, [new UseCaseInfo(Guid.Parse(Id2), "Facility management", null)]);
        Assert.Equal([Id1], deleted.Ids);
        await consumer.StopAsync(Ct);
    }

    private void SkipWithoutDocker()
    {
        if (fixture.SkipReason is not null)
            Assert.Skip(fixture.SkipReason);
    }

    // The service.

    private async Task CreateAsync(params UseCase[] useCases)
    {
        await using var scope = _service!.CreateAsyncScope();
        foreach (var useCase in useCases)
            await scope.ServiceProvider.GetRequiredService<IUseCasesRepository>().CreateUseCaseAsync(useCase);
    }

    private async Task UpdateAsync(UseCase useCase)
    {
        await using var scope = _service!.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IUseCasesRepository>().UpdateUseCaseAsync(useCase);
    }

    private async Task DeleteAsync(string useCaseId)
    {
        await using var scope = _service!.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IUseCasesRepository>().DeleteUseCaseAsync(Guid.Parse(useCaseId));
    }

    /// <summary>One publication cycle: the first after the start, which checks the topic, or a later one.</summary>
    private async Task PublishAsync(bool atStart = false)
    {
        await using var scope = _service!.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<UseCasesPublisher>().PublishAsync(atStart, Ct));
    }

    private UseCasePublicationHostedService HostedService()
    {
        var service = _service!;
        return new UseCasePublicationHostedService(
            service.GetRequiredService<IServiceScopeFactory>(),
            service.GetRequiredService<KafkaProducer>(),
            new UseCasePublicationSignal(),
            service.GetRequiredService<UseCasePublicationProgress>(),
            NullLogger<UseCasePublicationHostedService>.Instance);
    }

    private async Task<TopicPosition> PositionAsync()
    {
        await using var db = ServiceDb();
        return await db.TopicPositions.AsNoTracking().SingleAsync(Ct);
    }

    private async Task ServiceSqlAsync(Func<string, string> sql)
    {
        await using var db = ServiceDb();
        foreach (var table in new[] { "usecase", "use_case_publication", "topic_position" })
            await db.Database.ExecuteSqlRawAsync(sql(table), Ct);
    }

    private UseCaseDbContext ServiceDb() =>
        new(new DbContextOptionsBuilder<UseCaseDbContext>().UseNpgsql(ConnectionString($"service_{_suffix}")).Options);

    private string ConnectionString(string database) => $"{fixture.Postgres!.GetConnectionString()};Database={database}";

    // A consuming service.

    private async Task<IHost> StartProjectionAsync(DeletedUseCases deleted)
    {
        var builder = Host.CreateApplicationBuilder();
        var connectionString = ConnectionString($"consumer_{_suffix}");
        builder.Services.AddSingleton(deleted);
        builder.Services.AddDbContext<ConsumerDbContext>(o => o.UseNpgsql(connectionString));
        builder.Services.AddUseCaseProjection<ConsumerDbContext>(o =>
        {
            o.ConsumerGroup = $"consumer_{_suffix}";
            o.BootstrapServers = BootstrapServers;
        });
        builder.Services.AddUseCaseProjectionHandler<DeletionHandler>();
        var host = builder.Build();
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ConsumerDbContext>().Database.EnsureCreatedAsync(Ct);
        await host.StartAsync(Ct);
        return host;
    }

    private static async Task WaitUntilProjectedAsync(IHost consumer, UseCaseInfo[] expected)
    {
        var progress = consumer.Services.GetRequiredService<IUseCaseProjectionProgress>();
        var deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            await using (var scope = consumer.Services.CreateAsyncScope())
            {
                var useCases = await scope.ServiceProvider.GetRequiredService<IUseCaseCatalog>().GetUseCasesAsync(Ct);
                if (progress.Current.CaughtUp && useCases.SequenceEqual(expected))
                    return;
                if (DateTime.UtcNow > deadline)
                    Assert.Fail($"The projection holds [{string.Join(", ", useCases)}] ({progress.Current}).");
            }
            await Task.Delay(200, Ct);
        }
    }

    public sealed class ConsumerDbContext(DbContextOptions<ConsumerDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyUseCaseProjection("usecase_");
    }

    public sealed class DeletedUseCases
    {
        public List<string> Ids { get; } = [];
    }

    public sealed class DeletionHandler(DeletedUseCases deleted) : IUseCaseProjectionHandler
    {
        public Task OnBatchAppliedAsync(UseCaseChanges changes, CancellationToken cancellationToken)
        {
            lock (deleted)
                deleted.Ids.AddRange(changes.DeletedUseCases.Select(c => c.UseCaseId.ToString()));
            return Task.CompletedTask;
        }
    }

    // The topic.

    private sealed record Record(long Offset, string? Key, List<KeyValuePair<string, string>> Headers, string? Body)
    {
        public string? Header(string name) => Headers.LastOrDefault(h => h.Key == name).Value;
    }

    /// <summary>Every committed message of the topic, from its beginning to the end of the committed data.</summary>
    private Task<List<Record>> ReadTopicAsync() => Task.Run(() =>
    {
        using var consumer = new ConsumerBuilder<string?, byte[]?>(new ConsumerConfig
        {
            BootstrapServers = BootstrapServers,
            GroupId = $"reader_{Guid.NewGuid():N}",
            EnableAutoCommit = false,
            IsolationLevel = IsolationLevel.ReadCommitted,
            EnablePartitionEof = true,
        }).Build();
        consumer.Assign(new TopicPartitionOffset(UseCaseTopics.UseCases, 0, Offset.Beginning));
        var records = new List<Record>();
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            var result = consumer.Consume(TimeSpan.FromSeconds(1));
            if (result is null)
                continue;
            if (result.IsPartitionEOF)
                return records;
            records.Add(new Record(
                result.Offset.Value,
                result.Message.Key,
                result.Message.Headers.Select(h => new KeyValuePair<string, string>(h.Key, Encoding.UTF8.GetString(h.GetValueBytes()))).ToList(),
                result.Message.Value is null ? null : Encoding.UTF8.GetString(result.Message.Value)));
        }
        Assert.Fail("Reading the topic timed out.");
        return records;
    }, Ct);

    private async Task SendForeignAsync(string key, string body)
    {
        using var producer = new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = BootstrapServers }).Build();
        await producer.ProduceAsync(UseCaseTopics.UseCases, new Message<string, string> { Key = key, Value = body }, Ct);
    }

    private async Task<long> EndOffsetAsync()
    {
        using var admin = Admin();
        var listed = await admin.ListOffsetsAsync(
            [new TopicPartitionOffsetSpec { TopicPartition = new TopicPartition(UseCaseTopics.UseCases, 0), OffsetSpec = OffsetSpec.Latest() }],
            new ListOffsetsOptions { IsolationLevel = IsolationLevel.ReadCommitted });
        return listed.ResultInfos.Single().TopicPartitionOffsetError.Offset.Value;
    }

    private async Task<(int Partitions, Dictionary<string, string> Configs)> DescribeTopicAsync()
    {
        using var admin = Admin();
        var description = (await admin.DescribeTopicsAsync(TopicCollection.OfTopicNames([UseCaseTopics.UseCases]))).TopicDescriptions.Single();
        var configs = (await admin.DescribeConfigsAsync([new ConfigResource { Type = ResourceType.Topic, Name = UseCaseTopics.UseCases }])).Single();
        return (description.Partitions.Count, configs.Entries.ToDictionary(e => e.Key, e => e.Value.Value));
    }

    private async Task SetTopicConfigAsync(string name, string value)
    {
        using var admin = Admin();
        await admin.IncrementalAlterConfigsAsync(new Dictionary<ConfigResource, List<ConfigEntry>>
        {
            [new ConfigResource { Type = ResourceType.Topic, Name = UseCaseTopics.UseCases }] =
                [new ConfigEntry { Name = name, Value = value, IncrementalOperation = AlterConfigOpType.Set }],
        });
    }

    private async Task DeleteTopicAsync()
    {
        using var admin = Admin();
        try
        {
            await admin.DeleteTopicsAsync([UseCaseTopics.UseCases]);
        }
        catch (DeleteTopicsException ex) when (ex.Results.Single().Error.Code == ErrorCode.UnknownTopicOrPart)
        {
            return;
        }
        var deadline = DateTime.UtcNow + Timeout;
        while (admin.GetMetadata(TimeSpan.FromSeconds(5)).Topics.Any(t => t.Topic == UseCaseTopics.UseCases))
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("The topic was not deleted in time.");
            await Task.Delay(250, Ct);
        }
    }

    private IAdminClient Admin() => new AdminClientBuilder(new AdminClientConfig { BootstrapServers = BootstrapServers }).Build();

    private sealed class BrokerCalls
    {
        public int TopicChecks;
        public int ReadBacks;
        public int Transactions;

        public Counts Snapshot() => new(TopicChecks, ReadBacks, Transactions);

        public sealed record Counts(int TopicChecks, int ReadBacks, int Transactions);
    }

    private sealed class CountingTopicAdmin(KafkaTopicAdmin inner, BrokerCalls calls) : ITopicAdmin
    {
        public Task<TopicState> EnsureTopicAsync(string topic, IReadOnlyDictionary<string, string> configs, CancellationToken ct = default)
        {
            Interlocked.Increment(ref calls.TopicChecks);
            return inner.EnsureTopicAsync(topic, configs, ct);
        }
    }

    private sealed class CountingTopicReader(KafkaTopicReader inner, BrokerCalls calls) : ITopicReader
    {
        public Task<long> ReadAsync(string topic, Action<TopicRecord> onMessage, CancellationToken ct = default)
        {
            Interlocked.Increment(ref calls.ReadBacks);
            return inner.ReadAsync(topic, onMessage, ct);
        }
    }

    /// <summary>The real producer; runs <see cref="InterfereWith"/> once before the next transaction.</summary>
    private sealed class InterferingProducer(KafkaProducer inner, BrokerCalls calls) : IKafkaProducer
    {
        public Func<Task>? InterfereWith { get; set; }

        public void EnsureInitialized() => inner.EnsureInitialized();

        public async Task<IReadOnlyList<long>> SendTransactionAsync(
            string topic, IReadOnlyList<OutgoingMessage> messages, Action<IReadOnlyList<long>> beforeCommit, CancellationToken cancellationToken = default)
        {
            if (InterfereWith is { } interfere)
            {
                InterfereWith = null;
                await interfere();
            }
            Interlocked.Increment(ref calls.Transactions);
            return await inner.SendTransactionAsync(topic, messages, beforeCommit, cancellationToken);
        }
    }
}
