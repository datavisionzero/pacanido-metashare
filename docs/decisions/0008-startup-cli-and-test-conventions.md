# 0008 Startup, command line, and test conventions

**Status** — Accepted

**Date** — 2026-12-14

## Context

The vision asks that [startup applies migrations before readiness](../../Vision.md#releases-and-updates), that the [eight CLI commands](../../Vision.md#command-line-setup-and-recovery) have meaningful exit codes and keep secrets out of output, and that an agent can tell a starting share from one awaiting setup. Records [0001](0001-solution-layout-and-libraries.md) and [0006](0006-test-tiers-and-fixture-host.md) set the projects and test tiers.

## Decision

**Startup.** Waiting for PostgreSQL, applying migrations, and preparing the setup code run in `IHostedLifecycleService.StartingAsync`. The server does not listen until they succeed. A failure ends the process with status 1 and one log line naming the cause. `/readyz` returns 503 until startup completes and then reports `setup` as `pending` or `complete`.

**One binary.** `metashare` without arguments, or with host arguments starting with `--`, serves HTTP. A first argument that names a command, or `--help`, runs the CLI. `WebApplicationFactory` passes host arguments, so tests start the server through the same entry point.

**Exit codes.** All commands share one table: 0 success or ready, 1 failure, 2 invalid input, 3 setup already complete, 4 starting or database unavailable, 5 setup code rejected or not revealable, 6 awaiting setup, 7 not available in this build. `status` queries `/readyz` over HTTP, so it reports what the running server reports, and an unreachable server counts as starting.

**Secrets in the CLI.** Secrets come only from files or standard input (`-`). `setup code` prints the bare code in text mode, so a script can capture it, or writes it to an owner-only file. JSON output never contains it.

**Tests.** xUnit v3, Testcontainers with one `postgres:18-alpine` container per run, and a fresh database and in-process server per test. CLI commands run in process with the server's configuration and fake clock. Release-image tests that need a real process come with the Compose files.

Alternatives considered: serving 503 on every route while migrating (rejected because it needs a request gate that every later feature must respect), and a per-class shared share in tests (rejected because scenario tests mutate setup and membership).

## Consequences

An operator sees `starting` until the database is ready and migrated. Each extended test costs one database and one server start, well under a second locally. Adding a command means choosing an exit code from the table or extending it in the README and this record.
