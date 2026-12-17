# Web design guide

These rules apply across Metashare. The [product vision](../Vision.md#web-interface-and-navigation) covers individual workflows.

## Page layout

- Design for desktop first. Keep common tasks usable on tablets and reading easy on phones.
- Use the [shared components](../web/src/components/) and [design tokens](../web/src/styles/tokens.css). Reserve the warm accent for the main action in each area.
- Put the page title in the header once. Use short English labels. Put optional guidance behind Help and keep errors and consequences visible.

## Lists and actions

- **Show the list first.** Offer a visible action such as **Create invitation** or **Add video** to members who can add entries. Never push results down with a form.
- **Open the form on request.** Use a right-hand [panel](../web/src/components/FormPanel.tsx) for a single submission. Use a dedicated page for multiple steps, drafts or previews. Keep actions visible while fields scroll.
- **Keep filters compact.** Keep search, phase and sorting visible. One extra filter stays inline. For two or more, **Filters** opens a right-hand panel. Apply changes together and show removable conditions above the results. **Clear filters** keeps search, phase and sorting.
- **Preserve context.** On return, restore the query, filters, sort order, page, scroll position and focus.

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

### Paging

Show the filtered total at the upper right of the list, on the toolbar when space permits or directly above the results otherwise. Use a short label such as **238 entries** or **5 documents**. Count all matching rows across pages. Show zero for an empty result and omit the count while the total is unknown.

Place the [footer](../web/src/components/Pagination.tsx) immediately after the final row with a single divider, outside the table's horizontal scroll area.

| Results | Left | Right |
| --- | --- | --- |
| Empty | Show the empty state and omit the footer | — |
| Complete list of 1–25 | **1 result** or **18 results** | — |
| More than 25 with a known total | **51–100 of 126** | **Per page** and previous / next arrows |
| Total unknown | **51–100** | Same controls with descriptive tooltips such as **Newer entries** and **Older entries** |

Offer 25, 50 and 100 rows per page. Start at 50 and remember the member's choice. Keep the controls if a smaller size would allow paging or if a previous or next page exists. Disable unavailable directions. Reset to the first page after changing search, filters, phase, sort or page size. Preserve these choices while paging. Never treat a server limit as a total.
