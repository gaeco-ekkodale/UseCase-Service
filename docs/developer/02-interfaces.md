# Interfaces

## API

Swagger UI at `/swagger`, health at `/health`; both and `/hubs/progress` are open without a token.

| Endpoint | Who | What |
|---|---|---|
| `GET /usecases` | authenticated | All use cases |
| `GET /usecases/{id}` | authenticated | One use case; a route id that is no GUID answers 404 |
| `POST /usecases` | admin | Create |
| `PUT /usecases/{id}` | admin | Update |
| `DELETE /usecases/{id}` | admin | Delete |

Tokens must name the service's client `core-use-case` in `aud`; the PlatformConfig client gets
such a token because it lists `core-use-case` in its label `app.client.audiences`. **Admin** is the
policy `Admin`: the client role `Keycloak:AdminRole` (`admin`) of `Keycloak:AdminClientId`
(`core-platform-config`) in the token's `resource_access`, as core-guideline and core-ontology check
it; anyone else gets 403. The fields of a use case are in [Data model](03-data-model.md).

## Kafka

Topic `ekkodale.gaeco.core-use-case.public.usecases`, keyed by the use case id. Contract in
`Gaeco.UseCase.Contracts` ([README](../../Packages/Contracts/README.md)): `UseCaseUpserted` carries the
full state (id, name, description); a deleted use case is a tombstone (`ce_type`
`UseCaseDeleted`). One partition, compacted, CloudEvents 1.0 headers (`ce_source` = the client id).
The use case id also names the graph state topic `ekkodale.gaeco.graph.public.<useCaseId>.current`
of the event router.

The broker lets the client write only `ekkodale.gaeco.core-use-case.*` and use only consumer
groups starting with `core-use-case.`. A stored use case without a name is not published. How the
topic is written: [Architecture](01-architecture.md#publication-cycle).

## Progress hub

SignalR hub `/hubs/progress` (anonymous; counts and use case ids only), message `ProgressChanged`
with one entry for the source `useCases`, at most every 500 ms and only on change, plus the current
state on connect: `pending`, `applied`, `subjectId`, `retrying`, and `rereading` while the topic is
read back. PlatformConfig follows the publication with it.

## Packages

| Package | What |
|---|---|
| `Gaeco.UseCase.Contracts` | Topic, events, headers, JSON ([README](../../Packages/Contracts/README.md)) |
| `Gaeco.UseCase.Projection` | The topic as tables in a consumer's database ([README](../../Packages/Projection/README.md)) |
