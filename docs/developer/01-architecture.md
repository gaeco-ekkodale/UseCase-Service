# Architecture

core-use-case keeps the use cases of gaeco in PostgreSQL and publishes them on a compacted Kafka
topic. Other services keep them in their own database with `Gaeco.UseCase.Projection` instead of
calling this service. The service has no UI; admins manage use cases on the page **Use cases** of
[PlatformConfig](https://github.com/gaeco-ekkodale/PlatformConfig), which calls the API.

The use case id is referenced across the platform, by the
[Access service](https://github.com/gaeco-ekkodale/Access-Service) for rights, by the event router
for the graph of each use case.

## Parts

| Project | What |
|---|---|
| `Server/Api` | ASP.NET Core with FastEndpoints: endpoints (`Endpoints/UseCases/`), the publication (`Services/Publishing/`, `Producer/`), the progress hub (`Hubs/`) |
| `Server/Domain` | `UseCase`, `UseCasePublication`, `TopicPosition`, repository interfaces |
| `Server/Infrastructure` | EF Core `UseCaseDbContext`, migrations, repositories |
| `Packages/Contracts` | `Gaeco.UseCase.Contracts`: topic, events, headers, JSON ([README](../../Packages/Contracts/README.md)) |
| `Packages/Projection` | `Gaeco.UseCase.Projection`: the topic as tables in a consumer's database ([README](../../Packages/Projection/README.md)) |

## Publication cycle

The use cases are published from their stored state, not from an outbox; the topic is in
[Interfaces](02-interfaces.md#kafka).
`UseCasePublicationHostedService` runs a cycle right after a change through the API
(`UseCasePublicationSignal`) and every 10 s otherwise. A cycle (`UseCasesPublisher`) holds a
PostgreSQL advisory lock; the producer is transactional with the fixed `transactional.id`
`core-use-case.usecases`, so Kafka fences any other instance. The producer is initialized at start,
which aborts a transaction a crashed instance left open.

1. **Topic check** (first cycle after start or after a failure): the topic is created if missing
   (`KafkaTopicAdmin`), drifted settings are set back, more than one partition fails the cycle. Its
   id and end are compared with `topic_position`. If nothing is recorded or they disagree, the keys
   on the topic are read back (`KafkaTopicReader`, `read_committed`) with unknown content, so the
   diff sends every use case again and a tombstone for every key the database lacks.
2. **Diff**: an upsert for every use case whose body hash in `use_case_publication` differs or is
   missing, a tombstone for every recorded use case no longer stored, all in one transaction. The
   offsets must continue the recorded end; otherwise the transaction is aborted and the cycle
   checks the topic again. After the commit the records are saved.

A retriable commit error is retried up to five times; an error that requires an abort sends the
changes again in a new transaction, at most three times; a fatal error drops the producer and the
next cycle checks the topic. A cycle with nothing to send makes no broker call.

## Restoring from a backup

- **This service's database**: the topic is ahead of the record; the service republishes its state
  at the next start or send, with tombstones for use cases created after the backup.
- **Kafka or the topic**: the topic is behind or has another id; the service republishes. A
  consumer with `Gaeco.UseCase.Projection` whose position no longer fits rebuilds.
- **A consumer's database**: its read position goes back with its data; it reads on from there.
