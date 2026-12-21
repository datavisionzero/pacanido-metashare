# Contribution API v1 draft

**pacanido Server** reads a published profile, fetches the records its library matched and checks them for corrections. **pacanido Editor** proposes records, adds file versions and follows the member's work through review. Both use the same [OpenAPI 3.1 contract](contribution-v1.openapi.json). [Install and connect the clients](integration-guide.md#install-the-clients) or follow the [worked examples](integration-guide.md#examples).

Discovery reports **1.0.0-draft.4** in `contractVersion`. Update [both clients](integration-guide.md#client-limitations) before the share. This draft removes the library comparison operation. Check the [release notes](#release-notes) for the replacement. Drafts can change incompatibly. See [compatibility](#compatibility) for stable 1.x.

## Getting started

Paths below are relative to `https://<share>/api/contributions/v1` unless they start with `/api/`. Issue a [separate key](integration-guide.md#connect) per application. On each connection call `GET /capabilities`. Check the contract, effective permissions and allowed actions, active profile, record requirements, upload limits, review policy and remaining capacity. Keep local mappings and pending requests separate for each pair of `shareId` and `memberId`. Recheck the destination before sending any private work.

- [Server workflow](#server-workflow) · [profile](#published-profile-export) · [batch reads](#bounded-record-reads) · [proofs](#read-proofs-and-studio-artwork) · [observations](#automatic-match-observations)
- [Editor workflow](#editor-workflow) · [validation](#validation) · [proposals](#proposals) · [file versions](#file-versions-and-matches) · [feedback](#following-submissions)
- [Connection failures](#when-the-share-is-unreachable) · [permissions by operation](#authentication-and-key-permissions) · [safe retries](#operation-ids-and-safe-retries) · [reference](#reference)

## Server workflow

A bound library needs **Read**. It discovers the share on both APIs, syncs only the [Metadata Source hash index](metadata-source.md#local-matching-with-the-hash-index) and compares files locally. The index covers version assignments and confidence. This API supplies published records and changes to their descriptions.

1. For a binding preview, check `profile.exportAvailable` and [download the published profile](#published-profile-export). Check it again before confirming. Revisions of the same profile can install automatically. A different profile requires a new review.
2. Collect distinct matched video IDs. Send `{"items":["exvideo000000001"]}` to `POST /records/batch`, up to 50 IDs at a time. Ask for [read proofs](#read-proofs-and-studio-artwork) with `Prefer: include-read-proof` when offered. Check the returned version IDs and OSHashes against the index before applying a match. Fetch linked records separately. Reuse the initial batch for the import.
3. Save the published ID, revision, `changeToken` and any `readProof` together. Send these in `POST /records/changes` for known records, including linked people and studios, even if a sync reported no changed hashes. Refresh changed documents in batches. A merge points to `currentId`. Check the survivor directly. See [the comparison rules](#bounded-record-reads) for `archived` and `missing`.
4. Only with **Confirm** and explicit consent for this library and source may the server send [match observations](#automatic-match-observations). They are off by default. A member's own file adds no evidence. Reading and matching require no writes.

The [pinned server](integration-guide.md#client-limitations) checks the index immediately and every 15 minutes by default. It checks linked records on a separate schedule. The pause between complete comparisons is at least 15 minutes and grows for large libraries to budget about 2,400 comparison requests per day without changes. Both clients share the member's [daily allowance](#daily-request-limit).

## Editor workflow

A Contributor or higher normally gives the Editor **Read**, **Contribute** and **Manage submissions**. Add **Confirm** for match reports. The [Editor steps](integration-guide.md#editor-workflow) show what the member sees.

1. Look up selected files through `POST /api/v1/lookup/batch`. This sends OSHashes, even for files the share cannot identify. File names, paths and video bytes stay local. For a missing match, show the proposed search text for review, then use `POST /api/v1/search`. Use `GET /records?type=studio&q=Northwind` for link candidates and `GET /records/{id}` for editing context and revision.
2. **Existing video.** A title can be published without a version. With the member's approval send `POST /videos/{id}/versions` with the OSHash, chosen technical fields and a fresh `Idempotency-Key` header. A free hash gives 201 `added` immediately, even under a record lock. A repeat on the same video gives 200 `exists` and adds no confirmation. Check [conflicts, reservations and reports](#file-versions-and-matches) before deciding what to do next.
3. **New video.** Prepare a [proposal](#proposals) with the version. Send the JSON below to `POST /proposals/validate` without an operation ID. Inspect `valid`, the comparison, errors, warnings, optional improvements, potential duplicates and `outcome`. A validation never places a claim. A conflicting write can. Show the outgoing data to the member before submitting.
4. **Publish or submit.** After approval by the member, send `POST /proposals` with a fresh operation ID and the same items. Include the optional `previewToken` to require the comparison to remain current. A write always rechecks permissions, requirements and the latest data. This example uses a synthetic hash and a placeholder key.

```http
POST /api/contributions/v1/proposals HTTP/1.1
Host: share.example
Authorization: Bearer mshr_EXAMPLE_KEY_DO_NOT_USE
Content-Type: application/json
Idempotency-Key: 6d0e1f22-0000-4000-8000-0000000000a1

{"items":[
  {"ref":"new-video","type":"video","action":"create",
   "versions":[{"oshash":"0000000000000001","label":"1080p"}],
   "document":{"title":"Harbor Lights","studioIds":["new-studio"],
               "credits":[{"personId":"new-person","role":"Actor"}]}},
  {"ref":"new-studio","type":"studio","action":"create","document":{"name":"Northwind Pictures"}},
  {"ref":"new-person","type":"person","action":"create","document":{"name":"Rowan Example"}}
]}
```

### Publication and community review

| Validation | Write response | What the Editor and server can see |
|---|---|---|
| `publish_now` | 201 `published`, permanent `recordIds` | On a share of your own the first Administrator can publish ordinary work immediately with direct publication enabled. The Editor keeps the receipt in **Queue**. There is no submission or feed event. The file can match at once. |
| `submit_for_review` | 201 `submitted`, `submissionId` and `revision` | The proposal and all its versions wait for approval. Follow **Feedback & Drafts** or **My contributions**. Lookups and the index expose only published versions. A new unmatched file stays a playable placeholder. |

Manual review on a community share has no fixed deadline. The share may enable `timed_approval` for eligible work. Use the actual response and [follow the submission](#following-submissions) for comments, correction deadlines and decisions. Send corrections to `POST /submissions/{id}/revisions` using the current revision. On approval, map each temporary ref to the published `recordId`. [Proposing a studio once](integration-guide.md#propose-a-studio-once) shows how to reuse an ID safely.

After publication the next successful index update can match the file with the Editor closed. A title correction travels through the separate record check. Neither polling interval sets a deadline for review. On a one-member share use the web app for direct archival, reactivation, removal of a version and transfer of a reserved hash. A key cannot decide its owner's submission.

## When the share is unreachable

- **Server.** Keep the last metadata and index. Local playback continues. Retry temporary failures without treating lost contact as a missing record. On lost Read access or a changed share, member or profile ID, pause and [review the binding](integration-guide.md#bind-the-server) again.
- **Editor.** Local file tools remain available. Defer catalog decisions until lookup works again. Check the share before resending an uncertain write. In **Catalog & Queue… → Queue** use **Send Approved Request** for unsent work or **Retry Original Request** for the same operation and payload. The pinned Editor stops retries after 23 hours from the first attempt, inside the [24-hour receipt window](#operation-ids-and-safe-retries).
- **Both.** Respect `Retry-After` for temporary errors and the daily reset for 429. Recheck discovery before resuming under a replacement key.

## Reference

- [Compatibility](#compatibility)
- [Separation from the Metadata Source API](#separation-from-the-metadata-source-api)
- [Authentication and key permissions](#authentication-and-key-permissions)
- [Published profile export](#published-profile-export)
- [Bounded record reads](#bounded-record-reads) and [read proofs](#read-proofs-and-studio-artwork)
- [Automatic match observations](#automatic-match-observations)
- [Daily request limit](#daily-request-limit)
- [Operation IDs and safe retries](#operation-ids-and-safe-retries)
- [Editor batches and validation](#editor-batches)
- [Proposals](#proposals)
- [Partial updates: absent, null, and empty](#partial-updates-absent-null-and-empty)
- [Revisions and concurrent changes](#revisions-and-concurrent-changes)
- [Drafts, submissions, and the web app](#drafts-submissions-and-the-web-app)
- [Following submissions](#following-submissions)
- [Artwork](#artwork)
- [File versions and matches](#file-versions-and-matches)
- [Archival, reactivation, and reassignment](#archival-reactivation-and-reassignment)
- [Account restrictions](#account-restrictions)
- [When permissions, profile, or requirements change](#when-permissions-profile-or-requirements-change)
- [Errors](#errors)
- [Error codes](#error-codes)
- [Privacy](#privacy)
- [Not part of this API](#not-part-of-this-api)
- [Release notes](#release-notes)

## Compatibility

Every share that reports this contract version offers every operation in this guide. A client using only these operations can also use draft 3. Check draft versions explicitly. Ask the operator to update a share on draft 1 or 2. Treat a future draft as unverified until its changes have been reviewed.

**What discovery tells a client.**

- `contractVersion` identifies the contract. From 1.0.0 on, a share on 1.2.0 offers everything 1.0.0 and 1.1.0 define. Compare stable versions numerically. A new minor version adds features and a patch version clarifies the contract.
- `rights.actions` and the booleans `recordReadProof`, `studioLogoArtwork`, and `profile.exportAvailable` are always present. They say what **this key may do now**, which depends on its permissions, the member's role, and the share's settings. None of them depends on today's remaining requests: the allowance shows in `dailyRequests`, in the allowance headers, and in a 429. They never signal whether the share supports an operation.

**What can change within `v1`.** Later versions only add: operations, optional request members, response members, enumeration values, and error codes. Nothing documented here is removed, renamed, or given another meaning.

**What a client must tolerate.**

- Ignore response members and response headers it does not know.
- Never compare whole response objects to detect a change. Use `revision`, `changeToken`, a draft's `version`, or a checkpoint.
- Treat an unknown enumeration value as follows:

| Value | Unknown value means |
|---|---|
| Error `code` | Decide by the HTTP status and show `message` |
| Field `code` in `fields`, issue `code` in a validation | A problem with that field; show its `message` |
| Submission `status`, `phase`, match report `status` | Show it as is and read the resource again later; assume nothing about what the member may do |
| Event `kind` in the status feed | Skip the event and use the `submission` state that comes with it |
| `rights.actions[].action`, `restrictions[].code`, `blockedBy` | An action the client does not offer; a restriction to show with its `message` |
| Record `type`, field `kind`, `review.route`, `nextStep` | Leave the record, field, or step alone; never drop or rewrite what the client cannot represent |

**What the server refuses.** An unknown member of a request envelope or item is 400 `invalid_request`, never silently ignored, so a typo cannot change the meaning of a write. Send a request member only when `contractVersion` is at least the version that introduced it.

Two responses are fixed formats and stay closed. An unavailable row of `POST /records/batch` and `/records/changes` is `id` and `status` alone. The file of `GET /profile/export` follows pacanido's profile format, not this contract's versioning.

## Separation from the Metadata Source API

| | Metadata Source API | Contribution API |
|---|---|---|
| Base path | `/api/v1/` | `/api/contributions/v1/` |
| Discovery | `GET /api/v1/capabilities` | `GET /api/contributions/v1/capabilities` |
| Contract | pacanido's Metadata Source protocol | This guide and its OpenAPI document |
| Purpose | Read-only index sync, video fetch, lookup, browsing, search, artwork | Published profiles, record reads and comparisons, match observations and member contributions |

Connecting a library, looking up a file and refreshing a record never submit a proposal. Automatic match observations require separate, revocable opt-in and a dedicated write. Both APIs accept the same personal keys and share one [daily request limit](#daily-request-limit).

## Authentication and key permissions

Send the key as a bearer token on every request, discovery included: `Authorization: Bearer <key>`. A missing, malformed, unknown, expired, or revoked key returns **401** (`authentication_required` or `invalid_api_key`) with `WWW-Authenticate: Bearer`.

On every request Metashare intersects the key's selected permissions with the owner's **current** role and checks the account's restrictions. A demotion, revocation, or expiry applies to the next request. A promotion never adds permissions to an existing key. Missing rights return **403** `insufficient_scope` with `details.requiredPermissions` and `details.missingPermissions`.

| Key permission | Allows in this API | Lowest role |
|---|---|---|
| Read | Published profile download, discovery, published records and [archive status with proof of a previous read](#read-proofs-and-studio-artwork) | Reader |
| Confirm | Observe matches, confirm matches with optional consented details, report incorrect matches, read own reports | Reader |
| Contribute | Validate and submit proposals, read archived duplicate matches, upload images, add file versions, request archival, reactivation, or reassignment | Contributor |
| Manage submissions | Drafts, own submissions, status changes, feedback and replies, withdrawal, reuse of unsuccessful work | Contributor |
| Contribute **and** Manage submissions | Validating or submitting a revision or a draft | Contributor |

Each operation lists its permissions in the contract as `x-metashare-permissions` (`all` of the listed permissions, or `any` one of them), its lowest role as `x-metashare-minimum-role`, and whether it requires a write operation ID as `x-metashare-write`. Discovery and record reads accept any one permission, so every key can learn its own rights.

| Operation | Method and path | Permissions |
|---|---|---|
| `getCapabilities` | `GET /capabilities` | any |
| `getProfileExport` | `GET /profile/export` | Read |
| `searchRecords` | `GET /records` | any |
| `batchRecords`, `checkRecords` | `POST /records/batch`, `POST /records/changes` | any |
| `getRecord` | `GET /records/{recordId}` | any |
| `getArchivedRecord` | `GET /archived-records/{recordId}` | Contribute |
| `validateProposal` | `POST /proposals/validate` | Contribute |
| `submitProposal` | `POST /proposals` | Contribute |
| `listDrafts`, `getDraft` | `GET /drafts`, `GET /drafts/{draftId}` | Manage submissions |
| `createDraft`, `updateDraft`, `deleteDraft` | `POST /drafts`, `PATCH` and `DELETE /drafts/{draftId}` | Manage submissions |
| `validateDraft`, `submitDraft` | `POST /drafts/{draftId}/validate`, `/submit` | Contribute and Manage submissions |
| `listSubmissions`, `getSubmission` | `GET /submissions`, `GET /submissions/{submissionId}` | Manage submissions |
| `getSubmissionRevision` | `GET /submissions/{submissionId}/revisions/{revision}` | Manage submissions |
| `listSubmissionChanges` | `GET /submission-changes` | Manage submissions |
| `validateRevision`, `reviseSubmission` | `POST /submissions/{submissionId}/validate`, `/revisions` | Contribute and Manage submissions |
| `withdrawSubmission` | `POST /submissions/{submissionId}/withdraw` | Manage submissions |
| `copySubmissionToDraft` | `POST /submissions/{submissionId}/copy-to-draft` | Manage submissions |
| `listComments`, `addComment` | `GET` and `POST /submissions/{submissionId}/comments` | Manage submissions |
| `uploadImage`, `deleteImage` | `POST /images`, `DELETE /images/{imageId}` | Contribute |
| `getImage`, `getImageThumbnail` | `GET /images/{imageId}`, `/thumbnail` | Contribute or Manage submissions |
| `addVersion` | `POST /videos/{videoId}/versions` | Contribute |
| `observeMatches` | `POST /match-observations` | Confirm |
| `confirmMatch`, `reportMatch` | `POST /videos/{videoId}/versions/{versionId}/confirmations`, `/reports` | Confirm |
| `listMatchReports`, `getMatchReport` | `GET /match-reports`, `GET /match-reports/{reportId}` | Confirm |

The usual publication rules apply to the owner's work. No personal key, not even a Moderator's or Administrator's, reaches review decisions, moderation, merges, the archive browser, or share administration. Those stay in the web app.

## Published profile export

Use the pacanido Server connection's own bearer key with **Read**. A Reader can download the file. No editor key, additional role, browser session, request body or operation ID is needed. The endpoint accepts no profile selection.

1. Fetch `GET /capabilities` at the configured HTTPS origin. Require the expected `shareId` and `profile.exportAvailable: true`. Bind the share ID to the connection on initial setup. Never silently replace it after a change of origin or share. The flag says that the key has Read, not that requests remain today. When the allowance is used up the download answers 429 `daily_limit_reached` with `Retry-After`. A false flag or a failed download leaves the manual file import available.
2. Check the same connection's Metadata Source discovery at `GET /api/v1/capabilities` against Contribution discovery as below. Download `GET /profile/export` without following redirects. HTTP 200 returns the [pacanido JSON file](examples/contribution/12-profile-export.json) directly as `application/json`. Validate the file with the existing pacanido importer and compare its identity with both discoveries.
3. Keep the existing preview and explicit confirmation. Immediately before applying, repeat both discovery checks with the same connection and key. Require unchanged `shareId`, availability, profile ID, Standard flag and publisher revision. Re-fetch and compare the file with the preview as a name or description can change without advancing the revision. On a mismatch discard the preview and start again. On a failed check leave the library unchanged.

| Profile | Contribution discovery | Metadata Source discovery | File |
|---|---|---|---|
| Standard | `profile.standard` true, `profile.id` equal to `org.pacanido.standard`, null revision | `profiles: ["*"]` | Fixed ID `org.pacanido.standard`, omit `publisherRevision` |
| Custom | `profile.standard` false, exact `profile.id` and positive `profile.revision` | `profiles` contains only that ID and `profileRevisions[id]` equals that revision | `id` and `publisherRevision` match exactly |

Only Contribution discovery supplies `shareId`. Each download reads one published snapshot. Separate calls can observe different publications. The file contains `id`, `name`, optional `description`, the custom revision where applicable and `definition` with all published labels, external ID systems and code tables, including deprecated entries. Use these definitions unchanged. Never reconstruct a profile from form fields or map slots by label.

**Standard and library mode.** For read-only Metadata Source access, a Standard share works with any library profile without a switch. When the member explicitly enables pacanido’s Metashare library mode, keep the profile decision and require confirmation of `org.pacanido.standard` even for Standard. The source wildcard never selects a profile for that mode.

No drafts, share-specific requirements or member data enter the file. The GET leaves the profile and catalog unchanged. Normal key usage and quota accounting apply on each request. Handle 401, 403 (including `insufficient_scope`), 429 and 503 under the [usual error rules](#errors).

## Bounded record reads

Each operation takes a JSON object with `items` of length 1–50, up to 1 MiB per body. Each accepts any effective key permission like `getRecord`, including during read-only access. One POST costs one request and needs no operation key. One result per input position, including repeats, preserves order without sending local identifiers. Invalid inputs reject the whole request with 400 `invalid_request`, oversized bodies with 413. Send only selected data. Use Metadata Source for OSHash lookups. [Mixed examples](examples/contribution/09-editor-batches.json).

- `POST /records/batch` takes an array of permanent IDs. A `published` or `merged` result includes the requested `id`, current `currentId`, type, revision, filtered document with direct links, live `versions` for videos (possibly empty) and opaque `changeToken`. Use the single-record read for editing context such as locks. Unavailable records give only `id` and `status: missing`.
- `POST /records/changes` takes objects with `id`, positive last-seen `revision` and optional `changeToken`. A visible redirect gives `merged` and the current ID even if revisions coincide. Otherwise `changed` or `unchanged` compares the revision alone (`comparison: revision`) or both revision and token (`comparison: snapshot`). The token covers exactly the batch document, identity, revision and live versions including confirmation counts and confidence. Standalone version additions, automatic observations, manual checks, withdrawals and visibility changes can leave the revision unchanged. Start with a batch read and store its token alongside that snapshot. Refresh changed or merged rows before advancing local state. Link membership is included, linked records' metadata and reverse links are independent. Check known linked IDs separately. Neither a lock nor a profile change alone is covered. Use discovery to refresh profile rules.
- On changes, only a directly addressed, retained archive can yield `archived`. Effective Contribute still suffices without proof. A Read key can also receive this status under the rules below. The entire result is `{"id":"exstudio00000001","status":"archived"}`. Archive details still require the existing Contribute workflow. Deleted, withheld, unknown and inaccessible targets, including redirects without a visible published target, give just `id` and `status: missing`. Neither status authorizes local deletion.

### Read proofs and studio artwork

Check the top-level booleans `recordReadProof` and `studioLogoArtwork` in `GET /capabilities` with the server's own key on every refresh. Each says whether this key may use the extension now. Both require effective Read. Neither adds a Metadata Source capability. [Worked examples](examples/contribution/13-read-proof.json).

- `recordReadProof` enables the request header `Prefer: include-read-proof` on `POST /records/batch`. Send it to obtain an optional opaque `readProof` string (unpadded base64url, at most 512 characters) on directly `published` batch results. Store it privately with the exact `id`, `revision` and `changeToken` from that result. Send those four fields together in each `/records/changes` item. Proofs vary between reads of identical data and are outside the change token, which is why they come only on request. After a merge, batch the verified current ID directly.
- A proof authenticates that past snapshot for the same share, member and API key across restarts. An intervening edit before archival does not invalidate the original tuple. A missing, altered, transferred or mismatched proof or omitted token leaves an archive `missing` for Read alone. Invalid request types, nonpositive revisions and malformed change tokens still fail the batch with 400. Published comparisons, including after reactivation, work independently of proof. Reacquire the tuple from batch on refresh. Never log proofs or put them in URLs.
- When `recordReadProof` turns true for a connection, batch its existing links once to acquire proofs, even if changes reports unchanged. Keep the tuple with the corresponding remote snapshot. If a link is already unavailable, retain it and wait for a visible result before retrying. On key replacement acquire fresh proofs. Never transfer them to another connection. While the flag is false, omit the request field and skip proof acquisition. Preserve local data.
- `studioLogoArtwork` requires configured storage and enabled artwork. With Source `artwork`, fetch a studio's visible `document.logoImageId` through [Source artwork](metadata-source.md#studio-logos). Replacing, removing or hiding the logo changes the studio's snapshot token. Check studios separately from their videos. While the flag is false, skip the download.

## Automatic match observations

After one revocable opt-in per library and source, the pacanido server can report files present on disk, even without the Mac editor. Use the source's own bearer key with Read for lookup and Confirm for reporting. Never borrow the editor key. Check `GET /api/contributions/v1/capabilities` for the expected `shareId`, `memberId` and the entry in `rights.actions` with `action: "observe_matches"` and `allowed: true`. If it is denied, keep reading normally and skip observations. Stop sending when disabled. Lookup and import alone never write. Never automate `/confirmations`.

For either `probable` or `exact`, check the local file and its OSHash. Lookup has no version ID. Use `POST /api/contributions/v1/records/batch` with `{"items":["exvideo000000001"]}` and take the version's `id` only from an exact `oshash` match in that same published video. Skip stale mappings. Send only these three fields, never paths, filenames, local IDs, media or technical details.

```http
POST /api/contributions/v1/match-observations HTTP/1.1
Host: share.example
Authorization: Bearer mshr_EXAMPLE_KEY_DO_NOT_USE
Idempotency-Key: 6d0e1f22-0000-4000-8000-0000000000b1
Content-Type: application/json

{"items":[{"videoId":"exvideo000000001","versionId":"exver00001","oshash":"0000000000000001"}]}
```

HTTP 200 returns `{"items":[{"status":"counted"}]}`. [Worked example](examples/contribution/11-match-observations.json). Send 1–50 items. Each attempt costs one request. Malformed batches (including extra fields) fail together with 400 `invalid_request`. Normal write errors and retry rules apply. Results contain only a status per input, in order, including repeats.

| Status | Meaning |
|---|---|
| `counted` | First independent observation for this account and association. |
| `already_counted` | A manual confirmation or observation already counts across keys, clients, copies and libraries. |
| `own_match` | The caller supplied the match. |
| `disputed` | This member reported or claimed a conflict on this association, even if dismissed, or moderation removed their evidence. Do not retry on subsequent scans. |
| `unavailable` | Unknown, withheld, archived, blocked, stale or mismatched association. |

The existing `confirmations` total counts independent members with either kind of evidence. On batch reads, `automaticObservations` is the subset from file presence alone (absent at zero). Single record reads can flag `observedByYou` or an open `disputedByYou`. A later manual check replaces automatic evidence without a second count. A file observation says nothing about a human check. It affects confidence and the snapshot token just like a confirmation. Reassignment starts over. A deliberate report with explanation and optional correct video (or a conflicting claim) withdraws only that member's evidence immediately. The match stays published pending review. Dismissal does not restore evidence. A fresh manual check may count again after dismissal. Replays return the original status without applying it again.

## Daily request limit

Each member has one counter per UTC day, shared by all their keys, applications, and both APIs. The limit comes from the member's current role (10,000 by default for every role). Web sessions never count and stay usable when the allowance is exhausted.

- **What counts.** Every authenticated request counts once, whatever its outcome: discovery, reads, validations, image downloads, writes, retries, replays, and refusals such as 400, 403 `insufficient_scope`, 404, 409, 413, and 422. A write refused because of a read-only [account restriction](#account-restrictions) counts too. Only these do not count: a 401; a refusal of the account itself before the counter (an account restriction with the effect `no_api_access`); the allowance's own refusals, 429 `daily_limit_reached` and 403 `api_access_disabled`; and a 503 while the database is unreachable.
- **Headers.** Every counted response, and every 429, carries:

| Header | Value |
|---|---|
| `X-RateLimit-Limit` | The limit of the member's current role |
| `X-RateLimit-Remaining` | Requests left today after this one |
| `X-RateLimit-Reset` | The next reset, midnight UTC, in Unix seconds, for example `1797379200` |

- **Exhausted.** **429** `daily_limit_reached` with `Retry-After` in seconds until midnight UTC. Pause background work until `X-RateLimit-Reset`; checking again would only return 429.
- **Disabled.** A role limit of 0 returns **403** `api_access_disabled` for every request.
- **Changes.** A changed limit applies at once to the existing counter. Changing roles or replacing a key keeps the day's usage.

The [Metadata Source API](metadata-source.md#daily-request-allowance) uses the same headers and allowance.

## Operation IDs and safe retries

Every write (`x-metashare-write: true`) carries a client-generated operation ID in the `Idempotency-Key` header: 16 to 64 characters of `A-Z`, `a-z`, `0-9`, `-`, and `_`. Use a new UUID per intended change and reuse it for every retry of that change. A write without it is **400** `idempotency_key_required`; a malformed one is **400** `invalid_idempotency_key`. Validation and reads need none.

For **24 hours** after the first successful attempt, Metashare recognizes the combination of member, operation ID, operation (method and route with its path parameters), and payload digest:

- **Same member, same operation ID, same payload.** Metashare rechecks the caller's current permissions and restrictions, then returns the original status and outcome with the original resource IDs, marked `Idempotency-Replayed: true`. No second effect happens. This also holds after key rotation, because receipts belong to the member, not the key. A key without the needed permission gets the usual 403 instead of the replay.
- **Simultaneous retries.** One attempt acts; the others wait for it and replay its outcome. If it failed, the next one acts.
- **Same operation ID, different payload or operation.** **409** `idempotency_key_reused`. Nothing happens.
- **Failures other than flagged claims leave no receipt.** A 4xx or 5xx attempt changed nothing, so a retry with the same operation ID runs again. A retry after `merge_conflicts` with resolutions added is a different payload and needs a new operation ID.
- **After 24 hours** the receipt is gone. Check the current state (`GET /submissions`, `GET /records/{id}`) before trying again.
- **Each attempt counts** toward the daily limit.

The payload digest is the SHA-256 of the canonical JSON body (members sorted, insignificant whitespace removed), or of the raw bytes together with the `purpose` for image uploads. The receipt keeps only the member, operation ID, operation, digest, status, resource IDs, and time. It never keeps request bodies, images, or hashes.

## Editor batches

Discovery carries two top-level UUIDs, `shareId` and `memberId`. Scope local mappings and pending work by `(shareId, memberId)`. These opaque values survive renames, address changes, key rotation and database moves. A migration assigns them once to existing installations and members. A database restore preserves the identities present in that backup. A new account gets a new identity. Only the authenticated account's identifier is returned. Verify the destination and credentials separately before sending private work.

### Validation

See the [conflict example](examples/contribution/10-validation.json). `POST /proposals/validate`, `POST /drafts/{draftId}/validate`, and `POST /submissions/{submissionId}/validate` evaluate work exactly as the corresponding write would and return the preview: the comparison, errors, warnings, improvements, duplicates, the review route, and an optional `previewToken`. Each needs the permissions of its write and is refused during a read-only restriction like the write.

Validation changes nothing. Repetition never creates or refreshes a claim, report, notification, operation receipt, draft, lock, or submission. Every attempt consumes the usual request allowance. Content problems are issues in the 200 body. A request that cannot be evaluated at all, such as one without `items`, `version`, or `revision`, is 400 or 422 like the write.

On `hash_conflict` a visible holder has `match.videoId`, `match.versionId`, and `match.nextStep: report_match`. A withheld holder has no match details. With explicit member consent, use the Confirm-scoped report endpoint with an explanation and an operation ID. Submitting, revising and adding a version flag a conflicting OSHash for reviewers as a [claim](#file-versions-and-matches). A refused write with a flagged claim keeps its receipt.

## Proposals

A proposal is a list of 1 to 100 items, accepted or refused as a whole. Each item names one record:

| Member | Meaning |
|---|---|
| `ref` | The record ID of an existing record, or a temporary reference such as `new-studio` for a new one. Temporary references share the record ID syntax (`^[A-Za-z0-9][A-Za-z0-9._:-]*$`, at most 200 characters) and are unique within the proposal. |
| `type` | `video`, `person`, `studio`, `category`, `genre`, `tag`, or `source` |
| `action` | `create`, `edit`, `reactivate`, `archive`, or `reassign` |
| `document` | The complete new record, only for `create` |
| `changes` | The changed fields of an existing record, for `edit` and `reactivate` |
| `baseRevision` | The revision the client started from, required for `edit` and `reactivate` |
| `versions` | New file versions of a video, or for `reassign` the one reserved OSHash |
| `removedVersions`, `versionCorrections` | Deleting or correcting published file versions in a video `edit` |
| `explanation` | Why a flagged new record is not a duplicate, or the reason of an archival or reassignment request |

Any field that links to a record (`studioIds`, `credits[].personId`, `ownerPersonId`, `parentId`, …) accepts a record ID or the `ref` of a new or reactivated record in the same proposal. Publication assigns permanent IDs and returns the mapping in `recordIds`. A link alone never locks, changes, or reactivates the linked record.

Field names follow the pacanido sidecar where it has them. The fields a share offers depend on its active profile, and `GET /capabilities` lists them per type in `recordTypes` with `required`, `requiredBy` (`catalog` or `share`), limits, link targets, external ID systems, and code tables. A field the profile does not offer is rejected with `field_not_enabled`.

**Outcomes.** Submission revalidates everything, even after a validation. A preview token is optional: send the `previewToken` of a validation only if the client wants the submission refused with `preview_outdated` when the comparison changed. The answer is:

- `published` with `recordIds` when the member may publish directly and nothing requires review. This answer has no `submissionId`, and the status feed never mentions it ([Following submissions](#following-submissions)), or
- `submitted` with `submissionId`, `revision`, and the `review` route (`timed_approval` or `manual_decision`, with the reason).

**Duplicates.** New records are compared with published records, pending submissions, and the archive. A flagged record needs an `explanation` (at most 2,000 characters) for every published or archived match before the proposal can enter review. A Trusted Contributor cannot publish a flagged duplicate directly. With direct publication enabled, a Moderator or Administrator can decide an explained duplicate when publishing their own otherwise eligible work. In the queue, a flagged duplicate requires manual review unless the share explicitly allows timed approval for duplicates. A match with another member's pending submission is reported only as `pending_submission` with the next step `retry_after_review`. An archived match carries `request_reactivation`; see [archival](#archival-reactivation-and-reassignment).

**Limits.** At most 100 records per proposal, 20 open submissions per member (an Administrator may change this), 50 drafts, and 1 GB of optimized images (1 GB = 1,073,741,824 bytes, as in the web app) in the member's uploads, drafts, and open submissions. Discovery reports the remaining capacity. A refusal is **409** `limit_reached` with `details.limit`, `maximum`, and `usage` and a message that says how to free capacity. Directly published edits and standalone file versions never count as open submissions. Request bodies may be at most 1 MiB (`request_too_large`).

## Partial updates: absent, null, and empty

For an existing record the client sends only what changes. This lets a client that cannot represent a profile field, or that never loaded it, leave the field intact.

| In `changes` | Effect |
|---|---|
| Field absent | Unchanged. The latest published value, or the latest value of the proposal, stays. |
| `null` | Clears the field. Removals are always explicit. |
| `""` or only spaces | Same as `null` for an optional text field. |
| `[]` | Clears a list, same as `null`. |
| A value | Replaces the value. |
| A list | The complete list the client wants. Metashare compares it item by item with the list at `baseRevision`, so items another contributor added since then stay, and items the client left out are removed. Send a list only when it changes. |

Clearing a field that a share requirement already satisfied fails with `requirement_cleared`; clearing a primary name or title fails with `required`. Hidden content a moderator restricted is never sent to the client and is preserved when the client leaves the field out.

In a `document` for `create`, an absent field and `null` both mean "no value".

**Revisions and draft updates** use the same rule one level up. `items` are matched by `ref`. For an item already in the proposal, the item's `changes` are applied on top of what it proposes now, for a new record as well as an existing one (a new record also accepts the partial fields as `document`), and item members such as `versions` or `explanation` follow the absent, `null`, value rule. An item with a new `ref` is added and must be complete. Items not mentioned stay. `removeItems` takes items out explicitly. To return a field of an edited record to its published value, send that value.

**File version corrections** (`versionCorrections`) follow the same rule per version: a present field changes the value, `null` clears it, an absent field stays. Width and height travel together.

## Revisions and concurrent changes

Three numbers guard against overwriting newer work:

| What changes | Number the client sends | Stale number |
|---|---|---|
| A published or archived record | `baseRevision` per item (from `GET /records/{id}` or a validation's `currentRevisions`) | Independent changes combine. Conflicts return 409 `merge_conflicts`. |
| An own open submission | `revision` (from `GET /submissions/{id}`) | Independent changes combine. Conflicts return 409 `stale_revision`. |
| An own draft | `version` (from `GET /drafts/{id}`) | Always 409 `draft_conflict` with `details.currentVersion`. Read the draft and send the same change again. |

Combining uses the same rules as the web editor: changes to different fields combine, identical changes apply once, and collections such as credits, studios, tags, alternative names, file versions, and gallery images combine item by item. The following need a decision: both sides changed the same field or item differently (`both_changed`), one removed what the other changed (`removed_and_changed`), incompatible orders (`order`), conflicting selections such as the cover (`selection`), a base revision whose details history no longer holds (`base_unavailable`), and a combined gallery of more than 20 images (`limit`).

A 409 for a conflict carries `details.conflicts`, each with `ref`, `field`, `item`, `kind`, and the `base`, `proposed`, and `current` values, plus `details.currentRevisions` or `details.currentRevision`. The values come only from the published catalog and the member's own work. To continue, either refresh and rebuild, or send the same proposal again with `resolutions` and a new operation ID:

```json
{"ref": "exvideo000000002", "field": "publishedOn", "item": null, "choice": "proposed"}
```

`choice` is `current` (keep the published or latest value), `proposed` (use the client's value), or `correction` with `value`. Unresolved conflicts block the whole proposal, also for members who publish directly.

**Too many images after combining.** When the client's gallery and the images added to the published video meanwhile together exceed 20, the conflict has `kind` `limit`, `field` `imageIds`, and `item` `limit`. `proposed` lists the combined gallery in its combined order and `current` the published gallery. The member chooses which images to keep: `current` keeps the published gallery, and `correction` sends the images to keep as `value`, at most 20, each from the combined list and each once, in the order to keep. Any other list returns 422 `invalid_selection` on `resolutions`. Keeping the combined list returns the usual `too_many_items` validation error. When the chosen images leave out the cover, a `selection` conflict on `coverImageId` follows.

```json
{"ref": "exvideo000000002", "field": "imageIds", "item": "limit", "choice": "correction", "value": ["exImage000000000000001", "exImage000000000000002"]}
```

**Locks.** An open submission locks each published record it edits or reactivates. Another member's lock returns **409** `records_locked` with `details.lockedRecordIds` and nothing about the holder. `GET /records/{id}` shows `lock.locked` and identifies the caller's own lock. Adding a standalone file version, confirming, and reporting work on locked videos.

## Drafts, submissions, and the web app

API submissions and web submissions are the same thing: they enter one review queue and the member can open, correct, revise, or withdraw them in either place.

- **Direct submission** (`POST /proposals`) suits a client that already has complete work. It needs no draft.
- **Drafts** (`/drafts`) keep incomplete work privately on the server for 30 days after the last content change. Share requirements apply only when the draft is submitted. A draft created through the API appears in the web app's editor and the reverse; the web app's autosave and the API both check the draft `version`. One draft per member and record: when a draft of the member already edits a record, `createDraft` returns 409 `draft_exists` with `details.draftId` and `details.recordIds`, and the client must ask the member before repeating the request with `replaceDraftId`, which discards the old draft as a whole.
- **Correcting in the web app.** When a reviewer requests changes, the member may revise in the web app or the client. A web revision becomes the submission's next revision (`revisions[].source` is `web`). A client revision afterwards changes only what it names, so the web corrections survive. Revising needs no reply to comments.
- **After a decision.** A rejected, withdrawn, or closed submission stays readable for 30 days with its feedback. `copySubmissionToDraft` turns it into a new draft; submitting that copy always needs a manual decision.

## Following submissions

`GET /submissions` lists the member's own submissions with status (`pending`, `approved`, `rejected`, `withdrawn`, `closed`), phase (`awaiting_review`, `awaiting_corrections`), revision, deadlines, decision, and the permanent IDs of published records. Its last page returns a `checkpoint`.

`GET /submission-changes?checkpoint=…` returns only the submissions that changed after the checkpoint, each with its latest state and the events since then: `submitted`, `revised`, `approved`, `rejected`, `changes_requested`, `manual_review_required`, `issues_found`, `correction_reminder`, `withdrawn`, `closed`, `comment_added` (with the comment), and `deleted` (retention removed it; `submission` is then null). The kind `published` is reserved and never sent.

**Direct publications are not submissions.** A proposal that answers `published` creates no submission. It never appears in `GET /submissions` or `GET /submission-changes`, and no event follows it. The `recordIds` of that answer are the only place where the client learns the permanent IDs, so store them with the operation. A retry with the same `Idempotency-Key` returns the same answer.

- **Paging.** At most `limit` (1 to 100, default 50) submissions per page. While `next` is present, request `?cursor=<next>`; the cursor carries the checkpoint. Only the last page returns the new `checkpoint`. A submission that changes during a run appears again in the next run.
- **Expiry.** A checkpoint is valid for **7 days**. It also expires when the share is restored from a backup. An expired checkpoint or cursor returns **410** `checkpoint_expired`; list `/submissions` again and continue from its new checkpoint. A malformed one is **400** `invalid_cursor`.
- **Polling.** Every call costs one request. Poll no more often than the member needs, for example every 15 minutes while a submission awaits corrections and hourly otherwise, and stop at the daily reset when the allowance is low. There are no webhooks.

Correction deadlines appear in `deadlines.correctionRemindAt` and `correctionCloseAt` once a reviewer requests changes. A reviewer's comments, including comments on a specific record, field, or item, appear with the revision they refer to. Replies go to `POST /submissions/{id}/comments`.

**Targeted comments.** A comment's `target` names the record by `ref`, optionally a `field` (a field or relationship of the record's type such as `title`, `studioIds`, `credits`, or `imageIds`, or the proposal's `versions`), and optionally one `item` of that field by its key: an image ID of a gallery, a linked record ID, a credit as `role:personId`, an alternative name, the OSHash of a proposed file version, the ID of a deleted version, or a corrected version as `versionId` or `versionId.field`. Show each targeted comment beside the item it names. A target with an unknown field is refused with `validation_failed` (`unknown_field`), and an item needs its field. The item must be in that field of the current revision, or in the published record the revision removes it from; another key, or any item of a field with a single value such as `title`, is refused with `unknown_item`.

**Revisions.** `GET /submissions/{id}/revisions/{revision}` returns a stored revision in the shape a client sends and what changed since the previous revision (`changes`, record by record with `status` `added`, `removed`, `changed`, or `unchanged`). Use it to show a comment next to the version of the work it was written on. Reviewers compare revisions the same way in the web app.

A credited member (an author, reviewer, or commenter) appears as `{ "username": … }`. While the share has community profiles off, the credit also carries the member's current `role`, as the web app shows it.

## Artwork

When `uploads.artworkEnabled` is true, a client uploads each image with `POST /images?purpose=video|portrait|logo` as the raw request body (`Content-Type: image/jpeg`, `image/png`, `image/webp`, or `image/gif`, at most 20 MB). Metashare applies the orientation, removes all metadata including location, and stores a static WebP within the purpose's bounds without cropping or upscaling. `GET /images/{id}` and `/thumbnail` show the optimized result. The upload is private to the member and held for 24 hours until a draft or proposal references its ID in `imageIds`, `coverImageId`, `portraitImageId`, or `logoImageId`. A video holds at most 20 images, the cover included.

A proposal may also reference an image that a published record of the same type shows, or an image an earlier revision of the edited record showed. Each approved use of an image has its own ID and review status: when the change publishes, a record that takes over an image another record shows or showed gets a new image ID for the same stored file, and the published record carries that ID. Read the published record (`GET /records/{id}`) for the IDs it shows; the proposal keeps the IDs it was submitted with.

Errors: 413 `image_too_large`, 422 `unsupported_image_type` or `image_processing_failed`, 409 `artwork_disabled`, 409 `limit_reached` (image budget), and 503 `storage_unavailable` while object storage is unreachable. Published artwork is delivered by the Metadata Source API, not here.

## File versions and matches

### Add a version

For an existing video use `POST /videos/{videoId}/versions` with **Contribute**. Send an `oshash` of 16 lowercase hexadecimal digits. Metashare does not convert case. Optional fields are `label`, `fileSize`, `width` with `height`, and `durationSeconds`. A missing lookup alone cannot tell the Editor whether a hash is available. See the [worked example](examples/contribution/07-matches.json).

| Result | Meaning and next step |
|---|---|
| 201 `added` | The version is published immediately, even while the video is locked for a metadata edit. Check the match. |
| 200 `exists` | This video already has the hash. `nextStep: confirm_match` offers a separate confirmation. Repeating an addition never confirms the match. |
| 409 `hash_conflict` | Another video holds the hash. The existing match stays in place. Check the [flagged claim](#conflicting-claims) before reporting a mistake. |
| 409 `hash_reserved` | An archived video holds the hash. `details.nextStep` is `request_reassignment`. See [reassignment](#archival-reactivation-and-reassignment). |
| 409 `hash_blocked` | A moderator blocked this OSHash as a collision. Stop adding it. |
| 409 `version_limit_reached` | This video already has 100 versions. |

### Conflicting claims

A conflicting addition creates or updates the member's open claim on that match (`kind: claim`). Reviewers see one claim per member and match. `details.reportId` identifies it. For a visible match, `details` also includes `videoId`, `versionId` and `nextStep: report_match`. A hidden match reveals none of those three fields. A retry with the same operation ID replays the conflict without a second claim.

A new video, an edit or a reactivation can include `versions`. They publish together with the proposal. [Validation](#validation) flags conflicts without creating claims. Submitting or revising a proposal that claims another published video's hash returns 409 `hash_conflict`. In addition to the fields above, `details.refs` names the affected items and `details.claims` gives one entry per conflicting version. The share keeps the claims and operation receipt. It discards the refused proposal.

Removing the last valid version always needs a manual decision and archives the video. Validation warns of `consequence: archive_last_version_lost`.

### Confirm or report a match

Both actions require **Confirm**. Use the published video and version IDs from the [batch read](#bounded-record-reads).

- **Confirm.** After the member checks the file, send `POST /videos/{videoId}/versions/{versionId}/confirmations`. Ask for consent separately for `fileSize`, `resolution` and `durationSeconds`. Supply all three flags in `consent`. Sending a value without its flag set to true gives `consent_required`. Only empty fields can be filled. `filledFields` lists those published at once. The supplier cannot confirm their own match (403 `own_match`). Each member counts once across clients and keys.
- **Report.** Send `POST /videos/{videoId}/versions/{versionId}/reports` with an explanation and optionally a suggested published video. A repeat updates the open report. An open claim by this member becomes a report (`kind: report`). Both claims and reports withdraw the caller's evidence and leave the match available for a Moderator or Administrator to decide in the web app.
- **Follow up.** `GET /match-reports` shows the decision and reason. Use `limit` from 1 to 100 (default 50) and pass `?cursor=<next>` while `next` is present. The most recently changed report comes first. A report that changes during paging moves to the front and appears in the next run.

## Archival, reactivation, and reassignment

These are proposal items, submitted with `POST /proposals` and followed like any submission. Each always needs a manual decision by a Moderator or Administrator, also for Trusted Contributors.

- **Request archival.** `{"ref": "<recordId>", "type": "…", "action": "archive", "explanation": "…"}` alone in its proposal. The record stays published until approval. Only one archival request per record can be open; `GET /records/{id}` shows `archivalRequest.open`, and a second request gets `archival_request_open` without learning whose the first one is.
- **Request reactivation.** When a duplicate check reports `archived_record`, `GET /archived-records/{id}` returns the permitted details and the revision. An item `{"ref": "<recordId>", "action": "reactivate", "baseRevision": n}` reactivates it, optionally with `changes` and `versions`, and may be combined with new records and edits. For a video archived after losing its last valid version, `requiresOshash` is true and the item needs a new valid OSHash in `versions` (`oshash_required` otherwise).
- **Request reassignment** of a reserved OSHash: `{"ref": "<published videoId>", "type": "video", "action": "reassign", "versions": [{"oshash": "…"}], "explanation": "…"}` alone in its proposal. One request per hash can be open (`reassignment_request_open`). Validations and submissions list the hash with the version status `reassign`.
- **Links to archived records** are reported as `archived_reference` with a `target` that says whether reactivation is available. Include the record for reactivation, choose another, or remove the link.

## Account restrictions

Metashare checks the account on every request. A restriction that leaves read access is listed in discovery's `restrictions`, and its effect shows in `rights.actions[].blockedBy`. Every refused request returns **403** with the restriction's code and `details.restriction`:

```json
{"code": "acknowledgment_required", "effect": "read_only",
 "message": "A new revision of the Contribution Guidelines needs your acknowledgment before you can make changes.",
 "resolution": "Open the web app, read the Contribution Guidelines, and acknowledge them. Your API keys keep working afterwards.",
 "webPath": "/help/acknowledgments"}
```

| Code | Effect in this API | How the member clears it |
|---|---|---|
| `acknowledgment_required` | `read_only` for a read-only acknowledgment: reads work, writes are refused. `no_api_access` for a full restriction. | Acknowledge the document in the web app. Keys work again without replacement. |
| `two_factor_enrollment_required` | `no_api_access` | Set up two-factor authentication in the web app. |
| `email_verification_required` | `no_api_access` | Verify the email address in the web app. |
| `account_suspended` | `no_api_access` | Wait for the end of the suspension or contact an Administrator. Keys that were not revoked work again afterwards. |
| `share_under_review` | `no_api_access` for every non-Administrator after a restore | Wait until an Administrator reopens the share. Keys revoked by the restore stay invalid; create new ones. |
| `deletion_pending` | Keys are revoked, so requests get 401 `invalid_api_key` | Cancel the deletion in the web app and create new keys. |

A client shows the message, offers a link to `webPath` on the share, and stops background writes until discovery no longer lists the restriction. Work already queued from a restricted member never publishes automatically while the restriction lasts.

## When permissions, profile, or requirements change

Discovery is a snapshot. Between discovery and submission the following can change, and the server always decides with the current state:

- **Key or role.** A revoked or expired key gets 401. A demotion or a narrower key gets 403 `insufficient_scope`. A demotion to Reader closes the member's open catalog submissions; the change feed reports them as `closed` with `closedReason: demotion`.
- **Restrictions.** See [account restrictions](#account-restrictions).
- **Profile.** Every validation, draft, and submission names the `profile` ID and revision it was evaluated under. If an Administrator publishes a new profile revision or switches profiles, fields the new profile no longer offers are reported as `field_not_enabled` or `profile_context_changed`, and deprecated codes as `deprecated_code`. Fetch discovery again, show the member the affected fields, and keep the member's values until they decide.
- **Requirements.** A tightened requirement makes new records fail with `requirement_missing` at submission, and flags open submissions for manual review with `issues_found` in the change feed. Fetch discovery again before rebuilding forms.
- **Review policy.** The `review` route of a validation is a forecast. The submission result reports the route actually taken.
- **Artwork switched off.** Uploads fail with `artwork_disabled`; drafts may keep image changes but cannot be submitted with them.

A client should refresh discovery after any 403, after `field_not_enabled`, `requirement_missing`, or `profile_context_changed`, and at least once per editing session.

## Errors

Every error has one JSON shape:

```json
{
  "code": "validation_failed",
  "message": "Some fields need attention.",
  "documentation": "https://share.example/api-docs/contribution-v1.md#error-codes",
  "fields": [
    {"field": "items[0].document.publishedOn", "ref": "new-video", "code": "requirement_missing",
     "message": "This share requires a publication date for new videos."}
  ],
  "details": {}
}
```

- `code` is stable and snake_case. Clients branch on it, never on `message`.
- `message` is safe English text a client may show the member as is. It says what to do next.
- `documentation` links the error code table of this guide as the share serves it for its installed version, at `https://<share>/api-docs/contribution-v1.md`. It is for people. Do not parse it.
- `fields` lists **every** actionable problem of the request at once. `field` is the JSON path in the request body (`items[1].document.name`, `versions[0].oshash`), `ref` names the record, and `code` is a field code such as `required`, `requirement_missing`, `requirement_cleared`, `length`, `invalid_type`, `unknown_field`, `unknown_item`, `field_not_enabled`, `unknown_reference`, `wrong_type`, `self_link`, `archived_reference`, `invalid_oshash`, `oshash_required`, `deprecated_code`, `content_restricted`, `explanation_required`, `duplicate_link`, `too_many_items`, `consent_required`, `unknown_revision`, `invalid_choice`, `invalid_selection`, or `invalid_status`. The list grows; see [compatibility](#compatibility).
- `details` carries machine-readable data per code, for example `conflicts`, `currentRevision`, `currentRevisions`, `currentVersion`, `lockedRecordIds`, `draftId`, `limit`, `maximum`, `usage`, `restriction`, `requiredPermissions`, `missingPermissions`, `nextStep`, or `status`.

| Status | Meaning |
|---|---|
| 400 | The request is malformed: invalid JSON, a wrong envelope member or type, a missing or bad query parameter or cursor, a missing or invalid `Idempotency-Key` |
| 401 | Missing or invalid credentials |
| 403 | Insufficient key permissions or role, an account restriction, a role limit of 0, or the member's own match |
| 404 | The resource does not exist, is not the caller's, or is not visible to members. Metashare never says which. Also a path or method that matches no operation |
| 409 | A conflict with the current state: stale or unresolved revisions, locks, limits, unique names and external IDs, hash ownership, open requests, a reused operation ID |
| 410 | An expired status checkpoint |
| 413 | A body over 1 MiB, or an image over 20 MB |
| 422 | Validation failed; `fields` lists every problem |
| 429 | The daily allowance is exhausted |
| 503 | Temporarily unavailable; retry after `Retry-After` when present |

An unexpected failure is 500 `internal_error` without details. Retry it later with the same operation ID.

## Error codes

| Code | Status | Meaning and next step |
|---|---|---|
| `invalid_request` | 400 | The body or a parameter is malformed. Fix the client. |
| `invalid_cursor` | 400 | The cursor or checkpoint is not one Metashare issued. List again. |
| `idempotency_key_required` | 400 | A write lacks `Idempotency-Key`. |
| `invalid_idempotency_key` | 400 | The operation ID does not match `^[A-Za-z0-9_-]{16,64}$`. |
| `authentication_required` | 401 | No bearer key was sent. |
| `invalid_api_key` | 401 | The key is unknown, expired, or revoked. The member creates a new key. |
| `insufficient_scope` | 403 | The key or the current role lacks a permission. `details` names it. |
| `api_access_disabled` | 403 | The member's role has a daily limit of 0. |
| `acknowledgment_required` | 403 | A community document needs acknowledgment in the web app. |
| `two_factor_enrollment_required` | 403 | The role requires two-factor authentication. Set it up in the web app. |
| `email_verification_required` | 403 | The share requires a verified email address. |
| `account_suspended` | 403 | The account is suspended. |
| `share_under_review` | 403 | The share was restored and only Administrators have access until it reopens. |
| `own_match` | 403 | The member supplied this match and cannot confirm it. |
| `not_found` | 404 | The path or method matches no operation, for example a draft, submission, or report ID that is not a UUID. Answered before authentication, so it carries no allowance headers and does not count. Fix the client. |
| `record_not_found` | 404 | No such published (or, for `getArchivedRecord`, archived) record visible to members. |
| `draft_not_found` | 404 | No such draft of the caller. |
| `submission_not_found` | 404 | No such submission of the caller, or retention deleted it. |
| `revision_not_found` | 404 | The submission has no such revision, or it is no longer kept: 30 days after approval only the decided revision remains. |
| `image_not_found` | 404 | No such image the caller may see. |
| `version_not_found` | 404 | The version is not a published version of this video. |
| `report_not_found` | 404 | No such report of the caller. |
| `match_disputed` | 409 | Manual confirmation must wait for a decision on your open report or claim. |
| `idempotency_key_reused` | 409 | The operation ID was used for a different request in the last 24 hours. Use a new one. |
| `merge_conflicts` | 409 | A record changed since `baseRevision` and changes conflict. Resolve with `resolutions`. |
| `stale_revision` | 409 | The submission has a newer revision that conflicts with this change, or `withdraw` was guarded by an old revision. |
| `draft_conflict` | 409 | The draft has a newer version. Read it and send the change again. |
| `draft_exists` | 409 | A draft of the member already edits one of the records. Ask, then send `replaceDraftId`. |
| `records_locked` | 409 | Another open submission holds a record. Retry after its review. |
| `limit_reached` | 409 | A limit on unpublished work is reached. Free capacity as the message says. |
| `preview_outdated` | 409 | The comparison changed since the validation whose token was sent. Validate again. |
| `submission_not_open` | 409 | The submission was already decided, withdrawn, or closed. `details.status` gives the current status. |
| `submission_not_reusable` | 409 | Only rejected, withdrawn, or closed submissions can be copied into a draft. |
| `name_taken` | 409 | A published or archived record already has this unique name. Link it, edit it, or request reactivation. |
| `external_id_taken` | 409 | Another record or pending proposal holds this external ID. |
| `hash_conflict` | 409 | Another video holds the OSHash. [Check the flagged claim](#conflicting-claims). Only a visible match reveals the video and version IDs. |
| `hash_reserved` | 409 | The OSHash is reserved for an archived video. Request reassignment. |
| `hash_blocked` | 409 | A moderator blocked the OSHash as a known collision. |
| `version_limit_reached` | 409 | The video would exceed 100 file versions. |
| `archival_request_open` | 409 | An archival request for the record is already open. |
| `reassignment_request_open` | 409 | A reassignment request for the OSHash is already open. |
| `artwork_disabled` | 409 | The share does not accept artwork now. |
| `image_in_use` | 409 | A draft or submission still references the image. |
| `checkpoint_expired` | 410 | The status checkpoint or cursor expired. List `/submissions` again. |
| `request_too_large` | 413 | The JSON body exceeds 1 MiB. |
| `image_too_large` | 413 | The image exceeds 20 MB. |
| `validation_failed` | 422 | See `fields` for every problem. |
| `document_too_large` | 422 | A published video document would exceed 2 MiB with its linked records. `details.recordId` names the video and `details.ref` the proposal record, if it is one. |
| `schema_mismatch` | 422 | A published document would not match pacanido's pinned Metadata Source schema. `details` name the record (`recordId`, `ref`, `type`), the `field`, and the JSON `pointer`. Nothing was published. |
| `artwork_too_large` | 422 | A published artwork file would exceed 16 MiB. `details` name the record, the `field`, and the `imageId`. Nothing was published. |
| `unsupported_image_type` | 422 | Upload JPEG, PNG, WebP, or GIF. |
| `image_processing_failed` | 422 | The image could not be decoded or optimized. |
| `daily_limit_reached` | 429 | Wait until `X-RateLimit-Reset`. |
| `temporarily_unavailable` | 503 | The database is unreachable or a restore runs. Retry after `Retry-After` seconds. |
| `storage_unavailable` | 503 | Object storage is unreachable. Records stay available; retry the upload later. |

Some conflicts found by a validation appear as issues in its 200 body (for example `name_taken`, `external_id_taken` with a `holder`, `hash_reserved`, `archival_request_open`) and as 409 or 422 at submission when they still apply.

**The published representation.** Once a proposal has no other problem, validation builds the documents it would publish, the records themselves and every video whose complete document they change, and checks them against pacanido's pinned Metadata Source schema, the 2 MiB document limit, and the 16 MiB limit for each artwork file. A failure is an issue in the 200 body with the code `schema_mismatch`, `document_too_large`, or `artwork_too_large`, the `ref` and `field` of the proposal record, and `recordId` when the offending document is a published video the proposal changes through a linked record. Submission, revision, and direct publication run the same check and refuse with 422 and that code, before anything enters review; publication checks again before it commits, because the catalog may have changed since.

## Privacy

- **Limited disclosure.** Send only the records, fields, artwork, and optional hashes the member chose to share. Never send local paths, file names, video bytes, library identifiers, playback data, or private ratings. Use share record IDs for existing records.
- **Hashes.** This API never looks up a hash. Automatic observations compare the submitted OSHash with the published association in memory. Only the association ID and member evidence are recorded, with ordered statuses and a canonical request digest for retries. A refused hash is not stored, logged, or kept in an operation receipt.
- **Other members' work.** Responses never disclose another member's drafts, pending proposals, comments, or artwork. A conflict with another member's pending work names only its kind and the next step (`pending_submission`, `retry_after_review`, `holder.kind: pending_proposal`, `records_locked` without a holder). Reports never name other reporters.
- **Restricted content.** Content a moderator hid is never returned, also not in conflicts, duplicates, or errors. A withheld record behaves as if it did not exist (`record_not_found`, `unknown_reference`).
- **Secrets.** Keys never appear in URLs, responses, or errors. Send them only in the `Authorization` header.

## Not part of this API

- Review decisions, Request Changes, Require Manual Review, presence, and the review queue
- Moderation: hash report decisions, blocks, cleanup after misuse, direct archival, reactivation, version removal and reservation transfer, archived corrections, merges, content restrictions
- Administration: members, roles, invitations, settings, requirements, profile editing, branding, storage
- Content reports on records, fields, images, and member profiles (web app only)
- API key management, account settings, document acknowledgment, two-factor setup
- Bulk import, offline catalog copies, webhooks and a general catalog change feed. The [Metadata Source hash index](metadata-source.md#local-matching-with-the-hash-index) covers file matching only. A Read key can retrieve matched records with `records/batch`.
- Multi-tab draft merging (`merge`, `resolve` in the web app's private API); clients send `resolutions` with a validation or submission instead

## Release notes

| Contract | Metashare | Changes |
|---|---|---|
| 1.0.0-draft.4 | Unreleased | **Incompatible.** Removed `POST /records/resolve` (404). Use `GET /records` to find links for the member to choose. Use `POST /records/batch` and `POST /records/changes` for known IDs. The identities, proof and profile download are unchanged. Upgrade the server and Editor to builds accepting draft 4 before switching shares. |
| 1.0.0-draft.3 | 0.1.0-rc.3 | **Incompatible.** Removes `POST /proposals/preview`, `/drafts/{draftId}/preview`, and `/submissions/{submissionId}/preview`, which flagged a conflicting OSHash as a claim; use the `/validate` routes, which return the same preview without a claim. Removes `claim` from validation issues and `x-metashare-flags-claims`. The discovery action `preview_proposal` is now `validate_proposal`. `profile.exportAvailable` no longer turns false when the daily allowance is used up; the download answers 429. `GET /match-reports` is paged with `limit` (default 50) and `cursor` instead of returning up to 500 reports. `DELETE /drafts/{draftId}` without `version` and `GET /submissions` with an unknown `status` are 400 `invalid_request`. An image upload's operation ID now covers its `purpose`. **Compatible.** Every operation is part of every share; `recordReadProof`, `studioLogoArtwork`, and `profile.exportAvailable` are always present. States the [compatibility rules](#compatibility) and opens the response schemas of the bounded reads and observations for later additions. Documents 422 on the validation routes and 404 `not_found`. A status feed checkpoint ages from the start of its run. The error `documentation` link leads to the guide on the share itself. |
| 1.0.0-draft.2 | With 0.1.0-rc.3 | Added the published profile export with Read, read proofs on batch reads, and published studio logos. |
| 1.0.0-draft.2 | 0.1.0-rc.2 | Adds optional automatic match observations, safe validation, caller and share identities, bounded resolution, reads and snapshot comparison. Legacy previews retain claim behavior. |
| 1.0.0-draft.1 | Original draft | First draft. Revised with the first implementation, still as draft 1: the shared `X-RateLimit-*` allowance headers with the reset in Unix seconds and the counting rule of decision record 0023; 503 `temporarily_unavailable` and `storage_unavailable`; restriction `webPath` values of existing web pages; `changes` on new records in patches; no `details` on 429. The acceptance audit added the version status `reassign`, which previews and submissions already returned for a reassignment request. The hashes and shared records closure flags a conflicting claim: `hash_conflict` from `addVersion` carries `details.videoId`, `versionId`, `reportId`, and `nextStep: report_match`, and a match report has `kind` (`report` or `claim`); a claim has no `explanation`. The remaining-gaps closure flags the same claim from a proposal: a preview's `hash_conflict` issue carries `claim` (`HashClaim`), and a refused submission's 409 carries `details.reportId`, `videoId`, `versionId`, `nextStep`, and `claims`, kept with the receipt. The review-flow closure added `getSubmissionRevision` with `revision_not_found`, the preview's `improvements`, the `moved` item kind that ordered credits already returned, the field and item rules of comment targets (`unknown_field`; the second closure round added `unknown_item` for an item the targeted field of the revision does not hold), and states that a flagged duplicate never publishes directly. |
