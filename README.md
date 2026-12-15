<div align="center">
  <img src="https://raw.githubusercontent.com/gaeco-ekkodale/.github/main/assets/gaeco_logo_horizontal_color.png" width="200" alt="gaeco logo">

  # core-use-case

  <em>Manages use cases - the context that scopes which building data and which access rights apply.</em>

  [![License](https://img.shields.io/badge/license-fair--code-blue.svg)](LICENSE.md)
  [![Version](https://img.shields.io/github/v/release/gaeco-ekkodale/core-use-case)](../../releases)

  [gaeco-ekkodale Organization](https://github.com/gaeco-ekkodale) · [All Repos](https://github.com/orgs/gaeco-ekkodale/repositories)
</div>

---

gaeco (Graphs for Architecture, Engineering, Construction, Operations) is an event-driven microservice platform for BIM data management. It translates external building-industry standards (IFC, IBPDI, Brick Schema, ASHRAE 223 and others) into a shared, versioned classification and relationship model (Guideline + Ontology) and exposes consistent, graph-based building data (Instance) across use cases and departments — without forcing every consumer onto one rigid schema. Built for organizations managing building/portfolio data across disconnected departmental systems (construction, facilities management, leasing, accounting) that need automatic, reliable data propagation instead of manual, error-prone hand-offs.

> This project is licensed under the [Source Available](LICENSE.md). Source code is viewable and usable; commercial use is restricted.

---

## What it does

A use case is the context data is seen and edited in: every view and every access right in gaeco is
bound to one. core-use-case keeps the use cases (id, name, description) and publishes every change
on a Kafka topic; other services keep them in their own database with the package
`Gaeco.UseCase.Projection`. The use case id is referenced across the platform, by the
[Access service](https://github.com/gaeco-ekkodale/Access-Service) for rights, by the event router
for the graph of each use case. It has no UI: admins manage use cases in
[PlatformConfig](https://github.com/gaeco-ekkodale/PlatformConfig). What a use case is for users:
[user guide](https://github.com/gaeco-ekkodale/gaeco/tree/main/docs/user).

## Running it

core-use-case is part of the gaeco platform core and runs with it; see the
[quickstart](https://github.com/gaeco-ekkodale/gaeco).

## Develop locally

Needs Docker, the .NET 10 SDK and the local gaeco stack (Keycloak, Kafka).

```bash
cd _docker
cp .env.example .env
docker compose up -d --build     # docker-compose.yml + docker-compose.override.yml
```

The image restores the `Gaeco.*` packages with the build secret `nugetconfig`
(`../../_docker/docker-compose-files/nuget.config`). Ports on `127.0.0.1`: API `5130`
(Swagger at `/swagger`), PostgreSQL `5511`.

```bash
dotnet run --project Server/Api      # appsettings.Development.json, http://localhost:5130
dotnet test Gaeco.UseCase.sln        # Docker needed (Testcontainers)
```

| Folder | What |
|---|---|
| `Server/Api`, `Server/Domain`, `Server/Infrastructure` | The service |
| `Packages/Contracts` | `Gaeco.UseCase.Contracts`: the Kafka contract ([README](Packages/Contracts/README.md)) |
| `Packages/Projection` | `Gaeco.UseCase.Projection`: the topic as tables for consumers ([README](Packages/Projection/README.md)) |
| `_docker` | Compose files, env schemas and the package manifest for the AppOrchestrator |

## Documentation

- [User docs](docs/user/): what users notice of use cases
- [Developer docs](docs/developer/): [architecture](docs/developer/01-architecture.md),
  [interfaces](docs/developer/02-interfaces.md), [data model](docs/developer/03-data-model.md),
  [configuration](docs/developer/04-configuration.md), [development](docs/developer/05-development.md),
  [memory](docs/developer/06-memory.md)

## License

[Source Available](LICENSE.md)
