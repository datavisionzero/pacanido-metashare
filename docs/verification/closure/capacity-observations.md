# Closure: the two open capacity observations of M6-08

Scope: the two observations that the [M6-08 row](../M6.md#m6-08) left open, decision record
[0031](../../decisions/0031-security-verification-and-load-suite.md). One is the PostgreSQL connections above the pool
limit. The other is the cost of rechecking similar pending submissions inside an approval (proposed decision 5).

```
dotnet test tests/Metashare.Extended.Tests --filter "FullyQualifiedName~ConnectionBudgetTests|FullyQualifiedName~RecheckCostTests"
scripts/extended-tests.sh load
```

## Items

| Item | What changed | Commit | Tests | Still open |
|---|---|---|---|---|
| Connections above the pool cap (56 to 57 backends named `metashare` against a pool of 50) | **A measurement artefact, not extra connections.** PostgreSQL gives parallel query workers the application name of their leader. They use background worker slots (`max_worker_processes`, default 8), not `max_connections` slots, and cannot cause `53300`. A full pool of 50 plus up to 8 workers explains 56 and 57. The server opens no connection outside its single data source under that name. Backup and restore use `metashare-backup` and `metashare-restore`, with one connection each. The load sampler now counts server client connections, parallel workers, harness connections and all client connections separately. It fails the run if server client connections exceed the pool | `4f22d54` | `ConnectionBudgetTests.Server_client_connections_stay_within_the_pool_and_parallel_workers_only_share_its_name`: pool 4 with forced parallel plans; client backends peaked at exactly 4, plus 3 or 4 workers named `metashare` (two runs). `M6LoadTests`: server connections at most 50, workers at most 7 (run below) | Nothing. The server needed no change, so there is no fix for the test to fail without. Its teeth: it requires the pool to fill (exactly 4) and fails on a fifth client backend |
| Recheck cost inside approvals (0031 proposed decision 5) | Measured first, see below. The cost was the per-submission loop inside the publication transaction: about 20 statements and one full evaluation per similar pending submission. Query plans and lock waits were not the cause. Now a recheck evaluation skips the pending-match query, which never produces an issue. The publication transaction rechecks at most 10 affected submissions. One statement writes a durable `submission.recheck` action for the rest and for rows another transaction holds. Those rows were skipped and never rechecked before. The worker merges the requests per submission and flags it against the catalog as it is then. Proposed decision 5 is settled in 0031, with a note in 0014 | `ac7f16b` (code), `a20267e` (decision records) | `RecheckCostTests.Approval_cost_does_not_grow_with_the_number_of_similar_pending_submissions`: about 15 similar pending gave 244 statements and a median of 142 ms; about 150 gave 223 and 88 ms. Without the change the same test failed with 409 → 3,006 statements and 253 → 2,480 ms. `RecheckCostTests.A_submission_locked_by_another_transaction_still_learns_of_the_publication` failed without the change: the locked submission stayed unflagged. The existing recheck tests pass: `ReviewWorkflowTests`, `M2SettingsTests`, `M3CatalogRulesTests`, `M3ArchivalTests`, `M3VersionCorrectionTests`, `M3HashModerationTests` and others, 76 of 76 | Beyond the first 10, affected submissions learn after the commit, within one worker poll (5 s default) plus evaluation time. A reviewer approving in that window has not yet seen a new `new_potential_duplicate` note. A missing explanation or a conflict still blocks the approval, and an automatic approval rechecks everything. This is stated in 0031 |

## Measurements: recheck cost

A temporary probe, not committed, ran one test share per size with fast PostgreSQL settings. It created N pending videos titled "Harbour lights at dawn 000" … "N", each with an explanation, then measured:

- one approval, twice;
- two approvals at once by two reviewers;
- the number of statements, by counting Npgsql tracing activities for the share's database;
- lock waits, by sampling `pg_stat_activity` for `wait_event_type = 'Lock'` every 20 ms;
- the query plans, with `EXPLAIN (ANALYZE, BUFFERS)` after the rounds.

Host load averages were 7 to 17. Other agents ran test suites at the same time.

| N similar pending | Before: statements | Before: approval time | After: statements | After: approval time |
| ---: | ---: | ---: | ---: | ---: |
| 10 | 267–294 | 89–232 ms | 247–258 | 71–306 ms |
| 100 | 2,170–2,210 | 680–1,198 ms | 249–251 | 108–146 ms |
| 500 | 8,712–9,085 | 6.1–7.9 s (earlier run 6.0–11.8 s) | 196–223 | 46–428 ms |

- **Plans.** The candidate query took 0.4 ms at N=10, 1.1 ms at 100 and 5.0 ms at 500, a hash join over 498 names. The evaluator's pending-match query took at most 1 ms with a bitmap or sequential scan of 500 rows. The published-match query took 0.1 ms on `record_names_type_match_idx`. An index would not help.
- **Lock waits.** None were observed in any round, including two concurrent approvals. The loop uses `FOR UPDATE SKIP LOCKED`. Before the change, one of two concurrent approvals at N=500 took 58–77 ms because it skipped every row the other held. Those submissions then never learned of its publication. That was the gap now closed.
- **Where the time went.** Each similar submission cost about 18 round trips: settings, the revision, the profile, merge state, locks, published and pending matches, notifications, and a savepoint pair per save. Each evaluation also ran in-memory matching against up to 500 pending names. So the time per submission grew from about 8 ms at N=100 to 24 ms at N=500.
- **The deferred work.** At N=500 the worker processed 499 rechecks, merged from 1,953 requests, in 4.6–6.3 s outside any request. At N=100 it took 0.7–2.0 s.
- **Equivalence.** In every run, after the worker had run, the stored issues of every open submission equalled a fresh full evaluation: 0 differences at 10, 100 and 500. The capped code and the code without the cap ended with the same 282 of 498 flagged at N=500, and 98 of 98 at N=100. Not every candidate gets flagged, because the trigram candidate query is wider than the name matching rule.

## Load suite run

`scripts/extended-tests.sh load` passed in 3.9 minutes, on `73dfb3f`: this branch with `implementation` at `3d77fac` merged. It ran 2026-12-16 from 22:17 to 22:21 CET.

- **Load average:** 8.76, 15.55, 12.53 before, and 33.74, 22.93, 16.18 after. Other agents were running Playwright browsers (three headless Chromium processes at 20–45 % CPU each), `node` and another `dotnet` process the whole time.
- **Connections:** server 49.7 mean, 50 max, against a pool of 50. Parallel workers 2.5 mean, 7 max. Harness 1. All client connections 50.7 mean, 51 max, against `max_connections` 100. A count by name alone would have peaked at 57, as in the earlier runs.
- **Result:** 49,068 requests, 272 per second, a mean of 51 and at most 137 in flight. There was no unexpected response and every invariant held.
- **Contributions:** 334 approvals, 17 rejections after a lost hash race, and 114 × `stale_decision`.
- **Medians (p99), compared with the M6-08 final run:**
  - lookup batch: 161 ms (643), was 75 ms (224);
  - Home: 218 ms (603), was 105 ms (299);
  - title search: 387 ms (1,010), was 200 ms (524);
  - video page: 92 ms (581), was 41 ms (166);
  - approval: 483 ms (1,472), was 178 ms (587).

**What the comparison can carry.** Every operation, reads included, is 2 to 2.5 times slower than in the M6-08 final run. Reads use no code this branch changed. The host load average rose from 8.8 to 33.7 during the run, from other agents' test suites. The M6-08 final run started at 6.1 and the earlier M6-08 run reached 64. Approvals slowed by the same factor as the reads. This run therefore shows no regression and no improvement in latency. The load test varies its titles, so it hardly exercises the recheck bound; `RecheckCostTests` and the probe measure that. What this run does establish is the connection breakdown: server connections never exceeded the pool, and the excess seen by name came from parallel workers.

## Checks run

All checks below ran on 2026-12-16, on `83d7d1b`: this branch with `implementation` at `3d77fac` merged.

- **`scripts/check.sh`:** passed in 59 s. Core 352 unit tests, Server 173, web 354 tests in 30 files, and the build with warnings as errors, format and lint.
- **`scripts/extended-tests.sh integration`:** 439 of 440 passed, with a load average of 17.8 to 39.6.
  - The failure was `M6SecurityTests.One_time_credentials_are_stored_only_as_verifiers_and_never_reach_a_log`: "the database holds credential 7 in plain text". Credential 7 is the API key's random suffix, searched for as a substring of the whole database dump.
  - Rerun alone, it passed 3 of 3. No code that test touches was changed here. It looks like a chance collision of the random suffix with other data in the dump, but that is not proven.
  - `ConnectionBudgetTests` and both `RecheckCostTests` passed in the full run.
- **`scripts/extended-tests.sh e2e`:** 163 of 167 passed, with a load average of 24 to 6.
  - The four failures all happened in the setup of a fresh share, before any test step: two `beforeAll` timeouts and two `invalid_setup_code`. They were `m5-dashboards`, `notifications`, `own-submission` and `screens`.
  - Other agents ran browser suites on the default port range 5180–5199 at the same time. Rerun alone with `E2E_PORT_RANGE=6420-6439`, the four files passed, 7 of 7 tests.
- **`scripts/extended-tests.sh load`:** passed on `73dfb3f`, see above.
