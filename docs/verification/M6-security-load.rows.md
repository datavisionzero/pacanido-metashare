# M6 security and capacity evidence rows: M6-03 and M6-08

These rows are for the [M6 verification record](M6.md). The design and the choices are in [decision record 0031](../decisions/0031-security-verification-and-load-suite.md).

All tests need only Docker. Names, passwords and keys are synthetic and generated per run. No row or report names a hash, key, member, address, password or code.

Tested commit: see [Final runs](#final-runs).

| Case | Evidence | Suite | Local | Nightly | Remaining work |
|---|---|---|---|---|---|
| M6-03 | One entry per sentence of the case, in the case's order, in the [M6-03 table](#m6-03) below | unit, integration, e2e, ops | Passed 2026-12-16 | Pending | See the [M6-03 table](#m6-03). |
| M6-08 | **`load` suite, `M6LoadTests`**, with the scenario, measurements, hardware, invariants and resulting changes in the [M6-08 section](#m6-08) below | load | Passed 2026-12-16 (`scripts/extended-tests.sh load`) | Pending | The figures come from one development machine, with requests in process and no TLS, proxy or network. One observation is open: the server held up to 57 PostgreSQL connections against a pool of 50, described below. |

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

`scripts/extended-tests.sh load` runs `M6LoadTests` (trait `Suite=load`). It writes `load-report.md` into the suite's results directory. The figures below are from the final run.

### Hardware and versions

| Component | Value |
|---|---|
| Machine | Apple M6, 12 cores, 32 GiB, macOS 27.2.1 Arm64 |
| Docker | 29.8.2 on OrbStack, 12 CPUs, 15.7 GiB |
| Runtime | .NET 10.0.16, Release build, server in process with no debugger |
| PostgreSQL | 18.7 (`postgres:18-alpine`) with default settings: fsync, synchronous commit and full page writes on, `max_connections` 100, `shared_buffers` 128 MB, `work_mem` 4 MB |
| Object storage | the S3-compatible test container |
| Server settings | database pool 50, production limits for rapid web actions, production log levels |
| Other load | Load average 6.7 before the run and falling. Nothing else ran except the agent processes, and there were no other containers. A `node` process and OrbStack activity appeared near the end. Load average afterwards was 64, mostly from this run |

### Scenario

- **Catalog:** written by the test-only `CatalogGenerator` in 20.9 s:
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
  - 451 attempts, of which 429 were submitted;
  - 22 refused at preview (5 `hash_conflict`, 17 `record_locked`);
  - 284 approved, and 15 rejected after a lost hash race.
- **Lookups:** 7,138 batch requests, 713,800 hash checks, 475,899 matches and 237,901 misses.

### Measurements

- **Concurrency:** mean 58.2 requests in flight, at most 137. In total 44,101 requests ran, 245 per second.
- **Connections:** the server held a mean of 51.7 PostgreSQL connections and at most 57, against a pool limit of 50. See the open observation below.
- **Outcomes:**
  - 200: 42,870 (97.2 %); 201: 880; 204: 233;
  - 409 `stale_decision`: 103 (competing moderators); 409 `hash_conflict`: 15.
  - No other status occurred. The error rate outside deliberate refusals was 0.

| Operation | Requests | Median ms | p95 ms | p99 ms |
| --- | ---: | ---: | ---: | ---: |
| lookup:batch100 | 7138 | 154.6 | 665.3 | 1047.0 |
| home | 3604 | 200.8 | 645.8 | 959.4 |
| browse:videos | 3955 | 137.0 | 625.8 | 927.9 |
| browse:people | 1353 | 85.8 | 423.1 | 696.4 |
| browse:filtered | 1323 | 119.9 | 558.7 | 908.1 |
| search:title | 2700 | 345.6 | 993.2 | 1339.4 |
| search:typo | 2621 | 118.1 | 523.7 | 814.5 |
| search:alias | 2739 | 157.4 | 631.2 | 913.9 |
| search:suggestions | 2667 | 320.0 | 1217.4 | 1629.0 |
| open:video | 8809 | 106.4 | 611.7 | 947.8 |
| open:person | 2012 | 80.1 | 485.5 | 772.3 |
| open:studio | 2032 | 80.8 | 464.4 | 711.7 |
| contribute:draft | 451 | 162.6 | 657.2 | 899.5 |
| contribute:preview | 451 | 157.0 | 805.9 | 1150.0 |
| contribute:submit | 429 | 385.6 | 1107.5 | 1317.0 |
| contribute:upload | 58 | 422.4 | 882.7 | 1450.5 |
| review:queue | 406 | 86.2 | 513.4 | 805.2 |
| review:open | 402 | 184.1 | 842.5 | 1255.9 |
| review:approve | 284 | 576.1 | 1515.7 | 1975.2 |
| review:reject | 15 | 126.7 | 277.5 | 441.0 |
| signin | 211 | 157.1 | 515.2 | 725.1 |
| signout | 211 | 48.8 | 262.7 | 361.7 |

- **Home totals (decision 0027, proposed decision 7):** 30 calls on the idle share took a median of 18.5 ms and a p95 of 21.8 ms. Under load, Home was in the range of the other reads, so the exact query stays (0031, proposed decision 4).
- **Storage:**
  - The database was 402 MiB. The largest tables were `record_links` 111 MiB, `records` 83, `record_revisions` 64, `record_names` 59, `hash_associations` 39 and `video_versions` 29.
  - Object storage held 116 objects, 42 KiB.
  - The server log at production levels had 44,343 entries, 10.7 MiB, with no warnings or errors.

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
| Approval cost with hundreds of near-identical pending titles (`OpenSubmissionRecheck` inside the publication transaction) | Approvals median 4 s, p95 68 s, 9 × 503, with host load average 65 from other work | The test uses varied titles: approvals median 576 ms, p95 1.5 s. Recorded as 0031 proposed decision 5 |
| Contributors without pauses | 538 × `too_many_actions`, 310 × `limit_reached` | 4 to 10 s between submissions. Both codes stay deliberate refusals |
| Moderators retried submissions that had lost a hash race | 508 × `hash_conflict` on approve | Moderators reject them: 15 conflicts, 15 rejections |

### Open observation: connections above the pool limit

At most 57 server connections appeared in `pg_stat_activity`, while the pool allows 50.

At the first sample above the limit, connections were in these states:

- active, waiting on `WALWrite`: 26;
- idle, `ClientRead`: 13;
- active: 10;
- idle in transaction: 3;
- others: 3.

A separate check found one data source with a maximum pool of 50. In that check, 400 parallel requests never showed more than 50 connections. The likely cause is backends finishing a commit flush after the client released or broke the connection, but this is not confirmed. The count stayed below PostgreSQL's limit of 100, and no request failed.

## Final runs

Filled in after the final checks.
