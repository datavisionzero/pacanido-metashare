# Web design guide

These rules apply across Metashare. The [product vision](../Vision.md#web-interface-and-navigation) covers individual workflows.

## Page layout

- Design for desktop first. Keep common tasks usable on tablets and reading easy on phones.
- Use the [shared components](../web/src/components/) and [design tokens](../web/src/styles/tokens.css). Reserve the warm accent for the main action in each area.
- Put the page title in the header once. Use short English labels. Put optional guidance behind Help and keep errors and consequences visible.

## Navigation and settings

- **Use one vertical menu at a time.** When an area needs its own menu, replace the contents of the existing sidebar or navigation drawer. Keep Help available and put a labelled back action at the top. Switching menus leaves the current page and its edits in place. Never add a second navigation column beside the sidebar.
- **Give each destination its own page.** Each menu item for a settings group or comparable area opens a stable URL and displays only that area's content. Highlight the current destination on direct visits and browser Back and Forward. Do not stack independently navigable forms on a long page or use menu items as scroll targets. Keep related fields and actions together on their own page.
- **Keep edits local to each page.** Save and undo only the current group. Preserve unsaved edits while moving between settings pages and mark the affected menu items. Link cross-page recommendations and validation errors to the relevant destination.

In [Share settings](decisions/0043-share-settings-navigation.md), **Registration** and **Email delivery** open separate pages. **Administration** restores the parent menu without closing the open settings page.

## Date entry

Use the [shared date popover](../web/src/components/DateField.tsx) for every calendar date in filters and create and edit forms, including inside panels and on narrow screens. Anchor it to the field and keep it within the viewport. Keep the form layout in place. Show shortcuts, editable `YYYY-MM-DD` inputs and a calendar together. A shortcut selects concrete dates that the member can refine by typing or clicking.

- **Single date.** Offer relevant days such as **Today**, **Yesterday** and **7 days ago**. Respect limits in shortcuts, typed input and the calendar. Offer future dates for expiration. For a deadline, keep the time and its zone visible separately.
- **Date range.** Use one field and one popover for **From** and **Until**. Count both days. **Last 7 days** includes today, **Month to date** starts on the first and **Last month** covers the previous calendar month. Support either bound alone where allowed. Keep the range together as one removable filter.
- **Confirm or discard.** Allow optional dates to be cleared. Show errors inside the popover and block invalid dates and reversed ranges. **Done** updates only the surrounding draft. **Cancel**, Escape and a click outside discard the picker edits. Keep **Apply filters** or the form's submit action separate.

## Lists and actions

- **Show the list first.** Offer a visible action such as **Create invitation** or **Add video** to members who can add entries. Never push results down with a form.
- **Open the form on request.** Use a right-hand [panel](../web/src/components/FormPanel.tsx) for a single submission. Use a dedicated page for multiple steps, drafts or previews. Keep actions visible while fields scroll.
- **Keep filters compact.** Keep search, phase and sorting visible. One extra filter stays inline. For two or more, **Filters** opens a right-hand panel. Apply changes together and show removable conditions above the results. **Clear filters** keeps search, phase and sorting.
- **Preserve context.** On return, restore the query, filters, sort order, visible result and focus.

### Loading list data

Every list that can grow must use server-side paging, regardless of how the user moves through the results. A fixed set such as the five community documents can be returned together.

- **Bound every request.** The server must supply a default page size and enforce a maximum even when the client omits the size or requests too many rows. Apply permissions, search, filters and a stable sort with a unique tie-breaker in the database before limiting the query. Return only the requested page and enough information to continue. Compute totals on the server.
- **Load on demand.** Request one page on first display. Fetch another only when the user navigates or scrolls near the end of the loaded results. Never request the full collection, automatically follow every cursor, or download all rows to count, filter, sort or page them in the browser. Rendering only visible rows does not limit the download.
- **Test the request boundary.** With several pages of matching data, verify that opening the list and waiting fetches only the first page. Check that advancing once requests one more page, that a match beyond the first page is searchable, and that the API enforces its limit for omitted and oversized requests.

## List layout

Use one layout for list pages in Administration and Review. Apply the same conventions to comparable lists elsewhere. Catalog grids, dashboards and editors have their own layouts. See [decision 0039](decisions/0039-administration-and-review-lists.md).

- **Align the edges.** Start at the page title and use the available width up to `--content-max` (1,360 px). Keep tabs, toolbar, results and footer aligned even when the list is empty or the active tab changes. Center the empty message inside that width.
- **Choose one of two row formats.** Use a table for comparing repeated fields such as roles, statuses or deadlines. Use text rows for reading conversations or decisions. Lead with the subject, align the status to the right and limit prose to 72ch.
- **Keep this order.** Place optional tabs above the toolbar, followed by active conditions, results and the footer. Omit unused rows. Leave 24 px between tabs, toolbar and results, with 8 px between related controls. On narrow screens wrap controls in order and scroll wide tables inside the results area.

### Tabs and toolbar

Use tabs when the task changes, as with **Open reports** and **Decisions**. Search within the active tab and restore each tab's query and position on return. Use a filter for a subset of the same list, including a role, status, date or queue phase.

Start the toolbar with search (up to 420 px) or phase, followed by the inline filter or **Filters**. Align sorting, **View options** and the primary action to the right, in that order. Keep a lone action such as **Create invitation** at the right edge, even on an empty list.

### Infinite scroll

Use [infinite scroll](decisions/0040-audit-log-infinite-scroll.md) with [client-side throttling](decisions/0042-infinite-scroll-throttling.md) for all growing lists, including catalog grids, Submissions and Hash reports. The [server paging rules](#loading-list-data) apply to every batch. Omit page numbers, arrows and page-size selectors.

- **Show the total at the top right.** Use the toolbar when space permits, otherwise place it directly above the results. Count all matching rows on the server. Show **0 invitations** for an empty list. Omit an unknown total. Never substitute the number loaded for the total.
- **Start with 20.** Request up to 20 items per list. On downward scrolling within 360 px of the end, request one more batch and append it without moving earlier results. Allow one continuation request at a time. A tall viewport, an appended batch, elapsed time or a reconnect must never trigger a sequence of downloads.
- **Throttle automatic loads in the browser.** Start the first eligible continuation immediately. Leave at least 300 ms between automatic request starts per list. Combine further downward movement during that interval into one pending request. Recheck the distance before sending it. Cancel it on upward movement, a manual load, a loading or error state, the end of the list or unmount. Never delay **Load more** or **Try again** for this interval.
- **Keep a manual way forward.** Place the [shared footer](../web/src/components/ScrollFooter.tsx) immediately after the final row with one divider, outside the table's horizontal scroll area. Show **20 results loaded** and **Load more** while a continuation exists. Use **Loading…** during the request. On failure keep the rows and offer **Try again** at the same position. Stop automatic loading until retry succeeds.
- **Show the end.** Once complete, show **All 41 results loaded** without a button. A fixed set such as Community documents needs only a count. An empty result has an empty state and no footer. Offer **Back to top** after scrolling half a viewport.
- **Keep the query consistent.** Changes to search, filters, phase or sort start a fresh first batch. Discard stale responses. Switching between grid and table keeps the same results and position. Use a stable cursor for live queues so resolving a case above the current position cannot skip another case. Preserve **Next in queue**. Multi-select actions must state when they apply only to loaded rows.
