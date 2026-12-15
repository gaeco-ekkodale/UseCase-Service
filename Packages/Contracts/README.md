# Gaeco.UseCase.Contracts

The Kafka contract of core-use-case: one message per use case, so a service can keep the
use cases in its own database. The platform rules (headers, keys, JSON, reading compacted topics, the
catch-up rule) are in the gaeco event contract,
[`docs/developer/06-contract.md`](https://github.com/gaeco-ekkodale/core-event-router/blob/main/docs/developer/06-contract.md) in
the core-event-router repository; this page lists what is specific to the use case topic.
`Gaeco.UseCase.Projection` keeps the use cases in a PostgreSQL database with EF Core.

## Topics

| Topic | Key | `ce_type` upsert / tombstone |
|---|---|---|
| `ekkodale.gaeco.core-use-case.public.usecases` (`UseCaseTopics.UseCases`) | `<useCaseId>` | `UseCaseUpserted` / `UseCaseDeleted` |

- **Compacted, one partition** (`UseCaseTopics.Partitions`, `UseCaseTopics.Configs`):
  `cleanup.policy=compact`, `delete.retention.ms=604800000` (tombstones stay 7 days), `segment.ms`
  and `max.compaction.lag.ms` = 1 hour, so a rebuild reads little history.
- **One writer:** core-use-case, with the transactional id `core-use-case.usecases`. It creates
  the topic and corrects its settings when it starts. One action of the service is one Kafka
  transaction; there are no end markers.
- **Republish.** If the topic is recreated or disagrees with the core-use-case database (e.g. after
  a restore), the service publishes its state again, in one transaction: an upsert per use case that
  differs, a tombstone per key it no longer has. A reader rebuilding from the start thus ends its
  rebuild with the whole state.

## Keys

`UseCaseEventKeys.UseCase(useCaseId)`: the use case id in the `D` format (lower-case, with hyphens).
`UseCaseEventKeys.TryParseUseCase(key, out useCaseId)` reads it back, decoding it first; it returns
false for any other key and never throws. `EncodePart` and `DecodePart` percent-encode a key part as
the contract says (a GUID has nothing to encode).

## Headers

CloudEvents 1.0, Kafka binary content mode, UTF-8, on every message including tombstones
(`UseCaseEventHeaders.Create(eventType, source, time, tombstone)`): `ce_specversion=1.0`, `ce_type`,
`ce_id` (a new GUID per message), `ce_source=core-use-case`, `ce_time` (RFC 3339, UTC) and
`content-type: application/json`, which a tombstone does not have.

## Bodies

JSON as `UseCaseEventJson.Options` writes it: PascalCase, null properties left out, `false` and `0`
written, GUIDs as lower-case strings with hyphens. At most 1 MiB (`UseCaseEventJson.MaxMessageBytes`).

### `UseCaseUpserted`

The full state of one use case; a reader replaces what it holds for it.

| Field | JSON | Required | Meaning |
|---|---|---|---|
| `UseCaseId` | string (GUID) | yes | The core-use-case id of the use case; the same as in the key. It names the state topic `ekkodale.gaeco.graph.public.<useCaseId>.current` and is the `UseCaseId` of every inbox event written for the use case. |
| `Name` | string | yes | The name, never empty. |
| `Description` | string | no | The description; absent if the use case has none. |

```json
{ "UseCaseId": "6f1c2a4e-0d3b-4c55-9a51-1b2c3d4e5f60", "Name": "Fire protection", "Description": "Fire ratings of walls and doors" }
```

### `UseCaseDeleted`

A tombstone: no body; the use case id is the key. When a use case is deleted, its state topic gets a
tombstone for every key and is then deleted, and its rights are deleted.

## Reader rules

- Read with `isolation.level=read_committed`. Once you have caught up (partition EOF), you hold every
  action you have seen in full.
- The type comes first: skip quietly a message whose value is not null and whose `ce_type` is not
  `UseCaseUpserted`, and a tombstone whose key is no use case key. Both belong to a newer contract
  version.
- A null value is a tombstone, whatever its `ce_type`: delete the use case of the key.
- The key is the identity, compared as a GUID: a body without `UseCaseId` takes the key; a body that
  names another use case is skipped and logged as an error.
- Ignore unknown headers and unknown body properties. Skip a message that cannot be decoded, and only
  that message.

## In .NET

| Type | Holds |
|---|---|
| `UseCaseTopics` | `UseCases`, `Partitions`, `Configs` (read-only) |
| `UseCaseEventTypes` | `UseCaseUpserted`, `UseCaseDeleted`, `IsKnown(type)` |
| `UseCaseEventKeys` | `UseCase(id)`, `TryParseUseCase(key, out id)`, `EncodePart`, `DecodePart` |
| `UseCaseEventHeaders` | the header names and values, `Create(type, source, time, tombstone = false)` |
| `UseCaseEventJson` | `Options`, `MaxMessageBytes`, `Serialize`, `SerializeToUtf8Bytes`, `Deserialize<T>`, `Read(key, type, value)` |
| `UseCaseEvent` | `UseCaseUpserted`, `UseCaseDeleted`; each has `Topic` and `ToKey()` |

`UseCaseEventJson.Read` applies the reader rules: it returns null for a message to skip quietly, and
throws `FormatException` (no key; a key that is no use case key; a body that names another use case)
or `JsonException` (no JSON of the type) for a malformed one.

```csharp
// message: a Confluent.Kafka Message<string, byte[]?>.
var type = message.Headers?.TryGetLastBytes(UseCaseEventHeaders.Type, out var t) == true ? Encoding.UTF8.GetString(t) : null;
switch (UseCaseEventJson.Read(message.Key, type, message.Value))   // throws for a malformed message
{
    case UseCaseUpserted upserted: /* replace the use case */ break;
    case UseCaseDeleted deleted: /* delete deleted.UseCaseId */ break;
    case null: /* a newer contract version: skip */ break;
}

// Writing, as core-use-case does.
var upserted = new UseCaseUpserted { UseCaseId = id, Name = "Fire protection" };
var headers = new Headers();
foreach (var (name, value) in UseCaseEventHeaders.Create(UseCaseEventTypes.UseCaseUpserted, "core-use-case", DateTimeOffset.UtcNow))
    headers.Add(name, Encoding.UTF8.GetBytes(value));
producer.Produce(upserted.Topic, new Message<string, byte[]?> { Key = upserted.ToKey(), Value = UseCaseEventJson.SerializeToUtf8Bytes(upserted), Headers = headers });
```
