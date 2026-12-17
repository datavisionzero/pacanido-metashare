# 0040 Infinite scroll across web lists

**Status** — Accepted

**Date** — 2026-12-17

## Context

The maintainer approved the [Audit log pilot](../../web/src/screens/admin/audit/AuditLogPage.tsx) for all lists, including Submissions and Hash reports. People can read continuously without choosing a page size. The first request stays small even when a collection grows.

## Decision

Use the [infinite scroll rules](../Design-Guide.md#infinite-scroll) across growing web lists. This replaces the web page controls in [0025](0025-catalog-search-and-list-views.md) and [0039](0039-administration-and-review-lists.md). Keep the existing layout and two row formats. Preserve stored legacy preferences and external API contracts.

Fetch up to 20 items per list. Count, filter, order and limit at the server. Append one batch on demand. A visible footer on a tall screen cannot initiate another request on its own. Keep a manual action for that case and for retries. Fixed sets such as the five community documents can be returned together.

Use cursor continuation on live queues. If a reviewer resolves one of the first 20 submissions, skipping 20 on the next request would miss the first unseen case. Continue after the last ordering key, including a unique tie-breaker. Keep the existing Next in queue action. Pause periodic queue refresh after expansion to avoid replaying earlier batches.

## Consequences

The UI keeps earlier batches in memory for the active view. Long sessions can grow the rendered list. Catalog views briefly retain loaded results for returning from a record and switching views. New searches start at the beginning. On compound screens such as Match cleanup and record history one request can return up to 20 rows per constituent list. Keep the combined action and identify the loaded scope of selections.
