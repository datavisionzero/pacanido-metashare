# Metadata Source API

This is the read-only API under `https://<share>/api/v1/`. A **server** can synchronize the published hash index and fetch matching videos by ID. The **Editor** sends selected folders' OSHashes for lookup and searches published records before contributing. Both need **Read**.

Start with [installation and keys](integration-guide.md#install-the-clients). For the protocol, follow [discovery](#discovery), [index synchronization](#local-matching-with-the-hash-index) or [lookups](#lookups). See also [endpoints](#endpoints), [limits](#limits), [errors](#errors) and the [pinned contract](#protocol-version).

## Connect pacanido

### Bound library

Use the [draft 4 server build](integration-guide.md#client-limitations). Connect the API source without selecting libraries, then [preview and confirm the binding](integration-guide.md#bind-the-server) under **Libraries → your library → Settings → Metashare**. Review the share, account, profile and impact on other libraries first. **Local hash index** starts immediately and repeats every 15 minutes by default. Published descriptions replace placeholders. A probable match stays marked until the index reports it as exact.

The binding reads the published profile and follows known IDs through the [Contribution API](contribution-v1.md#server-workflow). The same Read key covers both. Changes to a person's name or a video's title can reach the player even when no hash has changed. [Match observations](contribution-v1.md#automatic-match-observations) need Confirm and a separate opt-in for this library and source.

### Standalone connection

Released Server 0.5.0 supports the index through this API. Its Contribution client rejects draft 4 (`read_unavailable`), so use a standalone source until you upgrade.

1. In **Metadata sources → Add source → Connect an API source**, supply the **API endpoint** ending in `/api/` and a Read key. Select your library, choose **Local hash index** under **Matching for selected libraries** and choose **Connect source**. Standard works with any library profile. For a custom profile, install the share's matching pacanido JSON export under **System → Profiles** and use it in the library.
2. On the connection's **Libraries** tab, find the library's **Local reference catalog**. Select **Hash index**, choose **Every 15 minutes** and **Save and sync now**. Wait for the first complete run.
3. Check the catalog and player. This mode fetches matched videos individually with `POST v1/video`. Use a binding for automatic profile updates and ongoing comparisons of known records.

### Existing connections and Remote lookup

An existing connection keeps its matching mode after an upgrade. Choose **Verify and refresh** on the connection. When [discovery](#discovery) offers the index, go to **Libraries**, set **Matching** to **Local hash index** and schedule **Hash index** as above.

Remote lookup sends hashes, including unknown ones, to the share. Use it with consent on older shares such as Metashare rc.3. After publication choose **Overview → Check unmatched files again** for files checked too early. A scan of 10,000 files takes about 100 full batches. Index mode checks for new matches on each complete update.

## Identify files in the Editor

[Connect the Editor](integration-guide.md#editor-workflow) directly to the share. **Assign Share** starts remote lookup for the folder, independent of the server's mode. A file needs at least 128 KiB for OSHash. Only hashes and per-request IDs belong in the lookup. Even a hash alone can identify a video.

For **Unmatched**, check the suggested search text before sending it. Search also finds videos without file versions. If the video exists, [add a version](contribution-v1.md#file-versions-and-matches). Otherwise [propose a new video](contribution-v1.md#editor-workflow) with the version. An independent version addition can match immediately. A proposed version waits for publication of the proposal. Manual review on a community share has no deadline. The server can play the placeholder throughout.

### Interrupted connections

An outage is different from a completed lookup that found nothing. The server keeps playing local files with the last available metadata and retries temporary failures. It keeps the last complete index through an interrupted update. The Editor can still work with local files. Wait for the share before deciding a video is missing, then **Rescan**. [Check the queue](integration-guide.md#if-the-share-is-unreachable) before retrying any contribution. For a permanent authorization failure check the key and member account.

## Connection

| Setting | Value |
|---|---|
| Base URL | `https://<your share>/api/` |
| Authentication | `Authorization: Bearer <API key>` on every request, discovery and artwork included |
| Key permission | **Read** |

Each member creates personal API keys on the **API access** page in the account menu. A key acts for its member. Blocking, suspending or deleting the member stops the key. Role changes apply on the next request. Every operation here requires Read.

The server never redirects an API request and sets no cookies for it.

## Discovery

Check the installed share before choosing how to match files. This example shows a share with artwork and the draft 9 index enabled.

```json
{
  "apiVersion": "1",
  "name": "Example share",
  "authentication": "bearer",
  "capabilities": ["hashLookup", "batchLookup", "catalog", "search", "artwork", "sync", "videoFetch"],
  "syncCollections": ["hashIndex"],
  "profiles": ["*"],
  "hashAlgorithms": ["oshash"],
  "maxBatchSize": 100,
  "collections": ["categories", "genres", "people", "sources", "studios", "tags", "videos"],
  "filters": { "videos": ["publishedOn"] }
}
```

- `artwork` appears only while the administrator has artwork switched on and object storage is configured. It disappears at once when artwork is switched off.
- `profiles` is `["*"]` while the Standard profile is active, because the share then returns only standard fields. With a custom profile it is the exact profile ID, and `profileRevisions` names the current publisher revision.
- OSHash is the only hash algorithm.
- Use index mode only with `sync`, `hashIndex` in `syncCollections` and `videoFetch`. Offer Remote lookup only if advertised and the member agrees to send hashes. A failed discovery is no basis for choosing either mode.

## Local matching with the hash index

Each Read key can download all the published OSHashes that a lookup would match. A library compares them on its own device. The share learns which published records the library requests. It receives no unknown hash for local matches or misses. A separate, optional [match observation](integration-guide.md#key-permissions) for a known match needs consent and Confirm.

1. Send `{"collection":"hashIndex","limit":100}` to `POST v1/sync`. The two fields are required. The only other accepted member is `cursor`. A request for `videos` or any other collection answers 400. There is no offline catalog copy.
2. Stage each `snapshot` page. An item holds a video ID and all its visible versions. Each version has a stable ID, `hashes.oshash` and `confidence`. Metashare sends `exact` or `probable`. In draft 9 a missing confidence means exact. A video without visible versions has no item.
3. While a page has `nextCursor`, pass it back as `cursor`. A final page has a `checkpoint` instead. Publish the entire snapshot and save its checkpoint together. Each run pins its result when it starts. A page omits any version that is no longer visible when read. The next update also repairs omissions if visibility has since returned.
4. For later polls send the checkpoint as `cursor`. Stage all `changes` pages before applying them. Replace each listed video completely, remove the IDs in `deleted` and save the new checkpoint. Each affected video appears once per run. A confidence change replaces an item. An unchanged index returns two empty arrays and a new checkpoint. Apply the whole update before resolving moved hashes.
5. On HTTP 410 discard the unfinished run and take a fresh snapshot without a cursor. Keep the last complete local result until its replacement is ready. A token belongs to one share, collection and generation. It lasts up to 30 days from the start of the run. A rebuild, including after a threshold change or restore, can invalidate it sooner. A replacement Read key on the same share can continue the run. On 429 or 503 retry the same page after `Retry-After`.

### Fetch matched videos and follow their records

**Bound server.** Send up to 50 distinct matched video IDs to [`POST contributions/v1/records/batch`](contribution-v1.md#bounded-record-reads). Check the returned version IDs and OSHashes against the index before linking files. Fetch linked records in further batches. Preserve each ID, revision, change token and optional read proof. Check all known IDs separately with `records/changes` even after an empty index update. Proofs belong to the key that obtained them. A replacement key can keep the index checkpoint and must acquire its own proofs.

A moved hash takes its file to the destination video. A withdrawn hash returns the file to a placeholder. A merge of records gives `merged` with `currentId` in a batch read. Check the surviving record before following it. A `missing` record alone does not authorize deletion. [Archive checks](contribution-v1.md#read-proofs-and-studio-artwork) can distinguish a directly addressed archive with a valid proof.

**Standalone source.** For one live video, send only `{"id":"exvideo000000001"}` to `POST v1/video`. The result is a complete `SyncVideo` document with the same version IDs and hashes as the index at the same instant. Check those pairs again before using it. If they differ, refresh the index. A video with no visible version has `versions: []`. An unknown, withheld, archived or merged-away ID gives the same 404. An extra request member gives 400.

See the [complete index and fetch exchanges](examples/source/05-hash-index.json).

## Lookups

- A match answers HTTP 200 with its confidence and the complete video document. The document carries only the matching version, without its version ID. The confidence is `exact` when the match has at least the share's minimum number of independent confirmations, including [opted-in file observations](contribution-v1.md#automatic-match-observations) through the Contribution API (0 by default, so every match starts `exact`) or was supplied by a Trusted Contributor, Moderator, or Administrator. Otherwise it is `probable`.
- An unknown hash, a blocked hash, a hash reserved for an archived video, and a hash of a withheld video all answer 404. They are indistinguishable.
- A batch holds 1 to 100 items with unique IDs from 0 to 99. It answers one result per ID in any order: `match`, `missing`, `error` for an invalid item, or `retry`.
- `retry` means the item could not be answered now. Either the database was briefly unavailable, or the match did not fit into this response (see [Limits](#limits)). Send the item again. A failure is never reported as `missing`.
- A malformed request, duplicate IDs, an ID outside 0 to 99, or more than 100 items answer HTTP 400.

The share never retains an unknown lookup hash in a table, log, cache, exception or error response. Publishing a file version is a separate, explicit write.

## Browsing and search

- All seven collections can be browsed and searched. Record IDs are stable. A merged record's retired ID still finds its survivor through an exact ID search.
- Videos are sorted by ascending release date. Undated videos come last, then videos are ordered by title and ID.
- `filters.publishedFrom` and `filters.publishedTo` on videos are inclusive dates in `YYYY-MM-DD`. They apply before paging. An invalid date, a reversed range, or a filter on another collection answers 400.
- A cursor belongs to its collection, query, and filters. A cursor reused with a different selection answers 400.
- A video without a file version appears with an empty `versions` array.

## Documents

A video item and a lookup match carry the video and each linked record once in its collection: credited people, studios, categories, genres, tags, and the source. The owner of a linked studio and the parent of a linked category are included, so a library can resolve them without a copy of the whole catalog. Changes to a linked person or studio appear in the next lookup or catalog read of every video that uses it.

The following fields are omitted from Source documents.

- empty optional fields
- alternative names and titles (aliases)
- technical file fields
- studio logos, which have no v1 field
- records and values hidden after a community content report
- artwork while it is switched off, and image uses that a moderator hid.

With artwork on, a person's `portrait` and each entry of a video's `previewImages` hold an opaque artwork ID. `GET v1/artwork/{id}` returns the static WebP image to a key with Read. It answers 404 for hidden uses, images that no published record uses, and while artwork is off.

Publication keeps every video's complete document within the single-result limit. A shared edit that would push a linked video past it is refused with `document_too_large` and names the video.

Before it commits, publication also validates each written record and every affected video document against the pinned pacanido contract and sidecar schema, which the server embeds from `docs/api/vendor/`, and refuses a document the schema does not accept with `schema_mismatch`, naming the record and field. String limits are counted in code points, as JSON Schema defines them. Each published artwork file must fit 16 MiB. A larger stored file is refused with `artwork_too_large`, naming the image.

### Studio logos

Metashare also accepts the visible use ID in a studio's `document.logoImageId` from [Contribution batch](contribution-v1.md#read-proofs-and-studio-artwork) on the same origin. Check `studioLogoArtwork: true` in Contribution discovery and `artwork` in Source discovery. The pinned Source document schemas and capability names stay unchanged. See the [Metashare artwork OpenAPI supplement](artwork.openapi.json).

For example, send `GET /api/v1/artwork/ExampleStudioLogo00001` with the same Read bearer key. A visible published use returns HTTP 200 with static `image/webp`, an ETag and `Cache-Control: private, no-cache`. Revalidate with `If-None-Match` on every reuse. A matching validator may return 304 only after authentication, quota and visibility checks. Never follow redirects. An upload, draft, hidden, replaced or archived use alone gives HTTP 404 even with a matching ETag:

```json
{"code":"artwork_not_found","message":"This artwork does not exist or is not available."}
```

A missing or invalid key gives 401, missing Read gives 403, exhausted allowance gives 429 and a storage outage gives 503. Each authenticated attempt within the allowance costs one request.

## Limits

| Limit | Value |
|---|---|
| Request body of any Source POST | 64 KiB, larger requests answer 400 `request_too_large` |
| Items per lookup batch | 100 (`maxBatchSize`) |
| Single lookup, video fetch and catalog or search page | 2 MiB |
| Lookup batch or index page | 8 MiB |
| Index cursor or checkpoint lifetime | Up to 30 days |
| Page size (`limit`) | 1 to 100 |
| Search query | 200 characters |
| Cursor | 1024 characters |
| Daily API requests | 10,000 per member by default, set per role |

A batch whose matches together exceed 8 MiB returns the matches that fit and marks the others `retry`. A catalog or search page that would exceed 2 MiB ends early and carries a `nextCursor`.

### Daily request allowance

Each page, batch or single request normally counts once, including misses and retries. The [counting rules and exceptions](contribution-v1.md#daily-request-limit) cover both APIs. All keys of a member share one allowance. It resets at midnight UTC.

A first snapshot of 100,000 indexed videos costs about 1,000 requests at 100 items per page. Each later page costs one request, including an empty update. A 15-minute interval with no changes costs 96 requests per day. Each single video fetch costs one more. A client reading 200 matched videos through the Contribution API can request them in four batches of 50, plus any linked records. Index reads and fetches add requests to the statistics. File comparison happens locally, so neither operation adds a hash check or contributes to the lookup hit rate.

The administrator sets the allowance per role under **Administration → Share settings → API access**. Zero turns API access off for that role: its requests answer 403 `api_access_disabled`. A lowered allowance applies to the next request. The web app is never limited by it.

Every counted response carries these headers:

| Header | Content |
|---|---|
| `X-RateLimit-Limit` | The member's daily allowance |
| `X-RateLimit-Remaining` | Requests left today |
| `X-RateLimit-Reset` | The next reset as Unix seconds (midnight UTC) |

Once the allowance is used up, requests answer 429 `daily_limit_reached` with `Retry-After` set to the seconds until midnight UTC.

## Errors

Error bodies are JSON with a stable `code` and an English `message`. They never repeat the submitted hashes.

| Status | Code | Meaning | Retry |
|---|---|---|---|
| 400 | `invalid_json`, `invalid_request`, `invalid_cursor`, `request_too_large` | Malformed request, unsupported field, invalid date, invalid catalog cursor, wrong field type or size, or a body over 64 KiB | No, fix the request |
| 401 | `authentication_required`, `invalid_api_key` | No key, or the key is invalid, expired, or revoked | No, use a valid key |
| 403 | `insufficient_scope` | The key lacks Read | No |
| 403 | `api_access_disabled` | The member's role has an allowance of zero | No |
| 403 | `account_inactive`, `account_suspended` | The member cannot use the share now | No |
| 403 | `acknowledgment_required`, `two_factor_enrollment_required`, `email_verification_required` | The member must first act in the web app: acknowledge a community document that fully restricts access, enroll in two-factor authentication, or verify the email address. A read-only acknowledgment keeps reading allowed | After the member acts |
| 403 | `share_under_review` | The share was restored from a backup and only Administrators can sign in until one reopens it | After the reopening |
| 404 | `no_match`, `video_not_found`, `artwork_not_found` | No match, no published video at that ID, or no deliverable image | No |
| 410 | `cursor_expired` | Unknown, damaged, foreign, expired or superseded index token | Start a new snapshot without a cursor |
| 429 | `daily_limit_reached` | The daily allowance is used up | After `Retry-After` |
| 503 | `temporarily_unavailable` | The database is unavailable or busy, or the index is awaiting repair | After `Retry-After` (5 to 30 seconds) |
| 503 | `storage_unavailable` | Image storage cannot be reached (artwork only) | After `Retry-After` |

A temporary failure is never reported as a miss.

## Endpoints

| Operation | Request | Capability |
|---|---|---|
| Discovery | `GET v1/capabilities` | Always |
| Single lookup | `POST v1/lookup` | `hashLookup` |
| Batch lookup | `POST v1/lookup/batch` | `batchLookup` |
| Browse | `POST v1/catalog` | `catalog` |
| Search | `POST v1/search` | `search` |
| Artwork | `GET v1/artwork/{id}` | `artwork` |
| Hash index | `POST v1/sync` | `sync` with `hashIndex` in `syncCollections` |
| Single video by ID | `POST v1/video` | `videoFetch` |

## Protocol version

| Item | Value |
|---|---|
| Protocol | Metadata Source API v1, contract **1.0.0-draft.9** |
| Metadata Source reference | pacanido **0.5.0**, commit `8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2` |
| `apiVersion` in discovery | `1` |
| Contract | [Protocol guide](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/metadata-source-v1.md), [OpenAPI 3.1](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/metadata-source-v1.json) with its [shared schema](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/sidecar-v1.schema.json), and the [Signal fixture](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/examples/metadata-source/fixture.json) |

The files under `vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/` are unmodified copies of the pinned upstream files with their [MIT licence](https://github.com/datavisionzero/pacanido/blob/8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/LICENSE). A unit test compares their checksums with the pins in `scripts/fetch-pacanido-refs.sh`. The upstream originals are at [the pinned commit](https://github.com/datavisionzero/pacanido/tree/8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts). The nightly conformance suite runs the pinned, unmodified pacanido contract test against a share.

The API is read-only. Contributions from external applications use the separate Contribution API under `contributions/v1/`.
