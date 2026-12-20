# 0050 Restoring matches omitted from a page

**Status** — Accepted

**Date** — 2026-12-20

## Context

The [vision](../../Vision.md#connecting-a-library) requires a stable snapshot and a live visibility check on each page. [Decision 0049](0049-hash-index.md) describes how the journal combines changes to one video. Comparing only the two endpoints assumes that the library received every item at the first endpoint.

Consider a snapshot at sequence 40. An Administrator archives video B at 41, before the library reaches B. The page must omit B. At 42 the Administrator reactivates B with the original versions. The journal holds identical items at 40 and 42, so an ordinary comparison omits B again. The library could miss B indefinitely.

## Decision

When a live visibility check removes a version or a whole item from a pinned page, remember that the library received a filtered result. For the next change set, `HashIndexJournal.ChangesAsync` takes `fromFilteredCheckpoint: true`. It returns each touched video that has a final item once, including B. It keeps ordinary deletions and ignores videos absent at both endpoints. An unfiltered checkpoint still uses the ordinary comparison.

The phase 2 reader will carry this flag in the protected checkpoint. Intermediate cursors must keep two facts separate across pages.

- Whether the **previous** checkpoint was filtered determines which rows to read throughout this change set.
- Whether **any page of this result** was filtered determines the flag on the next checkpoint. It starts false for every new snapshot or change set.

The reader still checks current visibility before sending any version. When all versions of a replacement are hidden, a change page must remove the old client item. A snapshot simply omits the item.

## Consequences

The next change set after a filtered result can repeat a few items that changed and changed back. It never needs a list of suppressed IDs, a per-client table or a fresh snapshot. The journal test [MF1-03](../verification/Metashare-First.md#cases) covers recovery and ordinary coalescing. [MF-2.1](../Metashare-First-Plan.md#phase-2--fast-and-unattended) will exercise the tokens and HTTP pages.
