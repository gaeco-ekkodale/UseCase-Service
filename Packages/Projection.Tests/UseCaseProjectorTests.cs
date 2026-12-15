// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.UseCase.Projection.Entities;
using Gaeco.UseCase.Projection.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Gaeco.UseCase.Contracts;
using static Gaeco.UseCase.Projection.Tests.TestEvents;

namespace Gaeco.UseCase.Projection.Tests;

/// <summary>Batches, rebuilds and the checkpoint as the reader runs them, on PostgreSQL without Kafka.</summary>
public sealed class UseCaseProjectorTests(Containers containers) : IAsyncLifetime
{
    private const string Topic = UseCaseTopics.UseCases;
    private const int BlockSize = UseCaseProjector<SampleDbContext>.BlockSize;

    private DbProjection _projection = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HandlerLog Log => _projection.Log;

    public async ValueTask InitializeAsync() => _projection = await DbProjection.CreateAsync(containers);

    public async ValueTask DisposeAsync()
    {
        if (_projection is not null)
            await _projection.DisposeAsync();
    }

    [Theory]
    [InlineData(QueryTrackingBehavior.TrackAll)]
    [InlineData(QueryTrackingBehavior.NoTracking)]
    public async Task Batch_UpsertsAndTombstones_AreSavedWithThePosition_TheLastMessagePerUseCaseCounts(QueryTrackingBehavior tracking)
    {
        await _projection.DisposeAsync();
        _projection = await DbProjection.CreateAsync(containers, tracking);
        await ReadingAsync();

        await ApplyBatchAsync(3, Upsert(UseCase1, "Fire protection"), Upsert(UseCase2, "Facility"), Upsert(UseCase3, "Acoustics"));
        await ApplyBatchAsync(9, Upsert(UseCase1, "Fire safety"), Delete(UseCase2), Upsert(UseCase3, "Acoustics"), Delete(UseCase2), Upsert(UseCase2, "Facility changed"));

        Assert.Equal((9L, false), await CheckpointAsync());
        Assert.Equal([(UseCase1, "Fire safety"), (UseCase2, "Facility changed"), (UseCase3, "Acoustics")], (await RowsAsync()).Select(r => (r.Id, r.Name)));
        Assert.Equal(
            [(UseCase1, true), (UseCase2, true), (UseCase3, true), (UseCase1, false), (UseCase2, false)],
            Log.Of<UseCaseUpsertedChange>().Select(c => (c.UseCaseId, c.IsNew)));
        Assert.Empty(Log.Of<UseCaseDeletedChange>());
        Assert.Equal(5, (await _projection.RowsAsync<HandledEvent>()).Count);
    }

    [Fact]
    public async Task HookLists_AreInMessageOrder_OneCallPerBatch_NoCallWithoutChanges()
    {
        await ReadingAsync();
        await ApplyBatchAsync(2, Upsert(UseCase1, "Fire protection"), Upsert(UseCase2, "Facility"));
        Log.Clear();

        await ApplyBatchAsync(6, Upsert(UseCase2, "Facility"), Delete(UseCase1), Upsert(UseCase4, "Energy"), Upsert(UseCase3, "Acoustics"), Upsert(UseCase2, "Facility changed"));

        var changes = Assert.Single(Log.Batches);
        Assert.Equal([(UseCase4, true), (UseCase3, true), (UseCase2, false)], changes.UpsertedUseCases.Select(c => (c.UseCaseId, c.IsNew)));
        Assert.Equal([UseCase1], changes.DeletedUseCases.Select(c => c.UseCaseId));
        Assert.Equal(("Facility changed", (string?)null), (changes.UpsertedUseCases[^1].Name, changes.UpsertedUseCases[^1].Description));

        // Nothing changed: no call, but the position moves.
        await ApplyBatchAsync(7, Upsert(UseCase2, "Facility changed"), Delete(UseCase5));
        Assert.Single(Log.Batches);
        Assert.Equal((7L, false), await CheckpointAsync());
    }

    [Fact]
    public async Task Batch_HandlerQueriesTheProjectionAsTheBatchLeavesIt_AndItsChangesCommitWithIt()
    {
        await ReadingAsync();
        await ApplyBatchAsync(1, Upsert(UseCase1, "Fire protection"));
        List<Guid> seen = [];
        Log.OnCall = async (db, _) => seen = await db.Set<ProjectedUseCase>().Select(u => u.UseCaseId).OrderBy(id => id).ToListAsync(Ct);

        await ApplyBatchAsync(3, Delete(UseCase1), Upsert(UseCase2, "Facility"));

        Assert.Equal([UseCase2], seen);
        Assert.Equal(["Upserted", "Upserted", "Deleted"], (await _projection.RowsAsync<HandledEvent>()).OrderBy(h => h.Id).Select(h => h.Hook));
    }

    [Fact]
    public async Task Batch_HandlerFails_RollsBackTheBatchAndThePosition()
    {
        await ReadingAsync();
        Log.FailuresLeft = 1;

        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyBatchAsync(1, Upsert(UseCase1, "Fire protection")));

        Assert.Empty(await RowsAsync());
        Assert.Empty(await _projection.RowsAsync<HandledEvent>());
        Assert.Equal((0L, false), await CheckpointAsync());
    }

    [Fact]
    public async Task Batch_HookThrowsATransientException_ReachesTheCallerWrapped()
    {
        await ReadingAsync();
        Log.OnCall = (_, _) => throw new TimeoutException("Simulated timeout.");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyBatchAsync(1, Upsert(UseCase1, "Fire protection")));

        Assert.IsType<TimeoutException>(ex.GetBaseException());
        Assert.Empty(await RowsAsync());
        Assert.Empty(await _projection.RowsAsync<HandledEvent>());
        Assert.Equal((0L, false), await CheckpointAsync());
    }

    [Fact]
    public async Task Batch_HookThrowsATransientException_WithRetryOnFailure_TheWholeBatchIsRetried()
    {
        await _projection.DisposeAsync();
        _projection = await DbProjection.CreateAsync(containers, retryOnFailure: true);
        await ReadingAsync();
        var calls = 0;
        Log.OnCall = (_, _) => ++calls == 1 ? throw new TimeoutException("Simulated timeout.") : Task.CompletedTask;

        await ApplyBatchAsync(1, Upsert(UseCase1, "Fire protection"));

        Assert.Equal(2, calls);
        Assert.Equal([UseCase1], (await RowsAsync()).Select(r => r.Id));
        Assert.Equal([UseCase1], (await _projection.RowsAsync<HandledEvent>()).Select(h => h.UseCaseId));
        Assert.Equal((1L, false), await CheckpointAsync());
    }

    [Fact]
    public async Task Batch_WithoutCheckpoint_FailsAndWritesNothing()
    {
        await Assert.ThrowsAsync<CheckpointConflictException>(() =>
            _projection.ProjectorAsync(p => p.ApplyAsync([Batch(0, 1, 0, false, Upsert(UseCase1, "Fire protection"))], Ct)));

        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task TwoReaders_OnOneDatabase_SecondFailsCleanly_NoDoubleHooks()
    {
        await ReadingAsync();
        var seen = await _projection.ProjectorAsync(p => p.ReadCheckpointAsync(Topic, Ct));

        // Both readers read the checkpoint at 0 and the same messages.
        await _projection.ProjectorAsync(p => p.ApplyAsync([Batch(0, 2, seen!.Generation, false, Upsert(UseCase1, "Fire protection"))], Ct));
        await Assert.ThrowsAsync<CheckpointConflictException>(() =>
            _projection.ProjectorAsync(p => p.ApplyAsync([Batch(0, 2, seen!.Generation, false, Upsert(UseCase1, "Fire protection"), Upsert(UseCase2, "Facility"))], Ct)));
        await Assert.ThrowsAsync<CheckpointConflictException>(() =>
            _projection.ProjectorAsync(p => p.SavePositionAsync(Topic, 0, seen!.Generation, 3, Ct)));
        await Assert.ThrowsAsync<CheckpointConflictException>(() =>
            _projection.ProjectorAsync(p => p.StartRebuildAsync(Topic, "b", 0, seen, Ct)));
        await Assert.ThrowsAsync<CheckpointConflictException>(() =>
            _projection.ProjectorAsync(p => p.StartRebuildAsync(Topic, "b", 0, null, Ct)));

        Assert.Equal([UseCase1], (await RowsAsync()).Select(r => r.Id));
        Assert.Equal([UseCase1], (await _projection.RowsAsync<HandledEvent>()).Select(h => h.UseCaseId));
        Assert.Equal((2L, false), await CheckpointAsync());
    }

    [Fact]
    public async Task TwoReaders_OneEndsTheRebuildOfAnEmptyTopic_TheOtherStillRebuildingFails()
    {
        await StartRebuildAsync("a");
        var seen = (await _projection.ProjectorAsync(p => p.ReadCheckpointAsync(Topic, Ct)))!;

        // The first reader ends the rebuild at the same position; the second still takes it for a rebuild.
        await FinishRebuildAsync(0);
        await Assert.ThrowsAsync<CheckpointConflictException>(() =>
            _projection.ProjectorAsync(p => p.ApplyAsync([Batch(0, 1, seen.Generation, rebuilding: true, Upsert(UseCase1, "Fire protection"))], Ct)));
        await Assert.ThrowsAsync<CheckpointConflictException>(() =>
            _projection.ProjectorAsync(p => p.StartRebuildAsync(Topic, "b", 0, seen, Ct)));

        // Its batch would have kept the state before it and raised no hook.
        await ApplyBatchAsync(1, Upsert(UseCase1, "Fire protection"));
        Assert.Equal([(UseCase1, true)], Log.Of<UseCaseUpsertedChange>().Select(c => (c.UseCaseId, c.IsNew)));
    }

    [Fact]
    public async Task UnchangedUseCase_GetsOnlyTheNewGeneration_WithoutHook_AndTheSameGenerationWritesNothing()
    {
        await ReadingAsync();
        await ApplyBatchAsync(1, Upsert(UseCase1, "Fire protection", "Fire ratings"));
        var (written, _) = await StampAsync();
        Log.Clear();

        var second = await StartRebuildAsync("b");
        await ApplyBatchAsync(1, Upsert(UseCase1, "Fire protection", "Fire ratings"));
        await FinishRebuildAsync(2);

        Assert.Empty(Log.Batches);
        Assert.Equal((UseCase1, "Fire protection", second), Assert.Single(await RowsAsync()));
        var (updatedAt, version) = await StampAsync();
        Assert.Equal(written, updatedAt);

        // The same content and generation again: the row is not written at all.
        await ApplyBatchAsync(3, Upsert(UseCase1, "Fire protection", "Fire ratings"));
        Assert.Equal(version, (await StampAsync()).Version);
    }

    [Fact]
    public async Task Rebuild_OverUncompactedHistory_EmitsOnlyNetChanges()
    {
        var f = Ids(1)[0];
        await ReadingAsync();
        await ApplyBatchAsync(4, Upsert(UseCase1, "A"), Upsert(UseCase2, "B"), Upsert(UseCase3, "C"), Upsert(UseCase5, "E"));
        Log.Clear();

        // The topic again from its start, with every intermediate state of the last day.
        await StartRebuildAsync("b");
        await ApplyBatchAsync(4, Upsert(UseCase1, "A old"), Upsert(UseCase2, "B"), Delete(UseCase3), Upsert(UseCase4, "D"));
        await ApplyBatchAsync(10, Delete(UseCase1), Upsert(UseCase1, "A"), Delete(UseCase4), Upsert(UseCase3, "C"), Upsert(UseCase2, "B2"), Upsert(f, "F"));
        Assert.Empty(Log.Batches);

        await FinishRebuildAsync(11);

        // 1: deleted and recreated as before; 3: deleted and recreated; 4: created and deleted; 5: not on the topic.
        var call = Assert.Single(Log.Batches);
        Assert.Equal([(UseCase2, "B2", false), (f, "F", true)], call.UpsertedUseCases.Select(c => (c.UseCaseId, c.Name, c.IsNew)));
        Assert.Equal([UseCase5], call.DeletedUseCases.Select(c => c.UseCaseId));
        Assert.Equal([(UseCase1, "A"), (UseCase2, "B2"), (UseCase3, "C"), (f, "F")], (await RowsAsync()).Select(r => (r.Id, r.Name)));
        Assert.Equal((11L, false), await CheckpointAsync());
        Assert.Empty(await _projection.RowsAsync<UseCaseRebuildEntry>());
    }

    [Fact]
    public async Task CrashMidRebuild_ThenResume_EmitsTheCorrectNetChanges()
    {
        await ReadingAsync();
        await ApplyBatchAsync(3, Upsert(UseCase1, "A"), Upsert(UseCase2, "B"), Upsert(UseCase3, "C"));
        Log.Clear();
        await StartRebuildAsync("b");
        await ApplyBatchAsync(3, Delete(UseCase1), Upsert(UseCase2, "B tmp"), Upsert(UseCase4, "D tmp"));

        // The process stops here; the reader resumes the rebuild at its saved position, in its generation.
        Assert.Equal((3L, true), await CheckpointAsync());
        await ApplyBatchAsync(6, Upsert(UseCase1, "A"), Upsert(UseCase2, "B"), Delete(UseCase4));
        await FinishRebuildAsync(7);

        var call = Assert.Single(Log.Batches);
        Assert.Empty(call.UpsertedUseCases);
        Assert.Equal([UseCase3], call.DeletedUseCases.Select(c => c.UseCaseId));
    }

    [Fact]
    public async Task CrashMidRebuild_ThenANewRebuild_EmitsTheNetChangesAgainstTheStateBeforeTheFirst()
    {
        await ReadingAsync();
        await ApplyBatchAsync(3, Upsert(UseCase1, "A"), Upsert(UseCase2, "B"), Upsert(UseCase3, "C"));
        Log.Clear();
        var first = await StartRebuildAsync("b");
        await ApplyBatchAsync(3, Delete(UseCase1), Upsert(UseCase2, "B tmp"), Upsert(UseCase4, "D tmp"));

        // The topic was recreated meanwhile: another rebuild, over the remains of the first.
        var second = await StartRebuildAsync("c");
        Assert.True(second > first);
        await ApplyBatchAsync(3, Upsert(UseCase1, "A"), Upsert(UseCase2, "B2"), Upsert(UseCase4, "D"));
        await FinishRebuildAsync(4);

        var call = Assert.Single(Log.Batches);
        Assert.Equal([(UseCase2, false), (UseCase4, true)], call.UpsertedUseCases.Select(c => (c.UseCaseId, c.IsNew)));
        Assert.Equal([UseCase3], call.DeletedUseCases.Select(c => c.UseCaseId));
        Assert.Equal([UseCase1, UseCase2, UseCase4], (await RowsAsync()).Select(r => r.Id));
    }

    [Fact]
    public async Task FinishRebuild_InBlocks_AHandlerFailingInALaterBlock_ResumesWithoutLosingOrRepeatingChanges()
    {
        var gone = Ids(BlockSize + 2);
        await ReadingAsync();
        await ApplyBatchAsync(5, [Upsert(UseCase1, "A"), .. gone.Select(id => Upsert(id, "G"))]);
        Log.Clear();
        await StartRebuildAsync("b");
        await ApplyBatchAsync(1, Upsert(UseCase1, "A2"));
        Log.FailWhen = c => c is UseCaseDeletedChange { UseCaseId: var id } && id == gone[^1];

        await Assert.ThrowsAsync<InvalidOperationException>(() => FinishRebuildAsync(2));

        // The first block is reported and committed; the rest, and the end of the rebuild, are not.
        Assert.Equal([BlockSize], Log.Batches.Select(b => b.UpsertedUseCases.Count + b.DeletedUseCases.Count));
        Assert.Equal((1L, true), await CheckpointAsync());

        Log.FailWhen = null;
        await FinishRebuildAsync(2);

        Assert.Equal([UseCase1], Log.Of<UseCaseUpsertedChange>().Select(c => c.UseCaseId));
        Assert.Equal(gone, Log.Of<UseCaseDeletedChange>().Select(c => c.UseCaseId).Order());
        Assert.Equal(2, Log.Batches.Count);
        Assert.Equal([UseCase1], (await RowsAsync()).Select(r => r.Id));
        Assert.Equal((2L, false), await CheckpointAsync());
    }

    [Fact]
    public async Task Rebuild_ThatWritesNothing_DeletesEverything_WhenFinished()
    {
        await ReadingAsync();
        await ApplyBatchAsync(2, Upsert(UseCase1, "A"), Upsert(UseCase2, "B"));
        Log.Clear();
        await StartRebuildAsync("b");

        await FinishRebuildAsync(4);

        Assert.Equal([UseCase1, UseCase2], Log.Of<UseCaseDeletedChange>().Select(c => c.UseCaseId));
        Assert.Empty(await RowsAsync());
        Assert.Equal((4L, false), await CheckpointAsync());
    }

    [Fact]
    public async Task StartRebuild_TakesAGenerationAboveTheCheckpointAndEveryRow()
    {
        Assert.Equal(1, await StartRebuildAsync("a"));
        await _projection.DbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE usecase_checkpoint SET generation = 7", Ct));
        await ApplyBatchAsync(1, Upsert(UseCase1, "Fire protection"));

        Assert.Equal(8, await StartRebuildAsync("a"));
        Assert.Equal(9, await StartRebuildAsync("a"));
        // A checkpoint deleted by hand: still above the rows.
        await _projection.DbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM usecase_checkpoint", Ct));
        Assert.Equal(8, await StartRebuildAsync("a"));
    }

    [Fact]
    public async Task TestApi_Upserted_StoresTheUseCaseAndRaisesTheHook()
    {
        await _projection.ApplyAsync(Upsert(UseCase1, "Fire protection", "Fire ratings"));

        var row = Assert.Single(await _projection.RowsAsync<ProjectedUseCase>());
        Assert.Equal((UseCase1, "Fire protection", "Fire ratings"), (row.UseCaseId, row.Name, row.Description));
        var change = Assert.Single(Log.Of<UseCaseUpsertedChange>());
        Assert.Equal((UseCase1, "Fire protection", "Fire ratings", true), (change.UseCaseId, change.Name, change.Description, change.IsNew));
    }

    [Fact]
    public async Task TestApi_UpsertedAgain_ReplacesOnlyChangedContent_AndRaisesTheHookOnlyThen()
    {
        await _projection.ApplyAsync(Upsert(UseCase1, "Fire protection", "Fire ratings"), Upsert(UseCase2, "Facility"));

        await _projection.ApplyAsync(Upsert(UseCase1, "Fire safety"), Upsert(UseCase2, "Facility"));

        var rows = (await _projection.RowsAsync<ProjectedUseCase>()).OrderBy(r => r.UseCaseId).Select(r => (r.UseCaseId, r.Name, r.Description));
        Assert.Equal([(UseCase1, "Fire safety", (string?)null), (UseCase2, "Facility", null)], rows);
        Assert.Equal([(UseCase1, true), (UseCase2, true), (UseCase1, false)], Log.Of<UseCaseUpsertedChange>().Select(c => (c.UseCaseId, c.IsNew)));
    }

    [Fact]
    public async Task TestApi_Deleted_RemovesTheUseCase_AndRaisesTheHookOnlyWhenHeld()
    {
        await _projection.ApplyAsync(Upsert(UseCase1, "Fire protection"), Upsert(UseCase2, "Facility"));

        await _projection.ApplyAsync(Delete(UseCase1), Delete(UseCase3));

        Assert.Equal(UseCase2, Assert.Single(await _projection.RowsAsync<ProjectedUseCase>()).UseCaseId);
        Assert.Equal(UseCase1, Assert.Single(Log.Of<UseCaseDeletedChange>()).UseCaseId);
    }

    [Fact]
    public async Task TestApi_HandlerFails_RollsBackTheProjectionAndTheHandlersWrites()
    {
        Log.FailuresLeft = 1;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _projection.ApplyAsync(Upsert(UseCase1, "Fire protection")));

        Assert.Empty(await _projection.RowsAsync<ProjectedUseCase>());
        Assert.Empty(await _projection.RowsAsync<HandledEvent>());
    }

    [Fact]
    public async Task TestApi_InTheCallersTransaction_KeepsItOpen()
    {
        await using var scope = _projection.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();
        var projector = scope.ServiceProvider.GetRequiredService<Testing.IUseCaseProjector>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        await projector.ApplyAsync(Upsert(UseCase1, "Fire protection"), Ct);
        await projector.ApplyAsync(Delete(UseCase1), Ct);
        await projector.ApplyAsync(Upsert(UseCase2, "Facility"), Ct);

        Assert.Same(transaction, db.Database.CurrentTransaction);
        await transaction.RollbackAsync(Ct);
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task TestApi_DuringARebuild_WritesItsGeneration_SoTheSweepKeepsIt()
    {
        var generation = await StartRebuildAsync("a");

        await _projection.ApplyAsync(Upsert(UseCase1, "Fire protection"));
        Assert.Empty(Log.Batches);
        await FinishRebuildAsync(1);

        Assert.Equal([(UseCase1, "Fire protection", generation)], await RowsAsync());
        Assert.Equal([(UseCase1, true)], Log.Of<UseCaseUpsertedChange>().Select(c => (c.UseCaseId, c.IsNew)));
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000", "Fire protection")]
    [InlineData("11111111-1111-1111-1111-111111111111", "")]
    public async Task TestApi_EventTheReaderWouldSkip_ThrowsFormatException(string useCaseId, string name)
    {
        await Assert.ThrowsAsync<FormatException>(() => _projection.ApplyAsync(new UseCaseUpserted { UseCaseId = Guid.Parse(useCaseId), Name = name }));
    }

    [Fact]
    public async Task TestApi_DeleteWithoutId_ThrowsFormatException()
    {
        await Assert.ThrowsAsync<FormatException>(() => _projection.ApplyAsync(new UseCaseDeleted()));
    }

    /// <summary>A checkpoint at 0 that is not rebuilding, as after a rebuild of an empty topic.</summary>
    private async Task ReadingAsync()
    {
        await StartRebuildAsync("a");
        await FinishRebuildAsync(0);
        Log.Clear();
    }

    private Task<long> StartRebuildAsync(string topicId) => _projection.ProjectorAsync(async p =>
        await p.StartRebuildAsync(Topic, topicId, 0, await p.ReadCheckpointAsync(Topic, Ct), Ct));

    /// <summary>Applies a batch from the stored position to <paramref name="next"/>, as the reader does.</summary>
    private Task ApplyBatchAsync(long next, params UseCaseEvent[] events) => _projection.ProjectorAsync(async p =>
    {
        var checkpoint = (await p.ReadCheckpointAsync(Topic, Ct))!;
        await p.ApplyAsync([Batch(checkpoint.NextOffset, next, checkpoint.Generation, checkpoint.Rebuilding, events)], Ct);
    });

    private Task FinishRebuildAsync(long next) => _projection.ProjectorAsync(async p =>
    {
        var checkpoint = (await p.ReadCheckpointAsync(Topic, Ct))!;
        await p.FinishRebuildAsync(Topic, checkpoint.NextOffset, checkpoint.Generation, next, Ct);
    });

    private static TopicBatch Batch(long from, long next, long generation, bool rebuilding, params UseCaseEvent[] events) =>
        new(Topic, from, next, generation, rebuilding, events.Select(Message).ToList());

    private async Task<(long Next, bool Rebuilding)> CheckpointAsync()
    {
        var checkpoint = Assert.Single(await _projection.RowsAsync<UseCaseCheckpoint>());
        return (checkpoint.NextOffset, checkpoint.Rebuilding);
    }

    /// <summary>When the row of <see cref="TestEvents.UseCase1"/> last changed its content, and its row version.</summary>
    private async Task<(DateTimeOffset UpdatedAt, long Version)> StampAsync()
    {
        var updatedAt = (await _projection.RowsAsync<ProjectedUseCase>()).Single(u => u.UseCaseId == UseCase1).UpdatedAt;
        var version = await _projection.DbAsync(db => db.Database
            .SqlQueryRaw<long>("SELECT xmin::text::bigint AS \"Value\" FROM usecase_use_case").SingleAsync(Ct));
        return (updatedAt, version);
    }

    private Task<List<(Guid Id, string Name, long Generation)>> RowsAsync() => _projection.DbAsync(async db =>
    {
        var rows = await db.Set<ProjectedUseCase>().OrderBy(u => u.UseCaseId)
            .Select(u => new { u.UseCaseId, u.Name, Generation = EF.Property<long>(u, "Generation") })
            .ToListAsync(Ct);
        return rows.Select(r => (r.UseCaseId, r.Name, r.Generation)).ToList();
    });
}
