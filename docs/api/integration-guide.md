# Integration guide

Use one Metashare share for both applications. **pacanido Server** plays your files, matches them locally and keeps published metadata up to date. **pacanido Editor** on the Mac looks up files and sends the contributions you approve. Each connects directly to the share with its own key. They can run on different machines and at different times.

[Install the clients](#install-the-clients) · [Create keys](#connect) · [Bind a library](#bind-the-server) · [Contribute from the Editor](#editor-workflow) · [Check playback](#check-the-result) · [Recover after an outage](#if-the-share-is-unreachable) · [API examples](#examples)

| API | Path | Contract | Purpose |
|---|---|---|---|
| Metadata Source API | `v1/` | pacanido Metadata Source **1.0.0-draft.9**, [guide](metadata-source.md), [OpenAPI 3.1](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/metadata-source-v1.json) with its [shared schema](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/sidecar-v1.schema.json) | Read-only hash index sync, video fetch, lookups, browsing, search and artwork for pacanido libraries |
| Contribution API | `contributions/v1/` | **1.0.0-draft.4**, [guide](contribution-v1.md), [OpenAPI 3.1](contribution-v1.openapi.json) | Profile downloads, record reads, observations, proposals, file versions, reports and feedback |

For a private library, start with [a share of your own](https://github.com/datavisionzero/pacanido-metashare/blob/main/docs/Deployment.md#a-share-of-your-own). On a community share, ask for a member account with at least the Contributor role to try the Editor steps. A Reader can connect a server. For the guide matching the installed version, open **API access** on that share or fetch `https://<share>/api-docs/integration-guide.md`.

## Client limitations

These instructions use two **development builds**. Both accept Contribution drafts 3 and 4 and stable 1.x. Update the clients before upgrading a share from draft 3.

| Client | Revision | What works with this share |
|---|---|---|
| [pacanido Server](https://github.com/datavisionzero/pacanido/commit/61fe62a3e1e6559f618f80734e89da8d0debde40) | `61fe62a` | Library binding, local matching, profile and record updates, optional observations |
| [pacanido Editor](https://gitlab.com/pacanido/pacanido-editor/-/commit/b4c1a6caf4f0df8f0ab86689831d91639c33d390) | `b4c1a6c` | Lookup, publishing, submissions, versions and feedback. Building requires access to the Editor repository. |
| Released Server 0.5.0 | `8ce9300` | [Standalone Metadata Source](metadata-source.md#standalone-connection) including the index. Binding and observations need a newer build. |

Metashare 0.1.0-rc.3 offers Remote lookup and Contribution draft 3. Stay on that combination if your clients require draft 3. [Draft 4](contribution-v1.md#release-notes) removes `POST /records/resolve` (404). Search with `GET /records` and let the member choose a result. Read known IDs with `POST /records/batch` and `POST /records/changes`.

## Install the clients

Skip the build for each compatible client you already have. For a first run on an empty share of your own, the server repository includes two encodings of the same sample video. On a community share use only files you intend to identify and contribute. Keep a backup before binding an existing library.

### Server with Docker

Run in a new directory on a machine with Git and Docker. Use a fresh container name and data volume. If Metashare or another service already uses port 8080, publish `127.0.0.1:8081:8080` and use 8081 in both browser addresses below. For your own media, replace `$PWD/pacanido/samples/library` with its absolute directory, readable by UID 1000. Keep the `:ro` mount.

```sh
git clone --no-checkout https://github.com/datavisionzero/pacanido.git pacanido
git -C pacanido checkout --detach 61fe62a3e1e6559f618f80734e89da8d0debde40
docker build -t pacanido:61fe62a pacanido
docker run --detach --name pacanido-first --publish 127.0.0.1:8080:8080 \
  --volume pacanido-first-data:/data --volume "$PWD/pacanido/samples/library:/media:ro" \
  pacanido:61fe62a
```

1. On that machine open `http://127.0.0.1:8080` within 30 minutes. The first visitor can create the administrator. Use a passphrase of at least 15 characters. If setup has closed on an empty installation, run `docker restart pacanido-first`.
2. Sign in, choose **Libraries → Add library**, give it a name and add `/media` as the folder. Under **Access** grant the viewer read access, even if you use the administrator as the viewer.
3. Give the scanner at least a minute. The server waits for new files to stop changing before it analyzes them. Sign in at `http://127.0.0.1:8080/player.html`. A playable title derived from the file or folder name is a **Placeholder**. With the sample library, wait for both placeholders before binding.

### Editor on macOS

Use macOS 15 or later, full Xcode with Swift 6, Git and an SSH key with access to the GitLab project. If you have the pinned source archive, start in its extracted directory at `Scripts/build.sh`.

```sh
git clone --no-checkout git@gitlab.com:pacanido/pacanido-editor.git pacanido-editor
git -C pacanido-editor checkout --detach b4c1a6caf4f0df8f0ab86689831d91639c33d390
cd pacanido-editor
Scripts/build.sh
open ".build/Xcode/Build/Products/Release/pacanido Editor.app"
```

The local build is signed ad hoc by default. Allow Keychain access for the app you built. Make the same files available on the Mac, for example on a mounted volume. Paths may differ. The bytes of a given version must match.

## Connect

1. Sign in to Metashare. Open **API access** from the account menu, or **Account → Manage API keys**. Copy the final HTTPS base URL ending in `/api/`. Both the server container and the Mac must resolve the host and trust its certificate. Inside the container, `localhost` refers to the container itself. Avoid addresses that redirect.
2. Choose **Create key**, give it a recognizable name and select the permissions below. Copy the secret into that client before choosing **Done**. You see the secret only once. Repeat for the other client. A private share needs only one member.
3. Keep the two keys separate. To rotate one, create its replacement, switch that client, check **Last used** and revoke the old key. Protect the server's data volume and backups.

| Key | Select | Optional |
|---|---|---|
| Server | **Read** | Add **Confirm** only for [automatic match observations](contribution-v1.md#automatic-match-observations). Enable them separately per library and source. |
| Editor | **Read**, **Contribute**, **Manage submissions** | Add **Confirm** for incorrect match reports. |

For a custom client send `Authorization: Bearer <key>` with every request, including discovery. Never put keys in URLs. Append the relative paths in this guide to the base URL. Check `GET v1/capabilities` and `GET contributions/v1/capabilities` before sending library data. They require no browser session or cookie.

## Bind the server

1. Open **Metadata sources → Add source → Connect an API source**. Fill **API endpoint** and **API key** with the share URL and server key. Leave the libraries unselected and choose **Connect source**. This prevents a Remote lookup before binding.
2. Open **Libraries → your library → Settings → Metashare**. Select the **Server connection** and choose **Preview binding**. Check the share ID, member, profile, affected libraries and file count. Confirm that the proposed mode is **Local hash index**. Leave **Send match observations** off unless you want to send evidence of known matches.
3. Choose **Confirm binding** only when ready for the published profile and metadata to replace the library's descriptions. If the preview has changed (`stale_review`), preview again. Leave the server running. Check **Last check** and **Next library check** in the library's Metashare settings.

### Download a profile in pacanido Server

Preview downloads the profile with the server's Read key when `profile.exportAvailable` is true. Otherwise choose **Import the profile file manually** and supply the share's official pacanido JSON export. Review the choice even for Standard (`org.pacanido.standard`). Later revisions of the same profile install automatically. A different profile ID requires a fresh review. See [profile export checks](contribution-v1.md#published-profile-export).

### Match files locally

The server downloads the [published index](metadata-source.md#local-matching-with-the-hash-index) immediately and every 15 minutes by default. It compares OSHashes locally and reads just the matching videos and their linked records. Unknown hashes stay on the server. Every Read key can see the published hashes. The share sees which IDs the server reads. If discovery lacks index support or you have an older connection, review the [matching options](metadata-source.md#connect-pacanido) before sending any hashes.

### Refresh existing links with Read

A title correction can leave the index unchanged. In a bound library, a second check compares the linked records, including people and studios, and fetches changes. It uses [read proofs and studio artwork](contribution-v1.md#read-proofs-and-studio-artwork) when offered. Matching and these checks work with Read alone.

## Editor workflow

1. Choose **Connect Share…**, enter the same URL under **API root**, paste the Editor key into **Member key** and choose **Verify and Connect**. The key goes into Keychain.
2. Choose **Add Folder…** and select the folder. In the example it is `pacanido/samples/library`. Check its contents before continuing. **Assign Share sends OSHashes, including unmatched ones**, even when the server uses a local index. A hash can identify a video. File names, paths and video bytes stay local.
3. Select the account under **Share** and confirm **Assign Share**. Choose **None** to stop lookups for the folder. A file under 128 KiB has no OSHash. For **Matched** or **Probable**, check the published video. For a wrong link, use **Report Incorrect Match…** with Confirm.
4. Under **Unmatched**, select a file such as `signal-320.mp4`. Choose **Contribute…** and remove private text from the suggested title before **Search**. Search sends that text to the share. A video can already exist without a file version.
5. If the right video exists, choose **Add Version…** and check the destination, OSHash and technical fields. **Publish Now** attaches an available version immediately. If the video is new, choose **Propose New Video…**, review title, date and required fields, then **Validate and Review**. Inspect duplicates and outgoing data before **Publish Now** or **Submit for Review**.

### Check the result

- **On your own share**, the first Administrator can publish an ordinary new video immediately with direct publication enabled. Look in **Catalog & Queue… → Queue** for the receipt. **Rescan** to confirm the match. Search for that published title when adding `signal-480.webm` as a second version. It belongs to the same video.
- **On a community share**, a Contributor normally waits for a reviewer. **In review** means the video and the versions in that proposal are still private. Manual review has no deadline. Some shares allow timed approval for eligible submissions. Use **Catalog & Queue… → Feedback & Drafts** or **My contributions** on the web to read feedback and revise the same submission. Wait for approval before adding a second version to a proposed video.
- **In the player**, the placeholder is playable during review. After publication the next successful index update can identify the file with the Editor closed. The 15-minute default describes polling only. Review, retries, a large library or the daily limit can extend the wait. A probable match stays marked until confidence changes. For a correction, open **Catalog & Queue… → Catalog → Edit…** or edit on the share. The bound server follows the published record.

On a one-member share use the web moderation tools for direct archival, reactivation, version removal or transfer of a reserved hash. Give a reason. A personal key cannot approve its owner's requests.

## If the share is unreachable

| Client | During the interruption | When service returns |
|---|---|---|
| Server | The library retains its last metadata. Local playback and placeholders still work. The server schedules a retry. | Check the next library check and index status. For a revoked key, lost Read permission or changed share, member or profile identity, fix the connection and preview the binding again. |
| Editor | Local file tools still work. A failed lookup gives no evidence that a video is missing. Leave uncertain submissions in **Queue**. | **Rescan**. For approved work never sent choose **Send Approved Request**. If delivery is uncertain, check the share first, then use **Retry Original Request** with the saved operation ID and body. |

The Editor stops retrying 23 hours after the first attempt. The share retains [operation receipts](contribution-v1.md#operation-ids-and-safe-retries) for 24 hours. After that, verify the result before starting any new operation. For HTTP 429 wait for the [daily reset](#daily-allowance).

## Building an integration

Use the [Metadata Source guide](metadata-source.md) for sync, lookup and search, and the [Contribution guide](contribution-v1.md) for published records, versions and review. For example, a studio proposed separately must have a permanent ID before another proposal can refer to it.

### Propose a studio once

1. With Contribute and Manage submissions, validate and then explicitly submit `{"items":[{"ref":"studio-a","type":"studio","action":"create","document":{"name":"Northwind"}}]}`. Give the write a fresh operation ID. Store it locally for retries. Keep dependent videos local. A temporary ref works only inside its proposal.
2. For `submitted`, persist the returned submission ID and ref. Page through `GET /submissions`, then poll `GET /submission-changes?checkpoint=…`. Finish every page before advancing the checkpoint. Relist on 410. Reconcile unresolved IDs with `GET /submissions/{id}` after a lost event. While pending, including `awaiting_corrections`, pause the videos. Correct the same submission using its latest revision and preserve the ref. On rejection, withdrawal, closure, missing submission or removed ref, keep the videos blocked for member review.
3. For an approved submission find exactly one `submission.records[]` entry with ref `studio-a`, type `studio` and action `create`. Use its non-null `recordId`. For an authorized immediate `published` outcome use `recordIds["studio-a"]`. Recheck the published studio and any changed identity with the member. Never infer the mapping from a title, an array index or a pending ID.
4. For example, if the final ID is `exstudio00000001`, validate `{"items":[{"ref":"clip","type":"video","action":"create","document":{"title":"First Light","studioIds":["exstudio00000001"]}}]}`. Reuse that studio ID for later videos. Submit only selected work, each write with its own operation ID. Respect review, remaining capacity and daily limits. No server job submits the waiting videos.

## Key permissions

Members choose the permissions of each key. Only **Read** is selected by default.

| Permission | Allows | Lowest role |
|---|---|---|
| Read | Metadata Source including the complete hash index, published profiles, record reads and proof-based archive checks | Reader |
| Confirm | Sending automatic file observations, confirming OSHash matches with optional consented technical details, reporting incorrect matches, reading one's own reports | Reader |
| Contribute | Validating and submitting new records and edits, adding OSHashes and file versions, uploading images, requesting reassignment, archival, or reactivation | Contributor |
| Manage submissions | Drafts, following one's own submissions, feedback and replies, withdrawal | Contributor |

Revising a submission and submitting a draft need **Contribute and Manage submissions**. Contribution API discovery and record reads accept any one permission, so every key can learn its own rights. The [Contribution API guide](contribution-v1.md#authentication-and-key-permissions) lists the permissions of each operation, and its contract states them per operation as `x-metashare-permissions`.

On every request the share intersects the key's permissions with the owner's **current** role and account restrictions. A demotion applies to the next request. A promotion never adds permissions to an existing key. An expired or revoked key answers 401 at once. Reviewing other members' submissions, resolving reports, merging records, and administering the share require the web app, even for an Administrator.

## Daily allowance

Each member has one request counter per UTC day, shared by all their keys and both APIs. The administrator sets the limit per role, 10,000 by default. Discovery, misses, artwork, retries and errors normally count once each. Each page of up to 100 index items, each single video fetch, each batch of up to 50 matched records and each lookup batch of up to 100 hashes counts once. For example, looking up 1,000 files in ten full batches and loading 200 images costs 210 requests. See [which refusals count](contribution-v1.md#daily-request-limit). The web app never counts.

Every counted response carries these headers, and so do 429 and 403 `api_access_disabled`:

| Header | Value |
|---|---|
| `X-RateLimit-Limit` | The daily limit of the member's current role |
| `X-RateLimit-Remaining` | Requests left today |
| `X-RateLimit-Reset` | The next reset, midnight UTC, in Unix seconds |
| `Retry-After` | For 429, seconds until midnight UTC. For a temporary 503, seconds to wait before retrying. |

- **Used up.** HTTP 429 `daily_limit_reached` until midnight UTC. Pause background work until `X-RateLimit-Reset`.
- **Off for the role.** A role limit of 0 answers HTTP 403 `api_access_disabled` on every request. It is not temporary.
- **Changes.** A changed limit applies to the next request against the day's count. Changing roles or replacing a key keeps the count.

## Errors

Both APIs return JSON error bodies with a stable `code` and an English `message`. Source API errors never repeat the submitted hashes. Contribution API errors add field and record references.

| Status | Meaning | Retry |
|---|---|---|
| 400 | Malformed request, unsupported field, invalid catalog cursor or date | No, fix the request |
| 401 | Missing, invalid, expired, or revoked key | No, use a valid key |
| 403 | The key or role lacks the permission, the account is restricted, or API access is off for the role | No |
| 404 | No match, unknown record, or no deliverable image | No |
| 409 | Contribution API: lock, stale revision, or reused operation ID | After refreshing |
| 410 | Expired or unusable sync or submission checkpoint | Restart the index snapshot or relist submissions |
| 413 | Contribution API: upload too large | No |
| 422 | Contribution API: validation failures, all reported together | After correcting |
| 429 | Daily allowance used up | After `Retry-After` |
| 503 | Temporarily unavailable | After `Retry-After` |

A temporary failure is never reported as a miss. The API guides list every code.

## Examples

These requests use placeholder keys, fictional names and synthetic hashes. Tests validate their bodies against the contracts.

| Task | Exchanges |
|---|---|
| Connect and check rights | [Discovery and lookup](examples/source/01-read-only-connection.json), [profile export](examples/contribution/12-profile-export.json) |
| Keep a library current | [Index, fetch and restart](examples/source/05-hash-index.json), [record batches](examples/contribution/09-editor-batches.json), [read proofs](examples/contribution/13-read-proof.json) |
| Identify a file | [Mixed lookup results](examples/source/02-batch-mixed-results.json), [search without a hash](examples/source/03-video-without-hash.json), [observations](examples/contribution/11-match-observations.json) |
| Contribute | [Video, studio, person and correction](examples/contribution/01-m4-08-workflow.json), [video without a hash](examples/contribution/08-video-without-hash.json), [versions and reports](examples/contribution/07-matches.json) |
| Recover | [Lost response](examples/contribution/02-idempotent-retry.json), [stale revision](examples/contribution/03-revision-conflict.json), [field errors](examples/contribution/04-field-validation-error.json), [validation](examples/contribution/10-validation.json) |
| Handle limits | [Daily allowance](examples/source/04-daily-allowance.json), [exhaustion](examples/contribution/05-exhausted-allowance.json), [account restriction](examples/contribution/06-restricted-account.json) |

## Privacy

Send only selected search text, lookups and approved contributions or observations. Keep file names, paths, video bytes, library IDs, playback activity and ratings on the member's device. The share uses an unknown lookup hash only for the current response. It keeps no log, cache or statistic of it.

## Versions and deprecation

- API versions evolve independently of Metashare releases. The path carries the major version (`v1/`, `contributions/v1/`), and discovery reports the contract version.
- Compatible additions are operations, optional request fields, response fields, capabilities, enumeration values, and error codes. Clients ignore what they do not know. The Contribution API guide lists [what a client must tolerate](contribution-v1.md#compatibility), with a fallback for each kind of unknown value.
- Incompatible changes to a stable contract need a new major path beside the old one. Contribution drafts can still change incompatibly. See the [Contribution release notes](contribution-v1.md#release-notes) and the Metashare release notes.
- The Metadata Source API follows pacanido's contract. A new pinned contract version is announced in the Metashare release notes.
- Deprecations are announced in this guide and in the release notes before removal. Each announcement names what replaces the deprecated part and the release that removes it.
- **Minimum period.** Before Metashare 1.0.0 there is no guarantee. A deprecated part can be removed as soon as its replacement exists, even in the release that announces the deprecation. From Metashare 1.0.0 on, at least one full minor release lies between the announcement and the removal. For example, a part announced as deprecated in 1.3.0 still works in 1.4.0 and is removed in 1.5.0 at the earliest. The Metashare release determines this period. The Metadata Source API follows pacanido's contract, and drafts of the Contribution API may still change incompatibly, as described above.

| Deprecated | Replacement | Removed in |
|---|---|---|
| None | | |
