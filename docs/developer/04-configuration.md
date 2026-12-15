# Configuration

The server reads `appsettings*.json` and environment variables (`__` for `:`).
`_docker/docker-compose.yml` sets them from the `.env` variables; `_docker/.env.schema.yaml` is the
schema the AppOrchestrator fills.

| Setting | `.env` variable | What |
|---|---|---|
| `KEYCLOAK_CLIENT_ID` | fixed `core-use-case` | The service's client: audience of its API, Kafka login, `ce_source` |
| `KEYCLOAK_CLIENT_SECRET` | `KEYCLOAK_CLIENT_SECRET` | Its secret; label `app.client.secret`, the platform creates the client with it |
| `Keycloak__ServerUrl`, `Keycloak__Realm` | `KEYCLOAK_SERVER_HOSTNAME`, `KEYCLOAK_REALM` | Token issuer |
| `Keycloak__AdminClientId`, `Keycloak__AdminRole` | (defaults) | Who is admin: `core-platform-config` / `admin` |
| `Kafka__Address` | `KAFKA_ADDRESS` | The broker |
| `Kafka__TokenEndpoint` | `KEYCLOAK_URL`, `KEYCLOAK_REALM` | Token endpoint for the Kafka login (inside the Docker network) |
| `Database__Host`, `__Port`, `__Name`, `__User`, `__Password` | `USECASE_POSTGRES_PASSWORD` | The database |
| `OpenTelemetry__OtlpEndpoint` | `OTLP_ENDPOINT` | OTLP collector |

The server does not start without the Keycloak client and the OpenTelemetry section.
