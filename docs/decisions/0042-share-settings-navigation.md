# 0042 Share settings navigation

**Status** — Accepted

**Date** — 2026-12-17

## Context

The Administration menu and twelve settings links occupied adjacent columns. All twelve forms shared one scrolling page. The maintainer chose the menu switch from [0035](0035-navigation-and-page-headings.md) and a separate page for each destination.

## Decision

Follow [Navigation and settings](../Design-Guide.md#navigation-and-settings). The shell uses the same menu for the sidebar and drawer. Share settings groups the server's destinations under Share, Members, Catalog and System. New groups appear under Other until assigned. **Audit log retention** distinguishes the setting from the Administration event list.

Open General by default. Give each group a path under `/admin/settings/` using its stable group ID with hyphens in place of underscores. Replace older group and field fragments with the corresponding page in browser history. The settings editor keeps drafts in memory across these routes and renders only the selected group. Only labels, links and unsaved indicators go to the menu.

## Consequences

Returning to other administration destinations takes one extra menu action. Switching menus preserves the open page. Leaving the settings editor or reloading it ends the in-memory draft. The settings API, permissions and per-group saves stay unchanged.
