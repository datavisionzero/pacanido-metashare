# 0019 Archival requests, reactivation, archive retention, and direct moderation

**Status** — Accepted. The open product questions at the end are Proposed. The maintainer accepted the open items for 0.1.0-rc.1 on 2026-12-17, see [0033](0033-maintainer-decisions-for-the-first-release-candidate.md).

**Date** — 2026-12-15

## Context

[Decision record 0016](0016-hash-moderation-and-archival-primitive.md) added `ArchiveService`, `record_archivals`, the automatic archival after a video loses its last valid version, and reserved hashes. M3 still needs the rest of [catalog archival and reactivation](../../Vision.md#catalog-archival-and-reactivation):
- manual archival by Moderators and Administrators, and **Request archival** for Contributors;
- reactivation, also together with new records and edits in one proposal;
- moving a reserved OSHash off an archived video;
- archive retention with permanent deletion;
- the [direct moderation actions](../../Vision.md#contributing-and-reviewing) of a share with one Administrator and no Moderator.

Cases M3-09, M3-10, M3-11, and M3-18 illustrate them. The web screens arrive later and the Contribution API arrives in M4, so all rules live in shared services in `Features/Archive` and the web endpoints are thin. External ID claims (decision record 0015), stored images, and duplicate merges are built by other strands.

## Decision

### Requests are submissions

An archival request, a reactivation, and a request to reassign a reserved hash are proposal items with the new actions `archive`, `reactivate`, and `reassign`, so they are stored as ordinary submissions:
- **Archive** names a record and carries an explanation. It has no document, base revision, or versions.
- **Reassign** names the published video that should receive the hash. It carries exactly one version (`oshash`, optional `label`) and an explanation.
- **Reactivate** names an archived record and a base revision. It behaves like an edit: it may change the document, add versions, and appear next to new records and edits in one proposal. An empty document takes the archived document unchanged.

The queue, the open-submission limit (it counts pending submissions), withdrawal, revision, notifications, closing, retention of closed work, and the review screens apply unchanged. A sibling entity would have duplicated all of them. Archive and reassign items must each stand alone in their proposal (`request_not_alone`), so a decision on them never mixes with catalog edits.

`ReviewActionKinds.ForItems` derives the action kinds from the items: `archival`, `reassignment`, and `reactivation` plus `catalog_edit`. These kinds are always manual. A Trusted Contributor's request, and a Moderator's or Administrator's own, waits for a decision by another reviewer. Automatic approval never applies. `ContributionService` recomputes the final route on every submission and revision. `ReviewService.ApproveLockedAsync` also refuses a non-manual approval of such a submission (`manual_decision_required`), so a timer that slipped through cannot publish it.

### Claims, locks, and competing decisions

- **Reactivation** takes the record lock like an edit. Other edits of the record wait as usual. An open reactivation request is visible to contributors as `reactivationOpen` without revealing its author.
- **Archive and reassign requests take no record lock.** The record stays published and editable until approval. Instead, a new table `request_claims` (submission, kind, record, hash) has partial unique indexes: one open archival request per record and one open reassignment request per hash. The evaluator reports an existing claim as a field error (`archival_request_open`, `reassignment_request_open`, 422). A concurrent insert that loses the index race gets the same codes as 409. `SubmissionCloser.ReleaseAsync` deletes claims together with record locks, so every way a submission ends releases them.
- **Archival closes what it makes obsolete.** It closes the other open edits of the record (reason `archival`, as in 0016) and every open archival request for it. Ending a reservation (removal, transfer, reactivation, or deletion) closes the open reassignment requests for those hashes (reason `request_obsolete`). Claim holders are locked with `FOR UPDATE SKIP LOCKED`. A request that is busy at that moment is found obsolete by its own decision: publication throws `request_obsolete`, and `ReviewService.ApproveAsync` rolls back to a savepoint, closes the submission as obsolete, notifies the author, commits, and returns 409. Waiting for the claim holder instead could deadlock against the approval lock order.
- **Links and archival serialize.** Publication now locks link targets `FOR SHARE` in one global ID order, with the edited rows `FOR UPDATE` (`RecordLockService.LockRowsAsync`). Archival takes the record row `FOR UPDATE`. An approval that links a record and an archival of that record therefore cannot both commit. The archival rechecks incoming published links after its lock (`record_referenced`, 409), and the approval rechecks that every link target is published (`archived_reference`).
- `OpenSubmissionRecheck.AfterArchivalAsync` flags pending submissions that mention the newly archived record, as the vision's [conflicts discovered during review](../../Vision.md#contributing-and-reviewing) require.

### Archival rules

- **Only videos may have incoming links.** Any other record type with a published record linking to it cannot be archived. Links from archived records do not count, so a studio whose videos are all archived can be archived while its owner stays published.
- **Links to archived records** are reported as `archived_reference` with a hint to include the record for reactivation. A reactivated record in the same proposal counts as published for the other items. The issue carries `target`: the archived record's `recordId`, `type`, and `name` (the primary name, which Contributors may already open by ID through the duplicate check), and `reactivationAvailable`. When a reactivation cannot be requested, `reactivationUnavailable` says why: `reactivation_open` while another submission holds the record's lock, or `archive_expired` once its retention passed. Only videos are archived after losing their last version, and no record type links to a video, so a target never needs a new OSHash. The same `target` appears on preview errors, on review issues of flagged pending submissions, and in `details.archivedReferences` (a list of `{ref, field, target}`) of the 422 a submission, revision, or approval gets when the target was archived after the preview.
- **Duplicate checks include archived records.** A match has kind `archived_record` and next step `request_reactivation`. For videos it says whether reactivation needs a new OSHash (`requiresOshash`). An archived match needs an explanation like a published one. A unique name held by an archived record gives `name_taken` with a message suggesting reactivation.
- **Reactivation rechecks the current rules.** The document is validated again, links must resolve, new versions must be valid and unblocked, and the version limit applies. A video archived after losing its last valid version needs at least one new valid hash (`oshash_required`). On approval, unchanged reservations become visible again with their confirmations. `record_archivals` records the end (`end_kind` `reactivated`, `ended_by`, `end_reason`, `ended_submission_id`).

### Archival preview

`GET /api/web/records/{recordId}/archival-preview` (`ArchivalPreviewQueries`) tells what archiving a published record would do now. It needs `ContributeChanges`, so Readers get 403. Everyone gets the record's `recordId`, `type`, `title`, `blocked`, and `blockingLinkCount` (published records linking a non-video record; a video is never blocked by links). Contributors get nothing more, so they learn nothing about other members' pending work. Moderators and Administrators also get:
- `blockingRecords`: at most 50 linking published records with ID, type, and name;
- `closingSubmissionCount` and `closingSubmissions`: the pending submissions archival would close, each with `submissionId`, `kind` (`edit` for a holder of the record's lock, `archival_request`, or `reassignment_request` for a request to move a reserved hash to this video), `author`, and `submittedAt`;
- `reservedHashes` for a video: each live version's `versionId`, `oshash`, `label`, and `confirmations`, which stay reserved and invisible to lookups;
- `retentionDays` and `retainUntil`: the deadline the archival would get now (no `retainUntil` when retention is unlimited).

An archived record gets 409 `record_already_archived` for Moderators and 404 for everyone else; other unpublished records get 404. The preview changes nothing. The direct archive action and the approval of an archival request still recheck links and close submissions inside their own transaction, so a link published after the preview still blocks with `record_referenced`.

### Moving a reserved hash

An approved reassignment request or a direct transfer calls `ReservedHashTransfer.MoveLockedAsync`. It takes the two video rows in ID order and then the hash lock, and rechecks inside the transaction that:
- the association is still live;
- its video is still archived (otherwise `hash_not_reserved`, 409);
- the target is a published video;
- the target is within the version limit.

It ends the old association as `reassigned` and creates a version on the target with the same technical details, the optional new label, and zero confirmations. The acting reviewer becomes the supplier with their current role (as in 0016, proposed decision 1). A later reactivation of the archived video brings back only the hashes that are still reserved there. Reviewers see the source of a request on the archive detail page (`reservedVersions[].reassignmentRequested`).

`HashReviewService` keeps its own reassignment for report decisions. Both paths share `AssociationLifecycle` and the version limit. Moving the report decision onto `ReservedHashTransfer` is a later cleanup.

### Archive retention

The share setting `archive.retention_days` (group `archive`, default 0, range 0–36,500) sets the retention:
- **0** keeps archived records without limit.
- **A positive value** fixes `retain_until` on `record_archivals` at archival time, measured from that archival. Changing the setting affects later archivals only, so a deadline that members have seen never moves.

Archival schedules the action `archive.retention_deletion` (subject: the record, subject revision: the archival ID, priority 5). Reactivation cancels it. `ArchiveRetentionHandler` runs in the scheduled-action runner's transaction:
1. **It locks the record row with `SKIP LOCKED`.** The runner already holds the action row, and an approved reactivation holds the record row while it cancels the action. Waiting would deadlock, so a busy record is checked again after a minute.
2. **It checks that the action still applies.** The action is obsolete unless its archival is still current and the record archived.
3. **It defers while a request protects the record.** An open reactivation (it holds the record lock) or an open reassignment request for one of the video's reserved hashes defers deletion. The handler checks again every hour and never moves the deadline.
4. **Otherwise it deletes the record permanently.**

Past the deadline, nobody can start a new reactivation, not even directly (`archive_expired`). A request that was open in time is still decided normally. A deletion after downtime runs once, however late. Two workers never run one action (`SKIP LOCKED` on the action row), and a second run finds the record deleted.

**Permanent deletion** keeps the `records` row as a `deleted` tombstone with an empty document, so the ID is never reused and old references stay valid. It deletes the remaining revisions, names (freeing unique names), and outgoing links. Linked records stay intact. For a video it:
- ends the remaining reservations as `released` (a new `ended_kind`);
- deletes their confirmations;
- clears the technical details of its versions;
- closes their open reports as obsolete.

The hashes can then be submitted again from zero. Hash blocks stay in effect. Matches already moved to other videos keep their confirmations. The archival ends with `end_kind` `deleted`, and the audit log records `archive.record_deleted` from `system`.

### The seam for stored images

The image strand is not merged. `IArchivedRecordReferences.ReleaseAsync(recordId)` is called once per permanent deletion, inside the cleanup transaction, after the record's metadata is gone. The image feature implements it by releasing every image reference the record still holds. A stored file goes only when no other reference remains, after the delay for stored images. The default registration `NoArchivedRecordReferences` does nothing. The image module replaces it with `services.AddScoped<IArchivedRecordReferences, …>()` registered after `ArchiveModule`, or by removing the default. The extended tests use a recording double.

### Direct moderation

`DirectModeration.RunAsync` is the shared mechanism for every direct action of a Moderator or Administrator. It works as follows:
1. It requires the web, `Permission.ModerateCatalog`, and a written reason (at most the reason length of review decisions).
2. It takes the acting member's row lock (`MemberWriteGuard`) in a transaction.
3. It runs the action.
4. It writes an `administration` audit entry with the action (`moderation.*`), subject, reason, and result.
5. It commits.

A refused action writes nothing. The action does its own notifications. The direct actions of this strand are:

| Endpoint | Action |
|---|---|
| `POST /api/web/moderation/records/{id}/archive` `{reason}` | Manual archival (`moderation.record_archived`). Also for videos that never had an OSHash. |
| `POST /api/web/moderation/records/{id}/reactivate` `{reason, baseRevision?, document?, versions?}` | Reactivation through the same publication path as an approved request (`moderation.record_reactivated`). |
| `POST /api/web/moderation/videos/{videoId}/versions/{versionId}/remove` `{reason, expectArchival}` | Removes a file version of a published or archived video, archiving a video that loses its last valid version (`moderation.version_removed`). A wrong `expectArchival` gets `consequence_changed`. |
| `POST /api/web/moderation/associations/{associationId}/transfer` `{reason, targetVideoId, label?}` | Transfers a reserved hash (`moderation.reserved_hash_transferred`). |

These take effect at once whatever `contributions.direct_publication` says. The same Administrator's catalog edits still follow the review policy. The action names `moderation.archived_external_id_corrected` and `moderation.duplicates_merged` are reserved for the external ID and merge strands. They call `DirectModeration.RunAsync` with their own action and get the permission check, reason, and audit entry unchanged.

### Endpoints for members and the archive

| Endpoint | Who | Purpose |
|---|---|---|
| `GET /api/web/archive?type&cause&q&cursor&pageSize` | Moderators, Administrators | Archived records with reason, cause, time, acting member, retention deadline, `expired`, `deletionDeferred`, `requiresOshash`, open reactivation, and open reassignment requests. |
| `GET /api/web/archive/{recordId}` | Moderators, Administrators | The same plus the archived document, the archive history, and the reserved versions with hashes, details, confirmations, reports, and requests. |
| `GET /api/web/archived-records/{recordId}` | Contributors | The permitted details for a duplicate check: type, title, revision, document, `requiresOshash`, `reactivationOpen`. No reason, acting member, or hashes. Only by ID. |
| `POST /api/web/records/{recordId}/archival-requests` `{reason}` | Contributors | **Request archival**: submits a one-item proposal (201 with the submit result). |
| `GET /api/web/records/{recordId}/archival-request` | Contributors | Whether an archival request is open, and its ID when it is the caller's own. |
| `POST /api/web/reassignment-requests` `{oshash, targetVideoId, label?, reason}` | Contributors | Requests to move a reserved hash to a published video. |

`GET /api/web/records/{recordId}/archival-preview` (see "Archival preview") completes the member endpoints. Reactivation requests use the normal drafts and proposals with `action: "reactivate"`. A standalone hash addition that hits a reserved hash now returns `nextStep: "request_reassignment"`.

## Consequences

Uniqueness of requests, competing archivals and approvals, and competing cleanup workers are decided by PostgreSQL indexes and row locks, and every writer rechecks after its locks. The M4 Contribution API can submit the same proposal items and call `ModerationService`, `ArchiveRequestService`, and `ArchiveQueries` with a key actor where the vision allows it. Migration `202612151001` adds `request_claims` and extends `record_archivals` and `hash_associations`. The backup classification must list `request_claims` (catalog data, included).

## Proposed decisions

1. **Direct removal of any version.** The vision lists the removal of a video's last version among direct moderation actions. *Example:* an Administrator removes one of three versions without a report. *Assumption:* the direct endpoint removes any live version with a reason, and archives the video only when it was the last one and `expectArchival` says so. *Recommendation:* keep this, because it is the same decision as a report removal.
2. **A Moderator's own reactivation proposal.** *Example:* a Moderator drafts a reactivation together with a new video. *Assumption:* like every request it needs another reviewer, because the reactivation kind is always manual. The direct reactivation endpoint is the single-record shortcut. *Recommendation:* keep this, so combined proposals get a second look.
3. **Who may see archived records.** *Example:* Carla's new studio matches an archived studio. *Assumption:* Contributors get the permitted details by ID through the duplicate check, without reason, acting member, or hashes. They cannot browse or search the archive. *Recommendation:* keep this until the web strand designs the duplicate dialog.
4. **Deleted records as tombstones.** *Example:* a deleted video's ID appears in an old export. *Assumption:* the `records` row stays with state `deleted` and no metadata, so the ID is never reused and history rows keep their foreign keys. *Recommendation:* keep this. It also preserves archive history entries.
5. **Expiry before cleanup runs.** *Example:* the deadline passed an hour ago and the worker has not yet run. *Assumption:* new reactivations are refused at once (`archive_expired`). Only requests that were open in time can still succeed. *Recommendation:* keep this, so the outcome does not depend on worker timing.
6. **A reactivation submitted while cleanup deletes the record.** *Example:* a request is evaluated just before the deletion commits and takes its lock just after. *Assumption:* the request stays pending until a reviewer opens it. Evaluation then reports that the record no longer exists, and the reviewer rejects it. *Recommendation:* accept this rare case rather than locking every evaluation against cleanup.

## Notes from the M3 integration

The status of this record is unchanged.

- **Merge audit name.** 0020 named the merge's audit entry `record.merged`, while this record reserves `moderation.duplicates_merged` for it. The vision lists merging duplicates among the direct moderation actions an Administrator carries out alone with a recorded reason, so the merge now runs through `DirectModeration.RunAsync` with `moderation.duplicates_merged`. 0020 is corrected in its own notes.
- **Archived corrections.** `moderation.archived_external_id_corrected` is used as reserved. Removing obsolete profile values without setting one is `moderation.archived_profile_values_removed` (see 0015's notes).
- **Retention deletion releases external ID claims** (see 0015's notes).
- **Account changes.** Archival, reactivation, and reassignment requests are submissions, so a suspension keeps them for manual review or closes them like other open work, demotion to Reader closes them, and every closure releases their request claims and locks.
- **Reactivation after the loss of the last version.** Both paths refuse a reactivation without a new hash with `oshash_required` at field `versions` and the text "This video was archived after losing its last valid file version. Add a file version with a new valid OSHash to reactivate it." A hash that is live on another video (`hash_conflict`), reserved for another archived video (`hash_reserved`), or blocked (`hash_blocked`) is refused at `versions[i].oshash` in a preview and as a 409 with that code from the direct action, like any direct publication. Lifting a block changes nothing by itself; the video stays archived until a reactivation with a valid hash.
- **The link trigger.** `zz_record_links_target_live` was checked against reactivation, restoration, merges, retention deletion, and archival. The trigger matches the vision; one service was fixed: a merge rewrote an archived incoming record's links by deleting and reinserting all of them, which the trigger refused when the record also linked a deleted record. It now changes only the links that move. An archived record may keep a link to a deleted record; reactivating it with that link is refused at the field.
- **Content restrictions** (0021's notes). The archival preview answers 404 to members for a withheld record; Moderators keep it. A link to a withheld archived record is `unknown_reference`, never an `archived_reference` with a target. An archived correction may remove a hidden value but gets `content_restricted` when it sets one again.

## Notes from the M3 acceptance follow-up

`M3ArchiveRetentionTests.A_changed_retention_applies_to_later_archivals_and_never_moves_a_deadline_already_fixed` changes the setting from 30 to 10 days, then to 0, then to 5. Each archival keeps the deadline it got, the archive detail shows it unchanged, and each record is deleted at its own deadline. A record archived while the setting was 0 is kept after the setting turns positive again. The test proves the rule above. It does not settle the question below.

### Proposed decisions from the M3 acceptance follow-up

7. **Switching retention to 0 does not stop deletions that are already scheduled.** The vision calls 0 "unlimited" and measures a positive deadline "from the most recent archival". It does not say whether a changed setting moves deadlines that already exist. *Example:* with 30 days set, a moderator archives a studio. Ten days later an Administrator sets retention to 0, expecting the archive to be kept from now on. The studio is still deleted 20 days later. *Assumption:* a deadline that members and moderators have seen never moves, as stated above, and the settings page says the change applies to later archivals. *Recommendation:* keep fixed deadlines when the value is lowered or raised. If maintainers read "0 (unlimited)" as a promise for the whole archive, let a switch to 0 cancel pending deletions. That would be a small change in the settings handler: cancel the pending `archive.retention_deletion` actions and clear `retain_until`.
