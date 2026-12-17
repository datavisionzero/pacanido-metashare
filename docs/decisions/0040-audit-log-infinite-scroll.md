# 0040 Infinite scroll in the audit log

**Status** — Proposed

**Date** — 2026-12-17

## Context

The maintainer asked to try automatic loading on Audit log before deciding whether to replace the [paging footer](0039-administration-and-review-lists.md) across Administration and Review. Reading a sequence of events currently requires leaving one page for the next.

## Decision

Pilot [infinite scroll on Audit log](../../web/src/screens/admin/audit/AuditLogPage.tsx) only. Start with 20 events and show the filtered total above the table. On downward scrolling within 360 px of the footer, request up to 20 older events using the server cursor. Keep earlier rows visible. A tall viewport can fit the first batch without scrolling, so the footer also offers **Load older entries**. Show progress, allow retry at the same cursor and indicate the end. Offer **Back to top** after scrolling. A changed filter starts a new list. Leave saved page sizes untouched.

The [data loading rules](../Design-Guide.md#loading-list-data) apply to either interaction. Keep explicit paging elsewhere during the trial.

## Consequences

If the pilot works well, use the same interaction for Submissions and Hash reports. Both open individual items. The reviewer needs a reliable return position and a way to continue after a decision. A page number alone cannot provide that when another reviewer changes the queue. For example, removing the first of 20 rows before fetching offset 20 would skip the next item. Use a stable continuation and restore the row or its successor with the original filters and order. Preserve **Next in queue** and review presence.

The pilot keeps loaded rows in memory while the log is open. Measure long sessions before wider adoption and bound rendering costs while preserving the visible row.
