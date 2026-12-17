# 0038 Creating items from lists

**Status** — Accepted

**Date** — 2026-12-17

## Context

The invitation form pushed the table below the fold. Announcements and Member messages expanded a form above the list. API access used a centered dialog. The catalog already had dedicated pages for duplicate checking and editing.

## Decision

The maintainer chose [list first](../Design-Guide.md#lists-and-actions) across the app. See [Navigation](../../Vision.md#navigation).

- **One form, one submission** → open a right-hand panel. Reuse the [filter panel](0037-list-filters.md) placement and keep the actions visible as fields scroll. The list stays in place. The left edge remains available for navigation.
- **A workflow with multiple steps, a draft or a preview** → open a dedicated page. This gives the editor room for comparisons and related records.

Apply this rule to creating independent list entries. Saving a search, adding a file version to a video, proposing a linked record inside an editor and replying in a thread remain actions within the current task.

## Consequences

[Invitations](../../web/src/screens/admin/InvitationsPage.tsx), [Announcements](../../web/src/screens/community/AnnouncementsPage.tsx), [Member messages](../../web/src/screens/community/MessagesPages.tsx) and [API access](../../web/src/screens/account/CreateApiKeyDialog.tsx) use the same [form panel](../../web/src/components/FormPanel.tsx). It also handles editing announcements and replacing keys. Opening a message from a member still fills in the recipient. Sending opens the conversation.

Forms preserve input on error and ask before discarding edits. Invitation links and key secrets stay in the panel until **Done**. Filters share the [dialog layout](../../web/src/components/Dialog.tsx) but can still discard a draft immediately.
