// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.ComponentModel.DataAnnotations.Schema;
using Gaeco.UseCase.Projection.Entities;
using Gaeco.UseCase.Projection.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Gaeco.UseCase.Contracts;
using static Gaeco.UseCase.Projection.Internal.ProjectionDb;
using static Gaeco.UseCase.Projection.UseCaseProjectionModelBuilderExtensions;

namespace Gaeco.UseCase.Projection.Internal;

/// <summary>The projected content of a use case, hashed for <see cref="ContentHash"/>.</summary>
internal sealed record UseCaseContent(string Name, string? Description);

/// <summary>
/// A decoded message: the use case and its new state with its content hash, or a null state for a
/// tombstone.
/// </summary>
internal sealed record UseCaseMessage(Guid UseCaseId, UseCaseUpserted? State, string? ContentHash)
{
    /// <summary>The message of an event.</summary>
    /// <exception cref="FormatException">The id is missing, or an upsert has no name.</exception>
    public static UseCaseMessage From(UseCaseEvent useCaseEvent)
    {
        var id = useCaseEvent.UseCaseId;
        if (id == Guid.Empty)
            throw new FormatException("An event without a UseCaseId.");
        return useCaseEvent switch
        {
            UseCaseDeleted => new(id, null, null),
            UseCaseUpserted { Name: null or "" } => throw new FormatException($"{nameof(UseCaseUpserted)} without a Name."),
            UseCaseUpserted upserted => new(id, upserted, Internal.ContentHash.Of(new UseCaseContent(upserted.Name, upserted.Description))),
            _ => throw new FormatException($"{useCaseEvent.GetType().Name} is no event of the use case topic."),
        };
    }
}

/// <summary>The decoded messages of one topic in a polled batch, and the read position before and after them.</summary>
internal sealed record TopicBatch(string Topic, long From, long Next, long Generation, bool Rebuilding, IReadOnlyList<UseCaseMessage> Messages);

/// <summary>A row the upsert wrote.</summary>
internal sealed class UpsertedRow
{
    [Column("use_case_id")]
    public Guid UseCaseId { get; set; }

    [Column("is_new")]
    public bool IsNew { get; set; }
}

/// <summary>A use case at the end of a rebuild: its state before the rebuild against its state now.</summary>
internal sealed class NetChangeRow
{
    [Column("use_case_id")]
    public Guid UseCaseId { get; set; }

    [Column("changed")]
    public bool Changed { get; set; }

    [Column("was_absent")]
    public bool WasAbsent { get; set; }

    [Column("is_absent")]
    public bool IsAbsent { get; set; }

    [Column("name")]
    public string? Name { get; set; }

    [Column("description")]
    public string? Description { get; set; }
}

/// <summary>
/// Writes the projection: batches with their read positions, the start of a rebuild and its end.
/// </summary>
/// <remarks>
/// <para>
/// Every message holds the full state of its use case, so within a batch only the last message per use
/// case counts. Rows are written set-based (<c>unnest</c>, <c>ON CONFLICT</c>, <c>RETURNING</c>), each
/// stamped with the generation of the checkpoint; a row with the same <see cref="ContentHash"/> gets only
/// that, and is no change. Then the handlers run once with what changed, and <c>SaveChanges</c> writes
/// what they changed.
/// </para>
/// <para>
/// A rebuild runs no handlers while it reads. Before it first writes a use case, it keeps the use case's
/// content hash (null if absent) in <c>{prefix}use_case_rebuild</c>. At its end it deletes the rows it
/// did not write, keeping their hash the same way, and then compares every kept hash with the row now:
/// only the difference reaches the handlers. The hashes commit with the data, so a crash loses nothing;
/// the next rebuild keeps the hashes already there.
/// </para>
/// </remarks>
internal sealed class UseCaseProjector<TDbContext>(
    TDbContext db,
    IEnumerable<IUseCaseProjectionHandler> handlers,
    IOptions<UseCaseProjectionOptions> options) : IUseCaseProjector
    where TDbContext : DbContext
{
    /// <summary>The most use cases the end of a rebuild deletes or reports in one transaction.</summary>
    internal const int BlockSize = 1000;

    private readonly IUseCaseProjectionHandler[] _handlers = handlers.ToArray();
    private readonly UseCaseCheckpoints _checkpoints = new(db, options.Value.ConsumerGroup!);

    public Task<UseCaseCheckpoint?> ReadCheckpointAsync(string topic, CancellationToken ct) => _checkpoints.ReadAsync(topic, ct);

    /// <summary>Whether the projection holds rows of the topic.</summary>
    public Task<bool> HasRowsAsync(string topic, CancellationToken ct) => db.Set<ProjectedUseCase>().AnyAsync(ct);

    /// <inheritdoc cref="UseCaseCheckpoints.StartRebuildAsync"/>
    public Task<long> StartRebuildAsync(string topic, string? topicId, long from, UseCaseCheckpoint? seen, CancellationToken ct) =>
        db.InTransactionAsync(async token =>
        {
            var highest = await db.Set<ProjectedUseCase>().MaxAsync(u => (long?)EF.Property<long>(u, Generation), token) ?? 0;
            return await _checkpoints.StartRebuildAsync(topic, topicId, from, seen, highest, token);
        }, ct);

    /// <summary>Applies the batches and moves their read positions, in one transaction, with the handlers.</summary>
    /// <exception cref="CheckpointConflictException">Another reader moved a position.</exception>
    public Task ApplyAsync(IReadOnlyList<TopicBatch> batches, CancellationToken ct) => ApplyAsync(batches, new BatchTimings(), ct);

    /// <inheritdoc cref="ApplyAsync(IReadOnlyList{TopicBatch}, CancellationToken)"/>
    /// <param name="batches">The batches, one per topic.</param>
    /// <param name="timings">Collects where the time went.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task ApplyAsync(IReadOnlyList<TopicBatch> batches, BatchTimings timings, CancellationToken ct)
    {
        await db.InTransactionAsync(async token =>
        {
            timings.Start();
            foreach (var batch in batches)
            {
                // First: a second reader fails here, before it writes anything.
                await _checkpoints.MoveAsync(batch.Topic, batch.From, batch.Generation, batch.Rebuilding, batch.Next, endRebuild: false, token);
                var changes = await WriteAsync(batch.Messages, batch.Generation, batch.Rebuilding, token);
                timings.Written(batch.Topic);
                await NotifyAsync(changes, token);
                timings.Handled();
            }
        }, ct);
        timings.Committed();
    }

    /// <summary>Tells the handlers that the reader is at the end of the topic and saves what they changed.</summary>
    public Task CaughtUpAsync(string topic, CancellationToken ct) => _handlers.Length == 0 ? Task.CompletedTask
        : db.InTransactionAsync(async token =>
        {
            foreach (var handler in _handlers)
                await handler.OnCaughtUpAsync(topic, token);
            await db.SaveChangesAsync(token);
        }, ct);

    /// <summary>Moves the read position past offsets without data.</summary>
    public Task SavePositionAsync(string topic, long from, long generation, long next, CancellationToken ct) =>
        db.InTransactionAsync(token => _checkpoints.MoveAsync(topic, from, generation, rebuilding: false, next, endRebuild: false, token), ct);

    /// <summary>
    /// Ends a rebuild at the end of the topic: deletes the rows it did not write, then reports the net
    /// change of each use case, <see cref="BlockSize"/> per transaction; the last one sets the read
    /// position and ends the rebuild. A crash in between resumes here.
    /// </summary>
    /// <remarks>
    /// Each block first claims the checkpoint, unchanged: blocks of two readers cannot interleave, and
    /// the one that is no longer at <paramref name="from"/> fails.
    /// </remarks>
    public async Task FinishRebuildAsync(string topic, long from, long generation, long next, CancellationToken ct)
    {
        var table = db.Table<ProjectedUseCase>();
        var rebuild = db.Table<UseCaseRebuildEntry>();
        Task ClaimAsync(CancellationToken token) => _checkpoints.MoveAsync(topic, from, generation, rebuilding: true, from, endRebuild: false, token);

        // Keyset paging: each block starts after the last one, so deleted rows are not scanned again.
        Guid? after = null;
        while (true)
        {
            var gone = await db.InTransactionAsync(async token =>
            {
                await ClaimAsync(token);
                return await db.Database.SqlQueryRaw<Guid>($"""
                WITH gone AS (
                    DELETE FROM {table} AS t WHERE t.use_case_id IN (
                        SELECT use_case_id FROM {table} WHERE generation < @g {After(after)} ORDER BY use_case_id LIMIT {BlockSize})
                    RETURNING t.use_case_id, t.content_hash),
                kept AS (
                    INSERT INTO {rebuild} (use_case_id, content_hash) SELECT use_case_id, content_hash FROM gone
                    ON CONFLICT (use_case_id) DO NOTHING)
                SELECT use_case_id AS "Value" FROM gone ORDER BY use_case_id
                """, [Parameter("g", generation), .. AfterParameter(after)]).ToListAsync(token);
            }, ct);
            if (gone.Count < BlockSize)
                break;
            after = gone[^1];
        }

        after = null;
        while (true)
        {
            var rows = await db.InTransactionAsync(async token =>
            {
                await ClaimAsync(token);
                var rows = await db.Database.SqlQueryRaw<NetChangeRow>($"""
                    WITH done AS (
                        DELETE FROM {rebuild} AS r WHERE r.use_case_id IN (
                            SELECT use_case_id FROM {rebuild} WHERE true {After(after)} ORDER BY use_case_id LIMIT {BlockSize})
                        RETURNING r.use_case_id, r.content_hash)
                    SELECT d.use_case_id, d.content_hash IS DISTINCT FROM t.content_hash AS changed,
                        d.content_hash IS NULL AS was_absent, t.use_case_id IS NULL AS is_absent, t.name, t.description
                    FROM done d LEFT JOIN {table} t ON t.use_case_id = d.use_case_id
                    ORDER BY d.use_case_id
                    """, AfterParameter(after)).ToListAsync(token);
                var changed = rows.Where(r => r.Changed).ToList();
                await NotifyAsync(new UseCaseChanges
                {
                    UpsertedUseCases = changed.Where(r => !r.IsAbsent)
                        .Select(r => new UseCaseUpsertedChange { UseCaseId = r.UseCaseId, Name = r.Name!, Description = r.Description, IsNew = r.WasAbsent })
                        .ToList(),
                    DeletedUseCases = changed.Where(r => r.IsAbsent).Select(r => new UseCaseDeletedChange { UseCaseId = r.UseCaseId }).ToList(),
                }, token);
                if (rows.Count < BlockSize)
                    await _checkpoints.MoveAsync(topic, from, generation, rebuilding: true, next, endRebuild: true, token);
                return rows;
            }, ct);
            if (rows.Count < BlockSize)
                return;
            after = rows[^1].UseCaseId;
        }
    }

    async Task IUseCaseProjector.ApplyAsync(UseCaseEvent useCaseEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(useCaseEvent);
        var message = UseCaseMessage.From(useCaseEvent);
        await db.InTransactionAsync(async ct =>
        {
            var checkpoint = await _checkpoints.ReadAsync(UseCaseTopics.UseCases, ct);
            await NotifyAsync(await WriteAsync([message], checkpoint?.Generation ?? 0, checkpoint?.Rebuilding ?? false, ct), ct);
        }, cancellationToken);
    }

    /// <summary>
    /// Writes the last message of each use case: a delete for a tombstone, an upsert otherwise. Returns
    /// what changed, in message order; nothing during a rebuild, which keeps the state before it instead.
    /// </summary>
    private async Task<UseCaseChanges> WriteAsync(IReadOnlyList<UseCaseMessage> messages, long generation, bool rebuilding, CancellationToken ct)
    {
        var latest = LastPerKey(messages, m => m.UseCaseId);
        if (latest.Count == 0)
            return new UseCaseChanges();
        var table = db.Table<ProjectedUseCase>();

        if (rebuilding)
        {
            await db.Database.ExecuteSqlRawAsync($"""
                INSERT INTO {db.Table<UseCaseRebuildEntry>()} (use_case_id, content_hash)
                SELECT x.id, t.content_hash FROM unnest(@ids) AS x(id) LEFT JOIN {table} t ON t.use_case_id = x.id
                ON CONFLICT (use_case_id) DO NOTHING
                """, [Parameter("ids", latest.Select(m => m.UseCaseId).ToArray())], ct);
        }

        var tombstones = latest.Where(m => m.State is null).Select(m => m.UseCaseId).ToArray();
        var deleted = tombstones.Length == 0 ? [] : (await db.Database.SqlQueryRaw<Guid>(
            $"""DELETE FROM {table} WHERE use_case_id = ANY(@ids) RETURNING use_case_id AS "Value" """,
            Parameter("ids", tombstones)).ToListAsync(ct)).ToHashSet();

        // A changed or new row is written in full; an unchanged one gets only the generation, if it has another.
        var live = latest.Where(m => m.State is not null).ToArray();
        var written = live.Length == 0 ? [] : (await db.Database.SqlQueryRaw<UpsertedRow>($"""
            WITH x AS (
                SELECT x.id, x.name, x.description, x.content_hash, t.use_case_id IS NULL AS is_new
                FROM unnest(@ids, @names, @descriptions, @hashes) AS x(id, name, description, content_hash)
                LEFT JOIN {table} t ON t.use_case_id = x.id),
            written AS (
                INSERT INTO {table} AS t (use_case_id, name, description, content_hash, updated_at, generation)
                SELECT x.id, x.name, x.description, x.content_hash, now(), @g FROM x
                ON CONFLICT (use_case_id) DO UPDATE SET name = excluded.name, description = excluded.description,
                    content_hash = excluded.content_hash, updated_at = excluded.updated_at, generation = excluded.generation
                WHERE t.content_hash IS DISTINCT FROM excluded.content_hash
                RETURNING t.use_case_id),
            stamped AS (
                UPDATE {table} t SET generation = @g FROM x
                WHERE t.use_case_id = x.id AND t.generation <> @g AND x.id NOT IN (SELECT use_case_id FROM written))
            SELECT x.id AS use_case_id, x.is_new FROM x JOIN written w ON w.use_case_id = x.id
            """,
            Parameter("ids", live.Select(m => m.UseCaseId).ToArray()),
            Parameter("names", live.Select(m => m.State!.Name).ToArray()),
            Parameter("descriptions", live.Select(m => m.State!.Description).ToArray()),
            Parameter("hashes", live.Select(m => m.ContentHash!).ToArray()),
            Parameter("g", generation)).ToListAsync(ct)).ToDictionary(r => r.UseCaseId, r => r.IsNew);

        if (rebuilding)
            return new UseCaseChanges();
        return new UseCaseChanges
        {
            UpsertedUseCases = live.Where(m => written.ContainsKey(m.UseCaseId))
                .Select(m => new UseCaseUpsertedChange { UseCaseId = m.UseCaseId, Name = m.State!.Name, Description = m.State.Description, IsNew = written[m.UseCaseId] })
                .ToList(),
            DeletedUseCases = tombstones.Where(deleted.Contains).Select(id => new UseCaseDeletedChange { UseCaseId = id }).ToList(),
        };
    }

    /// <summary>The last message of each key, in the order of these last messages.</summary>
    internal static List<T> LastPerKey<T, TKey>(IReadOnlyList<T> messages, Func<T, TKey> key) where TKey : notnull
    {
        var seen = new HashSet<TKey>();
        var last = new List<T>(messages.Count);
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (seen.Add(key(messages[i])))
                last.Add(messages[i]);
        }
        last.Reverse();
        return last;
    }

    /// <summary>The keyset condition of a block after <paramref name="after"/>, parameter <c>@after</c>.</summary>
    private static string After(Guid? after) => after is null ? "" : "AND use_case_id > @after";

    private static object[] AfterParameter(Guid? after) => after is null ? [] : [Parameter("after", after.Value)];

    /// <summary>Runs the handlers, in registration order, on what a batch changed and saves what they changed.</summary>
    private async Task NotifyAsync(UseCaseChanges changes, CancellationToken ct)
    {
        if (_handlers.Length == 0 || changes.IsEmpty)
            return;
        foreach (var handler in _handlers)
            await handler.OnBatchAppliedAsync(changes, ct);
        // What the handlers changed through the shared DbContext.
        await db.SaveChangesAsync(ct);
    }
}
