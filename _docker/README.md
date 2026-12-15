# Use Cases

Manages the use cases, the context data is seen and edited in: every view and every access right
in gaeco is bound to one. Every module reads them from the events the service publishes.

- **use-case-server**: the API, reached through Traefik at `USECASE_SERVER_HOSTNAME`.
- **use-case-postgres**: PostgreSQL for the use cases, the publishing state and the Kafka read positions.

There is no UI of its own: admins manage use cases on the page *Use cases* of PlatformConfig.

User guide and developer docs: `docs/` in the repository.
