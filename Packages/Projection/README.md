# Gaeco.UseCase.Projection

Keeps a projection of the gaeco use cases (package `Gaeco.UseCase.Contracts`, topic
`ekkodale.gaeco.core-use-case.public.usecases`) in the consuming service's own PostgreSQL database. It
follows the reading rules of the gaeco event contract
([`docs/developer/06-contract.md`](https://github.com/gaeco-ekkodale/core-event-router/blob/main/docs/developer/06-contract.md)
in the core-event-router repository); nothing in it is needed to read the topic with any other Kafka client.

## Installation

The package is published to GitHub Packages (gaeco-ekkodale,
`https://nuget.pkg.github.com/gaeco-ekkodale/index.json`, source mapping `Gaeco.*`); restoring needs a
GitHub token with `read:packages`. Credentials never go into a committed `nuget.config`. It targets .NET 10, EF Core 10
and PostgreSQL (`Npgsql.EntityFrameworkCore.PostgreSQL`) and brings `Gaeco.UseCase.Contracts` along.

```xml
<PackageReference Include="Gaeco.UseCase.Projection" Version="..." />
```

## Setup

```csharp
builder.Services.AddDbContext<MyDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.AddUseCaseProjection<MyDbContext>(o =>
{
    o.ConsumerGroup = "app-my-service.usecase";              // also the Kafka client id
    o.BootstrapServers = builder.Configuration["KAFKA_ADDRESS"];
    o.ConfigureKafka = config => { /* SASL/OAUTHBEARER login, see the contract */ };
});
builder.Services.AddUseCaseProjectionHandler<MyHandler>();   // optional, any number

// MyDbContext.OnModelCreating
modelBuilder.ApplyUseCaseProjection(tablePrefix: "usecase_", schema: null);
```

Then add a migration. `ConsumerGroup` and `BootstrapServers` are required. One projection per
service, and **one running reader per database**: a second reader on the same database fails each
batch it tries to save and restarts (see the checkpoint below), so it never applies anything twice.

## Tables

Names are snake_case; the prefix is lowercase letters, digits and `_`, ending with `_`. Constraints
have EF's default names. There are no foreign keys.

| Table | Columns |
|---|---|
| `{prefix}use_case` | `use_case_id` (`uuid`, key), `name`, `description` (null if none), `updated_at` (when the content last changed), `content_hash` and `generation` (no properties) |
| `{prefix}checkpoint` | `topic` (`COLLATE "C"`) and `partition` (key), `next_offset`, `topic_id`, `generation`, `rebuilding`, `consumer_group` (information), `updated_at` |
| `{prefix}use_case_rebuild` | `use_case_id` (key), `content_hash`; the state before a running rebuild, empty otherwise |

A migration that rewrites a table should end with `ANALYZE` of it.

## How it reads

- `isolation.level=read_committed`, `auto.offset.reset=error`, `enable.partition.eof=true`,
  `enable.auto.offset.store=false`, `fetch.queue.backoff.ms=0`, `fetch.wait.max.ms=5000`,
  `client.id` = the consumer group.
  These settings are applied after `ConfigureKafka`, so the service cannot change them; it adds the
  login and, if it must, other settings such as the fetch sizes.
  The reader assigns partition 0 itself; there is no group rebalance. librdkafka's log and errors go
  to `ILogger`, as the state of the connection rather than each event: one warning when the reader's
  clients lose every broker (`Local_AllBrokersDown`) and one information when the broker answers
  again (a message, the end of a partition or an admin request). librdkafka reconnects by itself; its
  failed attempts (`Local_Transport`, `Local_Resolve`, `Local_TimedOut`, log facilities `FAIL`,
  `ERROR`, `OIDC`) are logged at `Debug`. Fatal errors are always logged, login and ACL errors at
  `Error` and other errors at `Warning`, each once until its message changes or the broker is reached
  again.
- **Position.** The next offset, the Kafka topic id and the rebuild generation are stored in
  `{prefix}checkpoint`, in the same transaction as the data. Each save is conditional on the
  checkpoint as the reader last saw it (position, generation, rebuild mark); if another reader changed
  it, the transaction rolls back and the reader starts over. After saving, the reader stores the
  offset in the client, which commits it to the consumer group for monitoring only.
- **Batches.** Up to 2000 messages or 16 MB of what is fetched already, one transaction per batch.
  Per use case the last message of the batch counts: an upsert writes the use case, a tombstone (null
  value) deletes it. Writes are set-based (`unnest`, `INSERT … ON CONFLICT … DO UPDATE … WHERE
  content_hash IS DISTINCT FROM`, `RETURNING`) through the DbContext, so its logging, command timeout
  and interceptors apply.
- **Unchanged content.** Every row stores `content_hash`, the SHA-256 of its projected content as
  JSON (name and description). An upsert with the stored hash only takes the current generation and
  is no change, however its body is written: the order of its properties and properties the reader
  does not project make no difference. The end of a rebuild compares the same hashes.
- **Decoding.** `UseCaseEventJson.Read(key, ce_type, value)` of the contract package. The key is the
  identity and the ids are compared as GUIDs: a body without an id takes the key, a body with another
  id is skipped. A message that cannot be decoded (no key, a key or body id that is no GUID, no JSON,
  no name) is logged as an error and skipped. The type comes before the key: a message of a newer
  contract version (an unknown `ce_type`, or a tombstone whose key is no use case key) is skipped
  with a debug log, whatever its key. Both log
  `Skipping {TopicPartitionOffset} ({EventType}, key {Key}): {Reason}`.
- **Batch log.** Every applied batch is logged at `Information`: its messages and milliseconds,
  split into decoding, writing, handlers and commit, and per topic the messages, tombstones and
  write time.
- **Rebuild.** A topic without a stored position, with another topic id, with a position outside the
  partition, or with unread messages older than its `delete.retention.ms` (`offsetsForTimes`; compaction
  may have removed tombstones among them) is read again from its start under a new generation. The use cases stay readable
  meanwhile and no handler runs. At the end of the committed data, the use cases the rebuild did not
  write are deleted, 1000 per transaction, and the handlers get the net change of every use case
  against the state before the rebuild, 1000 per call. An interrupted rebuild resumes at its stored
  position, unless its unread messages are older than `delete.retention.ms`; then it starts over. The
  state before it is kept in `{prefix}use_case_rebuild` and survives a crash.
- **Empty topic.** A rebuild that reaches the end without having read a message (aborted
  transactions read nothing; tombstones, unknown and malformed messages count) never deletes use cases:
  it keeps them while there are any, with `Rebuilding` true and `CaughtUp` false, and waits for
  messages, e.g. after Kafka lost its data, until core-use-case republishes. A topic that does not
  exist counts the same way; the reader looks for it again after 1, 2, 4 … up to 60 s.
- **Broker requests.** The reader asks the broker only when it assigns a topic: on start, on restart
  and when a missing topic appears. The watermarks and `offsetsForTimes` come from the consumer; the
  topic id (`DescribeTopics`) and `delete.retention.ms` (`DescribeConfigs`) from an admin client on
  the consumer's connection and login (`DependentAdminClientBuilder`), with no settings of its own.
  On that connection a request waits behind a fetch the broker holds, up to `fetch.wait.max.ms`. An
  idle reader keeps one fetch open, which the broker answers as soon as data arrives, or empty after
  `fetch.wait.max.ms`. A topic is at its end once the reader has consumed up to the high watermark of
  the last fetch answer (with an open transaction, at the end event).
- **Topic id.** The reader compares the topic id with the stored one when it assigns the topic, and
  only then; never on a timer. A topic recreated empty or shorter than the read position fails the
  next fetch (offset out of range); a deleted topic reaches the client's error handler after
  `topic.metadata.propagation.max.ms` (30 s, `UnknownTopicOrPart` or `Local_UnknownPartition`). Both
  restart the reader, which compares the topic id again.
- **Restart.** A read position outside the partition, or a topic deleted or recreated, restarts the
  reader, which then decides as on start. Any other failure, i.e. a database error or a handler that
  throws, restarts it after 1, 2, 4 … up to 60 s; `LastError` shows it.

## Hooks

`IUseCaseProjectionHandler` (scoped) has `OnBatchAppliedAsync(UseCaseChanges, CancellationToken)`:

| List | Holds |
|---|---|
| `UpsertedUseCases` | `UseCaseUpsertedChange`: id, name, description and `IsNew`; not unchanged content. |
| `DeletedUseCases` | `UseCaseDeletedChange`: deleted by a tombstone, or not found by a rebuild. |

- One call per applied batch, with each list in message order; a batch that changes nothing raises
  no call. The end of a rebuild reports net changes in id order, up to 1000 per call.
- The changes are kept per kind, so the order between the lists is not kept: a batch that deletes
  one use case and creates another reports both, but not which came first. Each key appears in one
  list at most, with its last message of the batch.
- The call runs after the batch is saved, in its scope and transaction: queries through the injected
  DbContext see the projection as the batch leaves it, and what the handler changes through it is
  saved after the last handler and commits with the batch and its position, or not at all.
- A handler that throws rolls the batch back and the reader restarts; side effects outside the
  database must be idempotent.
- `OnCaughtUpAsync(topic, CancellationToken)` (optional) is called each time the reader reaches the end
  of the topic, also after a start and at the end of a rebuild. A publication is one Kafka transaction
  and becomes readable as a whole, but may be applied in several batches; at the end the projection
  holds each of them in full. The call runs before `CaughtUp` turns true, in a transaction of its own;
  what the handler changes through the DbContext is saved after the last handler. It comes more than
  once for the same state, and a handler that throws restarts the reader, which calls again.
- An exception thrown by a hook rolls back the batch; Npgsql classes some exceptions (for example a `TimeoutException`)
  as transient, so it reaches the caller wrapped in an `InvalidOperationException` — use `GetBaseException()` to see it.
  With `EnableRetryOnFailure` the whole batch, hooks included, is retried.

```csharp
builder.Services.AddUseCaseProjectionHandler<DraftCleanup>();

public sealed class DraftCleanup(MyDbContext db) : IUseCaseProjectionHandler
{
    public async Task OnBatchAppliedAsync(UseCaseChanges changes, CancellationToken cancellationToken)
    {
        var deleted = changes.DeletedUseCases.Select(c => c.UseCaseId).ToList();
        if (deleted.Count > 0)
            await db.Drafts.Where(d => deleted.Contains(d.UseCaseId)).ExecuteDeleteAsync(cancellationToken);
    }
}
```

## Queries

- `IUseCaseCatalog` (scoped): `GetUseCasesAsync()`, `GetUseCasesAsync(ids)`, `FindUseCaseAsync(id)`;
  ordered by name (ordinal, in SQL) and then id.
- `IUseCaseQueries` (scoped): `UseCases` as an untracked `IQueryable<ProjectedUseCase>` of the same
  DbContext, so it joins with the service's own tables in one SQL query. Only the package writes the
  table.

```csharp
// The service's drafts with the name of their use case; Draft.UseCaseId is a Guid (uuid).
var drafts = await (
    from draft in db.Drafts
    join useCase in useCaseQueries.UseCases on draft.UseCaseId equals useCase.UseCaseId
    orderby useCase.Name
    select new { draft.Id, UseCase = useCase.Name }).ToListAsync(cancellationToken);

// Drafts whose use case is gone.
var orphans = await db.Drafts
    .Where(d => !useCaseQueries.UseCases.Any(u => u.UseCaseId == d.UseCaseId))
    .ToListAsync(cancellationToken);
```

For tests, `Gaeco.UseCase.Projection.Testing.IUseCaseProjector` (scoped) applies an event without
Kafka, handlers included: `ApplyAsync(new UseCaseUpserted { … })`, `ApplyAsync(new UseCaseDeleted { … })`.
The tests register it with `services.AddUseCaseProjector<TDbContext>()` after `AddUseCaseProjection`; a
service does not. For tests only; not while the reader runs.

## Data of deleted use cases

A service that keeps data per use case lets the package delete it once the use case is gone:

```csharp
builder.Services.AddUseCaseDataOwner<DraftOwner>();          // any number, before or after AddUseCaseProjection

public sealed class DraftOwner(MyDbContext db) : IUseCaseDataOwner
{
    public async Task<IReadOnlyCollection<Guid>> HeldUseCasesAsync(CancellationToken cancellationToken) =>
        await db.Drafts.Select(d => d.UseCaseId).Distinct().ToListAsync(cancellationToken);

    public Task ForgetAsync(Guid useCaseId, CancellationToken cancellationToken) =>
        db.Drafts.Where(d => d.UseCaseId == useCaseId).ExecuteDeleteAsync(cancellationToken);
}
```

- A use case counts as deleted when an owner holds it and the projection has lacked it for 5 minutes,
  checked only while the projection is `CaughtUp` and not `Rebuilding`. A cold start, a rebuild, or
  data saved right after a use case was created, before its event arrived, deletes nothing.
- Before `ForgetAsync`, a new scope checks again that the projection is caught up and lacks the use
  case. `ForgetAsync` is idempotent; it is called on the owners that listed the use case.
- A round runs at the start once the projection is caught up, on `Changed` of the progress, on
  `IUseCaseCleanupSignal.Wake()` (singleton; call it e.g. when an owner starts holding a use case
  it did not hold before), and at the earliest end of a grace. An idle service does not poll.
- One owner that fails is logged as a warning and keeps none of the others from going on; the round
  is tried again after 10 s, doubled up to 5 minutes. Each forgotten use case is logged at
  `Information` with the owner type.
- The cleanup needs `AddUseCaseProjection`; without it, it fails at start. It keeps the grace times
  in memory, so a restart starts them over. Unlike `IUseCaseProjectionHandler`, it also covers data
  saved after the deletion was applied.

## Progress

`IUseCaseProjectionProgress.Current` (singleton): `Topics` (per topic `Position`, `Pending`,
`Rebuilding`, `CaughtUp`) and over all topics `CaughtUp`, `Rebuilding`, `Pending` and `LastError`.

- `Position` is the read position saved with the data; `Pending` the client's cached high watermark
  minus it, 0 when caught up.
- `CaughtUp` is true only while the saved position is the end of the committed data (partition EOF
  under `read_committed`): at the end the reader saves the end offset, past the commit marker. It is
  false from the moment the reader has read past that end until it saved the batch. The
  core-use-case writes one action per transaction, so every action seen is then complete. Check it
  before acting on the absence of a use case.
- `LastError` is the error that last restarted the reader, null again once it saves.

`Changed` is raised after `Current` changed, on the reader's thread; a handler returns at once. One
that throws is logged; the other handlers and the reader go on. A service that sends the progress to
its clients wakes its sender there and sends at most every 500 ms, rather than comparing `Current` on
a timer:

```csharp
progress.Changed += (_, _) => signal.Writer.TryWrite(true); // a Channel<bool> of capacity 1, DropWrite
```

## Memory

The reader holds one batch (at most 2000 messages or 16 MB) and the client's fetch queue (16 MB).
The end of a rebuild works in blocks of 1000 rows in the database; nothing grows with the number of
use cases in memory.

## Limitations

- PostgreSQL only.
- One running reader per database; more readers on one database only take turns.
- Partition 0 only; the topic has one partition by contract.
- A rebuild reads every message the topic still holds, compacted or not, so it takes longer than the
  number of use cases suggests.
