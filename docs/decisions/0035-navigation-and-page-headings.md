# 0035 Navigation and page headings

**Status** — Accepted

**Date** — 2026-12-17

## Context

The full Administrator menu pushed destinations below the visible area on a desktop. The persistent catalog search competed with the search for members or videos. The separate page heading and repeated instructions pushed the first useful controls further down.

## Decision

The maintainer selected separate menus in the existing sidebar and a compact title in the header. See [Navigation](../../Vision.md#navigation).

- Opening Review, Administration, or Main menu changes only the menu. Following a link selects the area for the destination, including on direct visits and browser history navigation. Group administration links under Community, Catalog, and System after Overview. Keep Help accessible in each menu. Allow scrolling on short or zoomed screens so every destination stays reachable.
- Put optional guidance behind the question mark next to the page title. Keep errors, action consequences, and status visible. Keep long content titles beside their artwork or other identifying details.
- Keep catalog search on Home and make it available on demand with Ctrl+K or ⌘K. The slash key focuses the local search when available. Search open reports by record name, video title, or profile username before counting and paging. In personal lists and decision history, filter the entries already returned to the member.
- Offer Add on Home and My contributions. In Browse, give the current type a direct action and keep other types and reactivation in its adjacent menu. Pass the current search text to the existing duplicate check, excluding lookup hashes. The member still confirms creation before the editor opens.

The navigation uses the same role checks and destinations as before. No data migration is needed.
