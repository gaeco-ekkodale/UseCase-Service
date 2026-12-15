# Development

## Running from the IDE

`dotnet run --project Server/Api` uses `appsettings.Development.json`: API on
`http://localhost:5130` (Swagger at `/swagger`), PostgreSQL on `localhost:5511` (start
`use-case-postgres` from the compose files), Kafka and Keycloak of the local gaeco stack.

## Tests

```bash
dotnet test Gaeco.UseCase.sln
```

`Server/Infrastructure.Tests` (with `EndToEnd/`: the publication against a real broker, republishing
after a recreated topic or a restored database, and the projection reading what it wrote) and
`Packages/Projection.Tests` start PostgreSQL and Kafka with Testcontainers, so Docker must be
running.

## Database migrations

EF Core with PostgreSQL; the API applies pending migrations on start. From the repository root,
with dotnet-ef 10.0.x:

```bash
dotnet dnx dotnet-ef@10.0.16 --yes -- migrations add AddSomething \
  --project ./Server/Infrastructure/Infrastructure.csproj --startup-project ./Server/Api/Api.csproj

dotnet dnx dotnet-ef@10.0.16 --yes -- migrations has-pending-model-changes \
  --project ./Server/Infrastructure/Infrastructure.csproj --startup-project ./Server/Api/Api.csproj
```

Use a PascalCase name and commit the migration with its `.Designer.cs` and the model snapshot.
