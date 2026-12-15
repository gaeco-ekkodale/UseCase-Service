# core-use-case for developers

core-use-case keeps the use cases of gaeco (id, name, description) in PostgreSQL and publishes every
change on a compacted Kafka topic; other services keep them in their own database with
`Gaeco.UseCase.Projection`. It has no UI; PlatformConfig calls its API.

## Pages

1. [Architecture](01-architecture.md): parts, the publication cycle, restoring from a backup
2. [Interfaces](02-interfaces.md): REST API, the Kafka topic, progress hub, packages
3. [Data model](03-data-model.md): the use case and the tables
4. [Configuration](04-configuration.md): settings and `.env` variables
5. [Development](05-development.md): running from the IDE, tests, database migrations
6. [Memory](06-memory.md): runtime settings and what the service holds in memory
