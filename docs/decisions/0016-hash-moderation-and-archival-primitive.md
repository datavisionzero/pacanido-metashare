# 0016 OSHash moderation and the archival primitive

**Status** — Accepted. The open product questions at the end are Proposed.

**Date** — 2026-12-15

## Context

M3 adds [file versions and OSHash matches](../../Vision.md#videos-and-file-versions): confirmations, reports of incorrect matches, hash blocks, the loss of a video's last valid version, and the [cleanup after misuse](../../Vision.md#videos-and-file-versions). It also needs the first piece of [archival](../../Vision.md#catalog-archival-and-reactivation) that the loss of the last version triggers. M1 stored a bare `confirmation_count` on `hash_associations`. Records [0012](0012-multi-record-contributions.md) and [0014](0014-review-policy-timers-retention-and-notifications.md) provide the lock order, `SubmissionCloser`, `OpenSubmissionRecheck`, the review policy, and notifications. The web screens arrive later and the Contribution API arrives in M4, so all rules live in shared services and the web endpoints are thin.

## Decision

**Confirmations are rows.** Migration `202612150700` replaces `confirmation_count` with `hash_confirmations`: one row per member and association, with `removed_at`, `removed_by`, and `removal_reason` for cleanup. A partial unique index on `(association_id, member_id)` over counted rows decides races between two sessions or two keys of one member. The member row lock (`MemberWriteGuard`) already serializes a member's own requests. The supplier cannot confirm their own match (`own_match`, 403). The count is derived (`CatalogQueries.ConfirmationCountsAsync`) wherever a version is shown, looked up, or exported. Confidence still uses `MatchConfidenceRules`: the supplier's role at submission, or the count against `matches.minimum_confirmations`. Consented technical details are each written by a conditional `UPDATE … WHERE field IS NULL`. A concurrent confirmation can therefore never overwrite a value, and the response names the `filledFields`. Width and height travel together. Final deletion sets `member_id` to `NULL`, so a deleted member's confirmations keep counting anonymously.

**Associations end, they are not deleted.** `hash_associations` gains `ended_by`, `ended_kind` (`removed`, `reassigned`, `blocked`), and `ended_reason`. A check ties `ended_kind` to `state <> 'live'`. Ending an association also sets its `video_versions` row to `removed`. A video's valid versions are exactly its live associations. `AssociationLifecycle.EndAsync` is the only path that ends associations. It also closes their open reports as `obsolete` and tells each reporter.

**Version limit.** `VersionLimit.Fits(published, added, removed)` in Core counts after the whole operation. The standalone addition, the proposal evaluator, and reassignment all check it under the video row lock. Confirming or repeating a known hash adds nothing and always fits. `OsHash.MinimumFileSize` (131,072 bytes) rejects a smaller `fileSize` with `file_too_small`. `OsHash.ComputeAsync` documents the reference computation for clients.

**Hash locks and lock order.** Every writer that changes which video a hash belongs to takes `pg_advisory_xact_lock(1600, hashtext('oshash:' || hash))` for each hash in sorted order (`HashGuard.LockAsync`). The full order is: the acting member row, the open submissions that hold locks on the affected videos, the video rows, the hash locks, then the association rows. The approval path already holds its own submission and the record rows, and takes the hash locks inside publication. Standalone additions lock the video row and then the hash. Every writer rechecks blocks, reservations, and the limit after taking its locks.

**Reports and decisions.** `hash_reports` holds one open report per member and association (a partial unique index). Repeating a report updates it (`200 updated`). One decision resolves every open report of the association. The decision locks the association row `FOR UPDATE`, so a competing decision finds no open report (`no_open_reports`, 409). If the association ended meanwhile, its reports close as `obsolete` and the decision fails with `report_obsolete`. The decisions are:
- **Dismiss.** The match is unchanged.
- **Remove.** The association ends.
- **Reassign.** The association ends and a new version with the same technical details, an optional new label, and zero confirmations goes live on another published video within the limit.
- **Block.** The association ends and an active row is added to `hash_blocks`, which has a partial unique index per hash.

Lifting a block needs a reason and restores nothing. Reporters get `hash_report_decided` or `hash_report_closed` notices that never name other reporters. Reviews are web only for Moderators and Administrators (`ReviewSubmissions`). Pending reports change neither availability nor confidence. Lookups also exclude actively blocked hashes.

**Loss of the last valid version.** Proposals gain `removedVersions` (version IDs) on video edit items. Merging treats it as a keyed collection. The evaluator shows each removal with status `remove`. It sets `consequence: "archive_last_version_lost"` on a record whose valid versions drop from one or more to zero, and adds `ReviewActionKinds.LossOfLastValidVersion` to the proposal's action kinds. The policy treats that kind as always manual, except for a Moderator's or Administrator's own new proposal: the vision says that whoever carries out the change makes the decision (`ReviewActionKinds.RequiresDecisionFor`). The direct publication setting still governs that catalog edit. Queued work always needs another reviewer. A replacement in the same proposal (one removed, one added) archives nothing. At publication `PublicationService` ends the removed associations, inserts new versions, and calls `AssociationLifecycle.ArchiveLostAsync`, all in one transaction.

**A changed consequence needs a fresh decision.** An approval compares the archivals it would cause with the ones the reviewer saw. That is the latest `consequence_changed` review issue on the submission, or else the stored comparison of the revision. On a mismatch the approval rolls back to a savepoint, stores the new consequence as a review issue, commits that issue, and returns 409 `consequence_changed`. The next approval is made with the new consequence in view. Automatic approval flags the submission the same way. Report decisions send `expectArchival` and cleanup sends `expectedArchivedVideoIds`. Both are compared under the locks with the same 409 on a mismatch.

**The archival primitive.** `Features/Archive/ArchiveService` is the only way to archive a record:
- `LockForArchivalAsync(recordIds)` locks the lock-holding submissions and then the record rows.
- `ArchiveLockedAsync(ArchivalRequest(RecordId, Cause, Reason, ActingMemberId, CausingSubmissionId?))` sets `records.state = 'archived'` and inserts `record_archivals` with the cause (`manual` or `last_version_lost`), reason, acting member, time, and causing submission. It closes every other open submission that holds the record's lock through `SubmissionCloser` with `CloseReasons.Archival`, which releases its locks and timers, and sends a `submission_closed` notice with the `recordId`. It returns `ArchivalResult(RecordId, Cause, ArchivedAt, ClosedSubmissionIds)`.
- `ArchiveAsync` does both steps. `CurrentAsync(recordId)` reads the current archival.

All methods need the caller's transaction. A partial unique index on the open archival per record (`record_archivals_current_key`) decides competing archivals (`record_already_archived`, 409).

An archived record leaves every published read: record pages, browse, search, link search, home totals, and the Metadata Source API catalog, search, and lookups. All of these already filter on `state = 'published'`. A manually archived video keeps its live associations, so its hashes stay reserved (`hash_reserved`, 409, in standalone additions and previews) with their confirmations and reports, but they stop resolving. Archival requests, incoming-link checks, reactivation, retention, and direct Administrator actions are not built yet. They will call this service.

**Cleanup after misuse.** `MisuseCleanupService` lists the live matches a member supplied and the counted confirmations they gave since a date. The preview marks matches that others confirmed (`confirmedByOthers`), matches that are their video's last valid version (`lastValidVersion`), and the videos that the selection would archive. Removal takes one reason. It requires every selected entry to still be live and owned by the member (else `selection_changed`, 409). It removes the confirmations, ends the matches through `AssociationLifecycle` (Remove Match rules), and archives videos that lose their last valid version, all in one transaction. Suspension changes nothing. The list exists until final deletion, which detaches the member.

**Web endpoints** (under `/api/web`, all checked on the server):
- `POST /records/{videoId}/versions/{versionId}/confirm` confirms a match, optionally with consented details (Confirm permission).
- `POST /records/{videoId}/versions/{versionId}/reports` reports an incorrect match: `201` for a new report, `200` for an updated one.
- `GET /match-reports` and `GET /match-reports/{id}` return the member's own reports with outcome and reason.
- `GET /review/match-reports` returns the reported associations with open reports (Moderator or Administrator).
- `GET /review/match-reports/{associationId}` returns the decision screen with the supplier, their role at submission, counts, reports, and `archivesVideo`.
- `POST /review/match-reports/{associationId}/decide` takes `{decision, reason, expectArchival, targetVideoId?, label?}`.
- `GET /review/hash-blocks?includeLifted=` and `POST /review/hash-blocks/{id}/lift` with `{reason}` manage blocks.
- `GET /review/members/{username}/hash-contributions?since=`, `POST …/preview`, and `POST …/remove` run the cleanup after misuse.

## Consequences

Counting, uniqueness, competing decisions, and competing archivals are decided by PostgreSQL indexes and row locks, so retries and competing workers cannot double-count or double-archive. Every hash-changing writer follows one lock order, so the race tests do not deadlock. The M4 Contribution API can expose Confirm Match and Report Incorrect Match by calling `MatchService` with a key actor. Later archival features build on `ArchiveService` without changing its callers. Ended associations and removed confirmations stay as history, which reactivation (it needs a valid, unblocked hash) and the audit views can use.

## Proposed decisions

1. **Who supplies a reassigned match.** The vision does not say who the new association's supplier is. *Example:* Carla supplied a hash for video A, a Moderator reassigns it to video B, and a later cleanup of Carla's matches should not remove the Moderator's correction. *Assumption:* the reviewer becomes the supplier with their role at the decision, and the match starts with zero confirmations. *Recommendation:* keep this, because the reviewer vouches for the new target.
2. **Deleting versions in a proposal.** The vision speaks of "version edits and deletions" but defines no proposal shape. *Assumption:* video edit items carry `removedVersions` (version IDs). Corrections of a published version's label or details are not built in this strand. *Recommendation:* add version corrections with the editor, using the same evaluator path.
3. **Confirming the consequence the reviewer saw.** *Example:* a reviewer opens a report whose match is one of two versions and decides Remove. Meanwhile the other version was removed, so the decision would archive the video. *Assumption:* the decision fails with `consequence_changed` unless `expectArchival` matches. Cleanup works the same way with `expectedArchivedVideoIds`. *Recommendation:* the web screens send the value they showed.
4. **Moderators carrying out their own last-version removal.** *Example:* an Administrator's own proposal removes the only version of a video. *Assumption:* it publishes directly and archives the video, because the vision says that whoever carries out the change makes the decision. When direct publication for trusted roles is off, another reviewer decides. *Recommendation:* keep this. Queued work always needs another reviewer.
5. **Reserved hashes of archived videos.** *Example:* a member adds a hash that belongs to a manually archived video. *Assumption:* standalone additions and previews refuse it with `hash_reserved`. Transfer of a reserved hash ("Request Reassignment") is left to the archive strand. *Recommendation:* that strand adds the request flow on top of the same check.
6. **Reports and confirmations of deleted members.** *Assumption:* final deletion sets the reporter and confirming member to `NULL`. Open reports stay in the queue anonymously, and confirmations keep counting. *Recommendation:* keep this, because both describe the file rather than the person.

## Notes from the M3 integration

The status of this record is unchanged. Proposal 6 holds across the later strands: after final deletion of a Moderator, their reports and confirmations keep their effect with `NULL` references, while their archivals, reactivations, merges, blocks, and revisions show `Deleted User` through the tombstone. Proposal 5's transfer of a reserved hash is the reassignment request of 0019. A merge (0020) moves associations with their confirmations and open reports to the survivor; blocks are per hash and stay in effect. Restoring an earlier revision (0020) never revives a removed match and never lifts a block.
