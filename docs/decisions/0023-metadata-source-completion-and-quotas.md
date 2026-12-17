# 0023 Metadata Source completion, daily API allowance, and conformance

**Status** — Accepted, with proposed product decisions at the end. The maintainer accepted the open items for 0.1.0-rc.1 on 2026-12-17, see [0033](0033-maintainer-decisions-for-the-first-release-candidate.md).

**Date** — 2026-12-15

## Context

M4 completes the read-only [Metadata Source API](../../Vision.md#connecting-a-library) against pacanido Metadata Source **1.0.0-draft.8** (pacanido 0.1.0-rc.29, commit `daa6daba603aa6730abb2e0ded95e8aec8b38c1e`). Acceptance cases M4-03 to M4-07, the source side of M4-10, and the server side of M4-12 apply. Earlier records set the ground:

- [0009](0009-catalog-contribution-and-source-api-details.md): cursors, batch errors, usage aggregates, and discovery.
- [0017](0017-image-storage-and-artwork.md): image uses with their own IDs and visibility, delivery through the application.
- [0020](0020-history-restoration-and-merges.md): retired IDs that resolve to the survivor.
- [0021](0021-content-reports-and-restrictions.md): withheld records and hidden values in one read filter.

The member-facing guide is [docs/api/metadata-source.md](../api/metadata-source.md).

## Decision

### Complete documents through one loader

`SourceDocumentLoader` builds every source document: catalog and search items, single matches, and batch matches. It applies the content restrictions, the artwork setting, hidden image uses, and the active profile once per request.

- A video document carries each linked record once in its collection, with only direct credits and direct links in `credits` and `associatedIds`. The owner of a linked studio and the parent of a linked category are loaded in a second round and included, so the pinned client can resolve them without a synchronized copy.
- A link to a record that is not published or is withheld is dropped from the document, including `sourceId`, `ownerPersonId`, and `parentId`. The client never receives a dangling reference.
- A lookup match is the complete document with `versions` reduced to the matching version without its ID (`SourceDocuments.MatchOf`). Catalog items keep all published versions with their IDs.
- Artwork: `previewImages` lists the visible gallery images as `{ id, path }` with the image use ID as both values. `primaryPreviewImageId` names the cover when it is in the gallery. A person's `portrait` is the portrait use ID. Studio logos have no v1 field and stay out.
- Alternative names and titles, technical file fields, and empty optional values stay out (unchanged from 0009).

### Size limits at publication

Publication measures each affected video's complete document against `BatchBudget.DocumentLimit`. That is the 2 MiB single-result limit minus 2,048 bytes, which covers the match envelope and the page reserve. A shared edit of a linked person or studio that would push any video past it is refused with `422 document_too_large` and names the video. A batch measures match sizes with a counting writer and serializes only the matches that fit the 8 MiB budget. A batch of 100 large matches therefore holds at most one response in memory, not 100 serialized documents. The rest are `retry`, never `missing`.

### Artwork delivery

`GET v1/artwork/{id}` takes an image use ID and is counted like every API request. Each request rechecks:

- that artwork is on and storage is configured;
- that the use is not hidden;
- that its purpose is a video gallery image or a portrait;
- that at least one published, non-withheld record of the matching type still references it after the restriction filter.

Anything else is `404 artwork_not_found`. The server streams the stored WebP and never redirects. `artwork` is advertised only while the setting is on and storage is configured.

### Daily API allowance

- Settings `api.daily_limit.<role>` for reader, contributor, trusted_contributor, moderator, and administrator. Each defaults to 10,000 and ranges from 0 to 10,000,000. They appear in the group **API access** of the share settings.
- Table `api_request_allowance` (migration `202612151700_api_request_allowance.sql`) has one row per member: `member_id`, `day`, `requests`. A single statement counts a request atomically. It inserts the row, resets it on a new UTC day, or increments it while it is below the limit, and returns nothing once the limit is reached. Two keys in parallel can never exceed the limit, because PostgreSQL serializes the upsert on the member row. The table is in `BackupTables.Included`. The member deletion handler removes the row, and the M2-07 schema test classifies `member_id` as removed.
- `DailyApiAllowance` is an `IApiRequestCheck` and runs in the API key filter after authentication. It therefore applies to the Source API and the Contribution API route groups without change. `M4DailyLimitTests` shows this with real Contribution API reads, a write, and its idempotent replay counted against the same member counter as source requests. Web routes never pass through it. `GET /api/web/account/api-usage` reports limit, used, remaining, and reset time to the member.
- Every authenticated request counts once, whatever its outcome. A request without a valid key does not count. A request refused because the role's limit is zero (`403 api_access_disabled`) or the allowance is used up (`429 daily_limit_reached`) does not count either.
- Responses carry `X-RateLimit-Limit`, `X-RateLimit-Remaining`, and `X-RateLimit-Reset` (Unix seconds of the next midnight UTC). A 429 adds `Retry-After` with the seconds until midnight UTC. pacanido honours a `Retry-After` of up to 24 hours.

### Outages answer 503

`ServiceOutage` classifies the following as a temporary outage:

- PostgreSQL connection and resource errors: SQL state classes `08`, `53`, `57P`, and `58`, plus `55P03` lock timeout, `57014` query cancelled, and `55000` database not accepting connections;
- other Npgsql errors, socket errors, and timeouts;
- object storage errors.

The error handler answers `503 temporarily_unavailable` with `Retry-After: 30` on every route. Before, such a failure was a 500. The log entry is a warning with the sanitized exception (types and frames only, through `LookupBoundary.Sanitize`) and the SQL state. Lookups keep their own shorter retry hint of 5 seconds for a failing lookup query, and batch items become `retry`. A stopped database container therefore answers 503 on every source path, discovery and artwork included, and never a miss. The code matches the existing lookup code.

### Fixed IDs for conformance without a production route

Record creation asks `IRecordIdSource` for each new ID. The server registers `RandomRecordIds`. The private fixture host (`tests/Metashare.TestHost`, decision 0006) replaces it with `FixtureRecordIds`. That source hands out a fixed ID once for a reference armed through `POST /test-host/fixtures/record-ids`, and random IDs otherwise. The fixture records go through normal publication, sorting, and validation. The release server has neither the type nor the route, and the CLI has no import or seed command. An extended test checks the endpoints, the CLI help, and the Dockerfile's release stages.

### Conformance suite

`scripts/extended-tests.sh conformance` runs `PacanidoConformanceTests`:

1. It starts a share with the fixture record IDs, storage, and artwork on, and loads the pinned Signal fixture as published records.
2. It exposes the share on a loopback port through a small proxy, because the suite accepts plain HTTP only on loopback.
3. It runs the pinned, unmodified `tests/metadata-source-contract.py --url` in a `python:3.13-slim` container on the host network, with pinned dependencies from `tests/conformance/requirements.txt`.

The host needs Docker alone. The nightly workflow runs it as its own matrix entry. Pushes, pull requests, and tags never run it.

### Published contracts

The pinned OpenAPI contract, its shared schema, the protocol guide, the Signal fixture, and the upstream MIT licence are vendored unmodified under `docs/api/vendor/pacanido-<commit>/`. The vision requires publishing the contracts with each release. A unit test compares their SHA-256 values with the pins of `scripts/fetch-pacanido-refs.sh`.

## Client dependencies

These depend on pacanido, not on the share. The share's side is demonstrated by the extended tests named in the [M4 verification record](../verification/M4.md). The client side was observed with the real pinned client: pacanido 0.1.0-rc.29, commit `daa6dab`, built unmodified from that commit. The suite is `scripts/extended-tests.sh client`, and the evidence with the observed outputs is in the [M4 verification record](../verification/M4.md#client-observations) (M4-11 to M4-13).

| Dependency | Share side | Client side at 0.1.0-rc.29 (observed) |
|---|---|---|
| Profile files and revisions | The export carries `publisherRevision`. Discovery and profile-dependent documents carry the minimum revision | **Works.** A fresh installation imports revision 3 directly. Revisions 1 → 2 → 3 upgrade in place. Connecting is refused while an older revision is installed. A library on another profile uses a Standard share and receives standard fields. Title-only documents without `profileId` import into a custom-profile library |
| Automatic refresh of imported metadata | Documents always reflect current linked records (M4-07 test) | **Not supported.** The weekly or monthly recheck re-asks only files without a match. An applied file is asked again only when the administrator hands its video over to the source again, which overwrites the video unless it is locked. The guide recommends the weekly recheck for new versions and explains the first-version delay |
| Local edits and update notices | Not involved | **Only the lock protects.** A locked video refuses the re-lookup and gets no update notice. An edit without the lock is overwritten by the next applied match. pacanido records no edit state |
| Ambiguous and missing matches | `probable` confidence; a miss is 404 or `missing` | **Preserved.** A probable match becomes a suggestion, and a miss leaves the local video intact |
| Reassigned matches | The file's lookup returns the other video's document and ID | **Not preserved.** pacanido applies the other video's document to the existing local video, which keeps its ID and takes the new title and credits |
| Merge recognition | A retired ID resolves to its survivor in exact search; catalog lists only the survivor | **Not recognised.** pacanido stores no remote record ID from automatic matching and binds people by external ID or name. The survivor is linked under its own name, and the retired person's local record stays |
| Alias import | Aliases are not part of source v1 and are left out | No v1 field exists |
| Large batch retries | Deferred matches are `retry` and finish in later rounds within 8 MiB (M4-12 test) | **Three attempts, no smaller groups.** With 100 matches near 2 MiB, every response carried four matches (about 7.4 MiB). The first automatic cycle applied 12 files and failed 88 with "The source was unavailable after three attempts.", never as misses. Eight manual reruns (Recheck) finished the library |
| Standalone owner and parent resolution | Studio owners and category parents are included in each video document; search returns `ownerPersonId` and `parentId`, and exact-ID search returns the related record | **Resolved inside video documents only.** A lookup import links the local owner and parent. A live search result for a studio with an owner or a category with a parent fails the whole request with 502, because pacanido never fetches the related record by exact ID and Metashare offers no synchronized copy |
| Daily allowance | 429 with `Retry-After` until midnight UTC | **Honoured.** After a refused batch pacanido waits the full `Retry-After` (capped at 24 hours), sends nothing more, and marks no item failed or missing. A raised limit does not wake it; Refresh of the source does. The stop after five fully failed requests in a row was not reached, because the client waits instead of retrying. The guide's note that an exhausted allowance can pause a connection until reset holds |

## Proposed product decisions

1. **Discovery and artwork count against the allowance and can answer 429 and 503.** Example: a member who has used up the allowance gets 429 for `GET v1/capabilities` and for artwork, although the pinned contract lists neither status for those operations. *Assumption:* the vision counts every authenticated request, and a client treats unexpected statuses as failures. *Recommendation:* keep; propose the statuses upstream.
2. **A role with a zero allowance answers 403, not 429.** Example: an Administrator sets the Reader allowance to 0; Rhea's key answers `403 api_access_disabled` immediately, and the refused requests are not counted. *Assumption:* 0 means the role has no API access, which is not a temporary condition. *Recommendation:* keep.
3. **Refused requests are not counted.** Example: with an allowance of 8, Rhea's ninth to twelfth requests answer 429 and her usage stays at 8. *Assumption:* counting refusals would only move the reset further away for a client that keeps retrying. *Recommendation:* keep.
4. **The allowance resets at midnight UTC, not 24 hours after first use.** Example: a member who reaches the limit at 23:50 UTC can continue at 00:00 UTC. *Assumption:* one visible reset time is easier to explain and to show. *Recommendation:* keep.
5. **Outages answer 503 with a 30-second retry hint on every route, including the web API.** Example: while PostgreSQL restarts, the web app shows a temporary error instead of a generic server error. *Assumption:* every outage is temporary to the caller. Operators see the warning with the SQL state in the log. *Recommendation:* keep.
   *Update (M6-09 review):* a temporary failure while a lookup reads the catalog (`temporarily_unavailable` from `LookupService` and the web `IdentifyService`) answers with a 5-second hint; every other outage answers with 30 seconds (`ServiceOutage`). The [Metadata Source API guide](../api/metadata-source.md) gives the range.
6. **Artwork IDs are image use IDs.** Example: hiding one use of an image removes that artwork ID from documents and makes it answer 404, while another use of the same file stays deliverable. *Assumption:* uses are moderated individually (0017). *Recommendation:* keep.
7. **A dangling reference is dropped instead of refusing the document.** Example: a video's source is archived; its documents leave out `sourceId` and the source record. *Assumption:* the client cannot resolve the ID anyway, and the rest of the document stays useful. *Recommendation:* keep.

## Notes from the closure of the reconciliation (2026-12-16)

**Publication validates the published representation against pacanido's pinned schema** (reconciliation item 10). Until now only the size limits of the published documents were checked, so a document the pinned contract refuses could still be published and then break clients. Every publication now validates each written record inside its transaction, before commit, and a refusal rolls the whole publication back.

- **Video documents** are validated as `SyncVideo` with their linked records, and the lookup answer as `Match`, both from the vendored metadata source contract, under the profile the publication uses.
- **People, studios, classifications, and sources** are validated against their definition in the vendored sidecar schema.

The vendored contracts in `docs/api/vendor/pacanido-daa6daba603aa6730abb2e0ded95e8aec8b38c1e/contracts/` are embedded in the server assembly. A build target fails when either file is missing, and the Dockerfile copies them. So the check works offline and without a sibling checkout.

- **Library.** We use JsonSchema.Net (2020-12, the draft the contracts declare). It counts `maxLength` in text elements, while JSON Schema counts code points. A second pass therefore checks every string property that has a schema `maxLength` in code points. Example: a title of 300 letters, each with a combining accent, is 300 text elements but 600 code points. It passes Metashare's own 300-character limit and is refused with `schema_mismatch` on `title`.
- **Refusals.** A refusal is 422 `schema_mismatch` naming the record, its ref, and the field.
- **Artwork size.** An artwork file over 16 MiB is refused with 422 `artwork_too_large`, naming the image ID, the record, and the field. The size checked is that of the stored, optimized file, which is what clients download. Optimized uploads are far smaller in practice, so this guards against a later change of the optimizer more than against today's uploads.

The Contribution API contract (error codes), its guide, and the Metadata Source guide were updated with the change. `ClosurePublicationCheckTests` (two tests) fail without the checks. `PublishedRepresentationSchemaTests` cover the validator itself.

**The same check at preview and submission (second closure round, 2026-12-16).** The check ran only in `PublicationService`, so a submission the schema refuses waited in the queue and failed with `schema_mismatch` when a Moderator approved it, and the contributor never learned of it. The check now lives in `PublishedRepresentationCheck`, and two callers run it:

- **The proposal evaluator** runs it as its last step, once the proposal has no other error, at preview, submission, revision, direct publication, and in the reviewer's view. It builds the state the proposal would publish: the documents under their final IDs, placeholders of the same length for new records (so the measured size is the size it will have), and each video's file versions after the proposal's removals, corrections, and additions. A failure is an issue with the code (`schema_mismatch`, `document_too_large`, `artwork_too_large`), the `ref`, and the `field`. When the failing document is a published video outside the proposal, reached through a linked record that grows, the issue carries that video's `recordId`, and the web preview links to it. Submission through the web app needs a valid preview and therefore cannot pass. The Contribution API, where the preview is optional, refuses a submission or direct publication with 422 and the same code and details as publication.
- **Publication** runs it again against the rows as written, before it commits, because the catalog can change between submission and approval. Its evaluation skips the earlier copy (`RepresentationCheckedAfterWrite`), so an approval runs the check once.

`ClosurePublicationCheckTests` (preview, web, and Contribution API; approval still refused when a file changed after submission), `WriteGuardAndCatalogTests.A_shared_record_change_that_would_push_a_video_past_two_mebibytes_is_refused_at_publication` and `M4SourceApiTests.A_video_document_follows_changes_of_linked_records_and_carries_only_supported_fields` (the preview names the video), and Vitest `contributions.test.tsx` "shows a refusal of the published representation at preview…" cover it.
