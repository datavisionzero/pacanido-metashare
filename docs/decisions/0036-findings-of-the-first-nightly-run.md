# 0036 Findings of the first nightly run

**Status** — Accepted

**Date** — 2026-12-17

## Context

On 2026-12-17 a maintainer started the nightly workflow by hand on `main` at `f5173a4` ([run 49986291846](https://github.com/datavisionzero/pacanido-metashare/actions/runs/49986291846)). It was the first run on GitHub's hosted runners: Ubuntu 24.04, 4 cores, 15 GiB, Docker 28. Six suites passed: integration, ops, upgrade, conformance, client, and reference-provider. Two failed, although both passed on the development machine:

- **e2e: 3 of 182 specs.** `m5-06-devices`, `phone-reading`, and `screens` found the search results page 16 px wider than a 390 px phone. The row of record type tabs did not fit. During a search every tab carries a match count, and the web app uses the system font. On Ubuntu that font is DejaVu Sans, which is far wider than San Francisco on macOS.
- **load: 2 unexpected responses** among the requests of the M6-08 scenario. Two Browse requests answered 503 `temporarily_unavailable`. The server log names PostgreSQL error 53100. PostgreSQL's parallel queries exchange data through `/dev/shm`. Docker gives a container 64 MB of it unless told otherwise, and under load PostgreSQL then fails a query with "could not resize shared memory segment … No space left on device". The development machine's Docker gives containers 7.8 GB, so it never ran out.

The second finding concerns every installation, not just the test. A share on a server with several cores runs the same parallel queries as the load test, and `deploy/compose.yaml` did not set a size.

## Decision

1. **PostgreSQL gets 256 MB of shared memory.** `deploy/compose.yaml` sets `shm_size: 256mb` on the `postgres` service. This is an upper limit for a memory file system. It reserves nothing, and PostgreSQL uses only what its queries need. The test suites set the same size: the integration and load suites through Testcontainers, `tests/e2e/run.sh` and `scripts/dev-server.sh` with `--shm-size=256m`. Local runs, GitHub's runners, and installations then behave alike. The ops suite checks the setting in a running installation, and the load suite checks it in its container and states it in its report.

   How the size was chosen: in `postgres:18-alpine` with PostgreSQL's default settings (`work_mem` 4 MB, at most 8 parallel workers), 16 concurrent parallel hash joins over 3 million rows each failed 8 times with 64 MB and never with 256 MB. Metashare does not change these settings. An operator who raises `work_mem` or `max_parallel_workers` raises the shared memory as well. Alternatives considered: switching off parallel queries (`max_parallel_workers_per_gather = 0`), which slows the large catalog searches, and `dynamic_shared_memory_type = mmap`, which moves the data to the database volume and writes it to disk.

2. **The record type tabs must not depend on the font.** `b32568a` and `d735815`, made in parallel, already let the tabs wrap onto a second line on a phone and open the More menu toward the left. `phone-reading.spec.ts` now checks the search results at 320 px with a wide font (Verdana or DejaVu Sans) on every system, and that More and every entry of its menu stay on screen. Before those commits the check found 84 px of overflow on macOS too, so it no longer needs a Linux machine to catch the nightly failure. A first version of this fix, a sideways-scrolling row with More outside it, was dropped in favour of the wrapping tabs.

## Consequences

- Existing installations get the setting when they update their deployment files to the next release. The release notes of that release mention it. An installation that keeps its old `compose.yaml` keeps 64 MB and can meet the same 503 responses under load.
- The browser tests now depend less on the fonts of the machine that runs them. Other screens can still differ by a few pixels between macOS and Linux; the nightly run shows them.
- Nightly results still do not gate releases or merges. Both fixes need a new nightly run on GitHub to confirm them.

## The second run

A maintainer started the nightly workflow again on 2026-12-17 on `main` at `34aeea7`, with the fixes above and M7 ([run 50016748155](https://github.com/datavisionzero/pacanido-metashare/actions/runs/50016748155)). No query ran out of shared memory, and the search page fit the phone. Five suites passed. Three failed for reasons that the first run could not show:

- **upgrade: 1 of 71 checks.** The check that the application log of an update mentions no backup matched the name of M7's migration `202612170100_last_backup_time.sql`, which the log lists as applied. The application made no backup. The check now ignores the lines that name an applied migration. Renaming the migration was rejected: its name describes what it stores, and any later migration could contain the word.
- **e2e: 1 of 190 specs.** `closure-web-interface.spec.ts`, added in parallel with `b32568a`, pressed End in the tabs of My contributions at 390 px and found the last tab only 58 % visible. The tabs of Changes requested, Drafts and Pending show counts once their data has loaded. On the runner the counts arrived after End had scrolled the last tab into view, widened the row, and pushed that tab out again. Members on a slow connection see the same. The shared `Tabs` component now keeps the selected tab fully visible whenever the selection or a count changes. The spec holds the count requests until after End to repeat the order of the runner. Without the fix it fails the same way on the development machine.
- **load: the catalog was not written.** Writing the generated 100,000-video catalog with `COPY` took longer than Npgsql's default command timeout of 30 seconds on the runner. The load scenario itself did not start. The generator now allows each `COPY` 10 minutes, as it already did for the `ANALYZE` that follows. This concerns the test only.
