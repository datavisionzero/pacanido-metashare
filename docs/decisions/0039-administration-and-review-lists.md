# 0039 Lists in Administration and Review

[Decision 0040](0040-audit-log-infinite-scroll.md) supersedes the page controls and page-size rules below.

**Status** — Accepted

**Date** — 2026-12-17

## Context

At a desktop width of 1,920 px the list starts at x = 272. [Invitations](../../web/src/screens/admin/InvitationsPage.tsx) uses the [narrow page](../../web/src/styles/base.css) even with seven columns including actions. Its button ends at x = 1,152. [Members](../../web/src/screens/admin/members/MembersPage.tsx) and [Profile reports](../../web/src/screens/reports/ContentReportsPage.tsx) use the [1,360 px maximum](../../web/src/styles/tokens.css) and end at x = 1,632. More columns share the available space or [scroll inside the table](../../web/src/components/Table.css).

This inventory at `4ac1ec9`, before the first two screens changed, covers the 13 [menu destinations](../../web/src/app/navigation.ts) whose main task is a list. Dashboards, editors, settings and individual records are outside this comparison. All seven Review lists use the wider page. In Administration only Invitations, Member messages and Community documents use 880 px.

| Administration | Original controls | Original results and paging |
| --- | --- | --- |
| Members | Search and Filters | Table, shared pager |
| Invitations | Create invitation | Table, latest [1,000](../../src/Metashare.Server/Features/Invitations/InvitationService.cs) |
| Member messages | Username and New message | Conversation rows, latest [200](../../src/Metashare.Server/Features/Community/AdminMessageService.cs) |
| Community documents | None | Table, five fixed documents |
| Profile reports | Open reports and Decisions tabs, then search | Same as Content reports below |
| Audit log | Filters | Table, page number and Newer entries / Older entries, 50 per page |

| Review | Original controls | Original results and paging |
| --- | --- | --- |
| Submissions | Phase, Filters, sort and View options | Table, shared pager |
| Hash reports | Search | Table, shared pager |
| Content reports | Open reports and Decisions tabs, then search. Decisions adds Only restrictions in force | Open subjects use a table and shared pager. Decisions searches the latest [200](../../src/Metashare.Server/Features/ContentReports/ContentReviewService.cs) returned as text rows |
| Blocked hashes | Show lifted blocks | Table, latest [500](../../src/Metashare.Server/Features/HashModeration/HashReviewService.cs) |
| Hash history | Search, decision type and explicit submit | Table, shared pager |
| Match cleanup | Member, optional date and Show contributions | Two selectable tables, up to [1,000 each](../../src/Metashare.Server/Features/HashModeration/MisuseCleanupService.cs) |
| Archived records | Search and Filters | Table, Show more appends the next batch |

## Decision

Use [one list layout](../Design-Guide.md#list-layout) and two row formats. Tables make repeated fields easy to compare. Text rows leave room to read reasons and conversation summaries. A second page width would move controls when switching report tabs. Keep the footer aligned with the results in either format. Hide navigation only when the complete result set fits the smallest available page size.

The maintainer approved the standard and requested a pilot on two populated screens before adopting it elsewhere. Start with **Community documents** (a narrow, fixed list) and **Audit log** (a wide, filtered list with cursor paging).

## Consequences

- Six destinations already use [Pagination](../../web/src/components/Pagination.tsx). Share the [member preference](0025-catalog-search-and-list-views.md) across them. Keep explicit return links reproducible.
- [Audit log](../../web/src/screens/admin/audit/AuditLogPage.tsx) and [Archived records](../../web/src/screens/archive/ArchivePage.tsx) both use cursors. The pilot adds the filtered total to the audit response so members see the count before scrolling. The archive still has no total. When updating it, retain the cursor trail for backtracking and replace **Show more** with the same footer. Keep **Newer entries** and **Older entries** as the audit arrows' accessible names and tooltips.
- Capped responses in the inventory need server paging before the UI can promise access to every result. Apply search before paging, especially for Decisions. Never infer a total from a capped response. Keep Hash history search out of URLs and saved preferences.
- In Match cleanup, keep both tables visible with independent paging and preserve selections across pages for the combined preview. Make the scope of selection explicit. See [M3-19, M5-07 and M7-04](../Acceptance-Criteria.md) for selection, return context and review presence checks.
