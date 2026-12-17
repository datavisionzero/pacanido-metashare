# 0041 Date picker placement

**Status** — Accepted

**Date** — 2026-12-17

## Context

The [interactive study](../../design/concept/date-entry.html) compared an anchored popover with an expanding inline section. The maintainer chose the popover in every context so members can use the same interaction in the editor and in a [filter panel](0037-list-filters.md).

## Decision

Follow the [date entry rules](../Design-Guide.md#date-entry). Use one [DateField](../../web/src/components/DateField.tsx) for both modes. Keep independent dates such as release and recording separate. Present both bounds of the Submissions, Browse and Audit log filters in one popover per range. Render it in the browser's top layer so a scrolling form cannot clip it. Keep the actions in reach when the popover itself scrolls.

Resolve shortcuts to fixed dates when selected. On December 17, **7 days ago** means December 10, **Last 7 days** means December 11–17 inclusive, **Month to date** means December 1–17 and **Last month** means November 1–30. Equal bounds select a single day.

## Consequences

The popover can cover nearby fields while open. Dismissing it restores the prior selection and returns focus to the field. **Done** edits the draft and keeps the existing submit, save and filter behavior.

Submissions and Match cleanup use UTC days. Audit log uses local days. Catalog dates keep their written values without a time zone. Expiration shortcuts start tomorrow for API keys. Suspensions allow today and retain a separate local time with a future deadline check. URLs, saved views and API contracts keep their existing formats.
