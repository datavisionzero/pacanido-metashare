# 0021 Community content reports and restrictions

**Status** — Accepted, with proposed product decisions at the end

**Date** — 2026-12-15

## Context

The vision describes [community content reports](../../Vision.md#community-content-reports). Acceptance case M3-15 illustrates them, and the report sentences of M3-12 (restoration), M3-16 (reactivation), and M2-06 (roles) depend on them. Records are jsonb documents with derived index tables ([0002](0002-record-documents-and-index-tables.md)), publication passes one evaluator ([0009](0009-catalog-contribution-and-source-api-details.md), [0012](0012-multi-record-contributions.md)), image uses carry their own visibility ([0017](0017-image-storage-and-artwork.md)), and restoration and merging offer the seams `IRevisionRestorationCheck` and `IRecordMergeHandler` ([0020](0020-history-restoration-and-merges.md)). Member deletion runs `IMemberLifecycleHandler` ([0013](0013-account-security-roles-suspension-and-deletion.md)), and notifications use `INotifier` ([0014](0014-review-policy-timers-retention-and-notifications.md)).

## Decision

### Schema (migration `202612151400_content_reports.sql`)

- `content_reports`: one row per report. It holds the reporter (nullable after account deletion), the subject kind (`record`, `field`, `image`, `profile`), and a `subject_key` (`record:{id}`, `field:{id}:{field}`, `image:{useId}`, `profile:{memberId}`). The server identifies the item precisely: record ID and the revision the member saw, field name, image use ID, or member ID. It also holds the explanation (1–2,000 characters) and the status (`open`, `dismissed`, `hidden`, `closed` with `closed_reason` `subject_deleted`, `member_deleted`, or `record_merged`), the decision, and the times. A partial unique index allows one open report per reporter and subject.
- `content_decisions`: one row per decision. It holds the subject, the outcome (`dismissed`, `hidden`), the reason, the reviewer, the time, the record revision at decision time, and the reversal (who, when, why).
- `content_restrictions`: the active parts of a hidden decision. Scopes:
  - `record` withholds a whole record.
  - `field` holds the SHA-256 digests of the hidden values (`value_digests`).
  - `image` records whether this decision set `image_uses.hidden_at` (`hid_image`).
  - `profile` holds the digest of the hidden display name.
  A part is lifted by setting `lifted_at` and `lifted_by`.
- All three tables are in `BackupTables.Included`. The restore comparison in `M3BackupRestoreTests` covers real rows. The M2-07 schema test classifies every member column:
  - `reporter_id` is cleared at deletion.
  - The reported member, reviewer, reverser, and lifter columns keep the tombstone, shown as **Deleted User**.

### Value-based field restrictions

A hidden field is stored as digests of the hidden values, not as a field path. Each value is canonical JSON with sorted keys. A collection stores one digest per item; a scalar stores one digest. All name fields of a record (primary name and alternatives) share their digests. A hidden title therefore stays hidden when an edit moves it into the alternative names, and the reverse.

The digests come from the values at the revisions the reporters saw, read from the retained revisions. When none of those revisions keeps its detail, the current value is used. A publication that changed the field after the report therefore neither keeps the reported content visible nor gets its new, unreported value hidden. A report of a whole record can name `fields` in the decision to hide only those; without `fields`, the whole record is withheld.

**Withheld records.** A record is withheld when a `record` restriction is active, or when a restriction hides its label: the primary name or title, which the vision calls the required identifier. Members do not get a withheld record anywhere:

- Single reads and history return 404.
- Lists, counts, search, link search, and duplicate checks leave it out.
- The Metadata Source API leaves it out of browsing, search, and lookup.
- Links to it disappear from the documents of other records, which stay usable.
- A proposal cannot add a new link to it; the error is `unknown_reference`, the same as for a record that does not exist.

### Read-time filter, not a new revision

Hidden content stays in the stored document and is removed on every read for members. Hiding a cover therefore does not write a new revision; the published metadata loses the cover reference on read. Reasons:

- A restriction is a moderation state that can be reversed. A new revision would attribute an edit to the reviewer and would need yet another revision to reverse.
- The hidden value would still sit in every retained revision, so restoration would need the check anyway.
- Several records can share a hidden image use or value, and they change together with one decision.
- Imported libraries (pacanido) cannot be forced to delete what they already copied. They need a change signal either way.

**Interface for M4.** The Contribution API's change feed and library sync must treat `content_decisions.decided_at` and `reversed_at` (with the restriction's `record_id`) as changes of the affected records. Imported libraries then fetch the filtered document again. All member reads go through the shared services below, so the Contribution API inherits the filter when it calls them.

### Where the filter runs

Each cached snapshot (`RestrictionSnapshot`, per request, through `ContentRestrictions.CurrentAsync`) holds:
- the withheld record IDs;
- the digests per record;
- the hidden name keys.

Publication paths read a fresh one inside their transaction (`FreshAsync`). Restrictions are few, so the withheld IDs and hidden name keys reach SQL as array parameters, and paging and totals stay exact.

| Read path | Enforcement |
|---|---|
| Home (`/api/web/home`) | Counts, version counts, and recent videos exclude withheld records |
| Catalog lists and search (`/api/web/catalog/{collection}`) | `CatalogQueries` excludes withheld records and hidden name keys in SQL; documents are filtered |
| Single record (`/api/web/records/{id}`) | 404 for withheld records; `PublishedContent.FilterAsync` removes hidden values, links to withheld records, and hidden image uses |
| Link search (`/api/web/records/search`) | Filters documents; context names only from visible records |
| History (`/api/web/records/{id}/history`) | 404 for withheld records except for Moderators and Administrators; revision documents and comparisons were already reviewer-only (0020) |
| Archived record by ID for contributors | 404 when withheld; filtered document |
| Drafts, previews, submissions (author views) | `Redactor` filters proposal documents, comparisons, and titles of withheld records; `ProposalEvaluator` redacts every comparison and merge conflict and hides withheld records and hidden names from duplicate checks |
| Images (`/api/web/images/{id}`, `/thumbnail`) | Hidden uses return 404 except for reviewers; a use held only by withheld records follows the record |
| Metadata Source API (`/api/v1/catalog`, `/search`, `/lookup`, `/lookup/batch`) | Withheld videos and records are left out; sidecar documents filtered |

Authorized reviewers inspect the unfiltered material in the content review endpoints below. `M3ContentRestrictionSweepTests` enumerates every GET route of the running server. For members without review rights, it scans each response and the Metadata Source API for one hidden field value, one hidden record title, and one hidden image use. A new GET route with parameters fails the test until it is added to the sweep's parameter table. A Contribution API route fails the test until it is scanned.

### Proposals, restoration, reactivation, and merge

- **Preservation.** The rule is: anything sent to a contributor is filtered, and anything received is preserved. A contributor edits the filtered document. `RestrictedContent.Preserve` puts the hidden values and links back at their original positions before validation. A hidden scalar returns only when the proposal leaves the field empty, so a new value replaces the hidden one.
- **No reintroduction.** A proposal that adds a hidden value the current record does not hold gets `content_restricted` on the field. This applies to edits and reactivations, in drafts, previews, revisions, and approval. Approval rechecks with a fresh snapshot after its row locks. Image uses keep the image strand's rule: a hidden use cannot be referenced anew (`image_hidden`).
- **Restoration.** `ContentRestorationCheck` (`IRevisionRestorationCheck`) blocks a revision that holds hidden content (`content_hidden`, per field) or a hidden record (`record_hidden`). The image strand's check blocks hidden uses (`image_hidden`).
- **Reactivation** uses the same evaluator, so restrictions stay. They are attached to the record, not to its state.
- **Merge.** `ContentMergeHandler` moves active restrictions of the retired record to the survivor inside the merge transaction. It rewrites open record and field reports to the survivor's key and closes a reporter's duplicate as `record_merged`. Hidden values that the merge carried into the survivor stay hidden there.

### Reports and decisions

- **Report** needs `ReportContent`, which Readers have, and is web-only like every review action.
  - The record must be published and visible to the member.
  - A field must be restrictable and visible. Artwork is reported as an image use.
  - The image use must be one the member may view and not a profile picture. Profile pictures are reported with the profile.
  - The member must exist and not be the reporter (`own_profile`).
  - Anything the member cannot see is `404 subject_not_found`.
  - Repeating a report updates the open one (`200`, `outcome: updated`).
  - A member files at most 20 new reports per hour (`429 too_many_reports` with `Retry-After`). They are counted under the member row lock, like other per-member limits.
  - The first open report of a subject notifies the handlers once: Moderators and Administrators (`content_report_received`) for catalog content, Administrators alone (`profile_report_received`) for profiles.
- **Routing.** Catalog subjects are decided in the review area (`ReviewSubmissions`). Profile subjects are decided in administration (`ManageMembers`), and a Moderator gets 403 on every profile route, including the catalog routes with a profile key.
- **Decision.** One decision closes every open report of the subject: `dismiss` or `hide` with a reason.
  - Competing decisions serialize on `pg_advisory_xact_lock(2101, hashtext(subject_key))`. The open reports are rechecked `FOR UPDATE`, and the loser gets `409 no_open_reports`.
  - A hide of record content locks the record row `FOR UPDATE`, like publication does. A publication that would reintroduce the value either commits first and is hidden with the rest, or runs its checks after the restriction exists and is refused.
  - A hide of an image use sets `image_uses.hidden_at` through the same path as the image moderation endpoint (audit `image.hidden`).
  - A profile hide stores the display name digest and hides the current picture use. It changes neither role nor sign-in status. The member cannot set the hidden display name again (`content_restricted`).
  - Each reporter is notified once about their own report (`content_report_decided`) and sees the outcome and reason in **My reports**.
  - Audit entries: `content.hidden`, `content.reports_dismissed`, `content.restriction_reversed`.
- **Reversal.** Only a hidden decision can be reversed (`409 not_reversible`), and only once (`409 already_reversed`). It lifts every part. It reveals an image use only if this decision hid it and no other active restriction holds it (audit `image.revealed`). A dismissed subject can be reported again as a new report.

### Member lifecycle

Deleting a reporter keeps their reports anonymously, shown as **Deleted User**. Open reports about a deleted member's profile close as `member_deleted`, and each reporter receives `content_report_closed`. The profile digests are cleared, and the review notices about that profile are deleted. A role change, including a demotion to Reader, leaves reports and decisions unchanged.

### Endpoints

| Endpoint | Who | Result |
|---|---|---|
| `POST /api/web/content-reports` | Signed-in members | `{ kind, recordId?, field?, imageId?, username?, explanation }`; returns `201` created or `200` updated with `{ id, outcome, subjectKey }` |
| `GET /api/web/content-reports` | Signed-in members | The member's own reports with status, outcome, and reason |
| `GET /api/web/content-reports/{id}` | Signed-in members | One own report |
| `GET /api/web/review/content-reports` | Moderators, Administrators | Catalog subjects with open reports: kind, record, field, image, count, first and last report |
| `GET /api/web/review/content-reports/{subjectKey}` | Moderators, Administrators | Unfiltered material (current and reported values), the reports, and earlier decisions |
| `POST /api/web/review/content-reports/{subjectKey}/decide` | Moderators, Administrators | `{ decision: dismiss\|hide, reason, fields? }`; returns the decision |
| `GET /api/web/review/content-decisions?recordId=&activeOnly=` | Moderators, Administrators | Catalog decisions with restrictions and reversals |
| `POST /api/web/review/content-decisions/{id}/reverse` | Moderators, Administrators | `{ reason }`; returns the reversed decision |
| `GET /api/web/review/content/records/{recordId}` | Moderators, Administrators | Unfiltered record with hidden fields, hidden image IDs, and decisions |
| `GET /api/web/admin/profile-reports` | Administrators | Profile subjects with open reports |
| `GET /api/web/admin/profile-reports/{subjectKey}` | Administrators | Display name, picture, reports, decisions |
| `POST /api/web/admin/profile-reports/{subjectKey}/decide` | Administrators | As above |
| `GET /api/web/admin/profile-decisions?username=&activeOnly=` | Administrators | Profile decisions |
| `POST /api/web/admin/profile-decisions/{id}/reverse` | Administrators | Reverses a profile restriction |

The web screens (Report dialog, My reports, review queue, administration queue) belong to the web strand. The services hold every rule, so the Contribution API can reuse them.

## Proposed product decisions

1. **A field report hides every value of the field at the reported revision.** Example: a report on a video's alternative titles `["Night ferry", "Slur"]` hides both titles. The decision cannot pick single items. *Assumption:* field-level granularity, as the vision names "an individual field". The reviewer can correct the record afterwards. *Recommendation:* add item selection to the decision when the review screen is built.
2. **A hidden scalar cannot be emptied by an edit.** Example: a contributor removes a hidden description from the filtered document. The hidden value comes back on publication, because the contributor never saw it. Only a new value or a Moderator replaces it. *Assumption:* preservation protects against edits that could not see the content. *Recommendation:* keep.
3. **Reintroduction is checked per record.** Example: the hidden description of video A can be typed into a new video B. *Assumption:* a restriction concerns content in its place. Text reused elsewhere is a new report. *Recommendation:* keep. Share-wide blocklists are outside the release.
4. **Updating an open report moves its revision to the latest.** Example: a member reports a description, the field changes, and the member updates the explanation. The decision then hides the newer value. *Assumption:* the update means the member reports what they see now. *Recommendation:* keep.
5. **A reversal does not notify the reporters.** *Assumption:* the reporters already heard the outcome, and a reversal is an internal correction that reviewers can see. *Recommendation:* keep.
6. **The hidden display name is enforced where display names are shown.** Today that is the member's own account and administration. Member-facing profile pages arrive with M5, and they must use `ProfileRestrictions.VisibleDisplayNameAsync`. A re-upload of the same picture bytes as a new use is not blocked. *Assumption:* uses are moderated individually, as in 0017. *Recommendation:* M5 applies the helper. A repeated abusive upload becomes a new report.
7. **Duplicate checks never name withheld records, even to reviewers in the submission preview.** Reviewers find them through the content review. *Recommendation:* keep.
8. **The rate limit is fixed at 20 new reports per member per hour.** Updates do not count. *Recommendation:* keep fixed until an Administrator setting is needed.
