# 0022 Contribution API contract 1.0.0-draft.1

**Status** — Accepted for the draft contract, with proposed product decisions at the end. The maintainer accepted the open items for 0.1.0-rc.1 on 2026-12-17, see [0033](0033-maintainer-decisions-for-the-first-release-candidate.md).

**Date** — 2026-12-15

**Draft 2 follow-up.** [0044](0044-editor-integration.md) adds separate validation routes that never flag claims. The existing preview routes and the web workflow retain their behavior.

**[0045 follow-up](0045-match-observations.md).** The optional Confirm action accepts automatic observations independently of manual checks.

**[0048 follow-up](0048-contribution-api-before-1-0-0.md).** Draft 3 removes the preview routes from this API, pages own match reports, corrects five refusals, and links `documentation` to the guide the share serves itself. The web preview keeps its behavior.

## Context

The vision requires the [Contribution API](../../Vision.md#contribution-api-for-external-applications) to be documented before it is implemented, as an OpenAPI 3.1 contract at version 1.0.0-draft.1 under `contributions/v1/`, with permissions per operation, examples, validation errors, revision conflicts, idempotency, and status paging ([plan, M4 task 1](../Implementation-Plan.md#m4-external-applications); case M4-01). M1 to M3 built every rule the API needs as shared services behind the web app's private API: proposals with temporary references and three-way merges ([0012](0012-multi-record-contributions.md)), the review policy and timers ([0014](0014-review-policy-timers-retention-and-notifications.md)), requirements, profiles, and external ID claims ([0015](0015-catalog-rules-external-ids-profiles.md)), matches ([0016](0016-hash-moderation-and-archival-primitive.md)), images ([0017](0017-image-storage-and-artwork.md)), archival requests ([0019](0019-archival-reactivation-retention.md)), and content restrictions ([0021](0021-content-reports-and-restrictions.md)). Keys and their permissions come from [0004](0004-accounts-sessions-and-keys.md). Route `/api/contributions/v1/` is reserved by [0001](0001-solution-layout-and-libraries.md). The contract must let one set of services serve both entry points.

## Decision

### Deliverables

- [`docs/api/contribution-v1.openapi.json`](../api/contribution-v1.openapi.json), the contract. **JSON rather than YAML**: pacanido publishes its source contract as JSON, the fast test parses it with System.Text.Json without a YAML library, and JSON Schema 2020-12 examples paste unchanged. Large repeated examples live in `components/examples`.
- [`docs/api/contribution-v1.md`](../api/contribution-v1.md), the integration guide with everything a schema cannot say, and the error code table.
- [`docs/api/examples/contribution/`](../api/examples/contribution/), eight worked examples as request and response pairs in one JSON shape (`title`, `description`, `exchanges[]` with `operationId`, `request`, `response`).
- `tests/Metashare.Server.Tests/Contracts/ContributionContractTests.cs`, a fast test (see below).

### Resource model

31 operations under seven tags: discovery (`/capabilities`), records to prepare a proposal (`/records`, `/records/{id}`, `/archived-records/{id}`), proposals (`/proposals/preview`, `/proposals`), drafts, own submissions with revisions, withdrawal, reuse, comments, and status changes (`/submission-changes`), images, and matches (`/videos/{id}/versions`, confirmations, reports, own reports). Discovery is `GET /capabilities`, mirroring pacanido's `v1/capabilities` but under its own path, so a source connection and a contribution client never share a discovery document.

**Archival, reactivation, and reassignment requests are proposal items**, as in 0019, not separate endpoints. One submit operation, one result shape, one way to follow them. The web app's convenience endpoints (`archival-requests`, `reassignment-requests`) are thin wrappers over the same items and stay private.

**Previews** are `POST` (they take a body) but are not writes: no operation ID, no effect, a 200 even when invalid. They still pass the write gate of `ApiKeyFilter`, so a read-only acknowledgment refuses them like other unsafe requests. This keeps the existing filter unchanged.

### Proposal shape versus the web API

Reused as is: `items`, `ref` with the record ID syntax for temporary references, `type`, `action` (`create`, `edit`, `reactivate`, `archive`, `reassign`), `baseRevision`, `versions`, `removedVersions`, `versionCorrections`, `explanation`, preview records with `label`, `changes`, `consequence`, issues (`code`, `message`, `ref`, `field`, `holder`, `target`), duplicate flags, the review route, `recordIds`, limits as `limit`/`maximum`/`usage`, comments with `revision` and `target`, and every error code the services already throw.

Changed for the API, because the vision requires that [omitted fields remain unchanged and removals are explicit](../../Vision.md#contribution-api-for-external-applications):

- **`changes` instead of `document` for `edit` and `reactivate`.** The web editor holds the whole record and sends complete documents. An API client may not know every profile field. The API layer turns `changes` into a complete document by applying them to the document at `baseRevision` (absent keeps, `null` clears, a list replaces the list), then calls the same evaluator, which merges with the current record. Fields the client omitted are therefore untouched relative to the base and the current values win. `document` keeps its web meaning for `create`.
- **Revisions and draft updates are patches.** `RevisionRequest` and `UpdateDraftRequest` match items by `ref`, apply item `changes` on top of the current proposal, add new refs, and remove only refs named in `removeItems`. A naive client that resends one item therefore never drops the others, and corrections made in the web app survive a client revision (M4-08).
- **`proposed` instead of `draft`** as the author's side in `MergeConflict` and `Resolution.choice`. An API proposal need not be a draft. The API layer maps `proposed` to `ResolutionChoice.Draft`.
- **Consent per technical detail** (`consent.fileSize`, `consent.resolution`, `consent.durationSeconds`) instead of the web's single `shareTechnicalDetails`. The vision asks clients to obtain explicit consent before sending any of the values; one flag per value makes it auditable which values the member agreed to send. The API layer passes `shareTechnicalDetails: true` with only the consented values.
- **Submission items in the client's shape.** `getSubmission` and `getDraft` return `items` with `changes` for edits, derived from the stored complete document and its base (draft bases already track exactly the changed fields).

### Concurrency

- Edited records: `baseRevision` per item, three-way merge, unresolved conflicts 409 `merge_conflicts` with `details.conflicts` and `currentRevisions` (existing code and service).
- Submissions: `revision`. Unlike the web API, which refuses any stale revision with `stale_revision`, the API merges a stale patch with the latest revision using the stored revisions as base and current, and refuses only conflicting changes, with the same code plus `details.conflicts` and `currentRevision`. Reason: the vision asks for "the same comparison rules as the web editor", and a client polling every 15 minutes would otherwise fail after every web correction.
- Drafts: `version`. Old draft versions are not stored, so a stale version is always 409 `draft_conflict` with `currentVersion`. Because updates are patches, the client resends the same request against the new version.
- Conflict values come only from published records and the caller's own work. Another member's pending work keeps the existing privacy rules (`pending_submission`, `pending_proposal`, `records_locked` without a holder).

### Idempotency storage

The operation ID travels in the `Idempotency-Key` header (16 to 64 characters of `[A-Za-z0-9_-]`), the name of the IETF HTTP API draft that client libraries already support. A header works for JSON and raw image uploads alike. The implementation needs a table `api_operation_receipts` with primary key (`member_id`, `operation_key`) and the columns `operation` (method plus route template plus path parameter values), `payload_digest` (SHA-256 of the canonical JSON or the raw image bytes), `status`, `result` (`jsonb` with only resource IDs and outcome: submission ID and revision, record ID map, draft ID and version, image ID, report ID, confirmation outcome, `filledFields`), and `created_at`. Processing:

1. Take `pg_advisory_xact_lock` on a hash of member and key, so concurrent retries serialize.
2. Read the receipt. Same operation and digest: recheck current permissions and restrictions, rebuild the response from `result` and the current resource, return it with `Idempotency-Replayed: true`. Different: 409 `idempotency_key_reused`.
3. Otherwise act and insert the receipt in the same transaction as the effect, so a rolled-back attempt leaves none.

Only successful outcomes get a receipt, with one exception added by decision 0032: the 409 `hash_conflict` of `addVersion` keeps a flagged claim for reviewers, so it is recorded like a success and replayed. Receipts expire 24 hours after creation and a daily scheduled action deletes them. The table is excluded from backups (transient, and a restore ends retries anyway). It holds no request body, image, or hash, which satisfies "keep only the minimal receipt".

### Status checkpoints

`listSubmissions` returns a checkpoint on its last page; `listSubmissionChanges` takes it and returns the next one on its last page, with `next` cursors in between. The implementation needs an append-only journal `submission_events` (`seq bigserial`, `member_id`, `submission_id`, `kind`, `revision`, `comment_id`, `at`) written in the caller's transaction wherever a notification to the author is written today (0014 already centralizes those), plus `revised` and `deleted`. A checkpoint is a Data Protection payload of member ID, last `seq`, and issue time, purpose `Metashare.ContributionCheckpoint.v1`. It expires after 7 days, or when its `seq` is older than the journal's oldest kept row; the journal is pruned after 8 days. A restore invalidates all checkpoints through the issue time (`last_restored_at`). Expired: 410 `checkpoint_expired`, matching pacanido's convention of 410 for an expired cursor. Seven days is shorter than the 30-day retention of closed work, so a client that polls at least weekly sees every deletion.

The 0021 note asked the "change feed" to treat content decisions as record changes. That note targets a catalog change feed for imported libraries. This contract has no catalog feed (the vision rules out a background catalog feed), and the submission feed reports the caller's own work only, so the note stays with a future source `sync`.

### Error model

One shape, `Error` = `code`, `message`, `documentation`, `fields[]` (`field` path in the request, `code`, `message`, `ref`), `details`. It extends the existing `ErrorBody` with `documentation` (the guide's error table) and `ref` on field errors, so the existing middleware can serve it. Statuses follow M4-10: 400 malformed, 401 credentials, 403 rights and restrictions, 404 not found or not visible, 409 state conflicts, 410 expired checkpoint, 413 size, 422 validation, 429 allowance, 503 unavailable. Every error response in the contract lists its codes in `x-metashare-error-codes`. `limit_reached` stays 409 as in 0012, because capacity is state, not input.

### Daily limit headers

The names follow [decision record 0023](0023-metadata-source-completion-and-quotas.md), so one allowance has one set of headers on both APIs: `X-RateLimit-Limit`, `X-RateLimit-Remaining`, and `X-RateLimit-Reset` (Unix seconds of the next midnight UTC), plus `Retry-After` in seconds on 429. Every authenticated request counts once, whatever its outcome. Only a 401, a refusal of the account itself before the counter (a restriction with the effect `no_api_access`), and the allowance's own refusals (429, 403 `api_access_disabled`) do not count. A write refused by a read-only restriction is refused after the counter and counts.

### Account restrictions

Every restriction denial carries `details.restriction` with `code`, `effect` (`read_only` or `no_api_access`), `message`, `resolution`, and `webPath`. Discovery lists the restrictions that still allow it, which in practice is a read-only acknowledgment, and marks blocked actions in `rights.actions[].blockedBy`. The codes are the existing ones (`acknowledgment_required`, `two_factor_enrollment_required`, `email_verification_required`, `account_suspended`, `share_under_review`); `deletion_pending` revokes keys and so shows as 401.

### Left to the web app

Review decisions, presence, queue preferences, every moderation and administration action ([API key permissions](../../Vision.md#api-key-permissions)), profile editing, content reports (the vision's [role table and content reports section](../../Vision.md#community-content-reports) put them in the web app; incorrect-match reports, which the vision gives to the API, are included), key management, acknowledgment, and two-factor setup. Draft `merge` and `resolve` (multi-tab merging of the web editor) are left out: API clients resolve conflicts by sending `resolutions` with a preview, submission, or revision.

**Drafts are in the API.** The vision lists Save as Draft among the work members manage "through both the web app and the Contribution API", gives Manage submissions "the owner's drafts", and specifies how "the Contribution API identifies the existing draft to its author and requires an explicit discard". The API offers create, read, patch, discard, preview, and submit, with the one-draft-per-record rule (`draft_exists`, `replaceDraftId`). Draft operations need Manage submissions; previewing or submitting a draft also needs Contribute.

### The fast test

`ContributionContractTests` (8 tests, part of `scripts/check.sh` through the Server unit tests) validates the document against the official OpenAPI 3.1 schema (vendored as `openapi-3.1-schema-2022-10-07.json`), every component schema against JSON Schema 2020-12, and every inline and component example and every worked example against its schema. It also requires per operation the permission extension, prose permissions and a Vision citation, examples for every request body, parameter, success, and error response, the `Idempotency-Key` on writes, and 400/401/403/429/503; that every listed error code is explained in the guide; that example error codes are listed by their response; that the version is 1.0.0-draft.1; and that no file under `docs/api` contains a string in the real key format.

**Library: [JsonSchema.Net](https://github.com/json-everything/json-everything) 9.7.0** (MIT), test project only. It implements JSON Schema 2020-12 completely, which OpenAPI 3.1 uses for both the document schema and payload schemas, and needs no network. Alternatives: Microsoft.OpenApi parses OpenAPI and reports structural errors, but does not validate examples against schemas, so it would have been a second library; NJsonSchema targets draft 4 to 7. 9.7.0 is the newest release older than two weeks.

## Consequences

The next agent implements a thin `Features/ContributionApi` module that translates the API shapes (patches, `proposed`, per-value consent, item views) and calls `ContributionService`, `DraftService`, `ProposalEvaluator`, `MatchService`, `VersionService`, `ImageService`, and `ArchiveQueries` with a key actor, plus two new tables (receipts, submission events) and the checkpoint protector. All authorization, validation, moderation, and publication stay in those services. The contract can change freely until 1.0.0; every change must update the guide's release notes, and the fast test keeps the document, examples, and guide consistent. Writing the contract by hand in JSON is verbose (about 12,000 lines), which the test offsets by catching drift.

## Proposed decisions

1. **Discovery under a full restriction.** *Example:* a member with a full acknowledgment restriction starts the pacanido Editor. *Assumption:* discovery is refused like every other request (403 `acknowledgment_required` with `details.restriction`), because the vision says such members "lose access … to both APIs". The error carries the same explanation discovery would. *Recommendation:* keep this. Allowing discovery would contradict the vision for little gain.
2. **What counts against the allowance.** Settled by [decision record 0023](0023-metadata-source-completion-and-quotas.md): every authenticated request counts once whatever its outcome, including 400, 403 `insufficient_scope`, 409, 413, 422, and replays; only 401, refusals of the account before the counter, and the allowance's own refusals do not count.
3. **Checkpoint lifetime of 7 days.** *Example:* a laptop client is closed for two weeks. *Assumption:* its next poll gets 410 and lists submissions again (one or a few requests). *Recommendation:* keep 7 days. Longer would require keeping deletion events as long as closed work, for little benefit.
4. **A stale submission revision merges.** *Example:* the client revises from revision 2 while the member's web correction made revision 3 change another field. *Assumption:* the revision succeeds and keeps both changes; only a change to the same field conflicts. *Recommendation:* keep this, and consider the same behaviour for the web app's revise endpoint later.
5. **Per-value consent flags.** *Example:* a member agrees to share the duration but not the file size. *Assumption:* the client sends `consent` with three flags, and a value without its flag is 422 `consent_required`. *Recommendation:* keep this; the web app may adopt it too.
6. **Header names for the daily limit.** Settled: the names follow decision record 0023 (`X-RateLimit-*`, reset in Unix seconds), so one allowance has one set of headers.
7. **Readers and the record endpoints.** *Example:* a Read-only key of a Reader calls `GET /records/{id}`. *Assumption:* allowed, because any key may read what its member can browse, and Confirm keys need version details. *Recommendation:* keep this; it adds no capability beyond the source API.
8. **Polling guidance.** *Example:* a client polls status every minute. *Assumption:* the guide recommends 15 minutes while corrections are outstanding and hourly otherwise, without a server-side minimum interval, because the vision forbids quotas per endpoint or shorter interval. *Recommendation:* keep it as guidance only.
9. **Replaying draft and comment writes.** *Example:* a client retries `PATCH /drafts/{id}` after the member edited the draft in the web app. *Assumption:* the retry returns the original status with the draft as it is now, because the receipt keeps identifiers only, never content. Proposal submissions, revisions, and match outcomes replay their stored outcome exactly. *Recommendation:* keep this; storing bodies would retain private content for 24 hours.
10. **Where a revision came from.** *Example:* the member corrects a submission in the web app between two client revisions. *Assumption:* each revision records `web` or `api` (a new nullable column; older revisions read as `web`), and `getSubmission` lists it, so a client can tell which changes are the member's. *Recommendation:* keep this; the web app may show it too.

## Implementation notes (M4 task 2)

The implementation in `src/Metashare.Server/Features/ContributionApi/` follows the contract. These details of 1.0.0-draft.1 changed with it, and the guide, the examples, and the fast test were updated together:

- **Allowance headers and counting** follow decision record 0023 (see *Daily limit headers*). The 429 body carries no `details`; the reset is in the headers.
- **503 codes** are the ones every route already returns: `temporarily_unavailable` while the database is unreachable or a restore runs, and `storage_unavailable` for image operations while object storage is unreachable. `service_unavailable` is gone.
- **Restriction web paths** point to pages the web app has: `/help/acknowledgments` for acknowledgments and `/` otherwise (there is no `/account/acknowledgments` or `/account/security` page).
- **Patches of new records** accept `changes`, merged member by member like `document`, as the worked example of M4-08 already did.
- **Refusals in the contract's shape:** `records_locked` lists `details.lockedRecordIds`; an outdated draft version is always 409 `draft_conflict` with `details.currentVersion`, also on preview and submit; `draft_exists` lists `details.recordIds`; merge conflicts call the client's side `proposed`; field errors name the path in the request body (`items[i].document.x` or `items[i].changes.x`) and the `ref`.
- **The status feed** is written when a transaction commits, under one advisory lock, so `seq` follows commit order and a checkpoint never skips a late commit. `published` is reserved: a direct publication creates no submission, so the feed never reports it. Pending journal entries of a rolled-back transaction are discarded.
- **Operation IDs** are serialized per member and ID with an advisory lock; the receipt commits in the same transaction as the effect, because the shared services join an outer transaction through a savepoint. A refused write leaves no receipt.
- **Record reads** use the catalog services of the web app; search results and record views apply the content restriction filter, and the M3-15 sweep scans every read route of this API with a key.

