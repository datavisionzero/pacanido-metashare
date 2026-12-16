# 0009 Catalog, contribution, and source API details

**Status** — Accepted. Supersedes the interim discovery note of [0007](0007-setup-accounts-and-discovery-details.md)

**Date** — 2026-12-14

## Context

Record [0002](0002-record-documents-and-index-tables.md) fixes the record model. Implementing the M1 catalog, [contributions](../../Vision.md#contributing-and-reviewing), [review](../../Vision.md#contributing-and-reviewing), and the [Metadata Source API](../../Vision.md#connecting-a-library) needed further choices that later milestones build on.

## Decision

**IDs.** Record IDs are 16 random characters from `a-z0-9` (about 82 bits), and version IDs are 10. Both come from the CSPRNG and are never reused. A check constraint limits stored IDs to the proposal reference pattern, so a temporary reference and a record ID share one syntax and an edit item names its record directly.

**One draft per record.** `draft_records` holds one row per author and edited record with a unique index. A second draft for the same record returns 409 `draft_exists` with the existing draft ID. A draft stores the whole proposal as `jsonb` with an optimistic `version`. Saving unchanged content keeps the version and the expiry.

**Preview tokens.** A preview token is a Data Protection payload of the draft ID, draft version, member ID, and a SHA-256 digest of the evaluated comparison. Submit recomputes the comparison inside the publication transaction and rejects a stale token with 409 `preview_outdated`. No token state is stored.

**Locks and decisions.** Submission locks the record rows `FOR UPDATE` in ID order, evaluates the proposal against the locked state, and inserts all `record_locks` rows with `ON CONFLICT DO NOTHING`. A shortfall rolls back the whole submission with 409 `records_locked`. A decision rereads the reviewer's role `FOR SHARE`, locks the submission row `FOR UPDATE`, and rechecks status and revision. A check constraint also forbids `decided_by = author_id`. Creating a record locks nothing, because nothing exists to lock. Direct publication writes revisions of kind `direct` and creates no submission row.

**Unique names.** `record_names` carries `unique_scope` and `unique_key` columns with a partial unique index. Studios, genres, tags, and sources have a scope per type, and categories use `category:` plus a future parent ID. The key ignores case and spacing but keeps accents. The application checks names first for a field-level error, and the index decides races with 409 `name_taken`.

**Search.** `name_key` is lowercase, whitespace collapsed, and accent folded. The build uses invariant globalization, so `string.Normalize` is unavailable and folding uses an embedded Latin table plus a few letter mappings. Ranking is exact ID, exact name, name prefix, word prefix, then contains, with ties by ID in `C` collation. A trigram GIN index supports contains queries.

**Source API paging.** Catalog uses keyset cursors: videos by release date ascending with undated last, then sort key and ID; other types by sort key and ID. Search uses an offset cursor. A cursor is base64url JSON with a 128-bit digest of operation, collection, query, and filters, and the position. It holds no query text, and any other selection rejects it with 400 `invalid_cursor`. Pages stop before 2 MiB.

**Batch lookup.** A malformed hash value in one item makes that item an `error`, and a database failure makes items `retry`. Neither is ever reported as `missing`. Matches that exceed the 8 MiB response budget become `retry`, and a single match over 2 MiB becomes `error`. Bodies over 64 KiB return 400 `request_too_large`.

**Usage.** `api_usage_daily` holds one row per day and key with request, hash check, match, and miss counts. It holds no hash, path, or per-value data. Writing it never fails a request.

**Discovery.** Discovery now reports `hashLookup`, `batchLookup` with `maxBatchSize` 100, `catalog`, `search`, all seven collections, and the `publishedOn` filter for videos. This replaces the interim empty array of 0007.

## Consequences

Each concurrency rule has a PostgreSQL backstop and an extended test. Versions are standalone actions in M1 and are not yet proposal items. Size checks for published documents, merge, and the settings screen arrive later. Until then the threshold and direct publication settings change only through setup or the database.
