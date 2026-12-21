# Decision records

Record consequential engineering choices here so a later session can understand and revisit them. The [product vision](../../Vision.md) remains the source for product behavior. A decision record never overrides it.

## When to write a record

- **An engineering choice that shapes later work.** Examples are the project layout, a library, the database schema, search indexing, background processing, and test infrastructure. Skip routine choices that the code already explains.
- **An unresolved product conflict.** Use the status **Proposed**. Give a concrete example and a recommendation, then continue with independent work. Link the record from the [progress table](../Implementation-Plan.md#progress) until the question is answered. Move the answer into the vision once it is agreed.

## Format

Use one file per decision named `NNNN-short-title.md`. Number the files from `0001` in order of creation and keep each record short.

```markdown
# NNNN Title

**Status** — Proposed, Accepted, or Superseded by [NNNN](NNNN-short-title.md)

**Date** — YYYY-MM-DD

## Context

The situation, constraints, and the vision sections involved.

## Decision

The choice and the alternatives considered.

## Consequences

What becomes easier, what becomes harder, and what a later change would cost.
```

Leave the decision of an accepted record unchanged. Add a new record that supersedes it and update the status of the old one. Keep credentials, personal data, and lookup hashes out of every record.

## Index

Add each record to this table.

| Record | Status | Summary |
|---|---|---|
| [0001](0001-solution-layout-and-libraries.md) | Accepted | Two .NET projects, one server binary with CLI, feature modules, three route prefixes, and the library choices |
| [0002](0002-record-documents-and-index-tables.md) | Accepted | Catalog records as typed documents in `jsonb` with derived index tables for constraints and queries |
| [0003](0003-sql-migrations.md) | Accepted | Timestamped SQL migration files applied at startup. EF Core maps and queries only |
| [0004](0004-accounts-sessions-and-keys.md) | Accepted | Own member store, server-side sessions, hashed key and code verifiers, application keys in the database |
| [0005](0005-scheduled-actions-and-clock.md) | Accepted | One table and one worker for durable deadlines, with all time read from `TimeProvider` |
| [0006](0006-test-tiers-and-fixture-host.md) | Accepted | Fast and extended test tiers, and a separate fixture host that never ships in the release image |
| [0007](0007-setup-accounts-and-discovery-details.md) | Accepted, discovery note superseded by 0009 | Setup code storage, derived forgery token, password and username rules, key scope limits, typed settings, access check extension points, interim empty discovery |
| [0008](0008-startup-cli-and-test-conventions.md) | Accepted | Migrations before listening, one binary for server and CLI, shared exit codes, secrets only from files or standard input, one database per extended test |
| [0009](0009-catalog-contribution-and-source-api-details.md) | Accepted | Record and version IDs, one draft per record, preview tokens, lock order, unique name scopes, search ranking, source API cursors, batch error policy, usage aggregates, discovery |
| [0010](0010-container-image-and-compose-deployment.md) | Accepted | One multi-stage image, proxy modes as Compose override files, trusted proxy by fixed address, file secrets, and the Bash ops suite |
| [0011](0011-membership-settings-audit-email-and-documents.md) | Accepted | Grouped settings with shared rules, encrypted SMTP password and tested fingerprint, limited sessions and write checks, append-only audit log, atomic guessing limits |
| [0012](0012-multi-record-contributions.md) | Accepted | Related records through temporary references, field names, schema-driven merges, draft comparison data, one lock service, member re-check, the close operation, duplicate rules, the 2 MiB check at publication, and limits on unpublished work |
| [0013](0013-account-security-roles-suspension-and-deletion.md) | Accepted | TOTP with replay guard, pending second-factor sessions, one table of code verifiers, exclusive restrictions, advisory lock for the last Administrator, tombstone deletion, console recovery |
| [0014](0014-review-policy-timers-retention-and-notifications.md) | Accepted | One review policy function, submission phase and sticky manual reasons, prefixed timers with skip-locked cancellation, a postponed outcome for restricted authors, a settings change hook, rechecks of open work after publication, notifications in the caller's transaction, and retention |
| [0015](0015-catalog-rules-external-ids-profiles.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | Complete validation for the seven types, share requirements outside the profile file, external ID claims in one PostgreSQL table for open proposals and records, and the profile editor with a private working copy, atomic publication, and revisions that advance only on changed definitions |
| [0016](0016-hash-moderation-and-archival-primitive.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | A confirmations table with one row per member and match, one decision per reported match, liftable hash blocks, version removal in proposals, archival in the same transaction as the loss of the last version with a confirmed consequence, cleanup after misuse, and the minimal archival operation |
| [0017](0017-image-storage-and-artwork.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | A small SigV4 client for basic S3 operations with credentials from the environment only, SkiaSharp processing in memory to static WebP, content-addressed files separated from authorized uses with their own IDs and visibility, delivery through the application, the image budget, delayed deletion, and the inventory for missing and unknown files |
| [0018](0018-backup-and-restore.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | One ZIP file with a manifest and one COPY part per table through Npgsql, verification without a database, restore by replaying the backup's own migrations, classified tables, the review mode after a restore, and the post-restore hook |
| [0019](0019-archival-reactivation-retention.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | Archival, reactivation, and reassignment requests as ordinary submissions with their own actions and one open claim per record or hash, a fixed retention deadline that open requests defer, tombstones for deleted records, and one audited mechanism for direct moderation actions |
| [0020](0020-history-restoration-and-merges.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | Revision detail that expires 30 days after publication while the latest revision stays, restoration through the regular proposal route for reviewers, merges as a direct moderation action with retired records that resolve to the survivor, and a trigger that refuses links to records that are not published |
| [0021](0021-content-reports-and-restrictions.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | Reports on records, fields, image uses, and member profiles with one decision per subject, restrictions stored as fingerprints and applied when reading through one shared filter, a withheld record when its title is hidden, rechecks at publication, restoration, reactivation, and merge, and a sweep test over every read route |
| [0022](0022-contribution-api-contract.md) | Accepted for the draft contract; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | Contribution API contract 1.0.0-draft.1 as OpenAPI 3.1 under `/api/contributions/v1`, permissions per operation, edits and revisions as patches, archival and reassignment as proposal items, idempotency receipts kept 24 hours, a status feed with 7-day checkpoints, and the daily allowance shared with the Metadata Source API |
| [0023](0023-metadata-source-completion-and-quotas.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | Complete source documents with linked records and bearer artwork delivery, the size bounds for single results and batches, one daily allowance row per member counted atomically in the API key filter for both APIs, 503 for backing service outages, fixed fixture IDs only in the test host, and the pinned conformance suite in the nightly workflow |
| [0024](0024-api-documentation-and-api-access-page.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md); #4 built in M7 | The share serves its own API documentation at `/api-docs/` from the release image, the API access page shows usage with a nearly-used-up state at the last tenth, and replacing a key never revokes the old key automatically |
| [0025](0025-catalog-search-and-list-views.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | One PostgreSQL search for every web list over names normalized in C# with `pg_trgm` matching, one result per record, filters with any, all, and exclude, private saved searches that refuse lookup hashes, and list preferences kept per member on the server |
| [0026](0026-identification-navigation-and-home.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md); #6–#9, #11–#13 built in M7 | OSHash computed in the browser from the first and last 64 KiB, a web identify endpoint that answers an unknown, blocked, archived, or withheld hash alike and stores nothing, the home page order with requested corrections first, and the handoff from a missed lookup to a new proposal kept in memory only |
| [0027](0027-statistics-dashboards-and-audit-log.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md); #2 and #5 built in M7 | One definition of community totals, share-wide daily usage counters that store no hash, key, member, or address, daily snapshots that fill in after downtime, the administration dashboard with plain SVG charts, and one registry of audit actions |
| [0028](0028-community-communication-and-notification-delivery.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md); #7–#9 built in M7 | Per-type notification delivery with a daily summary, an email dispatcher where PostgreSQL decides which worker sends and each email goes out at most once after a recheck of permissions and deadlines, announcements, private conversations between Administrators and a member, member profile pages behind a share setting, and an optional onboarding checklist |
| [0029](0029-release-workflow-and-nightly-failure-issue.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | Release tag selection and the Compose pin as small Node.js scripts tested in the fast checks, a release workflow that runs the fast checks before it publishes the AMD64 image and the pinned release files, and one tracking issue for nightly failures that only scheduled runs change |
| [0030](0030-deployment-verification-upgrades-and-recovery.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | The deployment guide is executed literally by the ops suite in both proxy modes, the older release for upgrade tests is built from a milestone commit, a failed migration is forced by a table the migration also creates, readiness is held through the migration lock, and the PostgreSQL major version move goes through backup, a fresh volume, and restore |
| [0031](0031-security-verification-and-load-suite.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | Per-member limits on rapid web writes, lookups, and uploads, the permission check before any validation or storage read on every route, a database connection pool bounded at 50 by default, and the `load` suite with its 100,000-video generator, traffic mix, and invariants |
| [0032](0032-conflicting-hash-claims-and-decision-history.md) | Accepted; open items accepted for 0.1.0-rc.1 in [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | A claim of another video's OSHash is flagged as the member's open report with kind `claim`, the conflict names the holding match and the claim, the Contribution API keeps the claim with a 409 receipt, and reviewers read one history of hash decisions |
| [0033](0033-maintainer-decisions-for-the-first-release-candidate.md) | Accepted | The maintainer's answers of 2026-12-17: Moderators and Administrators publish their own explained duplicates directly, the profile picture switch stays, "incomplete" keeps its meaning, the remaining proposed decisions and the one remaining defect are accepted for 0.1.0-rc.1, and the branch goes to `main` with a first release candidate |
| [0034](0034-maintainer-decisions-for-m7.md) | Accepted | The maintainer's choices for M7 of 2026-12-17: no deprecation guarantee before Metashare 1.0.0 and one full minor release from then on, per-key hit rates on the API access page with 400 days of retention, the last backup's time on the dashboard without a warning, reactivation by ID under Add, and a new set of distinct icons |
| [0035](0035-navigation-and-page-headings.md) | Accepted | Separate menus for Review and Administration, compact page headings, one search for the current task, and contextual Add actions |
| [0036](0036-findings-of-the-first-nightly-run.md) | Accepted | The first nightly run on GitHub: PostgreSQL gets 256 MB of shared memory in the deployment and in every test suite, because Docker's default 64 MB fails parallel queries under load (53100), and a phone check with a wide font so the system font cannot widen the search page unnoticed; after the second run, tabs keep the selected tab in view when counts arrive late |
| [0037](0037-list-filters.md) | Accepted | Compact list controls, a right-hand panel for multiple filters, removable conditions and a shared menu for personal views |
| [0038](0038-creating-items-from-lists.md) | Accepted | A right-hand panel for short create forms and a dedicated page for multi-step work |
| [0039](0039-administration-and-review-lists.md) | Accepted | A shared list width, toolbar and paging footer for Administration and Review, with tables for comparison and text rows for reading |
| [0040](0040-audit-log-infinite-scroll.md) | Accepted | Infinite scroll in server batches of 20 across web lists, with stable cursors for live review queues |
| [0041](0041-date-entry.md) | Accepted | One anchored popover for single dates and ranges across forms and filters |
| [0042](0042-infinite-scroll-throttling.md) | Accepted | Space automatic list requests at least 300 ms apart in the browser and keep manual controls immediate |
| [0043](0043-share-settings-navigation.md) | Accepted | One vertical menu and a separate page for each settings destination |
| [0044](0044-editor-integration.md) | Accepted | Side-effect-free validation, scoped editor identities and targeted catalog checks |
| [0045](0045-match-observations.md) | Accepted | Count observed files once per member and association, and respect disputes across scans |
| [0046](0046-published-profile-export.md) | Accepted | Offer the published pacanido profile file to Read keys through Contribution v1 |
| [0047](0047-read-proofs-and-studio-artwork.md) | Accepted | Key-bound read proofs for archive status and published studio logos through existing artwork delivery |
| [0048](0048-contribution-api-before-1-0-0.md) | Accepted | Draft 3 as the candidate for 1.0.0: no legacy previews, everything baseline with compatibility rules, paged match reports |
| [0049](0049-hash-index.md) | Accepted | Offer the hash index and the video fetch from a commit-ordered journal that holds exactly what a lookup reveals |
| [0050](0050-filtered-index-pages.md) | Accepted | Restore matches omitted from a pinned page when they become visible again before the next synchronization |
| [0051](0051-retire-record-resolution.md) | Accepted | Retire library comparison in Contribution draft 4 and keep the reads used by bound libraries and external contributors |
