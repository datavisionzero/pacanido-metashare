# Metashare-first verification record

Evidence for the [MF1 acceptance cases](../Acceptance-Criteria.md#mf1-metashare-first-first-loop) and for the tasks of the [Metashare-first task list](../Metashare-First-Plan.md). The [guide](README.md) explains the columns and values.

Phase 1 was built and run locally on 2026-12-20. The maintainer asked for the phase and its merge on that day. The tested tree is the phase 1 commit, which follows `23aefec` on `main`; the tables call it *MF1*.

How the evidence was gathered:
- **The journal (MF1-01 to MF1-07)** has no route in this phase. The integration tests read it in PostgreSQL through `HashIndexJournal`, the same code the routes of phase 2 will use, and compare it with `VisibleVersions`, the shared visibility query.
- **Every integration test checks the journal.** `TestShare.DisposeAsync` ends each test by asserting that the server did not leave the journal stale and that every current item equals the visible versions of its video. A writer without a trigger fails the suite. This was tried: with the trigger on `content_restrictions` removed, 2 of 13 selected tests failed with "The hash index journal differs from the visible versions", and they passed again with the trigger restored.
- **The own share (MF1-08 to MF1-10)** runs in the integration suite against PostgreSQL in Docker and in the `ops` scenario `guide` against the release image over HTTPS, in both proxy modes.
- **Synthetic data.** Members, titles and OSHashes are generated per run. No lookup hash, key or password is written to a step or to this record.

## Cases

| Case | Commit | Evidence | Local | Nightly | Remaining work |
|---|---|---|---|---|---|
| MF1-01 | MF1 | **Integration** `MF1VisibilityTests.A_hidden_hash_is_in_neither_the_lookup_the_shared_query_the_record_reads_nor_the_index`: six videos, one visible and one each with a blocked hash, an archived video, a hidden record, a hidden title, and a removed version. For each hidden one the single lookup answers 404, the batch lookup `missing`, `VisibleVersions` by hash and by video nothing, the journal no item, and `records/batch` no version. The visible video keeps its hash in all five. After both content decisions are reversed and the archived video is reactivated, their three hashes are back everywhere; the blocked hash and the removed version stay out. The lookup, `SourceDocumentLoader` and `EditorRecords` read through `VisibleVersions`, and the existing lookup, catalog, privacy and editor tests pass unchanged | Passed 2026-12-20 | Pending | None |
| MF1-02 | MF1 | **Integration** `MF1JournalWriterTests` (5 tests), each comparing the journal with the shared query after every step: a standalone version, a direct publication that adds one version and removes another under one sequence number, and an approved submission; a new title, a confirmation that flips nothing, a lookup, a refused addition and a rolled-back transaction, which write no row and leave no note; report decisions that dismiss, remove, reassign and block, a lifted block, and the transfer of a reserved hash; cleanup after misuse, a merge, archival, reactivation, the loss of a last version, and archive retention; a hidden record and its reversal, a hidden field that withholds nothing, and a hidden primary title followed by a new title; confirmations and an automatic observation at a threshold of 2, where only the one that reaches the threshold takes a sequence number. The dispose check runs the same comparison after each of the suite's tests, the permission sweep included | Passed 2026-12-20 | Pending | None |
| MF1-03 | MF1 | **Integration** `MF1JournalHistoryTests.A_change_set_holds_each_video_once_as_a_replacement_or_a_deletion`: a hash moves from A to B in one transaction (both videos once, at one sequence), a video loses its last version and is archived (a deletion), a merge retires the loser (a deletion, the survivor a replacement), a reactivated video returns with its versions, and a probable version becomes exact after a confirmation. The change set over the whole range holds each video once with its final item, a video that changed and changed back is left out, an earlier snapshot still reads as it did, and no sequence between the first and the last shows one hash on two videos | Passed 2026-12-20 | Pending | None |
| MF1-04 | MF1 | **Integration** `MF1JournalHistoryTests.Writers_that_commit_in_the_opposite_order_of_their_start_never_hide_a_change_from_a_reader`: the writer that started first commits last; a reader between the two commits sees the other writer's video at the next sequence, and its next change set holds exactly the late one. `…A_thousand_competing_writers_and_a_paging_reader_never_miss_or_duplicate_a_video`: 1,000 writers at a parallelism of 24 change 40 videos in 1,500 committed transactions (adds, removals, moves between videos) and 100 rolled-back ones, while a reader applies change sets in pages of 7 to its copy. At every checkpoint the copy equals a fresh snapshot of that sequence. The final index equals the writers' plan, the sequence advanced by exactly 1,500, and `hash_index_pending` is empty. The test takes about 8 seconds | Passed 2026-12-20 | Pending | None |
| MF1-05 | MF1 | **Integration** `MF1JournalLifecycleTests.A_changed_confirmation_threshold_recomputes_every_confidence_and_starts_a_new_generation`: raising the threshold to 2 turns a Contributor's version probable and keeps the Administrator's exact; the generation changes, only current rows remain, and the journal equals the shared query. Storing the same value again changes nothing, another setting starts no generation, and lowering the threshold is another generation with the earlier confidence. **Load** `MF1HashIndexLoadTests`, see [the measurement](#rebuild-on-100000-videos): the settings request took 4.8 s for 100,000 videos, within its budget of 30 s, so the rebuild stays in the settings transaction | Passed 2026-12-20 | Pending | None |
| MF1-06 | MF1 | **Integration** `MF1JournalLifecycleTests.Closed_rows_leave_after_thirty_days_and_the_current_index_stays` with the controllable clock: on day 29 both closed rows stay and the floor is unchanged; on day 31 the row closed on day 0 is gone, the floor is its last sequence, and the row closed 29 days earlier stays. The current index and its snapshot are unchanged. After 40 more days without the server the overdue maintenance runs once after the restart, removes the last closed row, and schedules exactly one next run | Passed 2026-12-20 | Pending | None |
| MF1-07 | MF1 | **Integration** `MF1JournalLifecycleTests.A_new_share_has_a_journal_and_a_journal_behind_the_catalog_is_marked_stale_and_rebuilt`: the first start fills the journal the migration left stale; a restart keeps the generation and the sequence; an upgrade from a release without the journal, simulated with the migration's state and rows only in the catalog, is filled at the next start; a statement on a connection of its own marks the journal stale with that connection's name, never `metashare`, the server keeps writing meanwhile, and the daily maintenance and the next start each rebuild it under a new generation. `…A_backup_leaves_the_journal_out_and_a_restore_fills_it_under_a_new_generation`: the backup manifest lists none of the three tables, and the restored share has a complete journal with another generation. `M3BackupRestoreTests` expects the post-restore step `rebuild_hash_index`. **Upgrade suite** (129 checks): the new migration is the one a conflicting object stops in the failed update; after the successful update of a share installed from `7f817d6` and after the PostgreSQL 17 to 18 move from `924f8c5`, the journal is not stale and holds the populated video with its file version as an exact match | Passed 2026-12-20 | Pending | None |
| MF1-08 | MF1 | **Integration** `MF1OwnShareTests.One_account_with_one_key_publishes_identifies_and_reads_back_without_a_second_member`: setup with one account, one key with Read, Contribute, Manage submissions and Confirm, then only the key. Source discovery lists `hashLookup`, `batchLookup`, `catalog`, `search`, and `v1/sync` and `v1/video` answer 404. Contribution discovery shows the Administrator with four permissions and direct publication. Validation answers `publish_now`, the proposal 201 `published` with `recordIds` and no `submissionId`, both lookups `exact`, the second file 201 `added`, `records/batch` both versions as exact, and the observation `own_match` with no confirmation stored. One member, no invitation. **Ops** scenario `guide`, step "a share of your own", in both proxy modes against the release image after unattended setup: the same path through the Editor's key and the server's key, 29 checks per mode | Passed 2026-12-20 | Pending | None |
| MF1-09 | MF1 | **Ops** scenario `guide` (both proxy modes, part of the 421 checks of the suite): the blocks `own-share-keys`, `own-share-check` and `own-share-allowance` of [A share of your own](../Deployment.md#a-share-of-your-own) run word for word. Both key files have mode 600, the output holds neither key, the session files are removed, the share holds exactly the keys "pacanido Editor" and "pacanido server", the check stores no record, and the allowance setting reads 100000 while direct publication stays on and the threshold 0. The rerun of every block leaves accounts, settings and the number of keys unchanged. **Review:** the section names `contributions.direct_publication`, `matches.minimum_confirmations`, `api.daily_limit.administrator`, the permissions of both keys, and the six limits of a one-member share with what to do about each | Passed 2026-12-20 | Pending | None |
| MF1-10 | MF1 | **Integration** `MF1OwnShareTests` (same test): after the direct publication and its retry with the same `Idempotency-Key`, `submissions` and `submission_events` hold no row, `GET /submissions` lists nothing, and `GET /submission-changes` from the list's checkpoint is empty. **Review:** [contribution-v1.md](../api/contribution-v1.md) says the kind `published` is reserved and never sent and that a direct publication is no submission, the OpenAPI description of `SubmissionEvent.kind` says the same, and so does the comment on `SubmissionEventKinds`. **Fast:** the contract tests under `tests/Metashare.Server.Tests/Contracts` pass; the enum is unchanged, so the contract revision stays 1.0.0-draft.3 | Passed 2026-12-20 | Pending | None |
| MF1-11 | MF1 | **Review:** [Vision.md](../../Vision.md#connecting-a-library) describes Remote Lookup and the hash index side by side, what an index item holds, snapshots and changes, the missing offline copy, and draft 9; [Keeping imported metadata current](../../Vision.md#keeping-imported-metadata-current) and [A share of your own](../../Vision.md#a-share-of-your-own) follow the plan. [Decision 0049](../decisions/0049-hash-index.md) is accepted with the privacy trade and the example of a hash that moves during a snapshot. `grep -rn "no collection synchronization\|offline hash index" Vision.md docs/` finds only the quotation in 0049, the task list's review, and the acceptance case itself. The [reconciliation](Reconciliation.md) carries a dated note. **Integration** `M4SourceApiTests` still asserts that discovery omits `sync` and `videoFetch` and that both routes answer 404 | Passed 2026-12-20 (review) | Not nightly (review) | The maintainer reads the changed vision sections |

## Tasks

Each task of [phase 1](../Metashare-First-Plan.md#phase-1--first-loop) with its evidence.

| Task | Result | Evidence |
|---|---|---|
| MF-1.1 Change the vision | Passed | MF1-11. `Vision.md`, the compatibility paragraph and "After the first release" of the implementation plan, and `docs/api/metadata-source.md` |
| MF-1.2 Record the decision | Passed | MF1-11. [0049](../decisions/0049-hash-index.md), listed in the decision index and linked from the progress table |
| MF-1.3 Agree and pin the contract | Blocked | The proposal for 1.0.0-draft.9 is in 0049 and in the [task list](../Metashare-First-Plan.md#the-contract-change). No pacanido release contains it yet, so the pins stay at 0.1.0-rc.29 and 0.3.0. The conformance suite passes on the current pin with `sync` absent (the unmodified pinned suite, 1 test) |
| MF-1.4 Progress and evidence | Passed | The progress row, this record, and the cases MF1-01 to MF1-11 |
| MF-1.5 Shared visibility query | Passed | MF1-01. `VisibleVersions` |
| MF-1.6 Journal schema | Passed | MF1-07. Migration `202612200100_hash_index_journal.sql`, three tables in `BackupTables.Excluded`, post-restore step `rebuild_hash_index`. The journal is seeded by the server at its first start, not by the migration, because the visibility rule lives in the application |
| MF-1.7 Keep the journal current | Passed | MF1-02. Triggers and the commit step of `HashIndexInterceptor`; the journal lock is the last lock in the order documented on `HashGuard` |
| MF-1.8 Moves, deletions and commit order | Passed | MF1-03 and MF1-04 |
| MF-1.9 Threshold and generation | Passed | MF1-05 with the measurement below |
| MF-1.10 Retention | Passed | MF1-06. Scheduled action `hash_index_maintenance`, daily at 04:30 UTC |
| MF-1.11 Own-share proof | Passed | MF1-08 |
| MF-1.12 Own-share guide | Passed | MF1-09 |
| MF-1.13 Feed documents | Passed | MF1-10 |

## Rebuild on 100,000 videos

`scripts/extended-tests.sh load` on 2026-12-20, with the two load cases one after another, on an Apple M6 with 12 cores under OrbStack (Docker 29.8.2), PostgreSQL 18 with durable writes and 256 MiB of shared memory, the server built in Release.

| Measurement | Result |
|---|---|
| Catalog | 100,000 published videos, 90,007 of them with a file, 123,992 file versions |
| Rebuild of a stale journal, as at a start and in the daily maintenance | 5.0 s |
| Settings request that changes `matches.minimum_confirmations`, rebuild included | 4.8 s, budget 30 s |
| Comparison of every item with the shared visibility query | 7.8 s |
| Size of `hash_index_items` with its indexes | 52.5 MiB |

An earlier run of the case alone measured 5.0 s and 5.6 s. A run with the capacity scenario beside it measured 5.7 s and 13.3 s, which is why the load cases now run one after another (`LoadCollection`).

The bulk import through `COPY` on a connection of its own marked the journal stale, as a change outside the application should. The rebuild stays inside the settings transaction. While it runs, every transaction that changes a file version waits for the journal lock at commit; reads and lookups do not wait.

## Suites run on the phase 1 tree

| Suite | Result on 2026-12-20 |
|---|---|
| Fast checks (`scripts/check.sh`) | Passed: formatting and analyzers, Core 382, Server 185, web 463, and 29 CI script tests |
| `integration` | Passed: 540 of 540, none skipped, each ending with the journal comparison |
| `ops` | Passed: 421 checks in the scenarios `image`, `cli`, `caddy`, `proxy` and `guide` |
| `upgrade` | Passed: 129 checks in the scenarios `upgrade` and `pgmajor` |
| `conformance` | Passed against the pin of pacanido 0.1.0-rc.29, with `sync` and `videoFetch` absent |
| `client` | Passed: 8 of 8 against pacanido 0.1.0-rc.29 and pacanido Server 0.3.0. Their lookups and observations read through the shared visibility query |
| `e2e` | Passed: 211 of 211. The first run failed two cases of `m3-hash-screens.spec.ts`, whose setup was stale on `main` since decision 0045: the Reader confirmed and then reported the same match, and a report withdraws the reporter's own confirmation. The Administrator now confirms, and the suite passed completely |
| `load` | Passed: 2 of 2. MF1-05 as measured above. The M6-08 capacity scenario held every invariant with the journal's commit step in place, with no response outside success and deliberate refusals |

## Still open

- **MF-1.3** waits for the pacanido release with Metadata Source 1.0.0-draft.9. The proposal has to reach the server project.
- **Nightly coverage** of the new cases is pending until the next scheduled run.
- **No route reads the journal yet.** Tokens, 410 for an older generation or a sequence below the floor, and 503 while the journal is stale are part of MF-2.1.
