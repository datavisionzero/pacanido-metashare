# Integration guide

A Metashare share offers two bearer APIs under one base URL. This guide covers what both have in common: keys, permissions, the daily allowance, errors, examples, and versions. The API guides and contracts cover the details.

| API | Path | Contract | Purpose |
|---|---|---|---|
| Metadata Source API | `v1/` | pacanido Metadata Source **1.0.0-draft.9**, [guide](metadata-source.md), [OpenAPI 3.1](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/metadata-source-v1.json) with its [shared schema](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/sidecar-v1.schema.json) | Read-only hash index sync, video fetch, lookups, browsing, search and artwork for pacanido libraries |
| Contribution API | `contributions/v1/` | **1.0.0-draft.3**, [guide](contribution-v1.md), [OpenAPI 3.1](contribution-v1.openapi.json) | Downloading published profiles and submitting and following catalog work |

Every share serves this documentation for its installed version at `https://<share>/api-docs/`, for example `https://<share>/api-docs/integration-guide.md`. The files are the same as `docs/api/` in the Metashare repository at the release tag.

## Connect

- **Base URL.** `https://<share>/api/`. Clients append the paths above directly. API requests never redirect and never need a browser session or cookie.
- **Key.** Members create personal keys on the **API access** page in the account menu of the web app. A key looks like `mshr_<key id>_<secret>`, and the secret is shown once. Send it on every request, discovery included: `Authorization: Bearer <key>`. Never put a key in a URL.
- **One key per application.** Members can then revoke one application without interrupting the others. To rotate a key, they create a replacement, switch the application, check its **Last used** time on the API access page, and revoke the old key.
- **Check before working.** `GET v1/capabilities` and `GET contributions/v1/capabilities` confirm access, the active profile, and the effective rights without sending library data or creating a draft.

## Key permissions

Members choose the permissions of each key. Only **Read** is selected by default.

| Permission | Allows | Lowest role |
|---|---|---|
| Read | Every Metadata Source API operation, Contribution API profile export and archive status with proof of a previous read | Reader |
| Confirm | Sending automatic file observations, confirming OSHash matches with optional consented technical details, reporting incorrect matches, reading one's own reports | Reader |
| Contribute | Previewing and submitting new records and edits, adding OSHashes and file versions, uploading images, requesting reassignment, archival, or reactivation | Contributor |
| Manage submissions | Drafts, following one's own submissions, feedback and replies, withdrawal | Contributor |

Revising a submission and submitting a draft need **Contribute and Manage submissions**. Contribution API discovery and record reads accept any one permission, so every key can learn its own rights. The [Contribution API guide](contribution-v1.md#authentication-and-key-permissions) lists the permissions of each operation, and its contract states them per operation as `x-metashare-permissions`.

| Application | Recommended permissions |
|---|---|
| pacanido library (Metadata Source connection) | Read |
| Library with [automatic observations](contribution-v1.md#automatic-match-observations) enabled | Read, Confirm |
| Confirming or reporting matches | Read, Confirm |
| Editor that submits and follows proposals | Read, Contribute, Manage submissions |

On every request the share intersects the key's permissions with the owner's **current** role and account restrictions. A demotion applies to the next request. A promotion never adds permissions to an existing key. An expired or revoked key answers 401 at once. Reviewing other members' submissions, resolving reports, merging records, and administering the share stay in the web app: no personal key reaches them, not even an Administrator's.

Use a dedicated source key, separate from the editor key. Adding Confirm alone does not enable feedback. Opt in separately for each library and source on a compatible pacanido server. Turn it off there to stop future reports or revoke the source key to disconnect. Without an allowed `observe_matches` action, continue using Read alone. [Example request and response](examples/contribution/11-match-observations.json).

## Download a profile in pacanido Server

Use the server's Read key for `GET contributions/v1/capabilities`. When `profile.exportAvailable` is true, fetch `GET contributions/v1/profile/export` from the same origin. Follow the [share and revision checks](contribution-v1.md#published-profile-export) before preview and again before applying the confirmed file. Keep manual import available for earlier shares.

A Standard share supports read-only Metadata Source access from any library profile. Explicitly enabling Metashare library mode in pacanido requires a confirmed profile choice even for Standard (`org.pacanido.standard`).

## Refresh existing links with Read

Check the optional Contribution discovery fields `recordReadProof` and `studioLogoArtwork` separately. Send `Prefer: include-read-proof` on batch reads when `recordReadProof` is true. [Backfill missing proofs once and omit them on downgrade](contribution-v1.md#read-proofs-and-studio-artwork). Compare the studio itself for changes to its [logo](metadata-source.md#studio-logos). Keep the source key at Read for both operations.

## Match files locally

Check Source discovery for `sync`, `syncCollections` containing `hashIndex` and `videoFetch`. Until all three are present, use Remote lookup. The [index walkthrough](metadata-source.md#local-matching-with-the-hash-index) and [example](examples/source/05-hash-index.json) cover the draft 9 workflow.

Compare local files only against a complete index. A `changes` response can replace a video, move a file to another ID, change confidence or delete an item. Apply all pages together. Use `records/batch` for groups of up to 50 matched IDs and `v1/video` for a single complete live video. Compare version IDs and hashes with the indexed item before linking. A client that has not opted into observations can do all of this with Read.

## Daily allowance

Each member has one request counter per UTC day, shared by all their keys and both APIs. The administrator sets the limit per role, 10,000 by default. Every request with a valid key counts once, whatever its result: discovery, lookups that miss, artwork, retries, and errors. Each page of up to 100 index items, each single video fetch, each batch of up to 50 matched records and each lookup batch of up to 100 hashes counts once. For example, looking up 1,000 files in ten full batches and loading 200 images costs 210 requests. Requests without a valid key, and requests the allowance refuses, do not count. The web app never counts.

Every counted response carries these headers, and so do 429 and 403 `api_access_disabled`:

| Header | Value |
|---|---|
| `X-RateLimit-Limit` | The daily limit of the member's current role |
| `X-RateLimit-Remaining` | Requests left today |
| `X-RateLimit-Reset` | The next reset, midnight UTC, in Unix seconds |
| `Retry-After` | For 429, seconds until midnight UTC. For a temporary 503, seconds to wait before retrying. |

- **Used up.** HTTP 429 `daily_limit_reached` until midnight UTC. Pause background work until `X-RateLimit-Reset`; checking earlier only returns 429.
- **Off for the role.** A role limit of 0 answers HTTP 403 `api_access_disabled` on every request. It is not temporary.
- **Changes.** A changed limit applies to the next request against the day's count. Changing roles or replacing a key keeps the count.

## Errors

Both APIs answer JSON error bodies with a stable `code` and an English `message`. Source API errors never repeat the submitted hashes. Contribution API errors add field and record references.

| Status | Meaning | Retry |
|---|---|---|
| 400 | Malformed request, unsupported field, invalid catalog cursor or date | No, fix the request |
| 401 | Missing, invalid, expired, or revoked key | No, use a valid key |
| 403 | The key or role lacks the permission, the account is restricted, or API access is off for the role | No |
| 404 | No match, unknown record, or no deliverable image | No |
| 409 | Contribution API: lock, stale revision, or reused operation ID | After refreshing |
| 410 | Expired or unusable index cursor or checkpoint | Restart the snapshot without a cursor |
| 413 | Contribution API: upload too large | No |
| 422 | Contribution API: validation failures, all reported together | After correcting |
| 429 | Daily allowance used up | After `Retry-After` |
| 503 | Temporarily unavailable | After `Retry-After` |

A temporary failure is never reported as a miss. The API guides list every code.

## Examples

Each example file holds one or more exchanges, each with the operation ID of its contract, the request, the response, and a note. They use placeholder keys such as `mshr_EXAMPLE_KEY_DO_NOT_USE`, which never match the real key format, fictional names, record IDs that start with `ex`, and synthetic OSHashes that identify no real file. A unit test validates the bodies against the contracts.

| Example | File |
|---|---|
| Read-only connection: discovery under the Standard and a custom profile, a match, a miss, missing permission, no key | [examples/source/01-read-only-connection.json](examples/source/01-read-only-connection.json) |
| Standard and custom profile downloads | [examples/contribution/12-profile-export.json](examples/contribution/12-profile-export.json) |
| Batch with mixed results: match, missing, retry, error, invalid batch | [examples/source/02-batch-mixed-results.json](examples/source/02-batch-mixed-results.json) |
| Video without a hash: browsing, exact ID search, date filters | [examples/source/03-video-without-hash.json](examples/source/03-video-without-hash.json) |
| Video without a hash: publishing and editing it | [examples/contribution/08-video-without-hash.json](examples/contribution/08-video-without-hash.json) |
| Multi-record contribution and a correction: a video with a new studio and person, corrected in the web app and revised by the client | [examples/contribution/01-m4-08-workflow.json](examples/contribution/01-m4-08-workflow.json) |
| Recovery after a lost response: retries with the same operation ID, after key rotation, and with different content | [examples/contribution/02-idempotent-retry.json](examples/contribution/02-idempotent-retry.json) |
| Local hash matching, selective fetch, updates and restart after 410 | [examples/source/05-hash-index.json](examples/source/05-hash-index.json) |
| Daily allowance: last request, used up, off for the role | [examples/source/04-daily-allowance.json](examples/source/04-daily-allowance.json) |

The [contribution examples](contribution-v1.md) also cover revision conflicts, validation errors, account restrictions, and file versions and matches.

## Privacy

Clients send only what the member chose to share: OSHashes for lookups, and the records, fields, images, and optional hashes of a contribution. Never send file names, paths, video bytes, library IDs, playback data, or private ratings. The share uses an unknown lookup hash only to answer the current request. It keeps no log, cache, or statistic of it.

## Versions and deprecation

- API versions evolve independently of Metashare releases. The path carries the major version (`v1/`, `contributions/v1/`), and discovery reports the contract version.
- Compatible additions are operations, optional request fields, response fields, capabilities, enumeration values, and error codes. Clients ignore what they do not know. The Contribution API guide lists [what a client must tolerate](contribution-v1.md#compatibility), with a fallback for each kind of unknown value.
- An incompatible change needs a new major path, such as `contributions/v2/`, beside the old one. The only exception is the Contribution API while it is a draft: incompatible changes between drafts are allowed and are announced in its [release notes](contribution-v1.md#release-notes) and in the Metashare release notes. Draft 3 is the candidate for **1.0.0**, as the [Contribution API guide](contribution-v1.md) states.
- The Metadata Source API follows pacanido's contract. A new pinned contract version is announced in the Metashare release notes.
- Deprecations are announced in this guide and in the release notes before removal. Each announcement names what replaces the deprecated part and the release that removes it.
- **Minimum period.** Before Metashare 1.0.0 there is no guarantee: a deprecated part can be removed as soon as its replacement exists, even in the release that announces the deprecation. From Metashare 1.0.0 on, at least one full minor release lies between the announcement and the removal. For example, a part announced as deprecated in 1.3.0 still works in 1.4.0 and is removed in 1.5.0 at the earliest. The period follows the Metashare release, not the version of an API contract. The Metadata Source API follows pacanido's contract, and drafts of the Contribution API may still change incompatibly, as described above.

| Deprecated | Replacement | Removed in |
|---|---|---|
| None | | |

## Client limitations

These belong to pacanido 0.1.0-rc.29, not to the share. Decision record 0023 tracks them, and the [Metadata Source API guide](metadata-source.md#earlier-remote-lookup-clients) describes this earlier client.

- **Rechecks.** pacanido's recheck asks again only about files without a match. Set a recheck interval so a file version added later is found. Imported videos are refreshed only when looked up again; lock a video you edited locally before you do that.
- **Large batches.** When matched documents are large, a batch can mark items `retry`. pacanido makes three attempts per item and then reports a failure. Run Recheck for those files; they are never marked unknown.
- **Used-up allowance.** After a 429, pacanido waits until the `Retry-After` time and then continues. If the limit is raised sooner, refresh the source in pacanido.

## Editor workflow

Read [the batch and validation contract](contribution-v1.md#editor-batches) and [example exchanges](examples/contribution/09-editor-batches.json). Check `contractVersion` in discovery first: a share that still reports draft 1 or draft 2 predates these operations. Use Metadata Source for selected hash lookups. Resolve selected records and batch-read their candidates. Ask the member about ambiguous names. Track revisions together with snapshot tokens for later checks. If discovery returns a different share or member identity, isolate the local queue and mappings.

### Propose a studio once

1. With Contribute and Manage submissions, validate and then explicitly submit `{"items":[{"ref":"studio-a","type":"studio","action":"create","document":{"name":"Northwind"}}]}`. Give the write a fresh operation ID. Store it locally for retries. Keep dependent videos local. A temporary ref works only inside its proposal.
2. For `submitted`, persist the returned submission ID and ref. Page through `GET /submissions`, then poll `GET /submission-changes?checkpoint=…`. Finish every page before advancing the checkpoint. Relist on 410. Reconcile unresolved IDs with `GET /submissions/{id}` after a lost event. While pending, including `awaiting_corrections`, pause the videos. Correct the same submission using its latest revision and preserve the ref. On rejection, withdrawal, closure, missing submission or removed ref, keep the videos blocked for member review.
3. For an approved submission find exactly one `submission.records[]` entry with ref `studio-a`, type `studio` and action `create`. Use its non-null `recordId`. For an authorized immediate `published` outcome use `recordIds["studio-a"]`. Recheck the published studio and any changed identity with the member. Never infer the mapping from a title, an array index or a pending ID.
4. For example, if the final ID is `exstudio00000001`, validate `{"items":[{"ref":"clip","type":"video","action":"create","document":{"title":"First Light","studioIds":["exstudio00000001"]}}]}`. Reuse that studio ID for later videos. Submit only selected work, each write with its own operation ID. Respect review, remaining capacity and daily limits. No server job submits the waiting videos.
