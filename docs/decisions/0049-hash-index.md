# 0049 Hash index for libraries

**Status** — Accepted

**Date** — 2026-12-20

## Context

The [Metashare-first plan](../Metashare-First-Plan.md) makes Metashare the only place where catalog metadata is written. The pacanido server reads and plays, and the Editor writes with a member key. The server must learn a newly published OSHash without the Editor telling it and without asking the share about every file again.

Until now the vision said that Metashare offers "no collection synchronization, downloadable hash index, or offline catalog copy". Two alternatives were on the table.

- **Repeated lookups.** The server asks about its unmatched files on a schedule. A library with 20,000 unmatched files sends 200 batch requests per recheck, the share sees every unmatched hash each time, and a new version arrives a week late unless the recheck runs far more often.
- **A hash index.** The server downloads the published hashes once, then only the changes, and matches locally.

The maintainer chose the hash index and answered the open points of the [task list](../Metashare-First-Plan.md#decided-on-2026-12-20) on 2026-12-20. The vision was changed in the same step ([Connecting a library](../../Vision.md#connecting-a-library), [Keeping imported metadata current](../../Vision.md#keeping-imported-metadata-current), [A share of your own](../../Vision.md#a-share-of-your-own)).

**The privacy trade.** Every Read key can download all published OSHashes in a few requests. Members could already do that by paging through the catalog, so the change is one of convenience and scale. In return, a library in index mode no longer reveals its unmatched hashes to the share. The rule that unknown lookup hashes are never retained stays as it is.

## Decision

### What the share offers

- **`sync` with `hashIndex`, and `videoFetch`.** `hashIndex` is the only sync collection. A request for `videos` or a named collection answers 400. Metashare still offers no offline catalog copy.
- **Lookups stay.** `hashLookup` and `batchLookup` remain advertised and unchanged, because the Editor depends on them.
- **Advertise late.** Discovery lists `sync`, `syncCollections` and `videoFetch` only when both routes work and the pinned pacanido client and conformance suite pass against them. Until then both routes stay unmapped and answer 404.
- **Each page and each fetch costs one request** against the member's daily allowance and never counts as a hash check.
- **Matched videos are read in batches.** The server reads the videos it matched through `POST contributions/v1/records/batch`, 50 per request, which is already its read path for known records. A first import of 20,000 matched videos costs about 400 requests instead of 20,000. `POST v1/video` stays for single reads, because the contract's index mode requires `videoFetch`.

### One visibility rule

A file version is visible when its OSHash association is live, no active block covers the hash, the version is published, and its video is published and not withheld. `VisibleVersions` is the only code that decides this. Remote Lookup, the video documents of the Metadata Source API, `records/batch`, `records/changes` and the index journal read through it. A hash that a lookup hides never appears in the index, and the versions of a fetched video equal its index item.

An index item is the video ID with every visible version: its stable ID, its OSHash and its confidence. A video without a visible version has no item.

### The journal

- **Versioned rows in PostgreSQL.** Each row of `hash_index_items` holds the item of one video for a range of sequence numbers. A snapshot reads the rows valid at its sequence. A change set from sequence A to B lists each video whose item differs between the two, as a replacement or as a deletion. One table gives pinned snapshots, coalesced change sets and deletions.
- **Triggers note what a transaction touched.** A trigger on each table that can change an item writes the video ID to `hash_index_pending`: file versions, OSHash associations, confirmations, blocks, content restrictions, and the state of a video. A video's document counts only while a restriction on that video is active, because a hidden title withholds it. No writer calls the journal, so a new writer cannot forget it.
- **The application recomputes at commit.** Right before a transaction commits, `HashIndexInterceptor` takes one advisory lock, reads the touched videos through `VisibleVersions`, and closes and opens rows where the item changed. The lock is held through the commit, as in `SubmissionEvents`, so sequence numbers follow commit order and a reader never skips a change that commits late. The lock is the last one a transaction takes, after member rows, submissions, record rows, hash locks and association rows.
- **A row is written only when the item changes.** A confirmation that leaves the confidence unchanged writes nothing. Otherwise every observation on a community share would send the item to every library again.
- **The withheld rule stays in the application.** Whether a hidden title withholds a video depends on a digest that only the application computes. That is why the recomputation is not a database function.
- **Changes outside the application make the journal stale.** A deferred check finds pending rows that no commit step consumed, for example after a statement an operator ran by hand, and marks the journal stale with the connection's application name. The server rebuilds a stale journal at startup and in the daily maintenance. The index routes must answer 503 while it is stale.
- **A rebuild starts a new generation.** The generation is a random identifier. A new share, an upgrade, a restore from a backup and a changed `matches.minimum_confirmations` rebuild the journal from the current catalog. Every cursor and checkpoint of an earlier generation answers 410, and the client takes a fresh snapshot. The journal is not part of a backup.
- **Thirty days of history.** A daily action removes rows closed more than 30 days ago and raises the journal's floor to the last sequence it removed. A token below the floor answers 410. The current row of a video always stays. The period is a constant.
- **Tokens are opaque and protected.** A cursor and a checkpoint carry the collection, the generation and their sequence numbers, protected like the cursors of the submission feed. They are not bound to a key or member, because every Read key sees the same published data. A malformed, foreign or expired token answers 410.
- **A page never shows what a lookup already hides.** A pinned snapshot or change set drops an item, or a version of it, that is no longer visible when the page is read. This only omits data. The following change set reports the deletion or the smaller item.

**Example.** A library starts a snapshot at sequence 40 and has read the page with video A, which holds hash H. A Moderator then reassigns H to video B. The transaction touches A and B, and its commit step writes both changes at sequence 41: A without H and B with H. The library's remaining pages are still read at sequence 40, so they show B without H, and the snapshot never holds H twice. The page with B also drops nothing, because H was not on B at sequence 40. The change set from the snapshot's checkpoint 40 then names A and B once each, with their items at sequence 41. If H had instead been blocked, the page with A would already leave H out, and the change set would report A as smaller or deleted.

### The contract change

The pacanido server project owns the Metadata Source contract. Metashare proposes **1.0.0-draft.9**:

- `HashIndexRecord.versions[]` gains the optional member `confidence` with the values `exact` and `probable`. A version without it is exact. Metashare writes it on every version.
- The client accepts `confidence` in an index version and keeps rejecting every other member. It takes the confidence of a local match from the index.
- A changed confidence is a change of the item, and the service returns the item in the next change set.
- `SyncVideo` and `POST v1/video` stay as they are. The client compares version IDs and hashes only.
- The server reads matched videos through `POST contributions/v1/records/batch` and keeps `POST v1/video` for single reads.

The first pacanido release with draft 9 becomes the pin for the contract, the index cases and the observation cases.

### A one-member share

A share with one Administrator needs no mode of its own. Its limits are documented in the [deployment guide](../Deployment.md#a-share-of-your-own) and decided as follows.

| Limit | Decision |
| --- | --- |
| Archival, reactivation and reassignment sent as proposal items stay pending without a second reviewer. | Document. The Administrator uses direct moderation in the web app. |
| A hash reserved for an archived video answers `hash_reserved` to the Editor. | Document, with the `nextStep` the error already carries. |
| The Editor's key and the server's key share one daily allowance. | Document, and recommend a higher `api.daily_limit.administrator` for a large library. |
| A wrong match cannot be reported usefully. | Document. The Administrator removes the version and adds it to the right video. |
| Every match is exact. | Document. Probable matches exist only on community shares with a threshold of 1 or more. |

Direct moderation through the Contribution API would lift the first two limits. The maintainer decided to build it as a separate topic with its own record.

## Consequences

- A library notices a new, moved or removed hash at its next sync and sends no unmatched hash to the share.
- Every transaction that touches a version, an association, a confirmation, a block or a restriction waits for one lock at commit. The commit step reads only the touched videos, so the wait is short. A transaction that touches none of them pays one small query.
- A changed confirmation threshold rebuilds the journal inside the settings transaction. The measured time for 100,000 videos is in the [verification record](../verification/Metashare-First.md). If a share outgrows it, the rebuild can move to a scheduled action, with the journal stale in between.
- The journal holds published hashes and nothing else. Unknown lookup hashes are still never stored.
- A direct change of catalog tables by hand costs every library a fresh snapshot.
- Changing the item format means a rebuild, which a migration can request by marking the journal stale.
