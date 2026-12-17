# 0031 Per-member action limits, permission order, a bounded connection pool, and the load suite

**Status** — Accepted, with proposed product decisions at the end. The maintainer accepted the open items for 0.1.0-rc.1 on 2026-12-17, see [0033](0033-maintainer-decisions-for-the-first-release-candidate.md). Item #3 waits for the change that adds more than one application container and is listed under [After the first release](../Implementation-Plan.md#after-the-first-release).

**Date** — 2026-12-15

## Context

Acceptance case M6-03 verifies the [security rules of a public share](../../Vision.md#operating-a-public-share) against the shipped behavior. M6-08 runs the [initial capacity scenario](../../Vision.md#operating-a-public-share): 100,000 videos, 100 active sessions, and parallel batch lookups alongside sign-ins, searches, submissions, and reviews. Earlier records set the ground:

- [0004](0004-accounts-sessions-and-keys.md): sign-in throttling in memory for a single server process.
- [0006](0006-test-tiers-and-fixture-host.md): fixtures stay out of the release image.
- [0023](0023-metadata-source-completion-and-quotas.md): the daily API allowance.
- [0027](0027-statistics-dashboards-and-audit-log.md): the community totals, and proposed decision 7, which waited for this measurement.

The audit found three gaps:

- Rapid web actions were not limited per member.
- Several handlers validated input or read storage before they checked the caller's permission.
- The database connection pool was as large as PostgreSQL's default connection limit.

## Decision

### Per-member limits for rapid web actions

Every unsafe request of a signed-in session on `/api/web` passes one limit per member, after the session, forgery, and restriction checks and before the handler runs. The limit applies to the member ID, not the client address, so several members behind one address do not share it.

| Kind | Routes | Limits |
| --- | --- | --- |
| Lookup | `POST /api/web/identify` | 30 per minute and 600 per hour |
| Upload | `POST /api/web/images`, `PUT /api/web/account/picture`, `PUT /api/web/admin/share-logo` | 60 per 10 minutes |
| Write | every other unsafe method | 60 per minute and 1,000 per hour |

Signing out is exempt, so a member can always end a session. Reads are never limited.

A refused action answers 429 with `Retry-After` and changes nothing:

- A refused **lookup** uses the code `lookup_throttled`. Its message says that nothing was decided about the file and when to try again. It never carries a lookup outcome or the hash. It is not counted as a check or a miss, and nothing about it is stored.
- A refused **write or upload** uses the code `too_many_actions`.

Interactive use stays far below these numbers. One deliberate click a second for a whole minute is still within the write limit.

The limits live in memory in the server process, in the same sliding-window throttle as sign-in (0004). A share runs one application container, so one process sees every request. PostgreSQL enforcement would cost a write on every action and is not needed for a single instance. If the share ever runs several application instances, these windows move to a PostgreSQL table, like the daily allowance's single-statement counter.

The bearer APIs have no per-member short-interval limit. The vision's daily limit has "no separate quotas per key, endpoint, hash, application, or shorter time interval". On the Metadata Source API the only refusal of a lookup for volume is therefore the daily allowance's 429 `daily_limit_reached`. It also never reports a hash as unknown and records no miss.

### Permission first, on every route

Every handler checks the caller's permission before it validates input, resolves services that need configuration, or reads data. A member without the permission learns nothing about the input or the share's state from the refusal.

A sweep test enforces this. It calls every route of `/api/web`, `/api/v1`, and `/api/contributions/v1` as each role:

- signed out;
- Reader, Contributor, and Trusted Contributor;
- Moderator and Administrator;
- suspended;
- restricted by an unacknowledged document, read-only or full.

Each outcome must match a declared expectation, and a route without a declaration fails the test.

The sweep found these defects, now fixed:

- comments on submissions;
- version removal and hash transfer;
- image visibility;
- uploads;
- the profile slot list;
- Contribution API image reads, which resolved storage first;
- the content report and decision routes, where the review routes and the administration routes now each decide only their own area.

A member who can neither review nor manage members gets 404 from the image visibility route. That keeps the existence of hidden image uses private, as before.

### A bounded database connection pool

The server opens at most 50 PostgreSQL connections, `METASHARE_DATABASE_MAX_CONNECTIONS`. Requests beyond that wait for a free connection instead of failing.

Before, the pool defaulted to 100, PostgreSQL's own default `max_connections`. A busy server could take every connection, and further connections failed with `53300 too many clients`, answered as 503. That would lock out the command line and backups, and it made a parallel test flaky:

- **Before:** 3 of 24 parallel rounds of 80 requests had 503s.
- **After:** none of 24 rounds did.

`M4DailyLimitTests` now compares the whole status distribution, so any outcome other than 25×200 and 55×429 fails it.

### Offline password check

The ops suite runs setup in containers with only a loopback interface. PostgreSQL uses `--network none`, and the application joins its network namespace. Setup with a listed common password is refused with `common_password`, and a strong password completes setup. A blocklist that needed an outside service would fail or hang there.

### The load suite

`scripts/extended-tests.sh load` runs one test, `M6LoadTests`, in the nightly matrix. The integration suite excludes it.

- **Catalog.** `CatalogGenerator` builds the catalog with the server's own code:
  - the document types, the name normalization, and the derived name and link rows;
  - random record and version IDs;
  - synthetic OSHashes from a reproducible mix of a counter.

  It writes the rows straight to PostgreSQL with binary `COPY`, taking table and column names from the EF Core model, and analyzes the tables afterwards. The test project is the only place it exists. The release image has no such code, route, or command, and the fixture isolation test is unchanged.
- **Database.** PostgreSQL uses the pinned image with its default settings, as the bundled deployment runs it: durable writes and `max_connections` 100. The integration suite's fast settings are not used.
- **Server.** The server runs in process with the production limits for rapid web actions. The fake clock follows real time during the traffic.
- **Measurement path.** Requests go through the in-memory test transport. The figures cover the application and the database, without TLS, a reverse proxy, or a network.
- **Traffic.** For `METASHARE_LOAD_SECONDS`, 180 by default, all of these run at once:
  - 100 sessions browse, search, open records, and load Home;
  - 10 API clients send batches of 100 hashes, about one third of them unknown;
  - contributors submit new videos and edits of a few shared videos;
  - moderators approve from the head of the queue;
  - three browsers sign in and out.
- **Failures.** Only these refusals are deliberate:
  - the throttling codes;
  - the daily allowance;
  - the lost races of review, locks, and hashes, for example `stale_decision`, `records_locked`, and `hash_conflict`.

  Any other non-success response fails the test. There are no latency thresholds.
- **Invariants.** After the traffic, these must hold:
  - every lookup answered the generated video or nothing, and no hash is live twice;
  - every approved submission is fully published and nothing else is;
  - decided submissions hold no locks, and pending edits hold theirs;
  - the allowance, the per-key usage, and the share totals equal the requests sent;
  - no unknown hash is stored or logged, and no credential is logged.
- **Report.** `load-report.md` holds the latency per operation, outcomes by status, concurrency, connections, storage, hardware, and versions. It never names a hash, key, member, or address.

### Load results and what changed

The record of the final run is in the [M6 verification record](../verification/M6.md#m6-08). It used 100,000 videos, 180 seconds of traffic, an Apple M6 with 12 cores, and Docker with 12 CPUs. In short:

- 67,538 requests ran, 375 per second, with a mean of 31 and at most 137 in flight. Every response was a success or a deliberate refusal, and every invariant held.
- Medians were 30 to 200 ms for reads, searches and batch lookups, and 178 ms for approvals. The p99 of every operation was below 600 ms.
- An earlier run of the same code on a busier host had about twice these latencies.

The measurements changed four things:

- **The connection pool.** The bound above came from the flaky daily-limit test. Under load the server kept the pool full, and nothing failed.
- **The log check.** The capture used by the other suites holds every entry as text. At this volume it exceeded the largest .NET string. The load test therefore scans each entry as it is written and keeps only counts. It uses the production log levels, so it checks what a share would really write.
- **Approval cost with near-identical pending titles.** An early run gave hundreds of pending submissions almost the same title. Every approval then rechecked all of them inside its publication transaction (`OpenSubmissionRecheck`). Approvals took a median of 4 seconds and a p95 of 68 seconds, and 9 timed out as 503. The machine was also heavily loaded by other work. Real contributors do not submit hundreds of near-identical names at once, so the test now varies its titles. A later change bounds this cost; see proposed decision 5.
- **Bot-like test pacing.** Contributors that submitted without pauses hit `too_many_actions` and the limit of 20 open submissions per member, as intended. The test now waits 4 to 10 seconds between submissions. Reviewers reject a submission that lost a hash or lock race instead of retrying it forever.

**Home totals (0027, proposed decision 7).** At rest, 30 calls of the totals with 100,000 videos and 124,000 hashes took a median of 16.7 ms and a p95 of 20.1 ms. Under load, Home had a median of 105 ms, between opening a video (41 ms) and a title search (200 ms). The totals do not stand out, so the exact query stays and no counter table is introduced.

**Connections above the pool limit (resolved).** The first sampler counted at most 56 backends named `metashare` in `pg_stat_activity` (57 in the earlier run), while the pool allows 50. The excess was a measurement artefact:

- PostgreSQL starts parallel query workers for large scans, for example title searches over 100,000 videos. A worker appears in `pg_stat_activity` with `backend_type = 'parallel worker'` and the application name of the client connection it works for.
- Workers use background worker slots. Their number is limited by `max_worker_processes`, 8 by default. They take no connection slot under `max_connections` and cannot cause `53300 too many clients`. A full pool of 50 plus up to 8 workers matches the observed 56 and 57.
- The 400-request probe on a small share never exceeded 50, because small tables never get parallel plans.
- The server opens no other connections under that name. Migrations, readiness, the worker and every feature use the single data source. Backup and restore use their own names (`metashare-backup`, `metashare-restore`) and one connection each.

`ConnectionBudgetTests` shows this on a small share. It forces parallel plans with `debug_parallel_query` and uses a pool of 4. Client backends peaked at exactly 4, and 3 or 4 workers named `metashare` came on top. The load sampler now reports server connections, parallel workers, the test's own connections, and all client connections separately. The load test fails if server connections ever exceed the pool. The evidence is in the [M6 record](../verification/M6.md#resolved-observation-connections-above-the-pool-limit) and the [reconciliation](../verification/Reconciliation.md#built-in-the-closure-round).

## Consequences

- A member who scripts the web app hits a 429 within a minute. A library tool should use the Metadata Source API, where only the daily allowance applies.
- The application holds at most `METASHARE_DATABASE_MAX_CONNECTIONS` client connections, 50 by default. Parallel query workers do not count against `max_connections`. With PostgreSQL's default of 100, at least 50 connection slots stay free for the command line, a backup and an operator. An operator with an external PostgreSQL that allows fewer than about 60 connections should lower the setting.
- A publication rechecks at most 10 affected open submissions in its own transaction. The worker rechecks the rest right after the commit, normally within one poll interval (5 seconds by default) plus the time to evaluate them.
- The load figures describe one development machine, with requests in process and no TLS or proxy. They are initial conditions, not capacity promises.
- Home keeps the exact totals query of 0027.

## Proposed product decisions

1. **The limit values.** Writes are limited to 60 a minute and 1,000 an hour, lookups to 30 a minute and 600 an hour, and uploads to 60 in 10 minutes. *Assumption:* no person reaches them interactively. A moderator who clears a long queue makes about one decision every few seconds. *Recommendation:* keep them and revisit only if a real moderator reports a refusal.
2. **No short-interval limit on the bearer APIs.** *Assumption:* the vision's sentence about rapid lookups means the web app, because its daily limit forbids shorter quotas on the APIs. *Recommendation:* keep the daily allowance as the only API limit.
3. **Single instance.** *Recommendation:* keep the limits in memory while a share runs one application container. Move them to PostgreSQL in the same change that adds multi-instance support.
4. **No counter table for the Home totals.** This resolves 0027's proposed decision 7. *Recommendation:* keep the exact query, because it takes about 17 ms with 100,000 videos and Home is not slower than the other reads under load.
5. **Recheck cost inside approvals (settled 2026-12-16).** Each publication used to recheck every pending submission with a similar name in its own transaction. Measured with a test share (fast PostgreSQL settings, one approval at a time, host load average 7 to 17):

    | Similar pending submissions | Before: statements per approval | Before: time | After: statements per approval | After: time |
    | ---: | ---: | ---: | ---: | ---: |
    | 10 | 267–294 | 89–232 ms | 247–258 | 71–306 ms |
    | 100 | 2,170–2,210 | 0.7–1.2 s | 249–251 | 0.11–0.15 s |
    | 500 | 8,712–9,085 | 6.1–7.9 s | 196–223 | 0.05–0.43 s |

    - **The cost was the loop, not query plans or lock waits.** Every query in it ran in 5 ms or less with index or small hash scans, even at 500. A sampler of lock waits every 20 ms saw none, also with two concurrent approvals, because the loop takes `FOR UPDATE SKIP LOCKED`. The cost was about 20 statements and one full proposal evaluation per similar submission, all inside the publication transaction. That transaction held its record and row locks for seconds. Each evaluation also read up to 500 matching *pending* names, so the time per submission grew with N: about 8 ms at 100 and 24 ms at 500.
    - **What changed.** A recheck evaluation skips the pending-match query (`EvaluationOptions.SkipPendingDuplicates`), because matches with other pending work never become issues. The publication transaction rechecks at most `OpenSubmissionRecheck.InlineLimit` (10) affected submissions itself, oldest first. In one statement it writes a durable `submission.recheck` scheduled action for every other affected submission. That includes rows another transaction holds at that moment. Before, those rows were skipped and never learned of this publication. The worker merges the requests for one submission, locks it, evaluates it against the catalog as it is then, and flags it through the same `FlagAsync`.
    - **The rules stay intact.** Publication, uniqueness, and locks are unchanged and enforced in the same transaction. Nothing invalid can publish in between: an automatic approval rechecks everything before publishing, and every approval revalidates the whole submission. In measured runs at 10, 100, and 500, the final flags equalled a fresh full evaluation of every open submission, with no differences. The uncapped and the capped code also ended with the same 282 of 498 submissions flagged at N=500. The bound applies to every caller of the recheck, including requirement and profile changes that recheck all open work.
    - **The remaining trade-off.** Beyond the first 10, affected submissions learn of a publication after its commit, normally within one worker poll (5 seconds) plus evaluation time. At N=500, the worker needed 4.6 to 6.3 s for 499 rechecks, merged from 1,953 requests. A reviewer who approves one of them in that window has not yet seen a new `new_potential_duplicate` note. A missing explanation or a conflict still blocks the approval. `RecheckCostTests` fails if statements or time per approval grow with the number of similar pending submissions, or if a locked submission is never rechecked.
