# 0037 Compact list filters

**Status** — Accepted

**Date** — 2026-12-17

## Context

The Submissions filter form occupied 269 pixels above the results in the desktop example. Other lists offered a single search field or switch. The maintainer chose the right-hand panel after comparing it with a centered dialog and asked for the same interaction throughout the web app.

## Decision

Use the [shared list controls](../../web/src/components/FilterBar.tsx). Search, the current section or queue phase, and sorting stay visible. A single additional filter stays beside the main control. With two or more additional filters, **Filters** opens a modal panel at the right edge. The panel covers the full width on small screens. Its fields scroll independently of its actions.

Browse, Submissions, Archived records, Members and Audit log share this panel. Each list provides its own fields, empty values and removable conditions. Keep the existing server queries, permissions and return paths. In Hash history the search text remains in memory and travels in the request body.

**Apply filters** submits the draft together. **Clear** in the panel edits only the draft. Cancel, Escape, Close and a click on the backdrop discard it. Show up to three removable conditions above results, with a control to reveal the rest. Count each range once. **Clear filters** outside the panel keeps the main search, phase and sort.

Use **View options** for personal saved searches in Browse and default views in Submissions. Saving a queue view excludes **Returned to me**. **Reset view** returns to the built-in phase, sort and filters without overwriting the saved default.

## Consequences

The first rows remain visible when a reviewer opens the panel on a desktop. Composing several conditions takes one extra click to apply them and avoids reloading the results after every edit. A link with filters opens directly on the results with the conditions visible. No migration or API change is needed.
