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
using System.Text.Json;
using Gaeco.UseCase.Projection.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Gaeco.UseCase.Projection.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Gaeco.UseCase.Contracts;
using static Gaeco.UseCase.Projection.Tests.TestEvents;

namespace Gaeco.UseCase.Projection.Tests;

public sealed class UseCaseContractTests
{
    private static readonly string Id1 = UseCase1.ToString();
    private static readonly string Id2 = UseCase2.ToString();

    [Fact]
    public void Json_Upserted_IsPascalCaseWithStringIdsWithoutNullsAndUnescapedUmlauts()
    {
        Assert.Equal(
            "{\"UseCaseId\":\"11111111-1111-1111-1111-111111111111\",\"Name\":\"Brandschutz Türen\",\"Description\":\"Feuerwiderstand\"}",
            UseCaseEventJson.Serialize(Upsert(UseCase1, "Brandschutz Türen", "Feuerwiderstand")));
        Assert.Equal(
            "{\"UseCaseId\":\"11111111-1111-1111-1111-111111111111\",\"Name\":\"Fire protection\"}",
            UseCaseEventJson.Serialize(Upsert(UseCase1, "Fire protection")));
    }

    [Fact]
    public void Read_Tombstone_IsADeleteWithTheIdOfTheKey()
    {
        Assert.Equal(Delete(UseCase1), UseCaseEventJson.Read(Id1, UseCaseEventTypes.UseCaseDeleted, null));
        // Readers do not depend on the headers of a tombstone.
        Assert.Equal(Delete(UseCase1), UseCaseEventJson.Read(Id1, null, null));
    }

    [Fact]
    public void Read_Upsert_CaseInsensitiveAndIdFromTheKeyWhenAbsent()
    {
        Assert.Equal(Upsert(UseCase1, "Fire protection"), UseCaseEventJson.Read(Id1, UseCaseEventTypes.UseCaseUpserted,
            Encoding.UTF8.GetBytes("{\"useCaseId\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"Fire protection\"}")));
        Assert.Equal(Upsert(UseCase1, "Fire protection"), UseCaseEventJson.Read(Id1, UseCaseEventTypes.UseCaseUpserted,
            Encoding.UTF8.GetBytes("{\"Name\":\"Fire protection\",\"Unknown\":1}")));
    }

    [Fact]
    public void Read_ComparesTheIdsAsGuids()
    {
        // Upper case in the key or the body names the same use case.
        Assert.Equal(Upsert(UseCase1, "Fire protection"), UseCaseEventJson.Read(Id1.ToUpperInvariant(), UseCaseEventTypes.UseCaseUpserted,
            Encoding.UTF8.GetBytes("{\"UseCaseId\":\"11111111-1111-1111-1111-111111111111\",\"Name\":\"Fire protection\"}")));
        Assert.Equal(Delete(UseCase1), UseCaseEventJson.Read(Id1.ToUpperInvariant(), null, null));
    }

    [Fact]
    public void Read_UpsertWithAKeyThatIsNoUseCaseKey_Throws()
    {
        var ex = Assert.Throws<FormatException>(() => UseCaseEventJson.Read("uc-1", UseCaseEventTypes.UseCaseUpserted, "{\"Name\":\"Fire protection\"}"u8.ToArray()));
        Assert.Contains("no use case key", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UseCaseRenamed", "{}")]
    [InlineData(UseCaseEventTypes.UseCaseDeleted, null)]
    [InlineData(null, null)]
    public void Read_TheTypeComesBeforeTheKey_UnknownTypeOrTombstoneKeyOfANewerVersionIsNull(string? eventType, string? body)
    {
        // A newer contract version may bring a new type with a key of a new shape: skipped, not an error.
        var value = body is null ? null : Encoding.UTF8.GetBytes(body);
        Assert.Null(UseCaseEventJson.Read("usecase/uc-1", eventType, value));
    }

    [Fact]
    public void Read_BodyIdThatIsNoGuid_Throws()
    {
        Assert.ThrowsAny<JsonException>(() => UseCaseEventJson.Read(Id1, UseCaseEventTypes.UseCaseUpserted,
            Encoding.UTF8.GetBytes("{\"UseCaseId\":\"uc-1\",\"Name\":\"Fire protection\"}")));
    }

    [Fact]
    public void Read_UnknownType_IsNull_MalformedThrows()
    {
        Assert.Null(UseCaseEventJson.Read(Id1, "UseCaseRenamed", "{}"u8.ToArray()));
        Assert.Null(UseCaseEventJson.Read(Id1, null, "{}"u8.ToArray()));
        Assert.Throws<FormatException>(() => UseCaseEventJson.Read(null, UseCaseEventTypes.UseCaseUpserted, "{}"u8.ToArray()));
        Assert.Throws<FormatException>(() => UseCaseEventJson.Read(Id2, UseCaseEventTypes.UseCaseUpserted,
            Encoding.UTF8.GetBytes(UseCaseEventJson.Serialize(Upsert(UseCase1, "Fire protection")))));
        Assert.ThrowsAny<JsonException>(() => UseCaseEventJson.Read(Id1, UseCaseEventTypes.UseCaseUpserted, "not json"u8.ToArray()));
    }

    [Fact]
    public void Options_AreReadOnly()
    {
        Assert.True(UseCaseEventJson.Options.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => UseCaseEventJson.Options.WriteIndented = true);
    }

    [Fact]
    public void Contract_TopicConfigsKeyAndEventTypes()
    {
        Assert.Equal("ekkodale.gaeco.core-use-case.public.usecases", UseCaseTopics.UseCases);
        Assert.Equal(1, UseCaseTopics.Partitions);
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["cleanup.policy"] = "compact",
                ["delete.retention.ms"] = "604800000",
                ["segment.ms"] = "3600000",
                ["max.compaction.lag.ms"] = "3600000",
            },
            UseCaseTopics.Configs);
        Assert.IsType<System.Collections.ObjectModel.ReadOnlyDictionary<string, string>>(UseCaseTopics.Configs);
        Assert.Equal(Id1, UseCaseEventKeys.UseCase(UseCase1));
        Assert.Equal(Id1, Upsert(UseCase1, "Fire protection").ToKey());
        Assert.Equal(Id1, Delete(UseCase1).ToKey());
        Assert.Equal(UseCaseTopics.UseCases, Delete(UseCase1).Topic);
        Assert.Equal("abcdef01-2345-6789-abcd-ef0123456789", UseCaseEventKeys.UseCase(Guid.Parse("ABCDEF01-2345-6789-ABCD-EF0123456789")));
        Assert.True(UseCaseEventKeys.TryParseUseCase(Id1, out var parsed));
        Assert.Equal(UseCase1, parsed);
        // Each part is decoded, so an encoded key reads the same.
        Assert.True(UseCaseEventKeys.TryParseUseCase(Id1.Replace("-", "%2D", StringComparison.Ordinal), out parsed));
        Assert.Equal(UseCase1, parsed);
        Assert.Equal("a%2Fb%C3%BC-_.~", UseCaseEventKeys.EncodePart("a/bü-_.~"));
        Assert.Equal("a/bü-_.~", UseCaseEventKeys.DecodePart("a%2Fb%C3%BC-_.~"));
        Assert.False(UseCaseEventKeys.TryParseUseCase("uc-1", out _));
        Assert.False(UseCaseEventKeys.TryParseUseCase(null, out _));
        Assert.True(UseCaseEventTypes.IsKnown(UseCaseEventTypes.UseCaseUpserted));
        Assert.True(UseCaseEventTypes.IsKnown(UseCaseEventTypes.UseCaseDeleted));
        Assert.False(UseCaseEventTypes.IsKnown("UseCaseCreated"));
        Assert.False(UseCaseEventTypes.IsKnown(null));
    }

    [Fact]
    public void Headers_CloudEventsBinaryMode_ContentTypeOnlyWithAValue()
    {
        var time = new DateTimeOffset(2026, 11, 10, 10, 30, 0, TimeSpan.FromHours(1));

        var upsert = UseCaseEventHeaders.Create(UseCaseEventTypes.UseCaseUpserted, "core-use-case", time).ToDictionary();
        var tombstone = UseCaseEventHeaders.Create(UseCaseEventTypes.UseCaseDeleted, "core-use-case", time, tombstone: true).ToDictionary();

        Assert.Equal("1.0", upsert["ce_specversion"]);
        Assert.Equal("UseCaseUpserted", upsert["ce_type"]);
        Assert.True(Guid.TryParse(upsert["ce_id"], out _));
        Assert.Equal("core-use-case", upsert["ce_source"]);
        Assert.Equal("2026-11-10T09:30:00.000Z", upsert["ce_time"]);
        Assert.Equal("application/json", upsert["content-type"]);
        Assert.Equal("UseCaseDeleted", tombstone["ce_type"]);
        Assert.False(tombstone.ContainsKey("content-type"));
        Assert.NotEqual(upsert["ce_id"], tombstone["ce_id"]);
    }

    [Fact]
    public void ApplyUseCaseProjection_MapsSnakeCaseTables_UuidIds_TextKeysInCollationC_NoForeignKeys()
    {
        using var db = new SchemaDbContext(new DbContextOptionsBuilder<SchemaDbContext>().UseNpgsql("Host=unused").Options);
        var model = db.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;

        var tables = model.GetEntityTypes().ToDictionary(e => e.ClrType, e => (e.GetSchema(), e.GetTableName()));
        Assert.Equal(3, tables.Count);
        Assert.Equal(("projection", "x_use_case"), tables[typeof(ProjectedUseCase)]);
        Assert.Equal(("projection", "x_use_case_rebuild"), tables[typeof(UseCaseRebuildEntry)]);
        Assert.Equal(("projection", "x_checkpoint"), tables[typeof(UseCaseCheckpoint)]);
        Assert.All(model.GetEntityTypes(), e => Assert.Empty(e.GetForeignKeys()));

        var useCase = model.FindEntityType(typeof(ProjectedUseCase))!;
        Assert.Equal("PK_x_use_case", useCase.FindPrimaryKey()!.GetName());
        Assert.Equal("uuid", Column(useCase, nameof(ProjectedUseCase.UseCaseId)).GetColumnType());
        Assert.True(Column(useCase, nameof(ProjectedUseCase.Description)).IsNullable);
        Assert.Equal(
            ["content_hash", "description", "generation", "name", "updated_at", "use_case_id"],
            useCase.GetProperties().Select(p => p.GetColumnName()).Order());
        Assert.True(useCase.FindProperty("ContentHash")!.IsShadowProperty());
        Assert.False(useCase.FindProperty("ContentHash")!.IsNullable);

        var rebuild = model.FindEntityType(typeof(UseCaseRebuildEntry))!;
        Assert.Equal(["content_hash", "use_case_id"], rebuild.GetProperties().Select(p => p.GetColumnName()).Order());

        var checkpoint = model.FindEntityType(typeof(UseCaseCheckpoint))!;
        Assert.Equal(["Topic", "Partition"], checkpoint.FindPrimaryKey()!.Properties.Select(p => p.Name));
        Assert.Equal("C", Column(checkpoint, nameof(UseCaseCheckpoint.Topic)).GetCollation());
        Assert.Equal(
            ["consumer_group", "generation", "next_offset", "partition", "rebuilding", "topic", "topic_id", "updated_at"],
            checkpoint.GetProperties().Select(p => p.GetColumnName()).Order());
    }

    [Fact]
    public void AddUseCaseProjection_MissingOptionOrCalledTwice_Throws()
    {
        var services = new ServiceCollection();

        Assert.Contains(nameof(UseCaseProjectionOptions.ConsumerGroup), Assert.Throws<ArgumentException>(
            () => services.AddUseCaseProjection<SampleDbContext>(o => o.BootstrapServers = "broker:9092")).Message);
        Assert.Contains(nameof(UseCaseProjectionOptions.BootstrapServers), Assert.Throws<ArgumentException>(
            () => services.AddUseCaseProjection<SampleDbContext>(o => { o.ConsumerGroup = "group"; o.BootstrapServers = " "; })).Message);

        services.AddUseCaseProjection<SampleDbContext>(o => { o.ConsumerGroup = "group"; o.BootstrapServers = "broker:9092"; });
        Assert.Throws<InvalidOperationException>(() =>
            services.AddUseCaseProjection<SampleDbContext>(o => { o.ConsumerGroup = "group"; o.BootstrapServers = "broker:9092"; }));
    }

    [Fact]
    public void TestProjector_OnlyWhereTheTestsAddIt()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() => services.AddUseCaseProjector<SampleDbContext>());

        services.AddUseCaseProjection<SampleDbContext>(o => { o.ConsumerGroup = "group"; o.BootstrapServers = "broker:9092"; });
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IUseCaseProjector));

        services.AddUseCaseProjector<SampleDbContext>();
        Assert.Contains(services, d => d.ServiceType == typeof(IUseCaseProjector));
    }

    [Fact]
    public void ConsumerConfig_FollowsTheRuleSet_WhateverTheServiceConfigures()
    {
        var config = Internal.UseCaseProjectionConsumer<SampleDbContext>.CreateConsumerConfig(new UseCaseProjectionOptions
        {
            ConsumerGroup = "app-test.usecase",
            BootstrapServers = "broker:9092",
            ConfigureKafka = c =>
            {
                c.Set("sasl.mechanism", "OAUTHBEARER");
                c.Set("queued.max.messages.kbytes", "1");
                // The reading rules, which the service cannot change.
                c.Set("bootstrap.servers", "other:9092");
                c.Set("group.id", "other");
                c.Set("client.id", "other");
                c.Set("isolation.level", "read_uncommitted");
                c.Set("auto.offset.reset", "earliest");
                c.Set("enable.auto.offset.store", "true");
                c.Set("enable.auto.commit", "false");
                c.Set("enable.partition.eof", "false");
                c.Set("fetch.queue.backoff.ms", "1000");
                c.Set("fetch.wait.max.ms", "30000");
            },
        });

        Assert.Equal("broker:9092", config.BootstrapServers);
        Assert.Equal(("app-test.usecase", "app-test.usecase"), (config.GroupId, config.ClientId));
        Assert.Equal(Confluent.Kafka.IsolationLevel.ReadCommitted, config.IsolationLevel);
        Assert.Equal(Confluent.Kafka.AutoOffsetReset.Error, config.AutoOffsetReset);
        Assert.False(config.EnableAutoOffsetStore);
        Assert.True(config.EnableAutoCommit);
        Assert.True(config.EnablePartitionEof);
        Assert.Equal(0, config.FetchQueueBackoffMs);
        Assert.Equal(5000, config.FetchWaitMaxMs);
        // The login and the fetch sizes are the service's.
        Assert.Equal("OAUTHBEARER", config.Get("sasl.mechanism"));
        Assert.Equal(1, config.QueuedMaxMessagesKbytes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("_")]
    [InlineData("usecase")]
    [InlineData("UseCase_")]
    [InlineData("use-case_")]
    public void ApplyUseCaseProjection_InvalidTablePrefix_Throws(string? tablePrefix)
    {
        var error = Assert.ThrowsAny<ArgumentException>(() => new ModelBuilder().ApplyUseCaseProjection(tablePrefix!));

        Assert.Equal("tablePrefix", error.ParamName);
    }

    private static IProperty Column(IEntityType entity, string property) => entity.FindProperty(property)!;

    private sealed class SchemaDbContext(DbContextOptions<SchemaDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyUseCaseProjection("x_", "projection");
    }
}
