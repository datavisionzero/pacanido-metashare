# 0002 Record documents with relational index tables

**Status** — Accepted

**Date** — 2026-12-14

## Context

A catalog record appears in many forms: the published record, each [historical revision](../../Vision.md#record-history-and-restoration), a private draft, a submission revision, a review comparison, a merge preview, and the [Metadata Source API](../../Vision.md#connecting-a-library) document. All forms need the same validation, field-by-field comparison, and three-way merge. PostgreSQL must also enforce uniqueness, locks, and hash consistency under concurrency.

## Decision

**One document shape.** `Metashare.Core` defines a typed record document for each of the seven record types. Field names follow pacanido's shared schema (`title`, `publishedOn`, `externalId1`, `customInteger1`, and so on). Metashare-only data such as alternative names, studio logos, and technical version details are additional members of the same document. Validation, comparison, merge, and the projection to source API documents are pure functions over these documents and the active profile.

**Source of truth.** The table `records` holds one row per record with an opaque text ID, type, state (`published`, `archived`, `retired`, `deleted`), current revision number, and the current document as `jsonb`. `record_revisions` holds complete snapshots. An ID is unique across all types and is never reused. Normal member actions generate random IDs. Only the private fixture host can choose an ID.

**Derived index tables.** Publication rewrites these rows in the same transaction as the document. They exist for constraints and queries and are never edited on their own.

| Table | Purpose |
|---|---|
| `record_names` | Primary and alternative names with normalized keys for search, duplicate checks, and unique name constraints |
| `record_links` | Direct relationships and credits with role and position, for incoming reference checks and filters |
| `record_external_ids` | One row per record type, external system, and ID. Also holds claims of open submissions |
| `video_versions`, `hash_associations`, `hash_confirmations`, `hash_blocks` | File versions and OSHash moderation. These are first-class tables, not derived, because standalone hash actions bypass record revisions |

**Unpublished work.** A draft or submission revision stores a proposal document: a list of items with a reference (a record ID or a temporary reference), record type, action (`create`, `edit`, `reactivate`), base revision, and the proposed record document. `record_locks` has the record ID as primary key, so a second lock on the same record cannot exist. A submission inserts all its locks in one transaction or none.

**Publication.** One transaction locks the submission row, rechecks its state and revision, validates the final set of records together, writes documents, revisions, and index rows, releases locks and claims, cancels timers, and queues notices. Unique indexes are the last line of defense for names, external IDs, and hashes.

Alternative considered: one relational table per record type with columns per field. Rejected because every unpublished form would need a parallel structure, and 40 profile slots per type make wide tables awkward.

## Consequences

Comparison, merge, history, and restoration reuse one model. Filters on document fields need expression indexes or index tables. A change to the document shape needs a migration of stored `jsonb` or tolerant readers. Index rows can drift from documents only through a bug in the single write path, so tests compare both after each publication.
