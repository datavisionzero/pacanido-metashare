# Metadata Source API

A Metashare share is a read-only metadata source for [pacanido](https://github.com/datavisionzero/pacanido) libraries and other compatible clients. Libraries can identify files by remote OSHash lookup or, when discovery offers it, by local comparison with the published hash index. Media files and paths never leave the library.

This guide covers what a share supports, its limits, and how to connect pacanido. The protocol itself is defined by pacanido. The [integration guide](integration-guide.md) covers what both APIs share, and its [examples](integration-guide.md#examples) show complete requests and responses.

## Protocol version

| Item | Value |
|---|---|
| Protocol | Metadata Source API v1, contract **1.0.0-draft.9** |
| Reference client | pacanido **0.5.0**, commit `8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2` |
| `apiVersion` in discovery | `1` |
| Contract | [Protocol guide](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/metadata-source-v1.md), [OpenAPI 3.1](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/metadata-source-v1.json) with its [shared schema](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/sidecar-v1.schema.json), and the [Signal fixture](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/examples/metadata-source/fixture.json) |

The files under `vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/` are unmodified copies of the pinned upstream files with their [MIT licence](vendor/pacanido-8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/LICENSE). A unit test compares their checksums with the pins in `scripts/fetch-pacanido-refs.sh`. The upstream originals are at [the pinned commit](https://github.com/datavisionzero/pacanido/tree/8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts). The nightly conformance suite runs the pinned, unmodified pacanido contract test against a share.

The API is read-only. Contributions from external applications use the separate Contribution API under `contributions/v1/`.

## Connection

| Setting | Value |
|---|---|
| Base URL | `https://<your share>/api/` |
| Authentication | `Authorization: Bearer <API key>` on every request, discovery and artwork included |
| Key permission | **Read** |

Each member creates personal API keys on the **API access** page in the account menu. A key acts for its member: blocking, suspending, or deleting the member stops the key, and role changes apply at the next request. Keys with only Confirm or Contribute do not read the catalog.

The server never redirects an API request and sets no cookies for it.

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

### Discovery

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
- Use index mode only when the share advertises all three parts shown above. A share without them supports Remote lookup.

### Local matching with the hash index

Each Read key can download all the published OSHashes that a lookup would match. A library compares them on its own device. The share learns which published records the library requests. It receives no unknown hash for local matches or misses. A separate, optional [match observation](integration-guide.md#key-permissions) for a known match needs consent and Confirm.

1. Send `{"collection":"hashIndex","limit":100}` to `POST v1/sync`. The two fields are required. The only other accepted member is `cursor`. A request for `videos` or any other collection answers 400. There is no offline catalog copy.
2. Stage each `snapshot` page. An item holds a video ID and all its visible versions. Each version has a stable ID, `hashes.oshash` and `confidence`. Metashare sends `exact` or `probable`. In draft 9 a missing confidence means exact. A video without visible versions has no item.
3. While a page has `nextCursor`, pass it back as `cursor`. A final page has a `checkpoint` instead. Publish the entire snapshot and save its checkpoint together. Each run pins its result when it starts. A page omits any version that is no longer visible when read. The next update also repairs omissions if visibility has since returned.
4. For later polls send the checkpoint as `cursor`. Stage all `changes` pages before applying them. Replace each listed video completely, remove the IDs in `deleted` and save the new checkpoint. Each affected video appears once per run. A confidence change replaces an item. An unchanged index returns two empty arrays and a new checkpoint. Apply the whole update before resolving moved hashes.
5. On HTTP 410 discard the unfinished run and take a fresh snapshot without a cursor. Keep the last complete local result until its replacement is ready. A token belongs to one share, collection and generation. It lasts up to 30 days from the start of the run. A rebuild, including after a threshold change or restore, can invalidate it sooner. A replacement Read key on the same share can continue the run. On 429 or 503 retry the same page after `Retry-After`.

Read matched videos in groups of up to 50 IDs with [`POST contributions/v1/records/batch`](integration-guide.md#refresh-existing-links-with-read). It accepts a Read key. Follow the returned IDs to read related records in further batches. A hidden or archived ID gives `missing`, and a merged ID gives `merged` with its current ID. To distinguish an archive, request a read proof while the record is published and use it with `records/changes`.

For one live video, send only `{"id":"exvideo000000001"}` to `POST v1/video`. The result is a complete `SyncVideo` document with the same version IDs and hashes as the index at the same instant. Check those pairs again before using it. If they differ, refresh the index. A video with no visible version has `versions: []`. An unknown, withheld, archived or merged-away ID gives the same 404. An extra request member gives 400.

See the [complete index and fetch exchanges](examples/source/05-hash-index.json).

### Lookups

- A match answers HTTP 200 with its confidence and the complete video document. The document carries only the matching version, without its version ID. The confidence is `exact` when the match has at least the share's minimum number of independent confirmations, including [opted-in file observations](contribution-v1.md#automatic-match-observations) through the Contribution API (0 by default, so every match starts `exact`) or was supplied by a Trusted Contributor, Moderator, or Administrator; otherwise it is `probable`.
- An unknown hash, a blocked hash, a hash reserved for an archived video, and a hash of a withheld video all answer 404. They are indistinguishable.
- A batch holds 1 to 100 items with unique IDs from 0 to 99. It answers one result per ID in any order: `match`, `missing`, `error` for an invalid item, or `retry`.
- `retry` means the item could not be answered now. Either the database was briefly unavailable, or the match did not fit into this response (see [Limits](#limits)). Send the item again. A failure is never reported as `missing`.
- A malformed request, duplicate IDs, an ID outside 0 to 99, or more than 100 items answer HTTP 400.

The share stores no hash that it does not know. Unknown hashes appear in no table, log, cache, exception, or error response.

### Browsing and search

- All seven collections can be browsed and searched. Record IDs are stable. A merged record's retired ID still finds its survivor through an exact ID search.
- Videos are sorted by ascending release date. Undated videos come last, then videos are ordered by title and ID.
- `filters.publishedFrom` and `filters.publishedTo` on videos are inclusive dates in `YYYY-MM-DD`. They apply before paging. An invalid date, a reversed range, or a filter on another collection answers 400.
- A cursor belongs to its collection, query, and filters. A cursor reused with a different selection answers 400.
- A video without a file version appears with an empty `versions` array.

### Documents

A video item and a lookup match carry the video and each linked record once in its collection: credited people, studios, categories, genres, tags, and the source. The owner of a linked studio and the parent of a linked category are included, so a library can resolve them without a copy of the whole catalog. Changes to a linked person or studio appear in the next lookup or catalog read of every video that uses it.

Documents leave out:

- empty optional fields;
- alternative names and titles (aliases);
- technical file fields;
- studio logos, which have no v1 field;
- records and values hidden after a community content report;
- artwork while it is switched off, and image uses that a moderator hid.

With artwork on, a person's `portrait` and each entry of a video's `previewImages` hold an opaque artwork ID. `GET v1/artwork/{id}` returns the static WebP image to a key with Read. It answers 404 for hidden uses, images that no published record uses, and while artwork is off.

Publication keeps every video's complete document within the single-result limit. A shared edit that would push a linked video past it is refused with `document_too_large` and names the video.

Before it commits, publication also validates each written record and every affected video document against the pinned pacanido contract and sidecar schema, which the server embeds from `docs/api/vendor/`, and refuses a document the schema does not accept with `schema_mismatch`, naming the record and field. String limits are counted in code points, as JSON Schema defines them. Each published artwork file must fit 16 MiB; a larger stored file is refused with `artwork_too_large`, naming the image.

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

Every authenticated request to the Metadata Source API or the Contribution API counts once against the member's daily allowance, whatever its result. Requests without a valid key do not count. All keys of a member share one allowance. It resets at midnight UTC.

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

## Connect pacanido

1. In Metashare, open **API access** in the account menu and create a key with the **Read** permission. Copy the secret now. You can only see it once.
2. In pacanido, open **Metadata sources → Add source → Connect an API source**. Enter the base URL `https://<your share>/api/` and the key. Leave the library selection empty and choose **Connect source**. This avoids starting Remote lookup before binding.
3. In pacanido Server 0.5.0, choose **Libraries → your library → Settings → Metashare** and select the connection. Choose **Preview binding**. Check the share, account, profile, library and matching mode. When both operations are advertised, the preview selects local index matching with a 15-minute interval.
4. Choose **Confirm binding**. Leave the server running. Files without a match keep their placeholders. A newly published version can match at the next update, even after the Editor is closed. Probable matches are marked until the index reports them as exact.

An existing binding in Remote lookup mode keeps its settings. In the source, choose **Verify and refresh**, select **Local hash index** for the library and schedule the **Hash index** collection.

**Remote lookup.** If the share or client lacks index mode, select Remote lookup. This sends OSHashes, including unknown ones, to the share. Configure a periodic recheck for unmatched files so a version published later can be found. A scan of 10,000 files takes about 100 full batches. When the allowance runs out, wait for the reset. If an administrator raises the limit sooner, refresh the source.

### Earlier Remote lookup clients

Observed with pacanido 0.1.0-rc.29 against a share by the client test suite. These are client behaviours, not share settings. Metashare decision record 0023 tracks them.

pacanido does:

- import custom-profile records once the same profile is installed, also a newer revision on a fresh installation;
- connect a library on another profile to a Standard share and import the standard fields;
- keep a `probable` match as a suggestion, and leave a video unchanged when its file is unknown;
- wait out a used-up allowance without marking files failed or unknown.

pacanido does not:

- **Refresh videos it already imported.** Recheck skips them. To get corrections, look the video up again in pacanido.
- **Protect local edits unless the video is locked.** Lock a video you edited locally before you look it up again; otherwise the lookup overwrites your edits. A locked video gets no notice of corrections.
- **Keep a video whose file moved to another video on the share.** A new lookup replaces the local video's title and credits with the other video's.
- **Recognize merged people.** The merged person's old local record stays.
- **Show a studio with an owner or a category with a parent in the editor's live search.** That search fails with 502. Lookups import them with their owner and parent.
- **Finish every large batch on its own.** After three attempts a deferred item can be marked failed. Run **Recheck** to process outstanding files.
