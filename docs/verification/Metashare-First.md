# Metashare-first verification record

Evidence for the [MF1 acceptance cases](../Acceptance-Criteria.md#mf1-metashare-first-first-loop), [MF2 acceptance cases](../Acceptance-Criteria.md#mf2-metashare-first-fast-and-unattended), [MF3 acceptance cases](../Acceptance-Criteria.md#mf3-metashare-first-removal), [MF4 acceptance cases](../Acceptance-Criteria.md#mf4-metashare-first-documentation) and the [Metashare-first task list](../Metashare-First-Plan.md). The [guide](README.md) explains the columns and values.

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
| MF2-10 | `b3aed61` | `MF2IndexClientTests` and `M4ClientObservationTests` exercised Server `61fe62a`. See [first import and concurrent comparisons](#first-import-and-concurrent-comparisons) and the [earlier client results](#client-results). | Passed 2026-12-21 (focused rerun) | [Passed][import-run] | None |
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

The new cases await their scheduled nightly run. No nightly workflow was started manually. Metashare 0.1.0-rc.4 is prepared locally. Its publication and any deployment are separate operations. The [caller inventory](#caller-inventory) follows in phase 3.

## Phase 3

### Caller inventory

On 2026-12-21 the comparison started with [Metashare after phase 2](https://github.com/datavisionzero/pacanido-metashare/tree/51e51aa2c8b5280a89190a99986b875f77934dad). Each row below is one method and path in the two OpenAPI files at that commit, relative to the API base URL. The artwork extension describes the same artwork operation. There were 8 Metadata Source and 37 Contribution operations.

The server column follows the [server tasks](https://github.com/datavisionzero/pacanido/blob/8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/metashare-first-server.md) and names files under [src/Pacanido](https://github.com/datavisionzero/pacanido/tree/8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/src/Pacanido) in 0.5.0. The Editor column follows the [Editor tasks](https://gitlab.com/pacanido/pacanido-editor/-/blob/5a9dc32d153fc4566ebe25437db653b4072842e5/metashare-first-editor.md) and names files under [App](https://gitlab.com/pacanido/pacanido-editor/-/tree/5a9dc32d153fc4566ebe25437db653b4072842e5/App). A dash means no call from a product workflow. Metashare's web app calls **none** of these operations. Its session requests go to `/api/web/`. The matches in `screens/account/apiDocs.ts` and `ApiAccessPage.tsx` display paths and a curl example.

| Method and path | Server | Editor | Decision |
|---|---|---|---|
| `GET v1/capabilities` | MetadataSource.cs:49 | ShareSource.swift:14 | Keep |
| `POST v1/lookup` | SourceLookup.cs:60, single lookup fallback | — | Keep |
| `POST v1/lookup/batch` | SourceLookup.cs:93 | ShareSource.swift:77–78 | Keep |
| `POST v1/catalog` | PluginAdmin.cs:232 → SourceCatalog.cs:47,67 | ShareSource.swift:27–36, empty query | Keep |
| `POST v1/search` | PluginAdmin.cs:232 → SourceCatalog.cs:47,67 | ShareSource.swift:27–36, search text | Keep |
| `GET v1/artwork/{id}` | SourceCatalog.cs:88, MetashareGraph.cs:117 | — | Keep |
| `POST v1/sync` | SourcePages.cs:110 | — | Keep |
| `POST v1/video` | SourceMatching.cs:162, standalone index | — | Keep |
| `GET contributions/v1/capabilities` | Metashare.cs:175,262 and ObservationApi.cs:11 | ContributionClient.swift:140 | Keep |
| `GET contributions/v1/profile/export` | MetashareSettings.cs:67–78 → Metashare.cs:254 | — | Keep |
| `GET contributions/v1/records` | — | — | Keep for linked record search with a key lacking Read |
| `GET contributions/v1/records/{recordId}` | — | ShareCatalogEditor.swift:259, Local/ShareDesk.swift:239 | Keep |
| `GET contributions/v1/archived-records/{recordId}` | — | — | Keep for a permitted reactivation's base revision |
| `POST contributions/v1/proposals` | — | ContributionClient.swift:174 | Keep |
| `GET contributions/v1/drafts` | — | ShareFeedback.swift:153 | Keep |
| `POST contributions/v1/drafts` | — | Local/LocalContribution.swift:72 → ShareFeedback.swift:360,220 | Keep |
| `GET contributions/v1/drafts/{draftId}` | — | ShareFeedback.swift:166 | Keep |
| `PATCH contributions/v1/drafts/{draftId}` | — | ShareFeedback.swift:224–226 | Keep |
| `DELETE contributions/v1/drafts/{draftId}` | — | ShareFeedback.swift:230–231 | Keep |
| `POST contributions/v1/drafts/{draftId}/submit` | — | Local/LocalShare.swift:304 → ShareFeedback.swift:342 | Keep |
| `GET contributions/v1/submissions` | — | ShareFeedback.swift:43–44, initial list | Keep |
| `GET contributions/v1/submissions/{submissionId}` | — | ContributionClient.swift:189 | Keep |
| `GET contributions/v1/submissions/{submissionId}/revisions/{revision}` | — | ShareFeedback.swift:175 | Keep |
| `GET contributions/v1/submission-changes` | — | ShareFeedback.swift:43–44, subsequent pages | Keep |
| `POST contributions/v1/submissions/{submissionId}/revisions` | — | ShareFeedback.swift:278–280 | Keep |
| `POST contributions/v1/submissions/{submissionId}/withdraw` | — | ShareFeedback.swift:244 | Keep |
| `POST contributions/v1/submissions/{submissionId}/copy-to-draft` | — | ShareFeedback.swift:248 | Keep |
| `GET contributions/v1/submissions/{submissionId}/comments` | — | ContributionClient.swift:208 | Keep |
| `POST contributions/v1/submissions/{submissionId}/comments` | — | ShareFeedback.swift:239 | Keep |
| `POST contributions/v1/images` | — | Local/LocalShare.swift:276 → ShareMediaArtwork.swift:224 | Keep |
| `GET contributions/v1/images/{imageId}` | — | — | Keep for full optimized previews during review |
| `DELETE contributions/v1/images/{imageId}` | — | — | Keep for abandoning an unattached private upload |
| `GET contributions/v1/images/{imageId}/thumbnail` | — | — | Keep for private thumbnails. ShareMediaArtwork.swift:249–252 defines a helper with no caller |
| `POST contributions/v1/videos/{videoId}/versions` | — | Local/LocalShare.swift:302 → ShareMedia.swift:73 | Keep |
| `POST contributions/v1/videos/{videoId}/versions/{versionId}/confirmations` | — | — | Keep for manual verification and consent to supply technical details |
| `POST contributions/v1/videos/{videoId}/versions/{versionId}/reports` | — | ShareMedia.swift:61 | Keep |
| `GET contributions/v1/match-reports` | — | Local/ShareDesk.swift:97 → ContributionClient.swift:223 | Keep |
| `GET contributions/v1/match-reports/{reportId}` | — | — | Keep for checking the member's own receipt by ID |
| `POST contributions/v1/proposals/validate` | — | ContributionClient.swift:165 | Keep |
| `POST contributions/v1/drafts/{draftId}/validate` | — | ShareQueue.swift:70 | Keep |
| `POST contributions/v1/submissions/{submissionId}/validate` | — | ShareFeedback.swift:264 | Keep |
| `POST contributions/v1/records/resolve` | — | — | Remove |
| `POST contributions/v1/records/batch` | MetashareWorker.cs:75, ObservationApi.cs:30 | ContributionClient.swift:245 | Keep |
| `POST contributions/v1/records/changes` | MetashareWorker.cs:75 → Metashare.cs:263 | — | Keep |
| `POST contributions/v1/match-observations` | ObservationApi.cs:51 | — | Keep |

### How to reproduce the inventory

Run these searches with `server`, `editor` and `share` pointing to the three repositories. The pins are commits, so a newer working copy does not change the result. Inspect the matching functions and follow the callers. In particular, `SourceCatalog.Preview` selects its route from the query, `ShareRead` builds the batch and changes routes, and the Editor builds draft and submission paths in `ShareFeedback.swift:160–162`. Its `write` helper sends several different HTTP methods. An allowlist, test fixture or method definition alone does not count as a caller.

```sh
p=8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2
e=5a9dc32d153fc4566ebe25437db653b4072842e5
m=51e51aa2c8b5280a89190a99986b875f77934dad
git -C "$server" grep -nE 'v1/|ShareRead\(|\.Preview\(host|"catalog" : "search"|shareId|memberId|readProof' "$p" -- src/Pacanido
git -C "$editor" grep -nE 'request\(|write\(|route\(|appending\(path:|\.savePrivate\(|\.optimizedThumbnail\(|shareId|memberId' "$e" -- App
git -C "$share" grep -nE 'api/web/|contributions/v1|v1/(lookup|search|catalog|sync|artwork|video|capabilities)' "$m" -- web/src
git -C "$editor" grep -n 'records/resolve' 47c4600f951320a124a36810bcf84c093a119c97 -- App
git -C "$editor" grep -n 'records/resolve' "$e" -- App
git -C "$server" grep -nE 'records/resolve|ShareRead\(' "$p" -- src/Pacanido
```

The previous Editor returned `App/ShareComparisonAPI.swift:136`. [The removal of library comparisons](https://gitlab.com/pacanido/pacanido-editor/-/commit/92b928fdd99a91bc079b833ae71bea343db160a8) deleted that call. The current Editor has no match. The server sends only `batch` and `changes` to the record path. Eight operations have two dashes. Seven support independent external workflows. [Decision 0051](../decisions/0051-retire-record-resolution.md) records why only the comparison operation left the contract.

Both clients still use `shareId` and `memberId`. In the Editor, `ContributionClient.swift:145` validates them, `ShareQueue.swift:9–23` scopes pending work and `ShareFeedback.swift:140–141` rechecks the account. In the server, `Metashare.cs:179–202` and `ObservationApi.cs:16` validate the destination and member. The worker stores a read proof with its scope, checks known snapshots and fetches changes. Removing the identifiers or proofs would affect active workflows.

Repeating the searches on the [draft 4 client commits](../Implementation-Plan.md#pacanido-compatibility) returned the same 35 matching lines in the server and 74 in the Editor after ignoring commit prefixes and line numbers. The client updates change the accepted versions only. The inventory agrees with both OpenAPI documents at `51e51aa` and has 45 distinct method and path pairs. Six have callers in both products, seven in the server alone and 24 in the Editor alone. All eight Metadata Source operations and 36 of the 37 Contribution operations remain. Comparing the retained operations and schemas with the previous contract found only the new draft number. The deleted schemas were `ResolveInput`, `ResolveResult` and `Candidate`.

### Cases on the phase 3 tree

| Case | Commit | Evidence | Local | Nightly | Remaining work |
|---|---|---|---|---|---|
| MF3-01 | `c18d150` | [Caller inventory](#caller-inventory) of both phase 2 contracts at `51e51aa` and the retained operations in phase 3. Repeated the searches on the compatible client builds. | Passed 2026-12-21 | Pending | The caller review is manual. Route and schema checks run automatically. |
| MF3-02 | `b3aed61` | `ContributionContractTests`, `M4ContributionDiscoveryTests`, `M4EditorTests`, `M6PermissionSweepTests` and the [client checks](#transition-from-draft-3-to-draft-4), including a [forced comparison](#first-import-and-concurrent-comparisons). | Passed 2026-12-21 | [Passed][import-run] | None |
| MF3-03 | `c18d150` | `MF2IndexClientTests`, `M4ClientObservationTests`, `apiAccess.test.tsx` and `m4-api-access.spec.ts`. Checked [current guidance](#connection-guidance) in both matching modes. | Passed 2026-12-21 | Pending | Scheduled run |

### Transition from draft 3 to draft 4

The [server](https://github.com/datavisionzero/pacanido/pull/23) at `61fe62a` and the [Editor](https://gitlab.com/pacanido/pacanido-editor/-/commit/b4c1a6caf4f0df8f0ab86689831d91639c33d390) at `b4c1a6c` are source builds. The earlier implementations failed the new draft 4 tests. Both updated clients accept drafts 3 and 4 and stable 1.x versions and reject draft 5. The released server 0.5.0 still passed the standalone index case, which needs only the Metadata Source API. It does not negotiate draft 4.

For each pairing below, start a fresh share, create a Read key and connect the API source without selecting a library. All four source connections succeeded. Open **Preview binding** on a new library to see the difference.

| Server | Metashare rc.3, draft 3 | Phase 3 share, draft 4 |
|---|---|---|
| Released image `ghcr.io/datavisionzero/pacanido:0.5.0` | HTTP 200, Remote lookup | HTTP 409, `read_unavailable` |
| Local build of `61fe62a` | HTTP 200, Remote lookup | HTTP 200, Local hash index |

This confirms the [client-first upgrade order](../Implementation-Plan.md#pacanido-compatibility). The standalone index remains an option for a released server.

The [server's two-product test](https://github.com/datavisionzero/pacanido/blob/61fe62a3e1e6559f618f80734e89da8d0debde40/tests/share-run.py) passed against both shares. With rc.3, the library used Remote lookup. On the draft 4 share, two placeholders acquired their published metadata at the first scheduled index update. The web player showed the records and an explicit opt-in produced two `own_match` results. Removing the last version of one video on the share archived it. A read without proof reported `missing`, while a prior read proof identified the archival. At the second scheduled update the file returned to a placeholder with its favorite and four-star rating intact. Both 15-minute intervals ran on the server's normal clock.

The server's unit and image checks passed on GitHub. Its [merge into main](https://github.com/datavisionzero/pacanido/commit/fcf3d920ab8ee2e1deb18999586adc32f061f36d) has the same tree as the pin. The Metadata Source documents, sidecar schema and conformance suite are unchanged from 0.5.0. The Editor merge has the same tree as `eaff1ea`. Neither client was released.

- **Share.** Discovery, OpenAPI, examples and the served guide agree on `1.0.0-draft.4`. Independent validation with `python3 -m openapi_spec_validator docs/api/contribution-v1.openapi.json` also passed. With or without a key, a request to the retired path returned 404 without a quota header or counter change. The two retained batch reads still check permissions, visibility and input limits. A 50-item read cost one request and a 51-item read failed.
- **Server.** All 391 .NET tests passed. The Python migration, catalog extension, discovery, metadata source and release script checks and OpenAPI checks passed. All four groups of `sh tests/acceptance.sh IMAGE` passed locally. The first file identity check timed out waiting for a replacement. Repeating the unmodified files group in a fresh directory confirmed that moving the file preserved its ID, replacing it assigned a new one and cleanup kept the replacement. The browser group included restoration behind a reverse proxy. The .NET, Swift, Kotlin and TypeScript SDK examples passed.
- **Editor.** [The two-stage share test](https://gitlab.com/pacanido/pacanido-editor/-/blob/b4c1a6caf4f0df8f0ab86689831d91639c33d390/verification.md#disposable-metashare) passed against rc.3 (`5f09478`) and the draft 4 share (OpenAPI blob `0dc8eb4`). The first pass published a video, added a version and submitted work. While the Editor was closed, the web client corrected the title, approved a studio and added a comment. The second pass found the correction, resolved the studio and replied. Strict lint on the changed Swift files, 55 Swift tests, the release build, signature verification, ZIP integrity and the empty app launch passed. The regular Swift run skips the disposable test run separately above. The locked Mac prevented Xcode from enabling automation for two additional UI tests. Neither started.
- **Binding.** The server installed a custom profile directly at revision 3. Comparing an unchanged record with a read proof required no document download. After a profile update and a title correction, it installed revision 4 and fetched one changed record. The playback ID stayed the same. No lookup or single video request reached the share.

### Connection guidance

The API access page and Help use the index when available, explain the 15-minute default and distinguish a standalone source from binding and optional observations. With the index unavailable, Help explains when Remote lookup sends unmatched hashes. A failed capabilities request offers a retry without suggesting a matching mode. All 20 unit tests for API access and the seven browser cases in `m4-api-access.spec.ts` passed, including the guide at 1360 and 390 px.

The phase 3 search returned no lines.

```sh
grep -rniE 'weekly recheck|update notice|locally edited' Vision.md docs/api
```

### Suites run on the phase 3 tree

The following checks ran locally on 2026-12-21. The extended commands use `scripts/extended-tests.sh` with the suite name in the first column. No nightly workflow was started manually.

| Check | Result |
|---|---|
| `scripts/check.sh`, `npm --prefix web run build` and `npm --prefix tests/e2e run typecheck` | Formatting and analyzers passed. All 384 Core, 187 Server, 465 web and 31 CI script tests passed. Vite retained the warning for the vendor chunk over 500 kB. |
| `integration` | All 557 tests passed, including anonymous and authenticated calls to the retired path and the permission sweep of all 36 current Contribution operations. |
| `e2e` | All 212 browser tests passed. |
| `ops` | All 494 checks passed. Caddy served OpenAPI 3.1 with the new draft number. The external proxy, backup, restore and both installation paths passed. |
| `upgrade` | All 129 checks passed with the default sources and again with `OPS_SEALED_FROM=5f094783725acf4f8b095d84440e3f8ab024d948`. The latter used the sealed backup from rc.3 for the PostgreSQL 17 to 18 move. The comparison covered 64 tables. The Reader’s key still worked and the restored catalog repopulated the hash index. |
| `conformance` | The unmodified Metadata Source draft 9 suite from pacanido 0.5.0 passed against an authenticated share. |
| `client` | All nine tests passed using the [pinned server](../Implementation-Plan.md#pacanido-compatibility). The first 200 matches took four batches of 50, zero single fetches and zero lookups. A later publication reached playback at the first scheduled update after 899.9 seconds. |
| `load` | Both cases passed. With 100,000 published videos, 100 browsing sessions, 10 lookup clients and 20 contributors, M6-08 served 67,549 requests in 180 s, including 16,018 lookup batches. Every invariant held. |
| `reference-provider` | The optional Bunny Storage test-zone check passed. |

The six index and binding cases cover a standalone match, a first import of 200 records, a profile upgrade and correction, a scheduled publication, a probable match promoted by a community observation and a threshold reset, plus reassignment, archival and merge. The three observation cases cover denied and revoked consent and a report that prevents an automatic observation from being counted again.

The client suite now builds one unmodified server from a pinned commit. Separate runs have distinct tags and port ranges. A tag with a different revision and a tag without a revision were both rejected without rebuilding either. A matching image was reused. The debug flag preserved a container for database inspection and the test host removed its synthetic media. The retained container and its run tag were removed after the check.

### Index measurements on the phase 3 tree

The local Release test host used .NET 10.0.16 and PostgreSQL 18.7 in Docker with durable writes. The catalog contained 100,000 published videos, 90,007 with a file and 123,992 versions. The two real-time client scenarios were between scheduled updates during measurement.

| Operation | Measured result |
|---|---|
| Full snapshot | 901 pages, 13.2 MiB in 6.37 s |
| 100 libraries requesting empty changes after the default interval | 88 ms overall, 83.5 ms at the 95th percentile |
| 1,000 commits from 16 writers | 2.32 s, followed by 10 pages of changes in 69 ms |
| Journal including indexes after the burst | 52.5 MiB |
| Threshold change including rebuild | 5.0 s within the 30 s settings budget |
| Comparison against the visibility query | 7.7 s, every item agreed |

### Fresh clone and handoff

A shallow clone of the pushed branch at [`c18d150`](https://github.com/datavisionzero/pacanido-metashare/commit/c18d1501c5787c08cabf259cbe2f574581606a9e) started without a cache or sibling checkout. All seven upstream checksums matched. The four vendored content files matched the downloaded originals and the license was present. A clean install of both npm projects, the fast checks, browser type check and production build passed. The local deployment archive and Compose file passed their checksums and matched the checkout after extraction.

The unmodified conformance suite passed again. Running `scripts/extended-tests.sh client -- --filter "Case=MF3-02"` fetched `61fe62a` directly from upstream and passed the binding, profile upgrade and correction check. Git reported a clean checkout after the run. The server and Editor changes are on their respective main branches. No release, live deployment or manual nightly run was made. Scheduled coverage is pending. [Phase 4](#phase-4) follows this handoff.

## Phase 4

The [installation](../Deployment.md#a-share-of-your-own) and [integration guide](../api/integration-guide.md) describe this checkout, [pacanido Server `61fe62a`](https://github.com/datavisionzero/pacanido/commit/61fe62a3e1e6559f618f80734e89da8d0debde40) and [pacanido Editor `b4c1a6c`](https://gitlab.com/pacanido/pacanido-editor/-/commit/b4c1a6caf4f0df8f0ab86689831d91639c33d390). Both clients are development builds. Released Server 0.5.0 at `8ce9300` remains the Metadata Source draft 9 reference and can use a standalone index. A bound library on Contribution draft 4 needs the newer server. Metashare rc.4 is a candidate in preparation.

### Cases on the phase 4 tree

The tested implementation is [`5c8a192`](https://github.com/datavisionzero/pacanido-metashare/commit/5c8a1926c45905c77961eaa579e244bdcf24fdf5).

| Case | Commit | Evidence | Local | Nightly | Remaining work |
|---|---|---|---|---|---|
| MF4-01 | `5c8a192` | `ApiDocumentationTests` and `ContributionContractTests` check the three guides, all 18 examples and both inline requests. `MF2IndexClientTests.A_community_video_waits_for_review_plays_during_an_outage_and_catches_up_on_retry` exercises Server `61fe62a`. [Both client builds](#checking-the-two-clients-together) ran against the same disposable share. | Passed 2026-12-21 | Pending | Scheduled run. The Mac check is optional. |
| MF4-02 | `5c8a192` | `tests/ops/guide.sh` executed both installation paths and compared all three guides over HTTPS with the source files. `apiAccess.test.tsx` and `m4-api-access.spec.ts` cover separate keys, local matching, Remote lookup, failed discovery and [the connection screens](#from-a-fresh-share-to-playback). | Passed 2026-12-21 | Pending | Scheduled run |
| MF4-03 | `5c8a192` | Compared the [changed vision sections](Reconciliation.md#reconciliation-by-vision-section) with the routes, UI, client sources and tests. `The_installation_commands_use_the_documented_clients_and_the_tested_server` checks the [compatibility section](../Implementation-Plan.md#pacanido-compatibility), README, guide and server build script. | Passed 2026-12-21 | Not nightly (review and fast) | None |

### From a fresh share to playback

- **Installation files.** Ran the second [checkout block](../Deployment.md#from-this-checkout) with a disposable path and tag and a user-owned target directory. The image reported `0.1.0-dev`. All six deployment files matched the checkout. Repeating the block stopped before replacing an existing installation. Separately, both checksums of the published rc.3 assets matched. Its archive contained all six files, and the standalone Compose file matched the archived one and pinned rc.3.
- **Private library.** `scripts/extended-tests.sh ops -- guide` runs the marked commands in the [deployment guide](../Deployment.md#verification-of-this-guide) for Caddy and an external proxy. The two personal keys belonged to the same Administrator. The Editor key published a video and attached a second version. The server key had only Read. It read both versions and received 403 `insufficient_scope` when it attempted an observation. Repeating the commands created no additional account or key. Separate Caddy and proxy cases ran without SMTP or image storage and checked that a member cannot confirm their own match.
- **Community.** `scripts/extended-tests.sh client -- --filter "Case=MF4-01"` used one Contributor key and an independent Reader's server key. A pending proposal left the index empty and the placeholder playable. Approval gave the same player entry an exact match. The local proxy then dropped the server's connections. A web correction succeeded while the server retained the previous title. During review and again during the outage, Direct Play returned HTTP 206 and the requested 1,024 bytes matched the local MP4. After reconnection the scheduled retry read the change with a proof and updated the title on the same entry. There were no remote lookups. The test brings the initial checks forward and leaves the retry timer unchanged.
- **Connection screens.** `scripts/extended-tests.sh e2e -- m4-api-access.spec` passed all seven tests. Reviewed API access and Help at 1360 and 390 px. The client steps appear side by side or stacked. The four mobile links reach their sections below the sticky header. The unit tests cover both matching modes, consent, permissions and queue recovery. When the connection details fail to load, Help offers a retry and withholds the Remote lookup instructions.

### Checking the two clients together

The required tests use Docker and the public API for the Editor steps. These additional local checks used macOS, Xcode, FFmpeg and authorized access to the Editor repository. They add no client checkout, service account or Mac requirement to the Metashare suites.

1. Ran the [client installation commands](../api/integration-guide.md#install-the-clients) from fresh clones at the two documented commits. The Docker image served the console and player on loopback. Created the administrator, library and viewing grant through the server's HTTP interface. Both sample encodings appeared as playable placeholders after the scanner's settling interval. `Scripts/build.sh` produced the signed Editor application. Checked its controls against the pinned source.
2. Ran `swift test` in the pinned Editor and its [two-stage integration check](https://gitlab.com/pacanido/pacanido-editor/-/blob/b4c1a6caf4f0df8f0ab86689831d91639c33d390/Scripts/metashare-integration.py) with this checkout as `--metashare`. All 56 tests passed. The two-stage check published an initial video, retried a lost response for a second encoding, queued work for review and picked up a correction and feedback after reopening. A separate local run bound Server `61fe62a` to the same test share. Both encodings appeared under the corrected title. Range requests returned each original file's first 1,024 bytes.
3. Followed the documented order on a separate empty share with only the first Administrator. A temporary Swift test called the pinned Editor's own scanner, lookup, proposal, validation, search and version code. The server had Read alone. The Editor had Read, Contribute and Manage submissions. Both files in the server's `samples/library` started as placeholders. After binding, the Editor published `signal-320.mp4`, found the new title and added `signal-480.webm`. Both lookups were exact. The Editor exited. With no change to the server's clock or schedule, the player showed one video with two versions 902 seconds after binding, measured at five-second intervals. Both range responses matched the source files.

The additional checks used loopback and disposable accounts. They exercised the native client code and HTTP interfaces. They did not involve an interactive Mac session, a public installation or study participants.

### Suites run on the phase 4 tree

Ran locally on 2026-12-21. Each extended suite uses `scripts/extended-tests.sh` followed by the name in the first column. The [README](../../README.md#extended-tests) lists the prerequisites and focused commands.

| Check | Result |
|---|---|
| `scripts/check.sh` | Locked restore, build, format, analyzers, lint and type checking passed. All 384 Core, 190 Server, 468 web and 31 CI script tests passed. |
| `npm --prefix web run build` and `npm --prefix tests/e2e run typecheck` | Both passed. The 28 files in `web/dist/api-docs` matched `docs/api` byte for byte. Vite warned about the application and vendor chunks over 500 kB. |
| `integration` | All 557 PostgreSQL integration tests passed. |
| `e2e` | All 212 browser tests passed. The seven API access cases passed again after the final wording changes. |
| `ops` | All 512 checks passed. The 259 guide checks passed again against the final copies of the three guides. Both proxies served the same bytes as the checkout. |
| `upgrade` | All 129 checks passed with the default sources and again with `OPS_SEALED_FROM=5f094783725acf4f8b095d84440e3f8ab024d948`. The latter moved an rc.3 backup from PostgreSQL 17 to 18, compared 64 tables, reused the Reader key and verified the rebuilt index. |
| `conformance` | The unmodified Metadata Source draft 9 suite from pacanido 0.5.0 passed against an authenticated fixture share. |
| `client` | All ten tests passed. The first 200 matches took four batches of 50 with no single fetches or lookups. A publication reached the player after 899.9 seconds on the first scheduled update. MF4-01 passed again with a playback check during review as well as during the outage. |
| `load` | Both cases passed on 100,000 published videos. Over 180 seconds, 100 browsing sessions, 10 lookup clients and 20 contributors made 56,922 requests, including 10,663 batches of 100 hashes. All publication, match, lock, allowance and privacy checks held. The stale journal rebuilt in 5.3 s. A threshold change took 5.6 s including the rebuild, within the 30 s budget. Every journal item agreed with the visibility query. The 901-page snapshot took 7.77 s. |
| `reference-provider` | The optional check against the Bunny Storage test zone passed. |

`scripts/ci/package-deploy.sh 0.1.0-rc.4 ghcr.io/datavisionzero/pacanido-metashare dist` resolved all four Compose combinations to the correct image. Both checksums verified and the extracted deployment files matched the checkout. This was a local packaging check.

### Phase 4 clean checkout

A shallow local clone of `5c8a192` started without a cache. `scripts/fetch-pacanido-refs.sh` verified all seven downloads. The four vendored content files matched the upstream copies and the license was present. A locked install of both npm projects, the fast suite, browser type check, production build and packaging checks passed. The unmodified conformance suite passed again. The focused MF4-01 test fetched the pinned server from its upstream repository, built it and passed with no sibling checkout required. Git reported a clean tree afterwards.

No release, live deployment or manual nightly run was made. Scheduled verification of the extended tests is pending. All four phases are complete. [Direct moderation through the Contribution API](../Metashare-First-Plan.md#outside-this-plan) needs its own decision, change to the vision, key permission and contract.

### First import and concurrent comparisons

On 2026-12-21 the [scheduled run](https://github.com/datavisionzero/pacanido-metashare/actions/runs/50766888200) and the [manual run on phase 4](https://github.com/datavisionzero/pacanido-metashare/actions/runs/50824227974) failed MF2-10. The player already had all 200 videos. During the second run, the binding worker compared 50 known records with read proofs while the index worker was still importing videos. The test counted every request under `records/` as a document download.

At `b3aed61`, MF2-10 requires four successful `records/batch` reads of 50, two snapshot pages of 100, no single video fetch and no remote lookup. A concurrent `records/changes` call must succeed with one proof and one unchanged result per item. The proxy retains only counts and a flag for this check. MF3-02 exercises the same assertion after a deliberate comparison, which reproduced the failure locally with the old assertion.

With Server `61fe62a`, the two focused cases passed locally, followed by all nine client tests selected with `scripts/extended-tests.sh client -- --filter 'FullyQualifiedName!~A_new_publication_reaches_playback_on_the_default_schedule'`. The 200-file case made four downloads and no comparisons locally. The one-file case made one download and one comparison. All fast checks and the optional Bunny Storage test passed locally.

The [manual Nightly run on `b3aed61`][import-run] passed on 2026-12-21. The [client job](https://github.com/datavisionzero/pacanido-metashare/actions/runs/50830009068/job/156874491834) passed all ten tests. Its report recorded four downloads and **one unchanged comparison** for 200 files, with no single video fetches or lookups. A publication reached playback at the first scheduled update after 899.6 seconds. The other required suites passed with 557 integration tests, 212 browser tests, 516 operations checks, 129 upgrade checks, source conformance and both load cases. The optional provider check was pending in CI without credentials. A manual run leaves [issue 3](https://github.com/datavisionzero/pacanido-metashare/issues/3) unchanged.

[import-run]: https://github.com/datavisionzero/pacanido-metashare/actions/runs/50830009068
