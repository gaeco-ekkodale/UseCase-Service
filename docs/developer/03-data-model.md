# Data model

## Use case

A use case has an id (GUID), a `name` (required, at most 150 characters) and a `description` (at
most 500, empty when none). `createdAt`, `createdBy`, `updatedAt`, `updatedBy` record who changed it
(the `name` claim of the token, else the user name); they are not part of the events.

## Tables

PostgreSQL, database `usecasedb`. The API applies pending migrations on start.

| Table | Columns | What |
|---|---|---|
| `usecase` | `id` (uuid), `name`, `description`, `created_at`, `created_by`, `updated_at`, `updated_by` | The use cases |
| `use_case_publication` | `use_case_id`, `hash` | SHA-256 of the last `UseCaseUpserted` body per use case alive on the topic; empty after a read back |
| `topic_position` | `topic`, `topic_id`, `next_offset` | The topic id and the end of its committed data after the last transaction |
