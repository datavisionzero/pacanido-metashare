# 0012 Multi-record contributions, merges, locks, duplicates, and limits

**Status** — Accepted

**Date** — 2026-12-14

## Context

M2 extends the M1 single-record workflow to [related records in one proposal](../../Vision.md#contributing-and-reviewing), three-way merges for drafts and outdated edits, locks across revisions, duplicate checks, and limits on unpublished work. Record [0002](0002-record-documents-and-index-tables.md) keeps documents in `jsonb` with derived index tables, and [0009](0009-catalog-contribution-and-source-api-details.md) fixed preview tokens and the lock order.

## Decision

**Field names.** Documents use the pacanido sidecar names where they exist: `sourceId`, `sourceUrl`, `ownerPersonId`, `parentId`, and credits as `{personId, role}` with the roles `Actor` and `Director`. Metashare adds `alternativeTitles`, `alternativeNames` (at most 50, unique ignoring case together with the primary name), `studioIds`, `categoryIds`, `genreIds`, and `tagIds`. Credits are stored Actor first, then Director, keeping the order within each role. `RecordFields` describes every field once, and validation, links, merges, and comparison derive from it.

**References.** A reference is a published record ID or the temporary reference of an item in the same proposal. `ReferenceRules` in Core checks the final set in one place (`unknown_reference`, `wrong_type`, `self_link`, `unavailable_reference`), and `CheckTarget` is the hook where M3 adds archived and retired targets. Publication generates IDs, rewrites references with `RecordLinks.Rewrite`, and returns the mapping. Linking a record neither locks it nor counts as changing it.

**Index rows.** Publication deletes and rewrites `record_names` (primary name at position 0, alternatives after it, unique scope only at position 0) and `record_links` (kind per field, `credit:Actor` or `credit:Director` with a position per role) in the publication transaction. Category names are unique per parent (`category:` plus the parent ID).

**Merges.** `RecordMerge` is a schema-driven three-way merge in Core. Scalars merge by field, collections by item key with optional group ordering, and selections, such as a cover choice, as single choices among the merged items. Conflicts are `both_changed`, `removed_and_changed`, `order`, `selection`, and `base_unavailable`. Resolutions choose `current`, `draft`, or a `correction` that must keep the item key. An OSHash cannot be moved to another version by a correction. The same engine merges a draft with the catalog (base from the draft's comparison data or the stored revision, otherwise unavailable so every difference needs a decision) and two tabs of one draft (`ProposalMerge`, keyed by reference).

**Draft comparison data.** `drafts.bases` keeps per edited record the base revision and the base values of only the fields the draft changes, updated on every save. Record revisions stay the full fallback, so a later retention policy can drop old revisions without losing safe merges of recent drafts.

**Preview tokens.** The digest now covers the outcome, comparison, conflicts, the author's view of duplicates, and the normalized items including each edit's current base revision. Any intervening publication of an edited record therefore invalidates the token. Revision tokens use the same scheme bound to the submission and its current revision.

**Locks.** `RecordLockService` is the single place that locks record rows (`FOR UPDATE`, ID order), sets exactly the needed locks for a submission or revision (all or nothing, 409 `records_locked` with the blocked record IDs and nothing about the holder), and releases them. Lock order is member row, submission row, record rows.

**Member re-check.** `MemberWriteGuard` locks the acting member `FOR NO KEY UPDATE` inside every catalog write transaction, checks the account status and the current role's permissions, and runs every `IMemberWriteCheck`. It returns the actor with the locked role, so the direct-publication outcome is computed from the locked member row and the settings read in the same transaction (`LockedSettings`, `FOR SHARE`).

**Closing a submission.** `SubmissionCloser.CloseAsync` is the single internal operation for `withdrawn`, `rejected`, and `closed`. It releases locks and name claims and cancels pending scheduled actions whose kind starts with `submission.` and whose subject is the submission ID. Later features schedule their timers under that prefix. Approval uses the same release. `closed_reason` names why a submission closed without a decision.

**Duplicates.** `NameMatching` compares primary and alternative names on both sides: exact, normalized (case, spacing, accents, and the umlaut spellings ae, oe, ue), or similar (Damerau distance 0 up to 4 characters, 1 up to 8, else 2, on both the folded and the plain key). `match_key` columns with trigram indexes preselect candidates in SQL. A published match needs an explanation of at most 2,000 characters. A match with another member's pending submission is reported as the kind `pending_submission` and the next step `retry_after_review` only, and never blocks: two pending proposals with the same unique name are both allowed, and the unique index decides at publication with `name_taken`. An exact unique conflict with a published record blocks without also asking for an explanation. Flags and explanations are stored with each revision, reviewers additionally see the matching submission ID, and the submission carries `has_potential_duplicates`. `submission_names` holds the names an open submission introduces.

**Versions in proposals.** The first published match wins. An identical live association on the same video is reused (`already_live`). A hash live on another video is an error in the preview, and when it goes live elsewhere while the proposal waits, approval fails with 409 `hash_conflict` and the submission stays open.

**Size limit.** Publication measures the complete sidecar-shaped document (`SourceDocuments.CompleteVideo`) of every written video and of every video linked to a changed shared record, directly or through a studio owner or category parent, against the 2 MiB single-match limit. A violation is 422 `document_too_large` naming the video and, when it is in the proposal, its reference. The source API projections do not yet include linked records; wiring `CompleteVideo` into lookups is left to the source API work.

**Limits.** Open submissions per member default to 20 (setting `contributions.max_open_submissions`, at least 1, read at submission so a lowered limit affects only new submissions), 100 records per submission, 50 drafts, and a 1 GB budget for unpublished images with an accounting hook (`UnpublishedImageUsage`) that artwork fills in M3. Refusals are 409 `limit_reached` with `limit`, `maximum`, and `usage` and a message naming the remedy. Direct publications, links, and standalone hashes do not count.

## Consequences

Every entry point, including the future Contribution API, calls the same services, so the rules above hold for both. Review features that add timers must use the `submission.` kind prefix to be cancelled on close. M3 adds archived and retired targets in `ReferenceRules.CheckTarget` and the unavailable-reference cases. Changing a field name later needs a document migration, because documents store the names directly.
