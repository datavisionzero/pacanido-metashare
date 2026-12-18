# 0032 Conflicting OSHash claims and the history of hash decisions

**Status** — Accepted, with proposed product decisions at the end. The maintainer accepted the open items for 0.1.0-rc.1 on 2026-12-17, see [0033](0033-maintainer-decisions-for-the-first-release-candidate.md).

**Date** — 2026-12-16

**Draft 2 follow-up.** [0044](0044-editor-integration.md) adds separate validation routes that never flag claims. The existing preview routes and the web workflow retain their behavior.

**[0045 follow-up](0045-match-observations.md).** A conflicting claim also withdraws the claimant’s own evidence and suppresses future automatic observations.

**[0048 follow-up](0048-contribution-api-before-1-0-0.md).** Draft 3 removes the Contribution API previews, so only its writes make a claim. The web preview keeps its behavior.

## Context

The vision's [videos and file versions](../../Vision.md#videos-and-file-versions) section says: "If the member explicitly claims the hash for a different video or version, Metashare flags the conflict for reviewers and preserves the published match." It also says: "The history records each decision, including who lifted a block and when."

The M6-09 reconciliation found both partly built:

- **Claims.** Adding a file whose OSHash belonged to another video was refused with 409 `hash_conflict`, in the web app and the Contribution API. Nothing reached Review, the response did not name the video, and the add-version dialog offered no way to report the match.
- **History.** Decisions were stored in their rows (`hash_reports.decided_*`, `hash_associations.ended_*`, `hash_blocks.lifted_*`). No reviewer screen showed who dismissed, removed, reassigned, or blocked a match, or why. The Hash blocks page showed lifted blocks only.

Decision records [0016](0016-hash-moderation-and-archival-primitive.md) (hash moderation) and [0022](0022-contribution-api-contract.md) (Contribution API receipts) set the ground.

## Decision

### A claim is the member's open report with kind `claim`

`hash_reports` gains `kind` (`report` or `claim`). A claim has no explanation (a check ties `explanation IS NOT NULL` to `kind = 'report'`). Its `suggested_video_id` is the video the member tried to add the file to.

When `VersionService` finds the hash live on another published video, `ConflictClaims.FlagAsync` upserts the claim under the existing unique index on open reports per member and association. It commits it, and only then throws the conflict. So the claim stays while the addition is refused. The rules:

- **Repeating the claim** updates the member's open claim. It never adds a second row.
- **A report replaces the claim.** A later report by the same member on that match turns the row into a report with the member's explanation.
- **A claim never overwrites a report.** If the member already has an open report on the match, the claim keeps that report's explanation and only fills an empty suggestion.
- **The first open report or claim of a match** notifies Moderators and Administrators once, by association ID only, as reports always did.
- **Claims are reviewed with reports.** They appear in the same queue entry (`openClaims` beside `openReports`) and on the decision screen as "Conflicting claim". One decision resolves both, closes them as obsolete when the match ends another way, and notifies every claimant like a reporter.
- **Claimants follow their claim** under their own match reports, in the web app and through `GET /match-reports` (`kind: claim`).

**Alternatives considered:**

- A separate `hash_conflict_claims` table. It would have duplicated the queue grouping, the decision, obsolete closure, member deletion, merge redirection, notices, and the member's own list.
- Refusing without a trace. That is the earlier behaviour, and the vision rules it out.

### What the member learns

The 409 `hash_conflict` carries `details.reportId` (the flagged claim), `details.videoId` and `details.versionId` (the match that holds the hash), and `details.nextStep: report_match`. A video that a content report withheld from members is not named; `details` then carries only `reportId`.

The add-version dialog shows "This OSHash belongs to another video", links the holding video, and offers **Report the match**. That opens the report dialog for the holding version, with the video the member was adding to as the suggested correct video. A link leads to the claim among the member's reports.

### The Contribution API keeps the claim with its receipt

The Contribution API runs every write in one transaction with its idempotency receipt, and a failure rolls everything back (0022). For this refusal the endpoint returns the 409 as the operation's outcome instead of throwing, so the claim commits with a receipt.

- **The receipt** holds identifiers only: the claim, the video, and the version, never the hash. The receipt status check now allows 409 as well as 2xx.
- **A retry** with the same operation ID replays the same body with `Idempotency-Replayed: true`. It never adds a second claim.

Every other refusal still leaves no receipt. The contract (still `1.0.0-draft.1`), the guide, the error table, the `MatchReport` schema (`kind`, optional `explanation`), and the worked example `07-matches.json` describe the claim. The changes are listed in the guide's release notes.

### A proposal in the record editor claims the same way

Vision 296 does not tell the two paths apart, so a new video, an edit, or a revision that carries another published video's OSHash is the same explicit claim as **Add file version** (settled 2026-12-16, see proposed decision 1). `ProposalEvaluator` records the live association behind each `hash_conflict` issue, internally only. The member's entry points then flag the claim with the rules above: one row per member and match, the edited video as the suggestion (none for a new video), the first open report or claim notifies reviewers once, and a withheld holder is not named.

- **Preview** (web drafts, proposals, and revisions; the Contribution API's `previewProposal`, `previewDraft`, and `previewRevision`). The claim is flagged in its own transaction after the hash lock, and each association is checked again: one that ended, or whose video was archived meanwhile, is no claim. The `hash_conflict` issue carries `claim` (`reportId`, and `videoId`, `versionId`, `nextStep: report_match` unless the holder is withheld) and the claim's wording. Previewing again updates the same claim. Previews take no operation ID; the upsert is what makes them repeatable.
- **Submission and revision.** `ThrowIfInvalid` raises `ProposalHashConflictException`, which carries the conflicting issues. The submission's transaction rolls back first, so nothing else of it stays (a submitted web draft, for example, is kept). The claims are then flagged in a new transaction, or in a savepoint of the Contribution API's operation, and the refusal is 409 `hash_conflict` with the first claim's fields, `refs`, and `claims` (one per conflicting version). The API returns that 409 as the operation's outcome, so the claims commit with its receipt (identifiers and field paths only), and a retry replays the same body without a second claim. In the web app a submission needs a current preview, so this path is reached when the hash went live elsewhere after the preview.
- **The editor** shows the same notice as the add-version dialog: the holding video, **Report the match** (with the edited video suggested when it is published), and **Follow your claim**.

Restoring an old revision and other proposals a feature builds rather than a member types keep the earlier refusal without a claim.

### The history of hash decisions is read from the decision rows

Moderators and Administrators open **Review → Hash history** (`GET /api/web/review/hash-history`). Each match's decision screen also shows **History of this OSHash** (`GET /api/web/review/match-reports/{associationId}/history`). Both routes check the reviewer role first. They name a match by association ID, so an OSHash never enters a path, a query string, or a cache key. The history is paged in PostgreSQL (`page`, `pageSize` up to 100, and `kind` in the query string; added 2026-12-16). A text filter can hold an OSHash, so it travels in the body of `POST /api/web/review/hash-history/search`, which checks the reviewer role first as well. It matches the OSHash, the decision, the videos, the reviewer, and the reason. The page keeps the typed text in memory and numbers each filter it sends, so the text never enters the address, the router state, or the client's cache key.

Every entry states the decision, when it was taken, who took it, the reason, the OSHash, the video and version, and how many reports and claims it closed. `HashDecisionHistory` reads it from the rows the decisions already write, with no new table:

| Entry | Source |
| --- | --- |
| `dismissed` | Dismissed `hash_reports`, grouped by association, decision time, reviewer, and reason. |
| `removed`, `reassigned`, `blocked` | Ended `hash_associations` (`ended_kind`, `ended_at`, `ended_by`, `ended_reason`). These rows come from a decision on reports, the cleanup after misuse, a direct removal, or an approved edit that removed a version. |
| `released` | An association that archive retention ended, with no reviewer. |
| `block_lifted` | `hash_blocks.lifted_*`. |

A Block decision ends the association and creates the block in one step, so it is listed once. A block without an association is listed from `hash_blocks`. A reassignment names the video that received the OSHash: the next association of the same hash. The history of one match is the history of its OSHash, so a later reassignment and a lifted block appear beside the original decision.

The list is newest first, one union of these sources ordered and cut into pages in PostgreSQL, with no cap (migration `202612153501_hash_history_paging.sql` indexes ended associations and lifted blocks). A former member is shown as "A former member". Where no reason was written, such as a version removed through an approved edit, the reason is absent.

**Alternative considered:** a separate append-only `hash_decisions` table written by every decision path. It would have had to be backfilled from the same rows and kept consistent across five write paths. The existing rows already hold every field the vision asks for.

## Consequences

- Review sees every explicit claim of a published hash without new tables or screens beyond a label. Reporting and claiming share one row per member and match, so a member cannot inflate the count by doing both.
- `explanation` is nullable now. Code that reads it must handle claims; the server views and the web types mark it optional.
- The history needs no new table and covers decisions taken before this change. It is paged with no cap.
- A share that wants to treat claims differently from reports later (for example a separate queue) can filter on `kind` without a migration.

## Proposed product decisions

1. **A proposal that carries another video's OSHash.** *Settled 2026-12-16 by following the Vision:* vision 296 does not distinguish the editor from the standalone addition, so the proposal flags the claim at preview and submission, names the holding video with the same wording and the same withheld-video rule, and keeps the claim with the Contribution API's receipt. See [A proposal in the record editor claims the same way](#a-proposal-in-the-record-editor-claims-the-same-way). The earlier assumption that a preview leaves no trace no longer holds for this one record: a preview writes the member's claim and nothing else.
2. **A claim on a hidden video is flagged, but the video is not named.** Example: video A was withheld after a content report, and Cleo adds A's hash to video B. Cleo is told that the hash belongs to another video and can follow the claim. She cannot report A, because members cannot report a withheld match ([0021](0021-content-reports-and-restrictions.md)). *Recommendation:* keep, so a withheld video stays undisclosed.
