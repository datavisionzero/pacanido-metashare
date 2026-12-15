# 0020 Record history, restoration, and merging of published duplicates

**Status** — Accepted, with proposed product decisions at the end

**Date** — 2026-12-15

## Context

The vision describes [record history and restoration](../../Vision.md#record-history-and-restoration) and [merging published duplicates](../../Vision.md#merging-published-duplicates). Acceptance cases M3-12 and M3-13 illustrate them, and M3-18 requires that a merge stays a direct moderation action with a reason even when direct publication is off. Records are jsonb documents with derived index tables ([0002](0002-record-documents-and-index-tables.md)), every catalog change passes one publication path ([0009](0009-catalog-contribution-and-source-api-details.md), [0012](0012-multi-record-contributions.md)), timers are rows of `scheduled_actions` ([0005](0005-scheduled-actions-and-clock.md)), and the review policy, submission retention, and record locks follow [0014](0014-review-policy-timers-retention-and-notifications.md). Hash moderation and the archival primitive are in [0016](0016-hash-moderation-and-archival-primitive.md).

## Decision

### Schema (migration `202612151100_history_and_merges.sql`)

- `record_revisions.document` and `kind` become nullable, with `expired_at`. A check keeps an expired revision minimal: no document, kind, or submission link; only the record ID, revision number, author, reviewer, and publication time remain. Kind `merge` is added for revisions written by a merge.
- `submissions.details_expired_at` marks an approved submission whose detail was removed.
- `record_merges` stores each merge: type, survivor, retired ID, `current_id` (where the retired ID resolves now), who merged it and when, the reason (1–2,000 characters), the survivor's revision after the merge, and a `details` jsonb (both documents, the field plan, choices, repointed records, moved versions, closed submissions) that expires after 30 days. `retired_id` is unique, so a record is retired at most once.
- Trigger `zz_record_links_target_live` refuses any `record_links` row whose target is not published (SQLSTATE 23503, constraint name `record_links_target_live`). It fires after the foreign key check, which already took a `KEY SHARE` lock on the target row, and reads a fresh snapshot, so a publication that links a record while a merge retires it either commits first (and the merge sees the new incoming link and refuses as outdated) or fails with `409 reference_merged`. This is the PostgreSQL backstop for every link writer.
- The migration seeds the expiry timers for existing history so an upgraded share expires old detail without waiting for a new edit.
- `record_merges` is in `BackupTables.Included`.

### Retention

`HistoryRetention`: the current revision of a record is always kept in full, whatever its age. Every other revision keeps its detail for 30 days after its own publication. The scheduled action `history.revision_expiry` (one per record and revision, priority 3) is created inside the publication transaction for the revision it supersedes and for archived records repointed by a merge. Its handler locks the record row `FOR SHARE`, postpones itself when the revision is not due, and postpones by 6 hours while the revision is the base revision of an open submission's current revision, because the three-way merge of that submission needs it. Otherwise it clears the document, kind, and submission link and sets `expired_at`. Readers never see expired detail even before the handler runs: `IsDetailed` checks the time. Like every timer, it runs once with competing workers (`FOR UPDATE SKIP LOCKED`) and after downtime.

`history.approval_details` expires an approved submission 30 days after the decision: the proposal keeps only the reference, type, and action of each item; comparisons and duplicate flags become empty; older submission revisions and all comments are deleted; review issues, the decision comment, and the changes-requested reason are cleared. The status, author, reviewer, times, and resulting record IDs remain. The timer name avoids the `submission.` prefix, because `SubmissionCloser.ReleaseAsync` cancels those at the decision. `history.merge_details` clears `record_merges.details` after 30 days; the merge row, reason, and redirect stay.

### History endpoints

| Endpoint | Who | Result |
|---|---|---|
| `GET /api/web/records/{id}/history` | Browse catalog (published records); Moderators and Administrators also for archived and retired records | Entries newest first: revision, publication time, author and reviewer (`Deleted User` for deleted accounts), kind and `detailed`, `current`; merges into the record with who and when (reason for reviewers only); `mergedInto` for a retired record |
| `GET /api/web/records/{id}/history/{revision}` | Moderate catalog | The retained document; `404 revision_expired` or `404 revision_not_found` |
| `GET /api/web/records/{id}/history/compare?from=&to=` | Moderate catalog | Field changes between two retained revisions (`to` defaults to the current one) |
| `POST /api/web/records/{id}/history/{revision}/restore/preview` | Moderate catalog | Substitutions of merged links, obstacles, and, when nothing blocks, the regular proposal preview with its review route and a token |
| `POST /api/web/records/{id}/history/{revision}/restore` | Moderate catalog | `{ currentRevision, previewToken }` → `201` with the regular submit result (`published` or `submitted`) |

Revision documents can contain content that a later moderation decision restricted, so only reviewers open them.

### Restoration

Only Moderators and Administrators restore (the permission that corrects published records). A restoration is an edit of the current record whose document is the retained revision's metadata and relationships. It passes `ContributionService` like any edit: preview token and digest, record locks, validation, unique names, external ID claims, requirements, and `ReviewPolicy`. The direct publication setting therefore decides whether it publishes at once or waits for another reviewer. File versions, hash associations, confirmations, reports, and blocks are not part of a revision and stay unchanged, so restoring an earlier title after a version was added keeps the version and all evidence.

Links of the retained revision to merged records resolve to their survivors and are listed as substitutions. A linked record that is missing, archived, or otherwise not published is an obstacle naming the field and record ID; the whole restoration is refused with `409 restoration_blocked` and the obstacle list. The confirmation runs a callback inside the submit transaction after the member row: it locks the record row, rechecks that the record is still at the previewed revision, takes the revision row `FOR SHARE`, and rechecks that it is retained and unrestricted. The expiry handler takes the same rows in the same order, so the two never deadlock and an expired revision is never restored.

**Interface for the image and content report strands.** `IRevisionRestorationCheck.FindRestrictionsAsync(recordId, revision, type, document)` returns restrictions (code, message, optional field) that block restoration, such as artwork whose file or use is no longer available or a field a reviewer hid. Implementations only read, and run for the preview and again inside the restoring transaction. None is registered by default, which permits every revision. The extended tests use a test double.

### Merging published duplicates

| Endpoint | Who | Result |
|---|---|---|
| `POST /api/web/review/merges/preview` | Moderate catalog | `{ survivorId, retiredId, choices }` → both sides with revision and lock state, the plan per field and relationship, the merged document, unresolved choices, errors and warnings, version counts and limit, incoming records to repoint, open submissions that will close, and a token when the merge can be confirmed |
| `POST /api/web/review/merges` | Moderate catalog | The same plus `reason` and `previewToken` → `201` with the merge ID, survivor revision, repointed records, moved version count, and closed submissions |
| `GET /api/web/review/merges?recordId=` | Moderate catalog | Recent merges, optionally of one record, with reason and (for 30 days) details |
| `GET /api/web/review/merges/{id}` | Moderate catalog | One merge |

**Plan (`DuplicateMerge` in Core, pure and deterministic).** The survivor keeps its ID and primary name or title unless the reviewer chooses the retired one. The other name becomes an alternative for people, studios, and videos (choice `keepOtherNameAsAlternative`, default true). A field only the retired record fills is filled from it unless the reviewer keeps the survivor's empty value. Different values of a single-valued field need an explicit choice (`choice_required`). Collections combine the distinct items of both records by the same item keys as the three-way merge, survivor first: overlapping credit roles of one person appear once, distinct roles stay. Links between the two records would become self-links of the survivor and are dropped. A combined list over its own limit (alternative names) requires the items to keep; a merged video over the 300 links allowed for the pacanido review limit, or two videos with more than 100 file versions together, are refused with an error rather than truncated. External IDs are scalar slots and follow the same rules.

**Transaction.** Preview and confirmation run the same steps in one transaction; the preview rolls back. Lock order: member row; open submissions whose current revision has an item for the retired record; the record rows of both records and of every record linking to the retired one, in ID order; hash advisory locks; association rows. The merge then rereads the incoming links (a new one means `409 merge_outdated`), requires both records to be published and of the same type, refuses when an open submission locks either record (`409 records_locked`), and compares the plan, both revisions, version lists, incoming records, and choices with the digest in the token (`409 merge_outdated`). The retired record changes to state `retired` and leaves the name, link, and external ID indexes, so the survivor can take its names and claims without violating uniqueness. File versions move to the survivor with their association rows, which keep their IDs, so confirmations, reports, and blocks move unchanged; a version ID the survivor already uses is replaced by a new one. The survivor (when changed) and every published incoming record are published through the regular publication path as revisions of kind `merge` with the moderator as author, which revalidates documents, limits, unique names, and claims. Archived incoming records are repointed with a merge revision of their own. Suggested videos of hash reports move to the survivor. A unique violation on `record_merges.retired_id` maps to `merge_outdated`, so two concurrent merges never both apply.

The merge is a direct moderation action, never a submission: it does not consult the direct publication setting, writes the audit entry `moderation.duplicates_merged` through `DirectModeration.RunAsync` (actor, survivor, retired ID, reason, counts; see the notes below), and stores the reason in `record_merges`.

**Open submissions.** Submissions that edit either record hold its lock and block the merge until they are decided. Submissions whose current revision has an item for the retired record but hold no lock (the future archival requests) are closed with `closed_reason = record_merged` through `SubmissionCloser`, and their authors are notified; they never become requests about the survivor. Submissions that only link to the retired record stay open: the evaluator rewrites such links to the survivor with the warning `reference_merged` at preview, review, and approval. An item that edits the retired record gets the error `record_merged` naming the survivor.

**Interface for the image and archival strands.** `IRecordMergeHandler.OnMergedAsync(RecordMergeContext)` runs inside the merge transaction after the catalog rows moved. The image strand moves image uses of the retired record to the survivor; the archival strand closes archival requests that are not submissions. A handler that throws rolls back the whole merge.

### How a retired ID resolves

The pinned pacanido protocol has no merge signal, clients do not follow redirects, and record IDs are never reused. A retired ID therefore resolves through the existing read paths instead of an error or a redirect:

- Web API: `GET /api/web/records/{retired}` returns the survivor with `resolvedFrom` set to the requested ID. An exact ID search in the link search and catalog search finds the survivor.
- Metadata Source API: `POST /v1/search` with the retired ID as query returns the survivor (one result under the survivor's ID), and lookups of the moved hashes return the survivor video. `/v1/catalog` never lists the retired record.
- A chain of merges resolves in one lookup: when a survivor is later retired, earlier merges into it update `current_id`.

## Proposed product decisions

1. **Restoration rights and route.** Example: a Moderator restores the title a vandal replaced while direct publication is off. Assumption: only Moderators and Administrators restore, and the direct publication setting applies to restorations like any catalog edit, so the restoration then waits for another reviewer. Recommendation: keep this; the vision names restoration among catalog edits governed by the setting.
2. **Who sees history.** Example: a Reader opens a video's history. Assumption: every catalog reader sees who changed a published record and when; revision documents, comparisons, and the history of archived and retired records are for Moderators and Administrators, because older content may have been restricted. Recommendation: keep.
3. **Base revisions of open submissions.** Example: a contributor's correction waits 40 days in review against revision 3, which was superseded 35 days ago. Assumption: revision 3 keeps its detail while it is the base of an open submission, so the three-way merge stays possible; it expires once the submission is decided. Recommendation: keep; the alternative forces conflicts on every long review.
4. **Incoming records locked by other submissions.** Example: video V links the retired person, and an open edit of V waits for review. Assumption: the merge still repoints V's published links (it does not take V's lock), and the open edit merges cleanly at approval through the three-way merge, which rewrites its own link to the survivor. Recommendation: keep; blocking merges on every related open edit would make them impossible on busy records.
5. **Defaults of the plan.** Example: the duplicate has a release date and the survivor none. Assumption: the date is filled from the duplicate unless the reviewer keeps it empty, and the duplicate's title becomes an alternative title unless the reviewer omits it. Recommendation: keep; the preview shows both defaults.
6. **What an approved submission keeps after 30 days.** Example: a member opens their approved correction a year later. Assumption: they see the status, the record IDs, the reviewer, and the times, but not the proposed documents, comparisons, comments, or the decision comment. Recommendation: keep, as the vision removes detailed comparisons and completed feedback.
7. **Requests that target the retired record.** Example: an open archival request on the duplicate. Assumption: it closes with `record_merged` and its author is notified; it is not moved to the survivor. Recommendation: keep; the survivor's archival would be a different decision.

## Notes from the M3 integration

The status of this record is unchanged. Each note resolves a conflict with 0019 or the vision, or records a defined state the strands left open.

- **Audit entry.** The merge writes `moderation.duplicates_merged` through `DirectModeration.RunAsync` (0019), not `record.merged`. The details hold the merge ID, survivor, retired ID, survivor revision, repointed records, moved versions, and closed submissions. The reason check, member lock, and audit entry are those of every direct moderation action.
- **Proposal 4 did not hold.** Approval of an open edit or reactivation of a record the merge had repointed failed with `base_revision_outdated`. The evaluator now accepts the older base when the submission holds the record's lock and every later revision is a `merge` revision; the three-way merge then rewrites the submission's own links.
- **Proposal 7, extended.** A reassignment request that names the retired video as its target also closes with `record_merged` and a notice; a new request can name the survivor. An archival request on the retired record closes without archiving the survivor. Open match reports move with their associations and are decided on the survivor; confirmations move with them; blocks are per hash and stay. A reactivation request of an archived record that links the retired record stays open and reactivates the record linked to the survivor. An open edit of either record blocks the merge through its lock.
- **Archived incoming records** keep their other links when repointed (0019's notes).
- **Limits.** A merge is refused beyond 300 links or 100 versions and applies at exactly both limits.
- **Restoration boundaries.** Restoring an earlier revision changes only the record's document. It never revives a removed match, lifts a block, or undoes an archival (an archived record gives 409 `record_not_published` and returns through reactivation). It never takes back an external ID another record now holds: the preview reports `external_id_taken` and issues no token. A link to a deleted record blocks the restoration with `reference_unavailable`.
- **Content restrictions across merges and restoration** (0021's notes). The merge, now a direct moderation action, runs `ContentMergeHandler` in its transaction; a withheld record merged into a visible survivor leaves the survivor visible, and its hidden title stays hidden as an alternative title. Restoration keeps `ContentRestorationCheck` in the preview and the restoring transaction. Neither lifts a restriction.
