# 0006 Test tiers and the private fixture host

**Status** — Accepted

**Date** — 2026-12-14

## Context

The [testing policy](../../Vision.md#releases-and-updates) separates fast checks from extended suites that run locally with Docker alone and in CI only in the nightly workflow. The [conformance suite](../Implementation-Plan.md#pacanido-compatibility) needs records with fixed IDs that no member action can create, and the loader for them must be unreachable in a normal installation.

## Decision

| Tier | Contents | Trigger |
|---|---|---|
| Fast | `Metashare.Core.Tests`, `Metashare.Server.Tests`, web lint, type check, and Vitest, formatting and analyzers. One command: `scripts/check.sh` | Development, every CI event |
| Extended | `Metashare.Extended.Tests`, `tests/e2e`, `tests/conformance`, `tests/ops`. One command: `scripts/extended-tests.sh [suite]` | Local development, the nightly workflow |

**Extended .NET tests** start PostgreSQL through Testcontainers and run the server in process through `WebApplicationFactory`. They act through the real HTTP surfaces with separate clients per member. Each test that proves an acceptance case carries a trait with the case ID, for example `[Trait("Case", "M1-03")]`, so the verification record can name it.

**Private fixture host.** `tests/Metashare.TestHost` references the server, reuses its composition, and adds what only tests may do: load fixture records with fixed IDs, control the clock, and read captured mail. The release image is built from `Metashare.Server` alone and contains none of this code. Browser, conformance, and installation suites that need fixtures build a test image from the fixture host. Suites that verify the release image use it unchanged and create data through member actions.

**Workflows.** `ci.yml` runs the fast tier. `nightly.yml` is the only workflow that runs extended suites, on a schedule or by manual start. `release.yml` publishes after the fast tier on a release tag.

Alternative considered: a fixture endpoint in the server behind a configuration flag. Rejected because a misconfigured installation could expose it.

## Consequences

A production binary cannot load fixtures or change time. Two images exist during testing, and a suite must state which one it verifies. Tests that need fixed IDs cannot run against the release image.
