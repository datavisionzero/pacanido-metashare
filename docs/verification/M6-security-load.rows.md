# M6 security and capacity evidence rows: M6-03 and M6-08

These rows are for the [M6 verification record](M6.md). The design and the choices are in [decision record 0031](../decisions/0031-security-verification-and-load-suite.md).

All tests need only Docker. Names, passwords and keys are synthetic and generated per run. No row or report names a hash, key, member, address, password or code.

Tested commit: `71b9d8d`, see [Final runs](#final-runs).

| Case | Evidence | Suite | Local | Nightly | Remaining work |
|---|---|---|---|---|---|
| M6-03 | One entry per sentence of the case, in the case's order, in the [M6-03 table](#m6-03) below | unit, integration, e2e, ops | Passed 2026-12-16 | Pending | See the [M6-03 table](#m6-03). |
| M6-08 | **`load` suite, `M6LoadTests`**, with the scenario, measurements, hardware, invariants and resulting changes in the [M6-08 section](#m6-08) below | load | Passed 2026-12-16 (`scripts/extended-tests.sh load`) | Pending | The figures come from one development machine, with requests in process and no TLS, proxy or network. One observation is open: the server held up to 56 PostgreSQL connections against a pool of 50, described below. |

## M6-03

| Sentence of the case | Evidence |
|---|---|
| Verify server-side permission checks … against the vision. | `M6PermissionSweepTests.Every_route_refuses_exactly_the_callers_its_declaration_excludes` (integration). It enumerates every endpoint of `/api/web`, `/api/v1` and `/api/contributions/v1` from the routing table. Each one is called as signed out, Reader, Contributor, Trusted Contributor, Moderator, Administrator, suspended, and restricted by a document in read-only and full form. Every outcome must match the route's declaration, and an undeclared route fails. The sweep found handlers that validated input or read storage before checking permission; decision 0031 lists the fixes. `M2SuspensionTests.Role_changes_reach_the_handlers_inside_the_transaction_and_promotion_never_publishes_queued_work` covers the recheck at commit. |
| … sign-in and recovery throttling … | `SessionTests.Sign_in_is_throttled_after_repeated_failures`; `M6SecurityTests.Password_recovery_attempts_are_throttled_per_address_and_per_username`; `AccountSecurityTests.A_member_disables_2FA_only_where_the_policy_allows_and_wrong_codes_are_throttled`; `MembershipHardeningTests.Parallel_invalid_setup_codes_are_throttled_and_the_installation_stays_unconfigured` (integration); `MembershipHardeningTests.Parallel_attempts_never_exceed_the_limit` (unit) |
| … password policy … | `AccountRulesTests` (Core unit): `Accepts_long_unusual_passwords`, `Rejects_weak_passwords`, `Rejects_password_equal_to_username`, `Rejects_passwords_longer_than_the_maximum`, `Embedded_blocklist_is_loaded`; `ApiKeyAndInvitationTests.Registration_validates_passwords_and_unique_usernames`; `AccountSecurityTests.Changing_the_password_needs_the_current_one_and_ends_only_the_other_sessions` (integration) |
| … session request protection … | `SessionTests.Unsafe_web_requests_need_the_forgery_token`, `SessionTests.Session_cookie_is_host_only_http_only_and_secure`, `SessionTests.Sign_out_ends_the_session_on_the_server` (integration); `SessionTests.Wrong_credentials_fail_without_revealing_which_part_was_wrong` |
| … and one-time credential handling … | `M6SecurityTests.One_time_credentials_are_stored_only_as_verifiers_and_never_reach_a_log`: the setup code, passwords, invitation tokens, recovery codes, an Administrator-issued temporary code, API keys and the session token appear in no table row and no log line, including after some of them were used. `M6SecurityTests.A_backup_code_completes_exactly_one_of_two_racing_sign_ins`; `M2RecoveryTests.Personal_recovery_codes_work_once_even_concurrently_and_a_new_set_replaces_the_old`, `M2RecoveryTests.Recovery_through_a_verified_email_address_works_once_and_reveals_no_accounts`, `M2RecoveryTests.An_Administrator_issues_a_temporary_code_only_after_identity_verification` |
| The bundled password blocklist works without an outbound request. | **`ops` scenario `cli`, check `offline`** (`tests/ops/offline.sh`): PostgreSQL runs with `--network none` and the release image joins its network namespace, read-only and without capabilities. Inside it, `/proc/net/dev` lists only `lo`, there is no default route, and an outbound request fails. `setup init` with a listed common password exits 2 with `common_password`, and status stays 6. A strong password completes setup, exit 0. The log holds neither password. `AccountRulesTests.Embedded_blocklist_is_loaded` shows the list is an embedded resource. |
| Rapid web writes, lookups, and uploads are throttled per member, … | `M6SecurityTests.Rapid_web_writes_are_throttled_per_member_and_the_limit_is_separate_from_reads_other_members_and_the_api`, `M6SecurityTests.Rapid_uploads_are_throttled_per_member_and_a_refused_upload_stores_nothing` (integration). The limits apply to the member, not the address, with values in decision 0031. In the load run, contributors without pauses hit `too_many_actions` before the pause was added. |
| … and a throttled lookup is never reported as an unknown hash. | `M6SecurityTests.A_throttled_web_lookup_is_a_temporary_failure_never_an_unknown_hash_and_counts_nowhere`: 429 `lookup_throttled` with `Retry-After`, no outcome and no hash in the body, and no check, miss or stored hash. `M6SecurityTests.An_api_lookup_refused_by_the_daily_limit_is_never_reported_as_unknown_and_counts_nowhere` covers the Metadata Source API, whose only volume refusal is the daily allowance. `M4DailyLimitTests.Parallel_requests_through_two_keys_on_both_apis_never_exceed_the_limit` |
| A forwarded address header from an untrusted sender does not change the throttled address in either proxy configuration. | **`ops` scenario `caddy`**, step "Client addresses behind Caddy: forged X-Forwarded-For cannot bypass sign-in throttling": through bundled Caddy, 30 failed sign-ins with forged `X-Forwarded-For` values from a container count as one client, and the 31st gets 429. **`ops` scenario `proxy`**, step "Forwarded headers: trusted only from the configured proxy", runs the same check through the external nginx proxy. |
| The bundled Caddy writes no access log by default. | **`ops` scenario `caddy`**, step "Network exposure and logs", check "Caddy writes no access log by default" |
| A session survives a browser restart and expires after 30 days without activity. | **e2e** `session-expiry.spec.ts`, "A session survives a browser restart and ends after 30 days without activity (M6-03)" (project `clock`). The session cookie is persistent, HTTP-only and SameSite Lax, and expires 30 days ahead. A browser restart keeps it, and it still works after 29 idle days. After 30 days and a minute, the restarted browser lands on sign-in. `M6SecurityTests.The_session_survives_a_browser_restart_and_ends_after_30_days_without_activity` and `SessionTests.Sessions_slide_with_activity_and_expire_after_30_idle_days` cover the server. |
| Check disabled accounts lose sessions and keys. | `M6SecurityTests.Disabling_an_account_ends_every_session_and_blocks_every_key_on_every_entry_point`: suspension and account deletion end both browsers' sessions on reads and writes and refuse every key, for reads and writes, on the Metadata Source and Contribution APIs. `M2SuspensionTests.Suspension_stops_sessions_and_keys_at_once_and_keys_work_again_when_it_ends`, `M2SuspensionTests.Permanent_revocation_keeps_keys_invalid_and_the_manual_review_choice_reaches_the_handlers` |
| No credential appears in logs or examples. | `CredentialScanTests` (Server unit) scans every tracked and unignored file of the repository: `No_file_of_the_repository_holds_a_credential_shaped_string`, `The_example_environment_file_sets_no_secret_value`, `No_tracked_file_contains_the_local_reference_provider_credentials`. Planted keys and codes were detected. The last test reads the local Bunny test-zone credentials when present and never prints them. Logs are covered by `M6SecurityTests.One_time_credentials_are_stored_only_as_verifiers_and_never_reach_a_log`, by the load run's scan of 44,343 entries at production levels (no credential, no unknown hash), and by the `ops` checks that no container log holds the Administrator password, setup code or storage secret key. No leak was found. |

## M6-08

`scripts/extended-tests.sh load` runs `M6LoadTests` (trait `Suite=load`). It writes `load-report.md` into the suite's results directory. The figures below are from the final run, on `35dd1fc`, started 07:37 CET. An earlier run of the same test code at 07:15 had more contention on the host. All of its invariants held too, and its latencies were about twice as high. It appears under [Earlier run](#earlier-run-for-comparison).

### Hardware and versions

| Component | Value |
|---|---|
| Machine | Apple M6, 12 cores, 32 GiB, macOS 27.2.1 Arm64 |
| Docker | 29.8.2 on OrbStack, 12 CPUs, 15.7 GiB |
| Runtime | .NET 10.0.16, Release build, server in process with no debugger |
| PostgreSQL | 18.7 (`postgres:18-alpine`) with default settings: fsync, synchronous commit and full page writes on, `max_connections` 100, `shared_buffers` 128 MB, `work_mem` 4 MB |
| Object storage | the S3-compatible test container |
| Server settings | database pool 50, production limits for rapid web actions, production log levels |
| Other load | Load average 6.1 before the run and 21.6 after. Other activity: an iOS Simulator map service at about 20 % of one core, an idle container of another worktree, and the agent processes |

### Scenario

- **Catalog:** written by the test-only `CatalogGenerator` in 19.5 s:
  - 100,000 published videos;
  - 123,992 file versions and OSHashes;
  - 20,000 people, 2,910 of them with an alias;
  - 1,500 studios and 400 tags;
  - 658,480 links and 134,882 names.
- **Traffic:** 180 seconds, all at once:
  - 100 signed-in sessions browse, search, open records and load Home, with 100 to 500 ms of think time;
  - 10 API clients send batches of 100 hashes, about one third unknown;
  - 20 contributors submit new videos and edits of 40 shared videos, with 4 to 10 s between submissions and an image upload in one of eight;
  - 4 moderators approve from the head of the queue;
  - 3 browsers sign in and out.
- **Contributions:**
  - 494 attempts, of which 462 were submitted;
  - 32 refused at preview, all `hash_conflict`;
  - 460 approved, and 1 rejected after a lost hash race.
- **Lookups:** 16,319 batch requests, 1,631,900 hash checks, 1,087,951 matches and 543,949 misses.

### Measurements

- **Concurrency:** mean 31.1 requests in flight, at most 137. In total 67,538 requests ran, 375 per second.
- **Connections:** the server held a mean of 51.5 PostgreSQL connections and at most 56, against a pool limit of 50. See the open observation below.
- **Outcomes:**
  - 200: 66,148 (97.9 %); 201: 956; 204: 273;
  - 409 `stale_decision`: 160 (competing moderators); 409 `hash_conflict`: 1.
  - No other status occurred. The error rate outside deliberate refusals was 0.

| Operation | Requests | Median ms | p95 ms | p99 ms |
| --- | ---: | ---: | ---: | ---: |
| lookup:batch100 | 16319 | 75.3 | 147.4 | 224.0 |
| home | 4917 | 105.1 | 184.1 | 298.5 |
| browse:videos | 5604 | 63.9 | 131.8 | 223.1 |
| browse:people | 1904 | 34.2 | 72.7 | 123.4 |
| browse:filtered | 1855 | 50.0 | 113.1 | 176.5 |
| search:title | 3738 | 199.6 | 325.7 | 524.0 |
| search:typo | 3711 | 55.1 | 111.8 | 182.1 |
| search:alias | 3817 | 76.6 | 169.5 | 299.7 |
| search:suggestions | 3695 | 141.6 | 267.9 | 401.3 |
| open:video | 12353 | 41.1 | 94.3 | 165.6 |
| open:person | 2789 | 29.8 | 69.2 | 118.5 |
| open:studio | 2802 | 30.3 | 72.5 | 138.7 |
| contribute:draft | 494 | 67.9 | 147.5 | 432.7 |
| contribute:preview | 494 | 63.8 | 156.2 | 268.6 |
| contribute:submit | 462 | 139.7 | 334.5 | 537.2 |
| contribute:upload | 59 | 123.2 | 537.2 | 540.2 |
| review:queue | 671 | 31.8 | 74.4 | 150.2 |
| review:open | 621 | 75.1 | 157.2 | 238.4 |
| review:approve | 460 | 178.1 | 357.6 | 586.8 |
| review:reject | 1 | 50.9 | 50.9 | 50.9 |
| signin | 241 | 100.8 | 152.3 | 247.1 |
| signout | 241 | 19.5 | 46.7 | 86.7 |

- **Home totals (decision 0027, proposed decision 7):** 30 calls on the idle share took a median of 16.7 ms and a p95 of 20.1 ms. Under load, Home had a median of 105 ms, between a video page (41 ms) and a title search (200 ms), so the exact query stays (0031, proposed decision 4).
- **Storage:**
  - The database was 403 MiB. The largest tables were `record_links` 111 MiB, `records` 83, `record_revisions` 64, `record_names` 60, `hash_associations` 39 and `video_versions` 29.
  - Object storage held 116 objects, 42 KiB.
  - The server log at production levels had 67,780 entries, 16.3 MiB, with no warnings or errors.

### Invariants

All held after the traffic:

- No lookup returned a wrong video, and no hash is live twice.
- No live association points to an unpublished version.
- Every approved submission has its revision. Published records have their revision and primary name. No other submission has a revision.
- Decided submissions hold no locks, and every pending edit holds its lock.
- The allowance per member, the usage per key (requests, checks, matches, misses) and the share totals equal the requests the test sent.
- No unknown hash is in `hash_associations`, `hash_blocks` or the server log, and no credential is in the log.

### What changed because of the measurements

| Finding | Before | After |
|---|---|---|
| The database pool equalled PostgreSQL's default connection limit. `M4DailyLimitTests` was flaky because extra connections got `53300 too many clients` and the server answered 503 | Pool 100 (Npgsql default). 3 of 24 rounds of 80 parallel requests had 503s | `METASHARE_DATABASE_MAX_CONNECTIONS`, default 50. None of 24 rounds failed. The test now asserts the whole status distribution (25×200, 55×429) |
| The log capture text exceeded the largest .NET string at 100,000 videos | Run aborted with `ArgumentOutOfRangeException` | `StreamingLogScan` checks each entry at production levels and keeps only counts |
| Approval cost with hundreds of near-identical pending titles (`OpenSubmissionRecheck` inside the publication transaction) | Approvals median 4 s, p95 68 s, 9 × 503, with host load average 65 from other work | The test uses varied titles: approvals median 178 ms, p95 358 ms. Recorded as 0031 proposed decision 5 |
| Contributors without pauses | 538 × `too_many_actions`, 310 × `limit_reached` | 4 to 10 s between submissions. Both codes stay deliberate refusals |
| Moderators retried submissions that had lost a hash race | 508 × `hash_conflict` on approve | Moderators reject them: 1 conflict, 1 rejection (15 and 15 in the earlier run) |

### Open observation: connections above the pool limit

At most 56 server connections appeared in `pg_stat_activity` (57 in the earlier run), while the pool allows 50. The state of the connections at the first sample above the limit differed between the runs:

- **Final run:** idle, `ClientRead` 23; idle in transaction 18; active 8; others 3.
- **Earlier run:** active, waiting on `WALWrite` 26; idle 13; active 10; idle in transaction 3; others 3.

The excess is still unexplained:

- The server builds one data source with a maximum pool of 50.
- The test's own connections use another application name and are not counted.
- A separate check on a small share sent 400 parallel requests and never saw more than 50 connections.

The count stayed below PostgreSQL's limit of 100, and no request failed. A candidate cause is connections that Npgsql has already given up while their backends have not yet ended.

### Earlier run, for comparison

Same test code at 07:15 CET. Load average was 6.7 before the run, falling, and 64 after it. A `node` process and OrbStack activity appeared near the end.

- **Volume:** 44,101 requests, 245 per second; mean in flight 58.2.
- **Contributions:** 284 approvals, 15 rejections.
- **Lookups:** 7,138 batches.
- **Latency medians (p99):**
  - lookup batch 155 ms (1,047);
  - Home 201 ms (959);
  - title search 346 ms (1,339);
  - video page 106 ms (948);
  - approval 576 ms (1,975).
- **Home totals at rest:** median 18.5 ms.
- **Result:** no unexpected response, and all invariants held.

## Final runs

Tested commit: `71b9d8d` on branch `t3/security-capacity-verification`. It merges `implementation` at `327da6a` into `ba4bf93`. Every suite below ran on 2026-12-16.

- **`scripts/check.sh`:** passed in 45 s on `71b9d8d`.
  - Core: 337 unit tests. Server: 173 unit tests, including `CredentialScanTests`.
  - Web: 329 tests in 29 files.
  - Build with warnings as errors, format and lint passed.
- **`scripts/extended-tests.sh integration`:** passed on `71b9d8d`, 407 of 407 tests.
- **`scripts/extended-tests.sh e2e`:** passed on `71b9d8d`, 167 of 167 tests in 2.4 min.
  - The first run, on `0aa0e1f`, failed in one test: M3-05 arranged 99 versions faster than the new per-member write limit allows and got `too_many_actions`.
  - `35dd1fc` moves the fixture clock forward during that arrangement. Every run since has passed.
- **`scripts/extended-tests.sh ops`:** passed on `71b9d8d`, 345 checks. The scenarios were `image`, `cli` with the new offline check, `caddy`, `proxy` and `guide`, on host ports 5830–5837.
- **`scripts/extended-tests.sh load`:** passed in 3.6 min on `35dd1fc`; this is the final run above. The merge after it changes no server, deployment or script file, only the web app, other tests and documents.
