# 0018 Backup and restore

**Status** — Accepted, with three proposed product decisions at the end

**Date** — 2026-12-15

## Context

The vision describes [manual backups, their handling, the restore, and the state after a restore](../../Vision.md#command-line-setup-and-recovery), [rollback through a backup and PostgreSQL major upgrades](../../Vision.md#releases-and-updates), and [images after a restore](../../Vision.md#identity-and-images). Record [0008](0008-startup-cli-and-test-conventions.md) set the exit codes and the rule that secrets stay out of CLI output, and record [0003](0003-sql-migrations.md) set the migration runner. Acceptance case M3-17 asks for a consistent backup under load, a verifier that needs no database, and a restore into a fresh environment with sessions ended, keys revoked, and access for Administrators only.

## Decision

### Tool: an application-level export through Npgsql COPY, not pg_dump

`backup create` reads every table with `COPY ... TO STDOUT` in text format over the application's own Npgsql connection. `backup restore` loads the tables with `COPY ... FROM STDIN` after recreating the schema by replaying the migrations that the backup itself names.

- **No client tools and no version coupling.** `pg_dump` must be at least the server's major version and adds roughly 10 MB of client packages to the image. A PostgreSQL major upgrade, which the vision performs as backup, fresh volume, restore, would then need a matching client in the image. COPY text works across major versions.
- **An exact schema.** Replaying the hand-written migrations recreates extensions (`pg_trgm`), constraints, indexes, and generated columns exactly as a fresh install creates them, and leaves `schema_migrations` with the original checksums and application times. A `pg_dump` schema section would instead carry whatever drift the source database had.
- **One consistent snapshot.** The export runs in one `REPEATABLE READ READ ONLY` transaction, so every table comes from the same moment while the share keeps serving requests and writing. A shared advisory lock on the migration lock key keeps a migration from running during a backup. Fixed session settings (UTF-8, ISO dates, UTC, `extra_float_digits 3`, hex `bytea`) make the text representation independent of the server's defaults.
- **Explicit coverage.** Every table is either in `BackupTables.Included` or in `BackupTables.Excluded` with a reason. `backup create` refuses to run when the database has a table in neither list, and a test fails for the same reason, so a new feature cannot be silently left out of backups.

Alternatives considered: `pg_dump --format=custom` with `pg_restore` (rejected for the reasons above, and because the custom format cannot be checked without the tools), and binary COPY (rejected because it is tied to PostgreSQL's internal type representations, and Npgsql's raw binary copy refuses text-format statements).

### Format: one ZIP file with a manifest

The file is a ZIP archive named `metashare-backup-<UTC time>.zip`, written forward-only so that it works on standard output:

| Entry | Content |
|---|---|
| `header.json` (first) | Format name `metashare-backup`, format version 1, Metashare version, creation time. Lets a reader reject an unknown format before reading further |
| `tables/<table>.copy` | One entry per included table: COPY text, UTF-8, deflate-compressed |
| `manifest.json` (last) | Format version, Metashare version, PostgreSQL server version, creation time, every applied migration with its checksum and application time, per table the column list, row count, byte count, and SHA-256 of the uncompressed content, sequence states, and the excluded tables with their reasons and row counts |

The manifest comes last because the row counts and hashes are known only after the export. `backup create` also reports the SHA-256 of the whole file, which the operator can pass to `backup verify --sha256` after copying the file elsewhere.

`backup verify` needs no database and no configuration: it checks the ZIP structure, the header, that the entries match the manifest exactly, every part's SHA-256, size and row count, and then the compatibility with this version. ZIP was chosen over tar because .NET reads and writes it without extra packages, deflate keeps the files small, and every operator tool can list it.

**Contents.** The whole database, including the Data Protection keys that protect cookies and encrypt 2FA secrets and the SMTP password, so a restore on a fresh server needs no other key material. The logo is part of the database by design (vision) and is included automatically once its table exists and is classified. The file never holds the server configuration, the database password, the object storage credentials, or the stored images; the S3 credentials never enter the database. The file is not encrypted: the CLI help, the text output, and the deployment guide tell the operator to treat it as a secret. The file is created with mode 0600.

**Excluded tables.** `schema_migrations` (the manifest holds the migration list, and the restore recreates the table by applying the migrations), `sessions` (the vision ends every restored session, so copying them would only spread live session verifiers), and `review_presence` (seconds-long reviewer presence, meaningless after a restore).

### Compatibility

A restore accepts a backup whose migrations are all known to this build with the same checksums and whose Metashare version is not newer than this one. It rejects:

- a format version above 1 (`backup_newer_format`);
- a migration this build does not know, or a newer Metashare version (`backup_newer_version`);
- a known migration with a different checksum (`backup_different_build`): the file comes from a different build of the same migration name, so replaying this build's script would not reproduce the schema the data was exported from.

An older backup restores and then migrates forward. **This is stricter than the vision's "applies pending migrations at the next start"**: the restore applies the pending migrations itself, inside the same transaction as the load. A failure therefore leaves the target exactly as it was, and the report lists the applied migrations. The next start finds nothing to migrate.

### Restore

`backup restore` verifies the file first and then works in a single transaction on the configured database:

1. It refuses while the server runs: any other connection with application name `metashare` makes it exit 11 (`share_running`). The vision says the share serves no requests during the restore; the operator stops the `app` service and runs the restore through `docker compose run`.
2. It takes the migration advisory lock, so a server starting during the restore waits.
3. A database with members needs `--replace-existing`, otherwise exit 10 (`confirmation_required`). A restore replaces and never merges.
4. It drops and recreates the `public` schema, applies the backup's migrations with their original application times, truncates the rows that migrations seed, loads the tables in foreign-key order, and sets the sequences from the manifest.
5. It applies this build's newer migrations.
6. It runs the post-restore steps and commits, then runs `ANALYZE`.

Before the restore, the command warns that accounts deleted and API keys revoked since the backup may reappear.

### Post-restore steps: `IPostRestoreStep`

Every step runs inside the restore transaction after the forward migrations, ordered by `Order`, and may add values to the report. The built-in steps:

| Order | Name | Effect |
|---|---|---|
| 100 | `end_sessions` | No session is ever copied into a backup. The step reports as `sessionsEnded` the sessions the backed-up share had (the manifest counts the rows of every excluded table) and deletes any session that exists by now |
| 200 | `revoke_api_keys` | Revokes every active key, unless `--keep-api-keys` is given for a planned server move |
| 300 | `enter_review` | Puts a completed share under review (`restore_review_since`). A backup from before setup completion leaves setup pending and drops its setup code |
| 400 | `audit` | Logs `share.restored` with the server console as source |

**The image hook for M3-21.** Image storage registers its own `IPostRestoreStep` with an order of 1000 or more. It must not call object storage inside the restore transaction. It schedules an action instead (for example, a check that lists the images the restored database references but storage no longer holds, and the delayed cleanup of files the restored database does not know), which the worker runs after the share starts. The report names every step that ran in `postRestoreSteps`.

### Review after a restore

`setup_state` gains `restore_review_since`, `last_restored_at`, and `restored_backup_created_at`. While `restore_review_since` is set, the access check `RestoreReviewCheck` (one of the shared member access checks, so it applies on the server to sign-in, web sessions, and API keys alike) refuses every non-Administrator with `share_under_review` and ends any session they have. Registration through an invitation is refused with the same code. Administrators sign in with their restored second factor, or through `admin recover`.

`GET /api/web/admin/restore-review` reports the state. `POST /api/web/admin/restore-review/reopen` lets an Administrator reopen the share for all members. It works once (a second call returns 409 `not_under_review`) and is logged as `share.reopened_after_restore`. Only web sessions of Administrators may call it; API keys cannot.

### Deadlines after downtime

Scheduled actions are data and are restored. Actions that fell due while the share was down run when the worker starts, through the existing handlers, which recheck the current state. A test restores a backup from an older schema with a deletion and a suspension end due, starts the share twenty days later, and checks that each runs once.

### Exit codes

Record 0008's table gains four codes, shared by all commands: 8 backup damaged (structure, checksum, or manifest), 9 backup incompatible (newer format or version, different build), 10 confirmation required (non-empty target without `--replace-existing`), 11 share in use (the server is running, or a migration or another backup or restore holds the lock). Exit 7 (`not_available`) is no longer used by any command and stays reserved.

## Consequences

Backups are portable across PostgreSQL major versions and readable with any ZIP tool. A backup of a share with 100,000 records takes seconds and stays a single file. New tables must be classified, or backups stop working, which is intended. The restore needs the server stopped, so it cannot run inside the serving process; this matches the vision. Restore holds every table in one transaction, so its peak WAL use is about the size of the data.

## Proposed product decisions

**P1. Automatic approval waits for the reopening.** The review policy treats a member who cannot pass the access checks as restricted, so while a restored share is under review, automatic approval of non-Administrator submissions does not run. *Example:* a submission with a 24-hour approval timer is due during the review; it stays pending and is approved by the first worker run after the Administrator reopens the share (or by a reviewer earlier). *Assumption:* this is wanted, because review exists to check affected accounts before their work takes effect. *Recommendation:* keep it and say so in the Administrator's restore-review screen.

**P2. Invitations and email links survive a restore.** Invitation tokens, email verification, and password recovery codes are restored like other data. *Example:* an invitation created two days before the backup still works after a restore, once the share is reopened. *Assumption:* they keep working; review blocks their use until reopening, and their own expiry still applies. *Recommendation:* keep them; an Administrator can revoke open invitations during review.

**P3. A backup taken before setup completion.** Such a backup restores with setup pending. The restore drops the setup code it carried, so the target applies its configured code or generates a new one at its next start; whoever knew the old server's code cannot complete setup on the new one. Review is not entered because no Administrator exists. *Example:* an operator backs up a freshly installed share before running setup and restores it on a new server; `metashare setup code` there shows a new code. *Assumption:* acceptable, because a share without setup holds no member data. *Recommendation:* keep it.

## Notes from the M3 integration

The status of this record is unchanged. The restore comparison test now fills every merged M3 table with real rows (profile revisions and drafts, external IDs, confirmations, reports, blocks, archivals, request claims, and a merge) and fails if any of them is empty. Every M3 endpoint resolves its actor through the shared access checks, so during review restored sessions fail and only Administrators sign in and moderate. Archive retention and history expiry are scheduled actions and run on schedule during review, through the handlers that recheck the current state. M3 requests are submissions, so P1 also keeps their automatic approval waiting.

`GET /api/web/admin/restore-review` (and the reopen response) also reports `apiKeysKept`, so the Administrators' banner does not read the audit log. It is the number of active keys the most recent restore kept, 0 when it revoked them, and null when the share was never restored. Migration `202612151300_restore_review_kept_keys.sql` adds `setup_state.restored_api_keys_kept`, set by the `enter_review` step from the `revoke_api_keys` result.
