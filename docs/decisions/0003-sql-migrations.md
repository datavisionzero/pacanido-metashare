# 0003 Hand-written SQL migrations

**Status** — Accepted

**Date** — 2026-12-14

## Context

[Startup applies all pending migrations](../../Vision.md#releases-and-updates) before readiness and exits nonzero when one fails. The schema relies on partial unique indexes, trigram indexes, and row locks. Several contributors add schema changes in parallel.

## Decision

Migrations are plain SQL files in `src/Metashare.Server/Data/Migrations/` named `YYYYMMDDHHMM_short_name.sql` with a UTC timestamp. They are embedded in the assembly. At startup a small runner takes a PostgreSQL advisory lock, applies pending files in name order, each in its own transaction, and records the name and a checksum in `schema_migrations`. A failure names the migration and the cause, releases nothing half-applied, and ends the process with a nonzero status. A recorded migration whose checksum no longer matches also stops startup. Once a migration is part of a milestone commit, never edit it. Add a new one.

EF Core maps entities to these tables and builds queries. EF Core migrations and its model snapshot are not used. An extended test queries every mapped entity against a migrated database, so a mapping that drifts from the SQL fails early.

The name of the newest applied migration is the schema version in the backup manifest. `backup restore` rejects a backup that names a migration the installed version does not know.

**Length checks are a backstop, validation is the limit** (added 2026-12-16). Members see text limits in characters, and the application counts text elements (`AccountRules.CountCharacters`, mirrored by the web app's counter). One text element can hold many code points, while PostgreSQL's `char_length` counts code points. So a check constraint never states the member-visible limit. A check on text that members write allows 16 code points per character of the validated limit (migration `202612153202_text_limit_backstops.sql`). The count treats text that stacks more than 16 code points on a character on average as code points ÷ 16, so text that validation accepted always fits the check. Real text stays far below this: an emoji family sequence has 7 code points. Example: 60 letters, each an "e" plus a combining accent, are 60 characters and 120 code points. Validation accepts them for a 100-character limit, and the database allows up to 1,600 code points. A letter under 40 accents counts as 3 characters. Columns that hold only codes, identifiers, keys, or ASCII usernames keep exact checks. `TextLimitBackstopTests` walks the limits with combining sequences and emoji and expects a stored value or a validation answer, never a 500. Every new limit on member text follows the same rule. Limits on text that is not stored count the same way: catalog search text, header suggestions, and the linked-record search (200 characters), the Contribution API's record search (255), and the Metadata Source API's search query (200, which counted code points before). The field and item a submission comment refers to count characters too, with backstop checks from migration `202612153500_comment_target_backstops.sql`. JSON Schema `maxLength` in the contracts counts code points, so a client that keeps to it always stays within these limits.

Alternative considered: EF Core migrations. Rejected because the single model snapshot conflicts whenever two branches change the schema, and PostgreSQL-specific constraints end up as raw SQL anyway.

## Consequences

The schema is explicit and reviewable. Parallel work adds separate files. Entity mappings and SQL must be kept in step by hand, guarded by the mapping test. There is no automatic down migration, which matches the [restore-based rollback](../../Vision.md#releases-and-updates).
