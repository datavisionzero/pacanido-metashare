# 0030 Deployment guide verification, upgrades, and recovery tests

**Status** — Accepted, with proposed product decisions at the end

**Date** — 2026-12-15

## Context

M6 asks that an operator or AI agent can install, verify, upgrade, and recover a share from the repository's instructions alone ([deployment by an AI agent](../../Vision.md#deployment-by-an-ai-agent), [releases and updates](../../Vision.md#releases-and-updates)). Acceptance cases M6-01 (installation in a disposable environment), M6-02 (the eight commands and emergency recovery), and M6-04 (updates, failed migrations, rollback, and a PostgreSQL major move) illustrate it. Before this record the `ops` suite installed shares with its own copies of the guide's commands ([0010](0010-container-image-and-compose-deployment.md)), restored a backup into a fresh volume ([0018](0018-backup-and-restore.md)), and covered the command surface. The guide and the suite could drift apart, nothing exercised an update, and no release exists yet to update from.

## Decision

### The guide's command blocks are executed word for word

[docs/Deployment.md](../Deployment.md) marks each command block that a suite runs with an HTML comment on the line before its fence, `<!-- ops-test: <name> -->`. `tests/ops/guide.sh` extracts a block by name, applies a fixed list of substitutions, and runs it with `bash -euo pipefail` in the share directory. `env-…` blocks are written into `.env` key by key. A missing, renamed, or empty block fails the run.

- **Substitutions stand for the operator's inputs and the local environment only**: the example domain, the edge subnet, the object storage values and key file paths, the image references of two releases, `curl` (adds the throwaway root certificate and `--resolve`), `sudo install -d … backups` (a root container sets the same owner and mode), and `docker compose pull` (skips the locally built application image). The guide lists them in its section "Verification of this guide", so a reader can see exactly what differs from a real server. The suite then sets its own project name, image, ports, and subnet in `.env` as overrides.
- **The guide's inputs are named once.** A table of inputs lists every example value an operator replaces. Passwords and setup codes are generated on the server into owner-only files, so a block never contains a secret.
- **Every block is safe to repeat.** Files that must be created once (`.env`, the database password, the setup code file, the Administrator password) are guarded with `[ -e … ] ||` or `[ -s … ] ||`. `setup code` writes to a temporary file and moves it only on success, so a rerun against a configured share (exit 3) keeps the code file. Key files are written in place with `cp`, never replaced. The verification block signs out again. The `guide` scenario reruns every block of steps 2 to 9 and compares accounts, password hashes, settings, and the setup state before and after.

Alternatives considered: generating the guide from the test script (rejected: the guide is written for people and agents, and generated prose reads poorly), and a fast test that only checks the blocks exist (kept implicit: the nightly suite fails on a missing block, and a fast check of block names would not show that a block works).

### Scenario layout and suites

- `ops` gains the scenario `guide`, which runs the guide in both proxy modes at a domain root, each with an S3-compatible storage container (RustFS, as in the other suites) on the edge network and a private bucket with throwaway keys. Caddy mode uses Caddy's internal authority; existing proxy mode uses a throwaway nginx with a certificate from a throwaway authority, attached to the edge network at the trusted address (the guide's second variant). Caddy mode also runs emergency recovery with and without `--reset-2fa` over HTTPS, computing RFC 6238 codes in the suite. The `cli` scenario checks that the command tables of the vision, the README, and the guide list exactly the commands the binary offers.
- A new suite `upgrade` runs the scenarios `upgrade` and `pgmajor` of the same runner. Building a second image and three installations would add about five minutes to `ops`; a separate suite keeps each nightly job focused and lets a developer run the update checks alone. It is in `AVAILABLE_SUITES` and in the nightly matrix, which `WorkflowScheduleTests` compares.
- Every host port of the runner is configurable (`OPS_*_PORT`), and every project, container, volume, and image name carries the run ID, so concurrent runs on one machine do not collide.

### Earlier releases are built from two earlier commits

No release exists yet, so the `upgrade` suite builds the release image of an earlier commit from `git archive` of that commit, with version `0.0.0-old.<commit>`, and installs it with the deployment files of the same commit. Its version sorts before the checkout's `0.0.0-ops.<time>` and before every real release, so backup compatibility behaves as between real releases. A shallow checkout (the nightly workflow's) fetches a missing commit from `origin` by its full hash.

Two commits stand in for earlier releases, because no single commit meets both needs:

| Stand-in | Default | Used by | Why this commit |
|---|---|---|---|
| `OPS_UPGRADE_FROM` | `7f817d6`, the M4 milestone commit | Scenario `upgrade`: the failed update, the refused in-place downgrade, the rollback in which this release restores its own backup, and the update with readiness held until the migrations finish | It leaves four migrations pending relative to the checkout. The suite requires at least two, so it can show that the migrations before a failed one stay applied. Its backups predate the seal of decision record 0018, and the current build refuses them |
| `OPS_SEALED_FROM` | `924f8c5`, the merge that introduced the backup seal | Scenario `pgmajor`: the move from PostgreSQL 17 to 18, which crosses releases, because the current build verifies and restores this release's backup | It is the first commit whose backups the current build reads. It has the checkout's 21 migrations, so its restore applies none today. The suite computes the pending list instead of assuming it |

A single stand-in with the seal and pending migrations does not exist: every commit after the seal has all current migrations. A later commit would get pending migrations only when the checkout adds one, so pinning it would not keep the update scenario meaningful. Only `pgmajor` builds the second image. That keeps the `upgrade` scenario at one extra build. In the first local run with both stand-ins, the suite took 232 seconds instead of 211.

The suite states the boundary between the two explicitly. The current build's `backup verify` and `backup restore` report the unsealed backup of `7f817d6` as damaged (exit 8, `backup_damaged`). The refused restore changes no table and not the file. This follows decision record 0018: development builds before the seal had no release, so their backups are not kept readable.

When the first release is published, it replaces both stand-ins: `OPS_SEALED_FROM` at once, and `OPS_UPGRADE_FROM` once a later commit adds at least two migrations. Its backups are sealed. Point the variables at its tag, and the suite then installs a real release instead of a reconstruction.

### A failed migration without anything test-only in an image

The test needs a migration that fails. Instead of a fixture migration, a build flag, or an environment switch, which would put a test-only path into the release image or need a second build of the current code, the suite creates, directly in PostgreSQL before the update, the table that the update's last pending migration creates (found by reading that migration's first `CREATE TABLE`). That real migration then fails with `42P07`, the way an object left by an operator or a half-finished manual repair would make it fail. Nothing in either image differs from a release build, so the existing check that the release image has no fixture host, no test routes, and only the eight commands needs no extension.

### Readiness held until migrations finish, observably

To show that readiness waits for migrations, rather than only that migrations are done once the share is ready, the suite holds the migration advisory lock (`MigrationRunner.AdvisoryLockKey`, compared with the source) from a `psql` session while the update starts. The new release then waits inside its migration step: `status` reports `starting` (exit 4) on every probe, the proxy answers 502 for `/readyz` and the web API, and no migration is recorded. After the lock is released, the guide's `update` block finishes, all migrations are applied, and `/readyz` reports the new version.

### What the M6-04 checks compare

Before and after the successful update, with the application stopped, the suite takes a digest of every table over the columns the earlier schema has, so columns added by the update are ignored. Every table must be identical except `schema_migrations` (gains the new rows, checked separately) and `scheduled_actions` (the new release's worker schedules its own recurring jobs). For the PostgreSQL move, every table the backup covers must be identical except the restore's own effects (`setup_state`, `audit_log`, `scheduled_actions`); the tables of `BackupTables.Excluded` are read from the source. "No automatic backup" is checked as an unchanged backup directory (name, size, and time of every file) and an update log that mentions no backup.

## Consequences

- An edit to a marked block in the guide is an edit to the nightly tests. Contributors run `scripts/extended-tests.sh ops -- guide` (about 1.5 minutes) after changing the guide.
- The `upgrade` suite needs both earlier commits on the remote. Today they exist only in the local history of `implementation`. They stay reachable only if that history is pushed as it is, without a squash merge, or if each commit gets a tag. If the nightly checkout cannot fetch a commit (for example a private repository with `persist-credentials: false`), the suite fails with a message naming the commit, and the job then needs `fetch-depth: 0`.
- Findings that changed the guide: a secret file replaced with a new inode (by `install` or `mv`) while the share runs leaves the containers with the old, deleted file, so the guide writes key files in place and asks for a recreate after a key change. PostgreSQL 18 started on a PostgreSQL 17 volume mounted at `/var/lib/postgresql` creates a new, empty cluster next to the old data instead of refusing to start, so the share reports `awaiting_setup`; the guide warns against switching the image alone.

## Proposed product decisions

**P1. Guard against an empty database after a PostgreSQL major change.** *Example:* an operator updates to a future release that pins PostgreSQL 19 with `docker compose pull && docker compose up -d`, skipping the release notes. PostgreSQL 19 initializes an empty cluster next to the old data in the same volume, the application migrates it, generates a new setup code, and `status` reports `awaiting_setup`. Nothing is lost (the old cluster remains in the volume) and setup still needs the code from the console, but the share looks new and an agent following "exit 6 means run setup" would create a second, empty share. *Assumption:* the guide's warning and the "When a step fails" entry are enough for this release. *Recommendation:* in the release that first changes the major version, name the database volume after the major version (for example `pgdata-19`), so the old volume stays untouched and obviously separate, and have the application refuse to generate a setup code when the volume holds a data directory of another major version. Decide before that release.

**P2. `setup init` without a code on a configured share.** *Example:* an agent reruns setup with an empty code file; the command exits 2 (`setup_code_required`) before it looks at the database, while the same command with any code exits 3 (`setup_complete`). *Assumption:* acceptable, because both change nothing and `status` is the documented way to learn that setup is complete. *Recommendation:* keep it; the guide's `setup code` block no longer empties the code file on a rerun, so the documented rerun exits 3.
