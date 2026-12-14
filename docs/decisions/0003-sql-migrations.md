# 0003 Hand-written SQL migrations

**Status** — Accepted

**Date** — 2026-12-14

## Context

[Startup applies all pending migrations](../../Vision.md#releases-and-updates) before readiness and exits nonzero when one fails. The schema relies on partial unique indexes, trigram indexes, and row locks. Several contributors add schema changes in parallel.

## Decision

Migrations are plain SQL files in `src/Metashare.Server/Data/Migrations/` named `YYYYMMDDHHMM_short_name.sql` with a UTC timestamp. They are embedded in the assembly. At startup a small runner takes a PostgreSQL advisory lock, applies pending files in name order, each in its own transaction, and records the name and a checksum in `schema_migrations`. A failure names the migration and the cause, releases nothing half-applied, and ends the process with a nonzero status. A recorded migration whose checksum no longer matches also stops startup. Once a migration is part of a milestone commit, never edit it. Add a new one.

EF Core maps entities to these tables and builds queries. EF Core migrations and its model snapshot are not used. An extended test queries every mapped entity against a migrated database, so a mapping that drifts from the SQL fails early.

The name of the newest applied migration is the schema version in the backup manifest. `backup restore` rejects a backup that names a migration the installed version does not know.

Alternative considered: EF Core migrations. Rejected because the single model snapshot conflicts whenever two branches change the schema, and PostgreSQL-specific constraints end up as raw SQL anyway.

## Consequences

The schema is explicit and reviewable. Parallel work adds separate files. Entity mappings and SQL must be kept in step by hand, guarded by the mapping test. There is no automatic down migration, which matches the [restore-based rollback](../../Vision.md#releases-and-updates).
