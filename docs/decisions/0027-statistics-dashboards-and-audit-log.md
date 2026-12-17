# 0027 Community statistics, the administration dashboard, and audit log completeness

**Status** — Accepted, with proposed product decisions at the end. The maintainer accepted the open items for 0.1.0-rc.1 on 2026-12-17, see [0033](0033-maintainer-decisions-for-the-first-release-candidate.md). Items #2 and #5 are built in M7 on 2026-12-17 as [0034](0034-maintainer-decisions-for-m7.md) #2 and #3 decided: per-key usage of the last 30 days on API access with 400 days kept, and the last backup on the dashboard.

**Date** — 2026-12-15

## Context

M5 adds the [community dashboard totals and the administration dashboard](../../Vision.md#dashboards), and completes the [administration audit log](../../Vision.md#administration-audit-log). Acceptance cases M5-09 and M5-10 apply. Earlier records set the ground:

- [0009](0009-catalog-contribution-and-source-api-details.md): per-key daily usage aggregates of the Metadata Source API.
- [0021](0021-content-reports-and-restrictions.md): withheld records, excluded wherever members read the catalog.
- [0023](0023-metadata-source-completion-and-quotas.md): the daily API allowance and how failed checks are counted.

The audit log itself already existed (append-only table with an `UPDATE` trigger, the `CHECK` that allows a client address only on security entries, **Deleted User** for deleted members, and the `audit_retention` scheduled action). This record covers what M5 adds to it.

## Decision

### One definition of the community totals

`CommunityStatisticsService.TotalsAsync` is the only definition of the community totals. Home, the public landing page counts, `GET /api/web/statistics/community`, and the daily snapshot all use it. Before M5 the landing page counted withheld records, and Home and the landing page each had their own queries. Both now agree with the catalog.

- **Listed** means published and not withheld. Archived, retired, and deleted records, drafts, and submissions are never counted.
- **File versions** are published versions of listed videos. **OSHashes** are live associations of listed videos.
- **Members** are accounts with status `active`. Suspended accounts are included, and accounts pending deletion are not (proposed decision 3).

The totals are computed exactly on every request in one statement, with no cache and no counters to keep in step. Records are counted from the partial index of published rows. Versions and hashes are counted in full and reduced by those of the few unlisted videos. The new partial index `records_unlisted_video_idx` (migration `202612152401`) finds archived, retired, and deleted videos without reading published ones. Withheld videos come from the restriction snapshot.

Measured on PostgreSQL 18 with 99,900 published videos, 3,100 archived or deleted videos, 206,000 versions and hash associations, 52,000 other records, and 50 withheld IDs:

| Query | Time per call |
| --- | --- |
| Join every published version and hash to its listed video | 60 to 65 ms |
| Count all, subtract the unlisted videos (adopted) | 26 to 30 ms on one core |

Both forms returned identical totals. The remaining cost is the two full counts, which grow linearly with the catalog. If the M6 load test shows that Home spends too much on them, the next step is a counter table maintained in the publication transactions (proposed decision 7). A time-based cache would make a just-published video missing from the totals for a while, so it is not used.

Home shows the totals in a compact "In this share" summary below the main tasks. Zero totals are left out, and the summary is absent until something is published.

### Usage counters for the whole share

The per-key table `api_usage_daily` (0009) is deleted with its key, and it counts only the Metadata Source API. The dashboard needs share-wide history that survives key deletion and includes the Contribution API. A new table `api_usage_totals_daily (day, slot, source_requests, contribution_requests, hash_checks, matches, misses)` holds it.

- The Metadata Source usage recorder writes both tables in the statement it already runs after each request. A batch adds one request, one check per item, and one match or miss per answered item. A failed request adds requests and checks but neither matches nor misses. The hit rate is `matches / (matches + misses)`, and `failedChecks = hashChecks - matches - misses`.
- Contribution API requests are counted by a filter on the Contribution API route group after the handler.
- Each day has 16 slots, and every request writes a randomly chosen slot. This keeps concurrent requests from queueing on one hot row. Reads sum the slots.
- The table has no key, member, hash, or address column. The privacy test lists it with the other usage tables and checks that no lookup hash reaches it.

### Catalog growth and active members

- **Catalog growth.** `community_statistics_daily` stores the totals once per day. The `statistics_snapshot` scheduled action runs after midnight UTC. It fills every missing day from the last snapshot (or the setup day) to yesterday with the current totals. That fill is exact after downtime, because nothing is published while the server is down. Today's value is always live. Days before setup are `null` and are not drawn.
- **Registrations** come from `members.created_at` (new index). Deleted members keep their creation date on the tombstone, so history does not shrink when they leave.
- **Active members** are counted once per member per day. `members.last_active_on` holds only the member's latest active day. When it moves forward, the same statement adds one to the day's `active_members`. No per-member history is kept. The column is cleared at final deletion. An in-memory set skips the update for members already counted today.
- Both statistics tables keep 400 days, enough for the 365-day chart, and are pruned by the snapshot action. Both are included in backups (proposed decision 4).

### The administration dashboard

`GET /api/web/admin/dashboard?range=7|30|365` (default 30, anything else `422 out_of_range`) requires a web session and `ManageShareSettings`. It is rendered on the Administration overview above the list of areas:

- health items for image storage, email delivery, and background tasks, each with a link to the place that fixes it;
- the moderation backlog (pending submissions, distinct reported content, distinct reported matches) with links to the review queues;
- the range's lookups with the hit rate, answered checks, failed checks, and requests;
- database size (`pg_database_size`) and image storage usage from the same status the storage page shows;
- six charts: published videos, registrations, active members per day, API requests per day, OSHashes checked per day, and hit rate per day;
- background task status: scheduled, overdue, and retrying actions, and the last completion. Failures name only the action kind and the exception type, never a payload.

**Charts are plain SVG** (`TrendChart.tsx`), with no chart library. Each chart has one series in the accent color, a recessive grid, and three axis ticks. Up to 31 days are bars, and 365 days are lines. A day with data but no neighbouring data gets a dot. Hovering shows a crosshair and a tooltip with the date and value. Each chart has an accessible name with its headline. All the numbers are also available in a table under "Show the numbers as a table". The range buttons keep the chosen range in the URL.

### Audit log completeness

- **One registry of actions.** `AuditActions` lists every action, including the moderation and content actions that used to be defined beside their features. `AuditActions.All` is built from the constants, and writing an action outside the registry throws. The web label map in `auditFormat.ts` names every action. The fast test `AuditActionLabelTests` fails when the server registers an action without a label, or when the web app labels one that no longer exists.
- **Filter by affected account.** `GET /api/web/admin/audit?account=<username>` returns entries whose subject is that member, alongside the existing actor, category, action, outcome, and date filters. A deleted member's entries cannot be found by the former username. They show **Deleted User**.
- **Client addresses** stay where they were: `audit_log.client_address`, allowed only on security entries by a `CHECK`. M5-10 adds a schema test that scans `information_schema` for any other address-typed or address-named column, and a behavioural test that finds a marker address only in `audit_log` after a full session of activity.
- **No per-entry edit or delete.** There is no route, CLI command, or button for it. The table's trigger refuses updates. Entries leave only through the retention job.

## Proposed product decisions

1. **A deleted member's own security entries keep the client address until retention removes them.** Example: Dana fails to sign in from 198.51.100.23 and later deletes their account. The entry now shows **Deleted User** as the subject but still shows the address to Administrators until the 90-day retention ends. The vision says the address "is deleted with the entry" and that deleted members "retain no personal identifiers". Entries are immutable, so removing the address early would need a sanctioned update path for one column. *Assumption:* an address on a security event is a property of the event, not a personal identifier of the account. *Recommendation:* keep it. If the product owner disagrees, add a single anonymizing `UPDATE` of `client_address` at final deletion, allowed by the trigger for that column only.
   *Settled by the Vision (closure, 2026-12-16):* final deletion now removes the address. Migration `202612153201_audit_address_erasure.sql` lets the trigger accept exactly one update: clearing a stored `client_address` while every other column stays unchanged. `MemberErasure` runs it in the deletion transaction for the member's own security events: those with the member as actor, and those without a verified actor that name the account (failed sign-ins, recovery attempts). An Administrator's address on an entry about the member stays, because it identifies the Administrator. The deletion preview lists the addresses under removed data. Tests: `M5AuditLogTests.Entries_about_a_deleted_member_show_Deleted_User_without_identifiers`, `SettingsAndAuditTests` (the trigger refuses every other update).
2. **Per-key daily match and miss counts have no reader.** `api_usage_daily` (0009) still stores matches and misses per key and day. They are aggregates without hashes, so they meet the vision, but they say how well one member's library matched on a given day and nothing shows them. *Recommendation:* drop the two columns in M6 unless the API access page starts to use them.
3. **The members total counts active and suspended accounts.** Example: 40 active, 2 suspended, and 1 pending deletion show 42 members. *Assumption:* a suspended member is still a member of the community. A member pending deletion has chosen to leave. *Recommendation:* keep it.
4. **Statistics are kept for 400 days and restored with backups.** A restore brings back the chart history. *Recommendation:* keep them in backups. The tables are small (one row per day, 16 slots for usage), and losing a year of charts on restore would surprise Administrators.
5. **No backup age on the dashboard.** The server does not see backup files, which the deployment's backup job writes. *Recommendation:* show the time of the last backup in M6 if the backup command starts to record it in the database.
6. **Home composition.** The totals moved from the home page into `CommunityStatistics.tsx`, which the home page renders below its lists. The navigation and home page strand owns the final placement of the summary.
   *Settled in the M5 audit (`4a9847d`):* Home follows the vision's order: requested corrections, Your tasks, onboarding, the announcement, Help improve the catalog, Recently added, Recently updated, and finally the community totals. The separate `.home-totals` styles are removed. `home.test.tsx` checks the order on the rendered page, and `M5HomeTests` checks that the lists show only published records.
7. **Counter table if Home is too slow at scale.** *Recommendation:* run the M6 load test with 100,000 videos first. Introduce counters maintained in the publication transaction only if the totals stand out. Counters would have to follow every state change of videos, versions, hashes, and restrictions, which is a larger surface for mistakes than a 30 ms query.
   *Settled by [0031](0031-security-verification-and-load-suite.md#load-results-and-what-changed) (proposed decision 4):* the load suite measured the totals at a median of 16.7 ms with 100,000 videos, and Home was not slower than other reads under load. No counter table.
