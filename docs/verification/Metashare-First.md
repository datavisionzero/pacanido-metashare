# Metashare-first verification record

Evidence for the [MF1 acceptance cases](../Acceptance-Criteria.md#mf1-metashare-first-first-loop), [MF2 acceptance cases](../Acceptance-Criteria.md#mf2-metashare-first-fast-and-unattended) and the [Metashare-first task list](../Metashare-First-Plan.md). The [guide](README.md) explains the columns and values.

[Phase 1](https://github.com/datavisionzero/pacanido-metashare/pull/6) was built and tested locally on 2026-12-20. The tested implementation is [`bb108ea`](https://github.com/datavisionzero/pacanido-metashare/commit/bb108eac9622bb7bcd4e78f45d215cd6e4b03c83). The first implementation was `f48e144`. Two additional PostgreSQL tests exposed races during a rebuild. A third test showed how an unchanged match could be lost after a filtered page. The results below include the fixes.

How the evidence was gathered:
- **The journal (MF1-01 to MF1-07)** has no route in this phase. The integration tests read it in PostgreSQL through `HashIndexJournal`, the same code the routes of phase 2 will use, and compare it with `VisibleVersions`, the shared visibility query.
- **Integration checks.** For each share that reached database readiness, `TestShare.DisposeAsync` checks that the server kept the journal current and compares its items with the visible versions. The two outage tests make this comparison immediately before stopping PostgreSQL. Database errors fail the check. When a fixture has deliberately made the journal stale through a separate connection, the check verifies the source of the stale flag. Removing the trigger on `content_restrictions` made 2 of 13 selected tests fail with "The hash index journal differs from the visible versions". Both passed again with the trigger restored.
- **The own share (MF1-08 to MF1-10)** runs in the integration suite against PostgreSQL in Docker and against the release image over HTTPS. In both proxy modes the `ops` suite exercises the default installation with one key and the deployment guide with a key per application.
- **Synthetic data.** Members, titles and OSHashes are generated per run. No lookup hash, key or password is written to a step or to this record.

## Cases

| Case | Commit | Evidence | Local | Nightly | Remaining work |
|---|---|---|---|---|---|
| MF1-01 | `bb108ea` | **Integration** `MF1VisibilityTests.A_hidden_hash_is_in_neither_the_lookup_the_shared_query_the_record_reads_nor_the_index`: six videos, one visible and one each with a blocked hash, an archived video, a hidden record, a hidden title, and a removed version. For each hidden one the single lookup answers 404, the batch lookup `missing`, `VisibleVersions` by hash and by video nothing, the journal no item, and `records/batch` no version. The visible video keeps its hash in all five. After both content decisions are reversed and the archived video is reactivated, their three hashes are back everywhere; the blocked hash and the removed version stay out. The lookup, `SourceDocumentLoader` and `EditorRecords` read through `VisibleVersions`, and the existing lookup, catalog, privacy and editor tests pass unchanged | Passed 2026-12-20 | Pending | None |
| MF1-02 | `bb108ea` | **Integration** `MF1JournalWriterTests` (5 tests), each comparing the journal with the shared query after every step: a standalone version, a direct publication that adds one version and removes another under one sequence number, and an approved submission; a new title, a confirmation that flips nothing, a lookup, a refused addition and a rolled-back transaction, which write no row and leave no note; report decisions that dismiss, remove, reassign and block, a lifted block, and the transfer of a reserved hash; cleanup after misuse, a merge, archival, reactivation, the loss of a last version, and archive retention; a hidden record and its reversal, a hidden field that withholds nothing, and a hidden primary title followed by a new title; confirmations and an automatic observation at a threshold of 2, where only the one that reaches the threshold takes a sequence number. The permission sweep uses the same end-of-test check | Passed 2026-12-20 | Pending | None |
| MF1-03 | `bb108ea` | **Integration** `MF1JournalHistoryTests.A_change_set_holds_each_video_once_as_a_replacement_or_a_deletion`: a hash moves from A to B in one transaction (both videos once, at one sequence), a video loses its last version and is archived (a deletion), a merge retires the loser (a deletion, the survivor a replacement), a reactivated video returns with its versions, and a probable version becomes exact after a confirmation. The change set over the whole range holds each video once with its final item, a video that changed and changed back is left out, an earlier snapshot still reads as it did, and no sequence between the first and the last shows one hash on two videos. `A_match_omitted_from_a_page_while_archived_returns_even_if_its_item_is_unchanged` models a filtered snapshot and reads the next changes one video per page. The restored video returns once alongside a deletion. Applying both changes yields the current index | Passed 2026-12-20 | Pending | None |
| MF1-04 | `bb108ea` | **Integration** `MF1JournalHistoryTests.Writers_that_commit_in_the_opposite_order_of_their_start_never_hide_a_change_from_a_reader`: the writer that started first commits last; a reader between the two commits sees the other writer's video at the next sequence, and its next change set holds exactly the late one. `…A_thousand_competing_writers_and_a_paging_reader_never_miss_or_duplicate_a_video`: 1,000 writers at a parallelism of 24 change 40 videos in 1,500 committed transactions (adds, removals, moves between videos) and 100 rolled-back ones, while a reader applies change sets in pages of 7 to its copy. At every checkpoint the copy equals a fresh snapshot of that sequence. The final index equals the writers' plan, the sequence advanced by exactly 1,500, and `hash_index_pending` is empty. The 1,000-writer test completed in 15 seconds in the full integration run | Passed 2026-12-20 | Pending | None |
| MF1-05 | `bb108ea` | **Integration** `MF1JournalLifecycleTests.A_changed_confirmation_threshold_recomputes_every_confidence_and_starts_a_new_generation`: raising the threshold to 2 turns a Contributor's version probable and keeps the Administrator's exact; the generation changes, only current rows remain, and the journal equals the shared query. Storing the same value again changes nothing, another setting starts no generation, and lowering the threshold is another generation with the earlier confidence. **Load** `MF1HashIndexLoadTests`, see [the measurement](#rebuild-on-100000-videos): the settings request took 5.8 s for 100,000 videos, within its budget of 30 s, so the rebuild stays in the settings transaction | Passed 2026-12-20 | Pending | None |
| MF1-06 | `bb108ea` | **Integration** `MF1JournalLifecycleTests.Closed_rows_leave_after_thirty_days_and_the_current_index_stays` with the controllable clock: on day 29 both closed rows stay and the floor is unchanged; on day 31 the row closed on day 0 is gone, the floor is its last sequence, and the row closed 29 days earlier stays. The current index and its snapshot are unchanged. After 40 more days without the server the overdue maintenance runs once after the restart, removes the last closed row, and schedules exactly one next run. `Maintenance_keeps_the_generation_of_a_rebuild_that_commits_while_it_waits` verifies that the waiting worker rechecks the stale flag after taking the journal lock. It kept the generation that the first worker committed | Passed 2026-12-20 | Pending | None |
| MF1-07 | `bb108ea` | **Integration** `MF1JournalLifecycleTests.A_new_share_has_a_journal_and_a_journal_behind_the_catalog_is_marked_stale_and_rebuilt`: the first start fills the journal the migration left stale; a restart keeps the generation and the sequence; an upgrade from a release without the journal, simulated with the migration's state and rows only in the catalog, is filled at the next start; a statement on a connection of its own marks the journal stale with that connection's name, never `metashare`, the server keeps writing meanwhile, and the daily maintenance and the next start each rebuild it under a new generation. `…A_backup_leaves_the_journal_out_and_a_restore_fills_it_under_a_new_generation`: the backup manifest lists none of the three tables, and the restored share has a complete journal with another generation. `M3BackupRestoreTests` expects the post-restore step `rebuild_hash_index`. `An_external_change_during_a_rebuild_keeps_the_journal_stale` removes a match on a second connection after the rebuild read the video. The external transaction marks the new generation stale and the next start removes that match. **Upgrade suite** (129 checks): a conflicting object stops `202612200100_hash_index_journal.sql` in the failed update; after the successful update of a share installed from `7f817d6` and after the PostgreSQL 17 to 18 move from `924f8c5`, the journal is not stale and holds the populated video with its file version as an exact match | Passed 2026-12-20 | Pending | None |
| MF1-08 | `bb108ea` | **Integration** `MF1OwnShareTests.One_account_with_one_key_publishes_identifies_and_reads_back_without_a_second_member`: setup with one account, one key with Read, Contribute, Manage submissions and Confirm, then only the key. Source discovery lists `hashLookup`, `batchLookup`, `catalog`, `search`, and `v1/sync` and `v1/video` answer 404. Contribution discovery shows the Administrator with four permissions and direct publication. Validation answers `publish_now`, the proposal 201 `published` with `recordIds` and no `submissionId`, both lookups `exact`, the second file 201 `added`, `records/batch` both versions as exact, and the observation `own_match` with no confirmation stored. One member, no invitation. **Ops** scenarios `caddy` and `proxy` use a single key with the default settings immediately after unattended setup, without SMTP or object storage. They check both discovery documents, validate the proposal with its first file and complete the workflow before the first invitation (26 checks per mode). Scenario `guide` repeats the workflow with storage and separate Editor and server keys in both proxy modes (31 checks per mode) | Passed 2026-12-20 | Pending | None |
| MF1-09 | `bb108ea` | **Ops** scenario `guide` (both proxy modes, part of the 477 checks of the suite): the blocks `own-share-keys`, `own-share-check` and `own-share-allowance` of [A share of your own](../Deployment.md#a-share-of-your-own) run word for word. Both key files have mode 600, the output holds neither key, the session files are removed, the share holds exactly the keys "pacanido Editor" and "pacanido server", the check stores no record, and the allowance setting reads 100000 while direct publication stays on and the threshold 0. The rerun of every block leaves accounts, settings and the number of keys unchanged. **Review:** the section names `contributions.direct_publication`, `matches.minimum_confirmations`, `api.daily_limit.administrator`, the permissions of both keys, and the six limits of a one-member share with what to do about each | Passed 2026-12-20 | Pending | None |
| MF1-10 | `bb108ea` | **Integration** `MF1OwnShareTests` (same test): after the direct publication and its retry with the same `Idempotency-Key`, `submissions` and `submission_events` hold no row, `GET /submissions` lists nothing, and `GET /submission-changes` from the list's checkpoint is empty. **Review:** [contribution-v1.md](../api/contribution-v1.md) says the kind `published` is reserved and never sent and that a direct publication is no submission, the OpenAPI description of `SubmissionEvent.kind` says the same, and so does the comment on `SubmissionEventKinds`. **Fast:** the contract tests under `tests/Metashare.Server.Tests/Contracts` pass; the enum is unchanged, so the contract revision stays 1.0.0-draft.3 | Passed 2026-12-20 | Pending | None |
| MF1-11 | `bb108ea` | **Review:** [Vision.md](../../Vision.md#connecting-a-library) describes Remote Lookup and the hash index side by side, what an index item holds, snapshots and changes, the missing offline copy, and draft 9; [Keeping imported metadata current](../../Vision.md#keeping-imported-metadata-current) and [A share of your own](../../Vision.md#a-share-of-your-own) follow the plan. [Decision 0049](../decisions/0049-hash-index.md) is accepted with the privacy trade and the example of a hash that moves during a snapshot. `grep -rn "no collection synchronization\|offline hash index" Vision.md docs/` finds only the quotation in 0049, the task list's review, and the acceptance case itself. The [reconciliation](Reconciliation.md) carries a dated note. **Integration** `M4SourceApiTests` still asserts that discovery omits `sync` and `videoFetch` and that both routes answer 404 | Passed 2026-12-20 (review) | Not nightly (review) | None for the local review |

## Tasks

Each task of [phase 1](../Metashare-First-Plan.md#phase-1--first-loop) with its evidence.

| Task | Result | Evidence |
|---|---|---|
| MF-1.1 Change the vision | Passed | MF1-11. `Vision.md`, the compatibility paragraph and "After the first release" of the implementation plan, and `docs/api/metadata-source.md` |
| MF-1.2 Record the decision | Passed | MF1-11. [0049](../decisions/0049-hash-index.md), listed in the decision index and linked from the progress table |
| MF-1.3 Agree and pin the contract | Passed in phase 2 | pacanido 0.5.0 supplies the confidence field for Metadata Source 1.0.0-draft.9. The checksum, schema, client build and [conformance checks](#draft-9-and-the-release-gate) passed, including a run before the routes were advertised. |
| MF-1.4 Progress and evidence | Passed | The progress row, this record, and the cases MF1-01 to MF1-11 |
| MF-1.5 Shared visibility query | Passed | MF1-01. `VisibleVersions` |
| MF-1.6 Journal schema | Passed | MF1-07. Migrations `202612200100_hash_index_journal.sql` and `202612201832_hash_index_stale_writes.sql`, three tables in `BackupTables.Excluded`, post-restore step `rebuild_hash_index`. The journal is seeded by the server at its first start, not by the migration, because the visibility rule lives in the application |
| MF-1.7 Keep the journal current | Passed | MF1-02. Triggers and the commit step of `HashIndexInterceptor`; the journal lock is the last lock in the order documented on `HashGuard` |
| MF-1.8 Moves, deletions and commit order | Passed | MF1-03 and MF1-04, including [recovery after a filtered page](../decisions/0050-filtered-index-pages.md) |
| MF-1.9 Threshold and generation | Passed | MF1-05 with the measurement below |
| MF-1.10 Retention | Passed | MF1-06. Scheduled action `hash_index_maintenance`, daily at 04:30 UTC |
| MF-1.11 Own-share proof | Passed | MF1-08 |
| MF-1.12 Own-share guide | Passed | MF1-09 |
| MF-1.13 Feed documents | Passed | MF1-10 |

## Recovery after a filtered page

In MF1-03 a video is archived as the library reaches its page, then reactivated with the same versions. In the first run the next change set contained only the deletion of another video. The client never received the restored video. With [decision 0050](../decisions/0050-filtered-index-pages.md), the journal recovers it after a filtered checkpoint and still omits it after an ordinary checkpoint. The test exercises the journal directly. Passing the flag through protected HTTP tokens remains part of MF-2.1.

## Concurrent rebuilds and maintenance

Both regression cases failed on the original implementation. The tests use PostgreSQL lock information to control when the rebuilding transaction commits.

- **MF1-06.** A maintenance worker that read the stale flag before taking the lock rebuilt a second time and invalidated the new generation. The worker now takes the journal lock before deciding whether to rebuild or prune. Pruning and rebuilding therefore cannot lock closed rows and the state row in opposite orders.
- **MF1-07.** A direct catalog write saw the previous generation’s stale flag and skipped the update. The new journal claimed to be current while it still contained a removed match. The deferred trigger now updates the state row even when the previous generation was stale, so it waits for the rebuild to commit. The follow-up migration also marks an existing journal for a fresh rebuild at startup.

Both tests passed after the fixes, first in the six lifecycle tests and again in the complete integration suite. Run them with `scripts/extended-tests.sh integration -- --filter "FullyQualifiedName~MF1JournalLifecycleTests"`.

## Rebuild on 100,000 videos

`scripts/extended-tests.sh load` on 2026-12-20, with the two load cases one after another, on an Apple M6 with 12 cores under OrbStack (Docker 29.8.2), PostgreSQL 18 with durable writes and 256 MiB of shared memory, the server built in Release.

| Measurement | Result |
|---|---|
| Catalog | 100,000 published videos, 90,007 of them with a file, 123,992 file versions |
| Rebuild of a stale journal, as at a start and in the daily maintenance | 6.0 s |
| Settings request that changes `matches.minimum_confirmations`, rebuild included | 5.8 s, budget 30 s |
| Comparison of every item with the shared visibility query | 9.9 s |
| Size of `hash_index_items` with its indexes | 52.5 MiB |

An earlier run of the case alone measured 5.0 s and 5.6 s. A run with the capacity scenario beside it measured 5.7 s and 13.3 s, which is why the load cases now run one after another (`LoadCollection`).

The bulk import through `COPY` on a connection of its own marked the journal stale, as a change outside the application should. The rebuild stays inside the settings transaction. While it runs, every transaction that changes a file version waits for the journal lock at commit; reads and lookups do not wait.

## Suites run on the phase 1 tree

| Suite | Result on 2026-12-20 |
|---|---|
| Fast checks (`scripts/check.sh`) and production build (`npm --prefix web run build`) | Passed formatting, analyzers, 382 Core tests, 185 Server tests, 463 web tests and 29 CI script tests. The production web build passed with a warning about bundles larger than 500 kB |
| `integration` | Passed all 543 tests with none skipped, including 17 phase 1 tests covering visibility, writers, history, rebuilds and the one-member share |
| `ops` | Passed all 477 checks in the scenarios `image`, `cli`, `caddy`, `proxy` and `guide` |
| `upgrade` | Passed all 129 checks in the scenarios `upgrade` and `pgmajor` |
| `conformance` | Passed against the pin of pacanido 0.1.0-rc.29, with `sync` and `videoFetch` absent |
| `client` | Passed all 8 tests against pacanido 0.1.0-rc.29 and pacanido Server 0.3.0. The clients exercised lookups and automatic observations on the current pins |
| `e2e` | Passed all 211 tests. The first run failed two cases of `m3-hash-screens.spec.ts`. The Reader confirmed and then reported the same match. Under decision 0045 a report withdraws the reporter’s own confirmation. The Administrator now confirms, and the suite passed completely |
| `load` | Passed both cases. See the measurement for MF1-05 above. The M6-08 capacity scenario handled 35,455 requests over 181 seconds, including 4,173 batches of 100 hash checks. All invariants held. The only refusals were 13 hash conflicts and 85 stale decisions from competing writers |

## Phase 2

The [acceptance cases](../Acceptance-Criteria.md#mf2-metashare-first-fast-and-unattended) cover tasks MF-2.1 to MF-2.11 and finish MF-1.3. The implementation tested locally is [`869593d`](https://github.com/datavisionzero/pacanido-metashare/commit/869593dd0a6f5d799089b16c556e5a9e5cdbb18b). All shares, libraries and media in the tests were disposable. The client test proxy counted operations, statuses and items without recording hashes, bodies or credentials.

### Draft 9 and the release gate

[pacanido Server 0.5.0](https://github.com/datavisionzero/pacanido/releases/tag/v0.5.0) at [`8ce9300`](https://github.com/datavisionzero/pacanido/commit/8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2) supplies the Metadata Source 1.0.0-draft.9 schemas, the conformance suite, the observation client and the index client. M4-11 to M4-13 still use 0.1.0-rc.29 until MF-3.3. Neither suite needs an adjacent checkout.

- The original draft 9 conformance test expected every fixture hash on Signal, including SHA-256, even though Metashare advertised OSHash alone. [pacanido PR 21](https://github.com/datavisionzero/pacanido/pull/21) compares the algorithms in discovery and still checks the exact set on the fetched document. The share remains OSHash-only.
- The first real import on the development client sent 200 single video requests and 199 more record reads. [pacanido PR 22](https://github.com/datavisionzero/pacanido/pull/22) batches matched IDs and retains the returned snapshots and read proofs for adoption. The [release workflow](https://github.com/datavisionzero/pacanido/actions/runs/50674873222) passed for AMD64 and ARM64. A separate download verified all eight GitHub digests and both checksum manifests. The GHCR tags `0.5.0`, `0.5` and `latest` resolved to the same Linux AMD64 and ARM64 manifest at publication.
- `scripts/fetch-pacanido-refs.sh` checked seven pinned files. The unchanged upstream conformance test ran first with both routes absent. A disposable test host then exposed both operations for client and conformance testing. The pinned client exercised both routes successfully before the share started advertising them. The published routes were tested again in the full matrix below.

### Cases on the phase 2 tree

| Case | Commit | Evidence | Local | Nightly | Remaining work |
|---|---|---|---|---|---|
| MF2-01 | `869593d` | `MF2SyncTests` read 250 items in pages of 100, 100 and 50. A retry across restart and key rotation returned the same versions. Publications committed during paging first appeared in the following run. Applying the paged replacements and deletions reproduced a fresh snapshot, followed by an empty change set. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-02 | `869593d` | `MF2SyncTests` moved a version from ahead of the snapshot cursor to a video behind it. The next two one-item pages carried both replacements without duplicating the hash. Blocking a version, hiding a page or the entire tail and reactivating records during two filtered runs respected [0050](../decisions/0050-filtered-index-pages.md). | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-03 | `869593d` | `MF2SyncTests`, `MF1JournalLifecycleTests` and `M4SourceFailureTests` checked 410 for invalid tokens, another share, a change set below the retention floor, a new threshold and a restore with the API key retained. A token worked at 30 days and expired one tick later. Both operations returned 503 with a retry delay for a stale journal and a stopped database. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-04 | `869593d` | `MF2ReadTests.Confidence_changes_in_both_directions_and_only_a_flip_replaces_the_item` checked probable, exact after confirmation, probable after a report and exact after an observation. A further confirmation produced no change. Record batches agreed throughout. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-05 | `869593d` | `MF2ReadTests` compared complete documents with the catalog, index and pinned `SyncVideo` schema. Signal had version `320`, Relay had none. Missing, archived, withheld and retired merge IDs gave the same 404. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-06 | `869593d` | `MF2ReadTests` read 20,000 distinct videos in 200 index pages and 400 batches of 50 with Read. IDs, hashes and confidence agreed. Separate batches resolved linked records. A mixed batch returned missing and merged outcomes alongside published records. With a read proof, `records/changes` reported archival. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-07 | `869593d` | `MF1VisibilityTests` compared the shared query, lookup, sync, video and record reads. `MF2AccessTests` checked rejected inputs, database tables, cache keys, server logs, error bodies and usage counters. `M3ContentRestrictionSweepTests` covered both routes. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-08 | `869593d` | `PacanidoConformanceTests` checked bearer discovery, the fixture, an invented cursor and an extra video request member. `SourceRequestTests`, `MF2AccessTests` and the permission sweep cover Read, collection, limit, cursor, duplicate members, malformed UTF-8 and unpaired escapes. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-09 | `869593d` | `MF2AccessTests` exhausted two requests, received 429 with a retry delay, resumed the same cursor after midnight UTC and checked member and admin counts. Four charged requests, zero checks, no hit rate. The response for 100 videos with 100 versions each measured 804,305 bytes against an 8 MiB limit. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-10 | `97937a2` | `MF2IndexClientTests` and `M4ClientObservationTests` exercised pacanido 0.5.0. See the [client results](#client-results) below. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-11 | `97937a2` | `MF1HashIndexLoadTests` measured the [index on the capacity data set](#index-on-the-capacity-data-set), compared all items with the catalog after the burst and checked an empty follow-up poll. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-12 | `869593d` | `ApiDocumentationTests` validated the vendored files, examples and cursor chain. `apiAccess.test.tsx`, `statistics.test.tsx`, `m4-api-access.spec.ts` and `m5-dashboards.spec.ts` checked instructions, permissions and usage. The installation tests compared sync and video fetch over HTTPS with both proxies. | Passed 2026-12-20 | Pending | Scheduled run |
| MF2-13 | `53160a0` | [Candidate 0.1.0-rc.4](../Releases.md#metadata-source-changes-in-010-rc4) has an exact Compose pin, upgrade and rollback instructions. Checked tag selection, deployment archive, both proxy configurations, production build and the full local matrix. | Passed 2026-12-20 | Pending | Publishing Metashare remains a separate decision |

**Additional check of MF2-02.** A separate local client used only HTTP on the candidate image. It created 40 videos and paged with limits between one and six. It archived and reactivated records between pages of a snapshot and three successive change sets, respecting the web API's retry delays. Across 12 runs it read 300 pages and made 412 changes to record visibility. No page exposed a hidden version and no ID appeared twice in one synchronization. After the writes stopped, one further change set always gave the same result as a fresh snapshot and the client's own list of active videos. The following poll was empty.

### Client results

Each scenario used pacanido 0.5.0, synthetic files and the normal administration and playback APIs. Index runs made zero lookup requests. The share still sees which published videos a library reads.

- **First import.** Two snapshot pages of 100 and exactly four `records/batch` requests of 50. No single video requests and no further record reads through the adoption of all 200 videos. All 200 records had a scoped read proof. In a separate standalone connection only the matching file triggered a single `v1/video` request. The unmatched file kept its placeholder and the connection used no Contribution API operation.
- **Unattended playback.** The library first synchronized an empty index. A new publication replaced the placeholder on the first scheduled update and kept the local video ID. Playback showed the new title after 900.2 s on the published image and 899.9 s on the local build. The Editor stayed closed throughout. The test left the 15-minute timer unchanged and triggered no manual update. Other cases advanced the worker’s next due time to exercise additional polls.
- **Observations.** The owner received `own_match`. On a community share a probable match appeared immediately, an opt-in observation counted once, and the next change set made it exact. A threshold change produced 410, a new snapshot and a probable marker on the same local video. The Remote lookup cases checked denied and revoked consent and the effect of an incorrect-match report.
- **Corrections.** Reassignment moved the file, archival restored a generated placeholder and the merge left both versions on the survivor. An early test read a null video ID while the merge was being applied. The assertion now waits for both files to point to one nonempty ID and verifies the playback document and both versions. Three consecutive isolated runs passed.

**Joint test.** The upstream `tests/share-run.sh` used the published ARM64 image of pacanido 0.5.0 and a local Metashare candidate image. Two placeholders became published videos on the regular schedule. The library also imported the linked studio and person. The web player listed both titles. The two observations from the owner returned `own_match` and added no confirmations. After an Administrator removed the only version of one video, the next scheduled index change restored its placeholder with its favorite and rating intact.

### Index on the capacity data set

The local test host served the API in process with PostgreSQL 18 in Docker, durable writes and 256 MiB of shared memory. The catalog held 100,000 published videos. Of those, 90,007 had at least one matchable version, for 123,992 versions in total. The poll test advanced the share clock by 15 minutes. The playback test used real time. These measurements describe this run and include no public network.

| Operation | Measured result |
|---|---|
| Full snapshot | 901 pages, 13.2 MiB in 4.90 s |
| 100 libraries requesting empty changes together | 103 ms total, median 89.6 ms, 95th percentile 99.7 ms, maximum 101.9 ms |
| 1,000 commits by 16 workers | 3.02 s to write, 10 change pages in 90 ms, then an empty poll |
| `hash_index_items` including indexes | 52.5 MiB before the burst and 52.5 MiB afterwards |
| Rebuild at startup or maintenance | 4.7 s |
| Threshold change including rebuild | 5.0 s within the 30 s settings budget |
| Comparison against the visibility query | 7.0 s, every item agreed |

### Suites run on the phase 2 tree

The local run covered all eight extended suites in the [scheduled workflow](../../.github/workflows/nightly.yml). The tested commits have identical application and deployment files. The only change in [`97937a2`](https://github.com/datavisionzero/pacanido-metashare/commit/97937a21e6ff7d0e644a0275df534beb1340aef1) points the test container's health probe at its assigned loopback port. The image's default probe checked port 8080 even when the test server used another port. The corrected probe reported healthy with both pinned clients.

| Check | Local result on 2026-12-20 |
|---|---|
| `scripts/check.sh`, web production build and browser type check | Passed formatting, analyzers, 384 Core tests, 186 Server tests, 465 web tests and 31 CI script tests, including two new release script regressions. The build retained the existing Vite chunk-size warning. |
| `integration` | All 557 tests passed, including visibility, read-only routing, permissions, restore and failures. |
| `e2e` | All 212 browser tests passed, including the new per-key index usage check and desktop and phone layouts. |
| `ops` | All 494 checks passed. The one-key setup and the two-key guide both exercised index updates and video fetch through Caddy and an external proxy. |
| `upgrade` | All 129 checks passed, including failed migration, refused downgrade, rollback and the PostgreSQL 17 to 18 move. |
| `conformance` | Passed the upstream bearer suite with artwork, sync and video fetch. |
| `client` | All 13 tests passed with both images built from the pinned sources. The same 13 passed with the published 0.5.0 image and the corrected probe. |
| `load` | Both cases passed. M6-08 handled 58,786 requests in 180 s, including 12,127 lookup batches. Every invariant held. See MF2-11 above. |
| `reference-provider` | Passed the optional Bunny Storage test-zone check. |
| Candidate packaging | The tag selector chose `0.1.0-rc.4` and `rc`. The archive and Compose checksums passed, as did Compose resolution with and without storage in both proxy modes. See the [linked checkout check](#packaging-from-a-linked-checkout). |
| Candidate image | Another 250 image and installation checks passed on a local build labelled `0.1.0-rc.4`. All 44 PostgreSQL move checks passed again using the rc.3 source at `5f09478` for the backup. The candidate verified the sealed backup, applied two pending migrations and rebuilt the item with its exact version. |
| Release platform | Built a local `linux/amd64` image and ran it under emulation on ARM64. Its 44 image and CLI checks passed, including all eight commands. A new installation served discovery, a snapshot and 40 matching video documents. After ten archives the next change set removed those videos, all ten fetches returned 404 and the next poll succeeded. |

### Packaging from a linked checkout

A fresh clone under the macOS temporary directory exposed a packaging failure after the normal checkout had passed. When the path contained a symbolic link, Node resolved the script's location but kept the link in the command line. The release tag selector and Compose pin script treated direct execution as an import. Both exited successfully with empty output, even when asked to reject a wrong pin.

[`53160a0`](https://github.com/datavisionzero/pacanido-metashare/commit/53160a00582a4d29c3f522c5076893208fbda513) fixes both entry points. Both regression tests failed on the previous code. All 31 script tests passed on Node 24.0.0, 24.24.0 and 26.15.0. Packaging from a fresh clone through a directory link with a space in its name then passed. The script rejected a mismatched pin and an invalid version. Both checksum entries verified, and the extracted deployment files matched the repository byte for byte.

### Remaining work

The new cases await their scheduled nightly run. No nightly workflow was started manually. Metashare 0.1.0-rc.4 is prepared locally. Its publication and any deployment are separate operations. The next task is MF-3.1, the inventory of callers of both APIs.
