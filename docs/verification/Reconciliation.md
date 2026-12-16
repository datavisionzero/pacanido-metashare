# Reconciliation of the vision with the implementation

This is the result of the M6-09 review. It maps every requirement of the [vision](../../Vision.md) to the code that implements it, the acceptance case and test that prove it, and a status. It also collects every open point of the six verification records in one place, in [the consolidated lists](#consolidated-lists).

The review started on 2026-12-16 from the `implementation` branch at `baa8afc` (M5 complete, M6 in progress) on the branch `t3/m6-acceptance-reconciliation`. Seven read-only searches mapped the vision's sections to code and tests. Every claim that something was missing was then checked again by hand. Requirements that were missing but contained were built in this review, with tests (see [built in this review](#built-in-this-review)).

After the first pass, `implementation` was merged again at `9003db4`. It brought the security and load strand (decision 0031, M6-03, M6-08) and a follow-up of the M5 audit that added tests for about 20 requirements and moved the M5-05 observations into decisions 0025, 0026, and 0028. The tables and lists below describe the merged state. Still outside it: the operations strand's fix of two timing faults in the guide and upgrade scenarios. See [notes for the strands still in work](#notes-for-the-strands-still-in-work).

## How to read the tables

- **Requirement** paraphrases the vision. The number in parentheses is the line in `Vision.md` at `baa8afc`, so the sentence can be found quickly; the section heading links to the vision.
- **Implementation** paths are relative to `src/Metashare.Server/` when they start with `Features/`, `Hosting/`, or `Cli/`, and relative to the repository root otherwise. `Core/` means `src/Metashare.Core/`.
- **Case and test** names the acceptance case and the test class and method, Vitest file and test name, browser spec, or ops scenario that asserts the behaviour.
- **Status** uses these values:

| Status | Meaning |
|---|---|
| Verified by test | A test asserts the behaviour and passed locally in this review or in the milestone's recorded run |
| Verified by review | The behaviour was confirmed by reading the code or by a documented manual review. Usually a negative requirement ("no scheduler", "never fetched") or a visual one |
| Built, no dedicated test | The behaviour exists, but no test asserts it. Listed in [built without a dedicated test](#built-without-a-dedicated-test) |
| Partly built | Part of the requirement is missing. Listed with an example in [requirements not built or partly built](#requirements-not-built-or-partly-built) |
| Not built | Nothing implements it on this branch |
| Client dependency | The share does its part; the remainder is pacanido's work. Listed in [list (b)](#b-pacanido-dependencies-and-client-limitations) |
| Outside the agreed release | The vision or AGENTS.md excludes it. The row confirms that nothing was built |

## Summary

| Status | Requirements |
|---|---|
| Verified by test | 492 |
| Outside the agreed release | 7 |
| Verified by review | 18 |
| Built, no dedicated test | 29 |
| Partly built | 16 |
| Not built | 1 |
| Client dependency | 3 |
| Total | 566 |

A row can name a second status in its text (for example "Verified by test (Client dependency for M4-11)"); the count uses the first. Six rows marked "built in this review" are counted as Verified by test.

The most consequential findings:
1. **One requirement is not built at all:** reviewers cannot compare submission revisions (646). After a resubmission a reviewer sees only the latest revision against the published record.
2. **Sixteen are partly built.** The most consequential: a claim of another video's hash is refused but never reaches reviewers (296), hash decisions have no reviewer-visible history (327), the editor and review do not show how many videos a shared record affects (98), and restoration ignores the profile a historical revision was written under (156).
3. **Five proposed decisions contradict the vision as written** and are built that way: roles are not shown in credits when profiles are off (0028 #5), profile pictures sit behind their own setting (0017 #1), one image use ID is shared when a published image is reused (0017 #6), a deleted member's security entries keep the client address (0027 #1), and without share requirements only videos can be incomplete (0025 #2). A sixth reading conflict concerns trusted direct publication of explained duplicates (decision 0014 against vision 624 and 679). They lead [list (c)](#c-proposed-decisions-awaiting-a-maintainer).
4. **Six gaps were built in this review**, and the merged strands closed two more (the per-member throttle, 999, and the capacity scenario, 991). The largest built here is the moderation rules, artwork, and daily API limits in both setup paths (17).

## Requirements not built or partly built

### Built in this review

| Requirement | What was missing | Commit | Tests |
|---|---|---|---|
| Setup offers registration, email, catalog artwork, moderation rules, and daily API limits per role, with the same settings and validation on both paths (17) | Neither path accepted daily API limits or the moderation rules. The wizard had no artwork, moderation, or limits step. A rule error from `setup init` named the setting key instead of the setup field | `89c8393` | Core `SetupValidatorTests` (4 new, one a theory of 8 cases); integration `M1SetupTests.Both_setup_paths_offer_the_moderation_rules_and_daily_api_limits_with_the_same_validation`; Vitest `screens.test.tsx`, `membershipHelpers.test.tsx`; e2e `m1-01-setup.spec.ts` (six steps, defaults shown) |
| The completion page links to the profile editor (13) | The completion page said "later in Administration" as text only | `89c8393` | Vitest `screens.test.tsx`; e2e `m1-01-setup.spec.ts` |
| Reactivation requires all current minimum fields and relationships (608) | A reactivation published an archived record that lacked a field the share now requires | `8675060` | `M3ArchivalPreviewTests.A_reactivation_must_meet_the_minimum_requirements_in_force_now` |
| The guidelines link is reachable from any catalog editing form (464) | The add-version dialog and the archival request dialog had no link | `ceab5eb` | Vitest `catalog.test.tsx` |
| Renaming offers to keep the old primary name as an alternative (104) | The member had to retype the old name; only the merge screen offered it | `9ff3095` | Vitest `editor.test.tsx` "renaming a published record" |
| Category searches can include child categories (96) | A filter on a top-level category found only videos linked to it directly | `9aa1a29` | `M5SearchTests.A_category_filter_can_include_the_child_categories`; Vitest `catalog.test.tsx` |

Built by other strands and merged during this review:

| Requirement | Where | Evidence |
|---|---|---|
| Throttle unusually rapid web writes, lookups, and uploads per member; a throttled lookup is a temporary failure, never an unknown hash (999) | `MemberActionThrottle`, decision 0031 | M6-03, `M6SecurityTests` ([M6 record](M6.md#m6-03)) |
| Validate capacity with 100,000 videos, 100 sessions, batch lookups, sign-ins, searches, submissions, and reviews (991) | `load` suite, decision 0031 | M6-08, `M6LoadTests` ([M6 record](M6.md#m6-08)) |
| A help icon beside **File versions** and guides that open without leaving the form (M5 follow-up) | `d09daaa` | `editor.test.tsx` ([M5 record](M5.md#closed-in-the-follow-up)) |

`ceab5eb` also adds the maintainer step for a PostgreSQL major change in the release notes (970) to [Releases.md](../Releases.md#starting-a-release-maintainers).

### Still open

Ordered by consequence. Each was searched for twice; the search terms are in the review's working notes and are not repeated here.

| # | Requirement | What is missing | Example | Recorded before |
|---|---|---|---|---|
| 1 | Reviewers can compare revisions (646) | `ReviewDetail.Revisions` holds only numbers and times; no route returns an earlier revision's proposal | After a resubmission the reviewer sees revision 2 against the published record, not what changed since revision 1 | Nowhere |
| 2 | A claim of a hash that belongs to another video is flagged for reviewers (296) | The published match is kept and the claim is refused with 409 `hash_conflict`, but nothing appears in Review, the response does not name the video, and `AddVersionDialog` offers no Report link | A Contributor adds hash H to video B while H belongs to A. Match reports stay empty and the member cannot tell which video to report. A submission that was already pending when H went live is flagged | Nowhere |
| 3 | History of hash decisions, including who lifted a block and when (327) | Decisions are stored in their rows, and the Hash blocks page shows lifted blocks, but no reviewer screen shows who dismissed, removed, reassigned, or blocked a match, or why | A Moderator wants to know why a match was removed last week; only the reporter's My reports and the database hold the answer | Nowhere |
| 4 | Shared edits show how many published videos use the record, before submission and during review (98) | The record page lists linked videos (M5), but the editor and the review show no count | A Contributor edits studio "North Pier", used by 12 videos; the standalone edit page says nothing about the 12 videos | M3 open points (stale, corrected in this review) |
| 5 | Historical revisions keep their profile context during restoration (156) | Revisions store no profile; restoration validates the old values against the current profile | Profile A maps `people.externalId1` to IMDb. The share switches to profile B, which maps it to TMDb. Restoring a revision from under A publishes the IMDb value as a TMDb ID, without `profile_context_changed` | Nowhere (0015 covers drafts only) |
| 6 | General and targeted comments on a field, image, or relationship, shown beside the item (640) | The server stores a free-text item target, but the web form offers only record and field, and the editor shows no comment beside its item | A reviewer cannot attach "wrong photo" to the third gallery image, and the contributor revising the cover sees no comment next to it | Nowhere |
| 7 | Incomplete records view shows the missing requirements; review shows requirement warnings and optional improvements (610) | List rows do not say what is missing; `ReviewDetail` carries no warnings; no optional-improvement hints exist | A reviewer approving a title fix on a video that lacks a required studio sees no warning | Decision 0025 #2 covers the default fields only |
| 8 | Closed work can be reused in a new reactivation request (363) | A copied submission keeps its `edit` action, which the evaluator refuses for an archived record | A member's edit of studio S closes because S was archived. The copy says the record does not exist, so the member retypes the changes in a new reactivation | Nowhere |
| 9 | Built-in views for recently added and incomplete records of every type (274) | The Views menu has video views only. Without share requirements, "Only incomplete records" matches nothing for other types | A person with no description, portrait, or alternative names never appears under People with "Only incomplete records" | Decision 0025 #2 (videos only) |
| 10 | Validate the published representation against pacanido's schema; each artwork file at most 16 MiB; name the offending image (817) | Publication checks only the 2 MiB document limit and names the video | If the field rules drift from the pinned schema, the change publishes and the first sign is a pacanido import failure. The 16 MiB limit holds by construction (2560 px WebP at quality 85) | Nowhere |
| 11 | Flag duplicates in the gallery (902) | The flag works only for a file dropped twice in one editor session | A contributor reopens a saved draft with image A and drops A again; it shows twice without a warning | Nowhere |
| 12 | Link to affected records in the profile preview where permitted (146) | Published records are linked; archived records and open proposals that block a switch appear as counts | An Administrator who must correct an archived record cannot reach it from the preview | Nowhere |
| 13 | Category parent in search results (89) | Shown in Browse and the link picker, not in header search suggestions | "Live" under Music and "Live" under Jazz look identical in suggestions | Nowhere |
| 14 | Roles shown wherever a member is credited while profiles are off (484) | Credits show the username and picture only | With profiles off, a video's change history shows "carla" without "Contributor" | Decision 0028 #5 (conflicts with the vision) |
| 15 | Profile pictures whenever the storage connection is verified, independent of the artwork policy (896) | Pictures depend on their own setting, off by default and switched on by setup when storage verifies | A share that adds and verifies storage after setup has no profile pictures until an Administrator switches them on | Decision 0017 #1 |
| 16 | One opaque ID and one review status per approved use (815, 930) | Reusing a published image puts the same use ID on a second record | A report hides a reused logo on studio B, and it disappears from studio A too | Decision 0017 #6 (the conflict is not noted there) |
| 17 | IP addresses deleted with the entry; deleted members retain no personal identifiers (742, 744) | A deleted member's own security entries keep the client address until audit retention removes them | A failed sign-in entry shows Deleted User and the address for up to 90 days. The deletion preview says nothing that identifies the member remains | Decision 0027 #1, M5-10 |
| 18 | Unattended setup offers the same settings as the wizard (17) | `auditRetentionDays` is accepted by `setup init` but not offered by the wizard | An operator using the wizard sets the audit retention in Administration after setup | Nowhere (minor) |
| 19 | OSHash actions while a video is locked (587) | Reporting and supplying technical details during a lock are built; only adding and confirming are asserted | — | Nowhere (test gap) |
| 20 | No self-service export of personal data; the operator answers from the database (538) | Correctly not built, but the operator procedure is not documented | An operator receiving an access request has no guide section to follow | Nowhere |

## Built without a dedicated test

These behaviours exist and were confirmed in the code, but no test asserts them. Most are cheap to add; none was added in this review, which spent its time on the missing requirements above. The per-section tables mark each one.

- **Membership and security:** the email request limits of password recovery; the registration throttle per address (only the per-invitation rule is tested); the `admin recover` notice containing no credentials; unattended `setup init` refusing Required email after a failing SMTP test (the shared web path is tested); the daily limit default of 10,000 for every role (only Contributor is asserted).
- **Review settings:** switching automatic approval off cancels pending timers; withdrawing the duplicate allowance or direct publication cancels them; re-enabling never restarts a timer; a new delay applies to future work only (`ReviewSettingsChangeHandler`). The duplicate recheck inside the automatic approval handler. The `potentialDuplicates` queue filter and "Save as my default view".
- **Catalog rules:** size, resolution, and duration cannot be made mandatory; a reactivation that adds versions past 100; the duplicate check's `archived_record` match with `request_reactivation` (`M3ArchiveLinkTests` asserts only the name rule); pending reports do not change confidence (the test runs at threshold 0); confirmations never resolve a report; 2,000-character limits on comments, explanations, reports, and reasons; announcement and message bodies of 5,000; saved search names of 100 and the limit of 100 saved searches; a private draft claims no external ID; social links survive a profile switch; a preview token goes stale after a profile publication.
- **Images:** the no-disk guarantee for the Contribution API upload, profile pictures, the share logo, and a failed decode (the watcher test covers `POST /api/web/images`); paste, drag and drop, and drag reordering in the gallery; the session duplicate flag; the published image staying deliverable while a replacement is pending; a 21st image refused through the Contribution API.
- **Web interface:** the 13 colors, the 16 px system font, and tabular numbers against `tokens.css`; the sticky editor bar; an admin page never changing the landing page; lazy thumbnails with reserved space; a missing image keeping the text link in lists; required and common fields first in the editor; errors staying visible until resolved; the deadline time zone.
- **APIs:** alias search and ranking through `POST v1/search`; `requiredBy: "share"` in capabilities; the blocked-hash explanation through the Contribution API.

The M5 audit's list of untested requirements was closed by its follow-up, which the [M5 record](M5.md#closed-in-the-follow-up) lists with the new tests. The merged security strand added tests for the password-recovery throttles, the persistent session cookie, the offline blocklist, and the credential checks (M6-03).

## Product boundary checks

| Boundary (AGENTS.md) | Result | Evidence |
|---|---|---|
| Member images only in S3-compatible storage, never on the server's disk | Holds | No server code writes image bytes to disk; the only file writes are backups and CLI output. `M3StorageConnectionTests` watches the file system during a web upload. Other upload routes read into memory only (no dedicated watcher test, see above) |
| Basic S3 operations without provider extensions | Holds | `S3ObjectStorage` uses put, head, get, list with a prefix, and delete with SigV4 (decision 0017). M6-10 ran them against the reference provider |
| OSHash only | Holds | `OsHash` is the only hash type in the source and contribution APIs, the web identify route, and the schema |
| Unknown lookup hashes never retained | Holds | `M1PrivacyTests` dumps every table and scans logs, metrics, caches, and exceptions; `M1PrivacyFailureTests` also reads the PostgreSQL server log. Saved searches refuse hashes (0025). Request logs record the route pattern only |
| Metadata Source API read-only | Holds | No write route under `/api/v1/`; bearer keys are refused on `/api/web/` (M1-06) |
| Contribution API documented before implementation | Holds | Contract 1.0.0-draft.1 under `docs/api/` preceded the M4 routes (decision 0022) |
| Exactly eight CLI commands | Holds | `CliTests.Registers_exactly_the_eight_commands_of_the_vision` and the ops `cli` scenario |
| Nothing from the out-of-scope list | Holds | No bulk import, profile import, offline catalog copy, general CLI administration, MCP service, or backup scheduler exists in any module, the CLI, or the web app |
| Extended tests run only in the nightly workflow | Holds | `WorkflowScheduleTests` (16 tests) fail if another workflow mentions an extended suite or uses `schedule` or `workflow_dispatch` |

## Number checks

Every figure in the vision was compared with the constant that implements it: field lengths, slot counts, batch and page limits, response budgets, image sizes and quality, retention periods, deadlines, defaults, session lifetime, chart ranges, colors, and the page size options. All match, except:

- **Share name in the setup wizard:** the wizard allowed 80 characters while the server and Administration allow 100. Fixed in `89c8393`.
- **Saved search names** are counted in UTF-16 units, so 60 emoji are refused as more than 100 characters. Every other limit counts text elements.
- **The unpublished image budget** is 1 GiB and the refusal shows "1,024.0 MB" where the vision says 1 GB. Decision 0017 #2 ("MB means MiB") covers the unit; the message could say "1 GB".
- **The Contribution API upload error** says "20 MiB" while the web says "20 MB" (0017 #2 asks for "MB").
- **Name uniqueness** ignores case and also collapses whitespace; the vision says "ignoring case". Asserted by `M3CatalogRulesTests`.
- **The lookup retry hint** is 5 seconds (`LookupService.RetryAfterSeconds`); other outages answer 30. Decision 0023 #5 said 30 everywhere; corrected there with a note in this review.

Numbers the code adds without a vision figure (throttle windows, password length and blocklist size, PBKDF2 iterations, 1–8,760 hour ranges, the 36,500-day retention cap, a 2-minute review presence timeout, the queue cap below) are consistent with their decision records.

## Other findings

Not requirement gaps, but worth a maintainer's attention. None was changed in this review unless it says so.

- **Hidden review queue cap.** `ReviewQueueService.ListQueueAsync` loads the oldest 2,000 pending submissions and returns at most 500. Newer submissions beyond that never appear, and the no-reviewer warning counts only those 2,000. No test or record mentioned it.
- **HTML `maxLength` silently cuts pasted text** in the bio, announcement, admin message, saved search name, API key name, reassignment reason, archived version labels, and share name fields. Pasting 600 characters into the bio keeps 500 without a message, against "never truncate". The record editor uses counters and lets the server refuse, which is the intended pattern.
- **The pre-restore warning in `--json` mode** appears only in the final result, not before restoring (vision 56 says "before restoring").
- **Restore migrations** are applied in the same step, not "at the next start" (vision 56). The outcome is the same and the guide says so.
- **The assisted recovery precondition is not enforced.** An Administrator can issue a code although the member still has a verified email or unused recovery codes (vision 494). No warning is shown.
- **An SMTP change while email is Required** needs no new test delivery; only switching delivery off is refused (vision 415, "the same checks for later policy changes").
- **Own lock gives the wrong advice.** The author of the locking submission is told to wait for a reviewer, not to revise their own submission (591). The API exposes `lockYours`; the web type does not.
- **Reactivation drafts claim nothing,** so the one-draft-per-record rule does not cover drafts that reactivate or edit an archived record.
- **Web queue filters work one way only:** a reviewer cannot select "not resubmissions" or "no duplicates", although the server accepts `false`.
- **Labels:** the review page says "Back to the queue" where the vision says "Back to results"; `versions=without` is "Videos without an OSHash" in Browse and "Videos awaiting a first file version" on Home; the navigation path is Administration → Catalog → Metadata profile, not Administration → Metadata Profile (a redirect exists).
- **Theme colors outside the vision's table:** a header shade, muted text, hover and tint shades, and a few hard-coded values (`Navigation.css`, `Notice.css`, `Toast.css`, `AppShell.css`, `MemberName.css`, `Field.css`). None contradicts the 13 values.
- **Paste needs focus.** The gallery promises "paste from the clipboard", but paste works only while focus is inside the drop zone.
- **A new API key starts with Read selected**, where the vision says members choose permissions explicitly.
- **The OSHash hint in search** links to Identify without handing the hash over; the member pastes it again.
- **Required documents are readable anonymously** in invitation-only mode. Not forbidden, but beyond a minimal landing page.
- **Help icons are sparse** (three screens), and the Identify help icon sits inside the collapsed paste section.
- **Record history is shown to every member** (decision 0020 #2) where vision 223 names Moderators and Administrators for history; revision detail stays with reviewers.
- **Moderation actions also appear in the audit log** besides their own histories (vision 748 says they remain in their histories). Not forbidden.
- **Throttle counters live in memory** and reset when the container restarts (decision 0031, proposed decision 3, for one application container). The deployment guide does not say it.
- **Decision 0028** says profile pictures follow both profile switches; the code follows `profiles.pictures_enabled` only, which matches the vision.
- **A stale code comment** in `SourceApiModule.ReadBodyAsync` says oversized bodies yield 413; the code and the documentation answer 400 `request_too_large`.

## Documents corrected in this review

| Document | Correction | Commit |
|---|---|---|
| `README.md` | The `setup init` row lists `--registration`, `--default-role`, `--email-policy`, `--smtp-password-file`, and the moderation and limit settings. The status paragraph describes what can be run now | `89c8393`, `fb7dbb1` |
| `docs/Releases.md` | Two anchors pointed to headings that no longer exist (`#selecting-a-version` and the downgrade section). New maintainer step 4: announce a PostgreSQL major change first in the release notes | `ceab5eb` |
| `docs/api/metadata-source.md` | A match carries the share's confidence, `exact` or `probable`, not always `exact`. The 403 table gains `acknowledgment_required`, `two_factor_enrollment_required`, `email_verification_required`, and `share_under_review` | `31f1cd6` |
| Decision records 0009, 0011, 0012, 0013, 0014, 0016, 0019, 0021, 0023 | Links to vision headings that had been renamed | `31f1cd6` |
| Decision 0015 #4, 0016 #5 | Marked *Settled* (by the image integration and by 0019) | `31f1cd6` |
| Decision 0021 #6 | Update note: the M5 profile pages enforce the hidden display name too | `31f1cd6` |
| Decision 0023 #5 | Note that lookups answer with a 5-second retry hint | `fb7dbb1` |
| Web UI text | The proposal editor's shared-record note said "after the whole proposal is approved", which is wrong for trusted direct publication. The Draft glossary entry. The profile warning sent members to the profile page, which is for Administrators; it now names API access and Help → Connect pacanido | `ceab5eb` |
| `docs/verification/M1.md` | The open review findings and remaining-work cells are replaced by the fix and its test | `fb7dbb1` |
| `docs/verification/M3.md`, `M4.md` | Stale open points (the video list built in M5, the change feed carried twice) are corrected and point here | `fb7dbb1` |
| `docs/verification/M6.md` | Assembled in the format of M5.md from the release fragment and, after the merge, the security and capacity fragment; both fragments were removed | `89c8393`, `fb7dbb1`, `c478961` |
| `README.md` `load` row | Said "Planned"; now describes the suite and its settings | `c478961` |
| Decision 0031 | Its link to the removed security fragment points to the M6 record | `c478961` |

Checked and found correct: the connection guides recommend the weekly recheck and explain why a first version reaches a library late (Help → Connect pacanido step 4, [metadata-source.md](../api/metadata-source.md#connect-pacanido), [integration guide](../api/integration-guide.md#client-limitations), and the API access page); client limitations are in the same places; the six required API examples exist and `ApiDocumentationTests` enforces them; every README command exists and matches the CLI help; `Releases.md` matches the three workflows.

## Consolidated lists

Each open point appears here once. The verification records point here instead of repeating them.

### (a) Evidence still pending

1. **Every Nightly cell is Pending.** The branch has never been pushed, so the nightly workflow has never run. A maintainer starts it manually only on explicit request.
2. **M6-03 and M6-08** passed locally on the security strand's branch (`71b9d8d`, the load run on `35dd1fc`) before its merge. The capacity figures come from one development machine with requests in process and no TLS, proxy, or network; 10,000 members are not simulated.
3. **Open observation from the load run:** the server held up to 56 PostgreSQL connections (57 in an earlier run) against a pool cap of 50. No request failed and the count stayed below PostgreSQL's 100; the cause is unexplained ([M6 record](M6.md#open-observation-connections-above-the-pool-limit)).
4. **Open observation from the load run:** an approval rechecks every similar pending submission inside its transaction. With hundreds of near-identical pending titles, approvals took seconds and held locks ([0031, proposed decision 5](../decisions/0031-security-verification-and-load-suite.md#proposed-product-decisions)).
5. **M6-01, parts not runnable locally:** a published image from GHCR, `git clone --branch <tag>`, the Bunny Storage dashboard steps and a live zone, `CADDY_TLS=acme` with a public domain, a proxy on the host through the edge gateway address, `backup verify` on a second machine.
6. **M6-06 and M6-07:** the release workflow and the nightly `failure-issue` job have never run on GitHub (GHCR push, generated notes, `--latest`, the rerun path, package visibility, `ci.yml` as a called workflow, label creation, issue commands).
7. **M6-10:** the reference provider check ran once on the image strand's tree. The nightly workflow has no credentials, so it stays pending there.
8. **M4-01 and M4-08:** the Contribution API contract stays 1.0.0-draft.1 until a real client completes the M4-08 flow.
9. **M2-16:** releasing images when an unsuccessful submission expires has no dedicated test.
10. **M3-20:** no browser spec for unreachable storage, because setup always verifies it.
11. **M5:** no first-time participants (M5-05); viewport emulation only, no real devices (M5-06); an unreadable file simulated with `NotReadableError` (M5-04); the remaining work of M5-08 and M5-10 (both in list (c)) and the points [still open](M5.md#still-open) in the M5 record.
12. **The behaviours in [built without a dedicated test](#built-without-a-dedicated-test).**
13. **The operations rows** in [M6-ops.rows.md](M6-ops.rows.md) are assembled into M6.md after the operations strand's fixes are merged.

### (b) pacanido dependencies and client limitations

Pinned client: pacanido 0.1.0-rc.29 (`daa6dab`), contract 1.0.0-draft.8. The share works without a pacanido checkout. Operators and members find these limitations in Help → Connect pacanido, [metadata-source.md](../api/metadata-source.md#connect-pacanido), and the [integration guide](../api/integration-guide.md#client-limitations); the evidence is in the [M4 client observations](M4.md#client-observations).

1. **Live search (M4-11):** a result for a studio with an owner or a category with a parent fails the whole request with 502 `invalid_source` in the client. The share returns `ownerPersonId`, `parentId`, and the related record.
2. **Large batches (M4-12):** the client makes three attempts and never sends smaller groups, so a library with many large matches needs manual reruns. The share keeps completed items and marks the rest `retry`.
3. **Refresh (M4-13):** no automatic refresh; a local edit is protected only by the lock; a reassigned match overwrites the local video under the same local ID; a merge is not recognized; aliases are not used.
4. **Merge versus reassignment (711):** libraries must tell a confirmed merge from a hash reassignment before updating a source link. The pinned protocol has no merge signal (decision 0020); the share resolves a retired ID to the retained record.
5. **Contribution flow (M4-08):** completing a multi-record contribution from pacanido or the pacanido Editor is client work.
6. **Minimum profile revision:** the share always sends `profileRevisions`. Fresh imports and upgrades were verified against rc.29 (M4-11); a later client must keep accepting them.

### (c) Proposed decisions awaiting a maintainer

Grouped by consequence and ordered within each group. Each line gives the assumption the code follows now. Items marked settled in their records, items that are notes rather than product questions (0016 #2, 0017 #8), and decisions without open items are left out.

**Tier 1. Built in a way that differs from the vision.** Each needs a choice: change the code, or change the vision.

| Record | Item | Assumption the code follows | Reason or recommendation in the record |
|---|---|---|---|
| [0028](../decisions/0028-community-communication-and-notification-delivery.md) | #5 | With profiles off, credits show plain names without roles (vision 484 asks for the role) | — |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #1 | Profile pictures follow `profiles.pictures_enabled`, off by default and switched on by setup when storage verifies (vision 896: whenever the connection is verified) | — |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #6 | A reused image keeps its use ID on both records, so hiding it on one hides it on both (vision 815 and 930: one ID per approved use) | — |
| [0027](../decisions/0027-statistics-dashboards-and-audit-log.md) | #1 | A deleted member's own security entries keep the client address until audit retention removes them (vision 742 and 744: deleted with the entry, no personal identifiers retained) | The address belongs to the event, not to the account |
| [0025](../decisions/0025-catalog-search-and-list-views.md) | #2 | Without share requirements only videos can be incomplete (release date, studio, people); other types never are (vision 274 names the views for every type) | — |
| [0014](../decisions/0014-review-policy-timers-retention-and-notifications.md) | decision text | An explained potential duplicate from a trusted role publishes directly when direct publication is on (`ReviewPolicy`: duplicates rule out the timer, never direct publication) | Vision 679 says flagged duplicates require manual review, and 624 says a required manual decision rules out direct publication by Trusted Contributors |

**Tier 2. Data, security, operations, and the API contract.** These shape stored data, recovery, or what clients depend on once the contract leaves draft.

| Record | Item | Assumption the code follows | Reason or recommendation in the record |
|---|---|---|---|
| [0030](../decisions/0030-deployment-verification-upgrades-and-recovery.md) | P1 | The guide's warning and its failure entry are enough for this release | Recommendation: in the first release that changes the major version, name the volume after it |
| [0031](../decisions/0031-security-verification-and-load-suite.md) | #5 | Each approval rechecks every pending submission with a similar name inside its transaction, so its cost grows with near-duplicate pending work | Hundreds of near-duplicates of one name are unusual with 20 open submissions per member |
| [0028](../decisions/0028-community-communication-and-notification-delivery.md) | #2 | An email interrupted after it was claimed is not retried (at most once); the notice stays in the app | — |
| [0019](../decisions/0019-archival-reactivation-retention.md) | #7 | Switching retention to 0 leaves deletions already scheduled in place; the settings page says the change applies to later archivals | — |
| [0018](../decisions/0018-backup-and-restore.md) | P1 | Automatic approval of non-Administrator work does not run while a restored share is under review | — |
| [0018](../decisions/0018-backup-and-restore.md) | P2 | Invitation tokens and email links are restored and work after the reopening, within their own expiry | — |
| [0018](../decisions/0018-backup-and-restore.md) | P3 | A backup taken before setup restores with setup pending and a new setup code | — |
| [0022](../decisions/0022-contribution-api-contract.md) | #1 | Discovery is refused with 403 `acknowledgment_required` like every other request | — |
| [0022](../decisions/0022-contribution-api-contract.md) | #3 | A checkpoint older than 7 days answers 410, and the client lists its submissions again | — |
| [0022](../decisions/0022-contribution-api-contract.md) | #4 | A stale submission revision merges | The revision succeeds and keeps both changes |
| [0022](../decisions/0022-contribution-api-contract.md) | #5 | The client sends one consent flag per value; a value without its flag is 422 `consent_required` | — |
| [0022](../decisions/0022-contribution-api-contract.md) | #7 | A Reader's key may call the record endpoints | — |
| [0022](../decisions/0022-contribution-api-contract.md) | #8 | The guide recommends polling every 15 minutes while corrections are outstanding and hourly otherwise; the server sets no minimum | — |
| [0022](../decisions/0022-contribution-api-contract.md) | #9 | A retried draft or comment write returns the original status with the current draft; receipts keep identifiers only | — |
| [0022](../decisions/0022-contribution-api-contract.md) | #10 | Each submission revision records whether it came from `web` or `api` | — |
| [0023](../decisions/0023-metadata-source-completion-and-quotas.md) | #1 | Discovery and artwork count against the allowance and can answer 429 and 503 | The vision counts every authenticated request, and a client treats unexpected statuses as failures |
| [0023](../decisions/0023-metadata-source-completion-and-quotas.md) | #2 | A role with a zero allowance answers 403, not 429 | 0 means the role has no API access, which is not a temporary condition |
| [0023](../decisions/0023-metadata-source-completion-and-quotas.md) | #3 | Refused requests are not counted | Counting refusals would only move the reset further away for a client that keeps retrying |
| [0023](../decisions/0023-metadata-source-completion-and-quotas.md) | #4 | The allowance resets at midnight UTC, not 24 hours after first use | One visible reset time is easier to explain and to show |
| [0023](../decisions/0023-metadata-source-completion-and-quotas.md) | #5 | Outages answer 503 with a 30-second retry hint on every route, including the web API | Every outage is temporary to the caller |
| [0023](../decisions/0023-metadata-source-completion-and-quotas.md) | #6 | Artwork IDs are image use IDs | Uses are moderated individually (0017) |
| [0023](../decisions/0023-metadata-source-completion-and-quotas.md) | #7 | A dangling reference is dropped instead of refusing the document | The client cannot resolve the ID anyway, and the rest of the document stays useful |
| [0025](../decisions/0025-catalog-search-and-list-views.md) | #8 | The Metadata Source API and Contribution API record searches keep the older matcher, without umlaut spellings or typo tolerance | Keeps the source side compatible with the pinned conformance suite |
| [0031](../decisions/0031-security-verification-and-load-suite.md) | #1 | Per member, web writes are limited to 60 a minute and 1,000 an hour, lookups to 30 a minute and 600 an hour, and uploads to 60 in 10 minutes | No person reaches them interactively |
| [0031](../decisions/0031-security-verification-and-load-suite.md) | #2 | The bearer APIs have no short-interval limit; the daily allowance is their only limit | The vision's daily limit forbids shorter quotas on the APIs |
| [0031](../decisions/0031-security-verification-and-load-suite.md) | #3 | The limits are kept in memory while a share runs one application container | Recommendation: move them to PostgreSQL in the change that adds multi-instance support |
| [0024](../decisions/0024-api-documentation-and-api-access-page.md) | #4 | No minimum deprecation period | Agree on at least one minor release between announcement and removal, and add it to the vision |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #1 | A field report hides every value of the field at the reported revision | Field-level granularity, as the vision names "an individual field" |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #2 | A hidden scalar cannot be emptied by an edit | Preservation protects against edits that could not see the content |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #3 | Reintroduction is checked per record | A restriction concerns content in its place |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #4 | Updating an open report moves its revision to the latest | The update means the member reports what they see now |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #5 | A reversal does not notify the reporters | The reporters already heard the outcome, and a reversal is an internal correction that reviewers can see |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #6 | The hidden display name is enforced where other members see display names | Uses are moderated individually, as in 0017 |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #7 | Reviewers inspect restricted material in the content review only | — |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #8 | The rate limit is fixed at 20 new reports per member per hour | 20 covers a member who reports a burst of spam records and stops a flood of reports |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #9 | Version labels cannot be reported as a field | A version label belongs to a file version, not to the record document the vision's field reports name, and version corrections already offer a reviewed fix with |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #10 | A withheld record that holds a claim is not identified | The record's ID would let her find out that the record exists and is withheld |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #11 | Review screens leave hidden content out for Moderators too | Consistent with decision 7, reviewers inspect restricted material in the content review only |
| [0021](../decisions/0021-content-reports-and-restrictions.md) | #12 | Contributors see which fields are restricted, never what was hidden | The fact of a restriction is not restricted content |
| [0020](../decisions/0020-history-restoration-and-merges.md) | #1 | Only Moderators and Administrators restore, and the direct publication setting applies to restorations like any edit | — |
| [0020](../decisions/0020-history-restoration-and-merges.md) | #2 | Every reader sees who changed a published record and when; revision documents and comparisons are for reviewers | — |
| [0020](../decisions/0020-history-restoration-and-merges.md) | #3 | A superseded revision keeps its detail while an open submission is based on it | — |
| [0020](../decisions/0020-history-restoration-and-merges.md) | #4 | A merge repoints published links without taking the lock; the open edit merges at approval | — |
| [0020](../decisions/0020-history-restoration-and-merges.md) | #5 | A merge fills empty survivor fields from the duplicate and keeps the duplicate's name as an alternative, unless the reviewer chooses otherwise | — |
| [0020](../decisions/0020-history-restoration-and-merges.md) | #6 | After 30 days an approved submission keeps its status, record IDs, reviewer, and times, without documents, comparisons, or comments | — |
| [0020](../decisions/0020-history-restoration-and-merges.md) | #7 | Requests that target a retired record close with `record_merged`, and the author is notified | — |
| [0019](../decisions/0019-archival-reactivation-retention.md) | #1 | The direct endpoint removes any live version with a reason and archives the video only on the last one with `expectArchival` | — |
| [0019](../decisions/0019-archival-reactivation-retention.md) | #2 | A Moderator's own reactivation request needs another reviewer; the direct reactivation is the single-record shortcut | — |
| [0019](../decisions/0019-archival-reactivation-retention.md) | #3 | Contributors see the permitted details of an archived record by ID through the duplicate check, and cannot browse the archive | — |
| [0019](../decisions/0019-archival-reactivation-retention.md) | #4 | Deleted records stay as tombstones with state `deleted` and no metadata, so IDs are never reused | — |
| [0019](../decisions/0019-archival-reactivation-retention.md) | #5 | After the archive deadline, new reactivations are refused at once (`archive_expired`) | — |
| [0019](../decisions/0019-archival-reactivation-retention.md) | #6 | The request stays pending; at review the record no longer exists and the reviewer rejects it | — |
| [0016](../decisions/0016-hash-moderation-and-archival-primitive.md) | #1 | The reviewer becomes the supplier of a reassigned match, and it starts with zero confirmations | — |
| [0016](../decisions/0016-hash-moderation-and-archival-primitive.md) | #3 | A decision fails with `consequence_changed` unless `expectArchival` matches what the reviewer saw | — |
| [0016](../decisions/0016-hash-moderation-and-archival-primitive.md) | #4 | A Moderator's own removal of a video's last version publishes directly and archives the video | — |
| [0016](../decisions/0016-hash-moderation-and-archival-primitive.md) | #6 | Final deletion clears the reporter and confirming member; open reports stay anonymously and confirmations keep counting | — |
| [0015](../decisions/0015-catalog-rules-external-ids-profiles.md) | #1 | Switching to an identical definition under a new ID is blocked too | Any change of the active ID is blocked while profile-dependent values exist |
| [0015](../decisions/0015-catalog-rules-external-ids-profiles.md) | #2 | Discovery requires the current publisher revision | `profileRevisions` always names the current revision, and documents name it too |
| [0015](../decisions/0015-catalog-rules-external-ids-profiles.md) | #3 | Changing the requirements revalidates open proposals | As for profile publication |
| [0030](../decisions/0030-deployment-verification-upgrades-and-recovery.md) | P2 | Exit 2 before the database is read is acceptable; the documented rerun exits 3 | — |
| [M4 record](M4.md) | change feed | The Contribution API has no change feed for content decisions and reversals; a client learns of one only by reading again | Restrictions apply when reading, so both APIs hide restricted content at once |

**Tier 3. Defaults, wording, and display.** The code follows the recommendation in the record; a maintainer can confirm them together.

| Record | Item | Assumption the code follows | Reason or recommendation in the record |
|---|---|---|---|
| [0017](../decisions/0017-image-storage-and-artwork.md) | #2 | MB means MiB | Recommendation: keep |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #3 | The budget counts the optimized file and thumbnail once each, only the current revision of a pending submission, and fresh uploads for 24 hours | Recommendation: keep |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #4 | JPEG, PNG, WebP, and GIF are accepted; HEIC, AVIF, and others are refused | Recommendation: keep for this release |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #5 | Hidden means hidden for the uploader too | Recommendation: keep, so a hidden image cannot be shared by its uploader's link |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #7 | Only moderators and reviewers open images found only on an archived record or an older revision | Recommendation: keep until a public history view exists |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #9 | Earlier artwork of the same record is available to every edit | Recommendation: keep |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #10 | Merges carry hidden uses and ignore the artwork switch | Recommendation: keep |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #11 | Restoration refuses every hidden image of the revision | Recommendation: keep |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #12 | An upload that never reached a saved draft counts against the budget until its 24-hour hold ends | Recommendation: keep the hold, which protects an upload that the editor has not saved yet, and do not change behaviour |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #13 | Restoration does not check the bucket; a lost file leaves the record readable and appears in the missing list | Recommendation: keep |
| [0017](../decisions/0017-image-storage-and-artwork.md) | #14 | The missing list covers optimized images only | Recommendation: keep for this release |
| [0024](../decisions/0024-api-documentation-and-api-access-page.md) | #1 | The API documentation is public on every share | The files reveal nothing about the share |
| [0024](../decisions/0024-api-documentation-and-api-access-page.md) | #2 | "Nearly used up" starts at the last tenth of the daily limit | Recommendation: keep |
| [0024](../decisions/0024-api-documentation-and-api-access-page.md) | #3 | Replacing a key never revokes the old key automatically | The vision's "verifying a replacement before revoking" means the member decides |
| [0025](../decisions/0025-catalog-search-and-list-views.md) | #1 | Typo tolerance starts at five characters | Short words match too many records by similarity |
| [0025](../decisions/0025-catalog-search-and-list-views.md) | #3 | With artwork disabled, every list is a table, and the member's grid choice is kept | A grid without images is worse than a table, and the choice should survive a temporary change |
| [0025](../decisions/0025-catalog-search-and-list-views.md) | #4 | A saved search keeps filter values that name records the member can no longer see | The member decides whether to edit the search |
| [0025](../decisions/0025-catalog-search-and-list-views.md) | #5 | A member can keep up to 100 saved searches | Enough for heavy use and a bound on storage |
| [0025](../decisions/0025-catalog-search-and-list-views.md) | #6 | The record page lists linked videos by release date, oldest first, twelve at a time | The same order as Browse's release date sort keeps one meaning for that order |
| [0025](../decisions/0025-catalog-search-and-list-views.md) | #7 | "Publication date range" filters by the video's release date | The vision uses "publication date" for the release date elsewhere |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #1 | Web identification does not count toward the daily API allowance; the per-member web throttle of 0031 limits it | The vision counts API requests made with keys |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #3 | Readers get no add-file actions after a missed lookup | Adding a version is a contribution and needs the Contributor role |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #4 | The handoff to Add → Video does not survive a reload | Keeping the hash out of storage is worth a lost step in a rare case |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #5 | Pasting an OSHash is offered but collapsed | The vision names files first, but some members already have hashes from their media tools |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #6 | "Your tasks" lists a Contributor's own submissions that wait for review | Recommendation: label it "Waiting for review" and place it after the tasks |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #7 | "Add my file here" publishes the version at once, with no hint before the click | Recommendation: add one line under the title search saying it publishes at once |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #8 | "Exact match" beside each version reads like the member's own check | Recommendation: label it "Confidence: exact" on record pages |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #9 | Some icons look alike at 16 px | Recommendation: choose more distinct icons in a design pass |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #10 | Adding a version prefills the file details, while confirming a match shares nothing unless the member opts in | Recommendation: no change |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #11 | "Propose a new person" shows every person field | Recommendation: show only the name, with "More details" collapsed |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #12 | "Reactivate an archived record" sits in the In this proposal panel of every edit | Recommendation: move it to Add, or behind a less prominent link |
| [0026](../decisions/0026-identification-navigation-and-home.md) | #13 | "You already confirmed this match" appears right after the first confirmation | Recommendation: say "You confirmed this match" during the same visit |
| [0027](../decisions/0027-statistics-dashboards-and-audit-log.md) | #2 | Per-key daily match and miss counts have no reader | Drop the two columns in M6 unless the API access page starts to use them |
| [0027](../decisions/0027-statistics-dashboards-and-audit-log.md) | #3 | The members total counts active and suspended accounts | A suspended member is still a member of the community |
| [0027](../decisions/0027-statistics-dashboards-and-audit-log.md) | #4 | Statistics are kept for 400 days and restored with backups | Recommendation: keep them in backups |
| [0027](../decisions/0027-statistics-dashboards-and-audit-log.md) | #5 | No backup age on the dashboard | Show the time of the last backup in M6 if the backup command starts to record it in the database |
| [0028](../decisions/0028-community-communication-and-notification-delivery.md) | #1 | The daily summary goes out at one fixed time, 07:00 UTC, shown on the settings page | — |
| [0028](../decisions/0028-community-communication-and-notification-delivery.md) | #3 | Members answer administrative conversations but do not start them | — |
| [0028](../decisions/0028-community-communication-and-notification-delivery.md) | #4 | Every Administrator reads and answers every administrative conversation | — |
| [0028](../decisions/0028-community-communication-and-notification-delivery.md) | #6 | An account pending deletion has no profile page (404, like a deleted one) | — |
| [0028](../decisions/0028-community-communication-and-notification-delivery.md) | #7 | Notifications do not name their subject | Recommendation: show the first affected record's title, read when the list is shown |
| [0028](../decisions/0028-community-communication-and-notification-delivery.md) | #8 | Home says "Continue editing" while the submission and the notice say "Revise and resubmit" | Recommendation: use "Continue editing" in the notice as well |
| [0028](../decisions/0028-community-communication-and-notification-delivery.md) | #9 | A Moderator sees their own presence in the queue | Recommendation: say "You are reviewing this" for the viewer's own presence |
| [0029](../decisions/0029-release-workflow-and-nightly-failure-issue.md) | #1 | A re-run of a scheduled run changes no issue; the next scheduled run closes it | — |
| [0029](../decisions/0029-release-workflow-and-nightly-failure-issue.md) | #2 | A failure in a run canceled later opens or comments on the issue, and never closes it | — |

The eleven M5-05 usability observations are the rows 0026 #6 to #13 and 0028 #7 to #9 above. Proposed decision 7 of 0027 (a counter table for the Home totals) is resolved by 0031 proposed decision 4: the exact query takes about 17 ms with 100,000 videos, so no counter table is needed.

### (d) Before the first push and release

1. **The stand-in commits must reach the remote.** The upgrade suite builds the earlier releases from `7f817d6` (the M4 milestone commit) and `924f8c5` (the merge that introduced the backup seal) and fetches them by SHA from `origin` when the checkout lacks them. Both are ancestors of this branch. Merge into the default branch without squashing or rebasing, or push a tag on each, so the nightly `upgrade` job can fetch them. After the first real release, point `OPS_UPGRADE_FROM` and `OPS_SEALED_FROM` at release tags.
2. **Merge the operations strand's fix** of the two timing faults and assemble its rows ([M6-ops.rows.md](M6-ops.rows.md)) into M6.md.
3. **Pin the Compose file before tagging.** `deploy/compose.yaml` pins `0.1.0-rc.1`. Run `node scripts/ci/pin-compose.mjs --pin ghcr.io/datavisionzero/pacanido-metashare:<version> deploy/compose.yaml` and commit it on the release branch; the release workflow's `plan` job refuses a tag whose version does not match the pin. See [Starting a release](../Releases.md#starting-a-release-maintainers).
4. **Make the GHCR package public after the first publication,** so operators can pull without signing in. A new package's visibility is set on GitHub, not by the workflow.
5. **Run the nightly workflow once on request** after the push, to fill the Nightly cells. Its results do not gate the release.
6. **Decide the tier 1 items of list (c),** or accept them as the documented behaviour of the first release candidate.

## Notes for the strands still in work

- **Decisions 0026 and 0027 (M5 strand):** 0031 resolves 0027's proposed decision 7 (no counter table) and adds the web throttle that 0026's proposed decision 1 deferred ("a separate web rate limit can follow if abuse appears"). Both records should say so.
- **Operations strand:** `Deployment.md` step 8 lists only `--registration invitation`; the CLI also accepts `open`, and `setup init` now accepts the moderation and limit settings. The guide could mention that throttle counters reset on restart.
- **M5 record:** M5.md links use `../Vision.md`, which resolves outside `docs/`; they need `../../Vision.md`. Decision 0025 links to `#search-and-browsing`, which is not a vision heading (now "Catalog search and saved searches").

## Reconciliation by Vision section

### Product scope

Vision: [Product scope](../../Vision.md#pacanido-metashare-product-vision)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| A share has its own name, members, catalog, profile and API base URL. A share can use open registration or invitations only (5) | `Features/Settings`, `Hosting/MetashareOptions.cs` (`ApiBaseUrl`) | M2-01 `M2RegistrationTests`; `OptionsAndThrottleTests.Public_url_defines_the_api_base_and_cookie_security` | Verified by test |
| Each share starts with an empty catalog. The same review process applies from the first record (7) | `Features/Setup/SetupService.cs`, `Features/Contributions` | M1-01 `M1SetupTests.Setup_creates_one_administrator_with_defaults…` (catalog tables count 0); M1-03/04 `M1CatalogWorkflowTests` | Verified by test |
| Bulk import is outside scope (7) | none: no import route in any `*Module.cs` | n/a | Outside the agreed release (nothing built) |
| Runs without pacanido. The web app can curate the whole catalog. Libraries read through pacanido's client (9) | `web/src/screens/editor`, `Features/SourceApi` | M5-04; M4-04 conformance; M4-11 | Verified by test (Client dependency for M4-11) |
| Video uploads, scanning, streaming and playback are out of scope (9) | Identify hashes in the browser only (`web/src/screens/identify`) | M5-04 (the file stays local) | Outside the agreed release (nothing built) |

### Guided and unattended setup

Vision: [Guided and unattended setup](../../Vision.md#guided-and-unattended-setup)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Web wizard and server console. Both need the first Administrator and the share name. Both activate Standard automatically. Unattended setup needs no profile file or browser (13) | `web/src/screens/setup/SetupWizard.tsx`, `Cli/SetupCommands.cs`, `Features/Setup/SetupService.cs`, `Core/Setup/SetupValidator.cs` | M1-01, M1-07 `M1SetupTests.Guided_and_unattended_setup_apply_the_same_rules_and_defaults`; e2e `m1-01-setup.spec.ts` | Verified by test |
| The completion page links the Administrator to the web editor to customize the profile (13) | `web/src/screens/setup/SetupWizard.tsx` (done step links `/admin/catalog/profile`, which opens after sign-in) | M1-01; Vitest `screens.test.tsx` "explains next steps after completion"; e2e `m1-01-setup.spec.ts` | Verified by test (built in this review, `89c8393`) |
| The operator can supply a code before first start. Otherwise one is generated and retrieved explicitly, also through Compose. Both paths need the code (15) | `SetupService.EnsureCodeAsync/RevealCodeAsync`, `SetupCommands.Code`, `deploy/compose.yaml` (`METASHARE_SETUP_CODE_FILE`) | M1-07 (exit 5 for a configured code, generated code to file); ops `caddy`; `CliTests.Setup_code_never_puts_the_code_in_json` | Verified by test |
| Completing setup creates the Administrator and invalidates the code in one transaction (15) | `SetupService.CompleteAsync` (conditional update + check constraint) | M1-07 `Competing_valid_attempts_configure_the_share_once`; `MembershipHardeningTests.Parallel_invalid_setup_codes_are_throttled…` | Verified by test |
| A restart or replaced container never reopens setup, even with a configured code present (15) | `SetupService.EnsureCodeAsync` returns early when complete | M1-01 restart/replay; ops `caddy` (restart, replacement, 3 replay codes, identical DB state) | Verified by test |
| The wizard offers registration, email/SMTP, catalog artwork, moderation rules and daily API limits per role. Each optional step shows its defaults and can be skipped. Unattended setup offers the same settings, defaults and validation (17) | `src/Metashare.Core/Setup/SetupValidator.cs` (shared by both paths: `directPublication`, `automaticApproval*`, `correction*Hours`, `dailyApiLimits`, `artworkEnabled`, `minimumConfirmations`), `SetupService.CheckSettingsAsync` (rule errors name the setup field), `web/src/screens/setup/SetupStepForms.tsx` (Catalog and moderation, API limits), `Cli/SetupCommands.cs` help | M1-07: Core `SetupValidatorTests.Moderation_rules_and_daily_api_limits_can_be_chosen_during_setup`, `Rejects_invalid_moderation_rules_and_limits_with_the_field_name`; integration `M1SetupTests.Both_setup_paths_offer_the_moderation_rules_and_daily_api_limits_with_the_same_validation`; Vitest `screens.test.tsx` "offers moderation rules and daily API limits…"; e2e `m1-01-setup.spec.ts` (six steps, defaults shown) | Verified by test (built in this review, `89c8393`). `auditRetentionDays` stays CLI-only, see the gaps list |
| Defaults: invitation only, email optional, no SMTP needed (17) | `Core/Settings/ShareSettings.cs` defaults | M1-01; e2e `m1-01-setup.spec.ts` | Verified by test |
| After setup, administrators change all settings under Administration. Profile compatibility checks apply. The catalog is empty after setup (19) | `Features/Settings`, `Features/Profiles`, `web/src/screens/admin` | M2 `M2SettingsTests`; M3-04 `M3ProfileTests`; M1-01 | Verified by test |

### Deployment by an AI agent

Vision: [Deployment by an AI agent](../../Vision.md#deployment-by-an-ai-agent)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Deploy and verify with Compose, without browser automation or prompts. README links a guide covering prerequisites, DNS, object storage, inputs, example config, startup, setup and HTTPS verification (23) | `README.md:94` → `docs/Deployment.md`; `deploy/*` | M6-01 ops `guide` (marked blocks run word for word, both proxy modes); M6-09 review | Verified by test (local; nightly pending) |
| Secrets come through protected files or stdin. They stay out of arguments, version control, logs and status output (25) | `CliInputs.ReadSecret`, Compose secrets, `deploy/.gitignore`, `Hosting/RequestLogging.cs` | ops `caddy`/`guide` `assert_no_secret`; `M6AdminRecoverTests` (inline password exits 2); M1-08 `M1CredentialPrivacyTests` | Verified by test |
| Machine-readable status, meaningful exit codes, actionable errors. An agent can tell starting, awaiting setup and ready apart (25) | `Cli/StatusCommands.cs` (0/6/4), `Cli/CliSupport.cs` `ExitCodes` | `CliTests.Status_distinguishes_starting_awaiting_setup_and_ready`, `Status_reports_starting_…`; ops `caddy` | Verified by test |
| Verify in a clean disposable Docker environment with a locally trusted certificate. Rerun against a configured share with no second Admin, no credential reset and no overwrite (27) | `tests/ops/guide.sh`, `caddy.sh`, `proxy.sh`; guide "Safe reruns" | M6-01 ops `guide` (second run of every block, DB-state compare) | Verified by test |

### Command-line setup and recovery

Vision: [Command-line setup and recovery](../../Vision.md#command-line-setup-and-recovery)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Exactly eight commands. They run in the app container through Compose. Each has unattended use, help, exit codes and secret-free JSON (31–42) | `Cli/CliApp.cs` (setup code/init, status, version, backup create/verify/restore, admin recover); `Dockerfile` `/usr/local/bin/metashare` | M6-02 `CliTests.Registers_exactly_the_eight_commands_of_the_vision`, `Unknown_commands_and_missing_arguments_are_usage_errors`; ops `cli` (list equals the Vision, README and guide tables; `--help`/`--json` per command) | Verified by test |
| `setup init` leaves an existing share unchanged (36) | `SetupCommands.Init` → exit 3 | M1-01 CLI replay; ops `caddy` (3 codes, exit 3, identical DB) | Verified by test |
| `version` shows the version alone (38) | `StatusCommands.Version` | `CliTests.Version_prints_the_version_alone` | Verified by test |
| `admin recover` resets an existing Administrator's password, also for a sole Admin with all codes lost. It cannot create accounts, grant roles or reopen setup (44) | `Cli/AdminCommands.cs`, `Features/Members/AdministratorRecovery.cs` | M6-02 `M6AdminRecoverTests` (3 tests); ops `guide_recover` | Verified by test |
| 2FA reset needs an explicit choice. A password reset alone keeps the authenticator. With `--reset-2fa` the old one stops working and a new one must be enrolled even if 2FA is optional (46) | `AdministratorRecovery` (`ClearFactor`, `TwoFactorResetRequired`) | `M6AdminRecoverTests.Resetting_2FA_needs_the_flag_forces_a_new_enrollment…` (optional policy, 403 until enrolled, new secret) | Verified by test |
| Recovery ends all sessions and invalidates recovery and backup codes. The log records time, account and 2FA reset. Logs and notifications exclude credentials (48) | `AdministratorRecovery` (`EndAllAsync`, `codes.InvalidateAsync`, `audit.Security`, notice data = username + flag) | `M6AdminRecoverTests.Recovery_resets_the_password_of_a_sole_Administrator…` (audit has no password or codes); ops `guide_recover` | Verified by test (notification secrecy by code only) |
| `backup create` writes one file: a consistent DB copy with accounts, settings, profile, catalog, logo, manifest (version and checksums) and the app keys. A restore needs no further key material (50) | `Features/Backup/BackupWriter.cs`, `BackupFormat.cs` (`data_protection_keys` included) | M3-17 `M3BackupRestoreTests.A_backup_taken_under_load_restores_into_a_fresh_environment…` (SMTP password decrypts, 2FA works); `BackupFormatTests`; `BackupCoverageTests` | Verified by test |
| Backups run only on explicit command. No built-in scheduler (50) | no backup scheduled-action kind; the only hosted services are `ScheduledActionWorker`, `NotificationEmailWorker` and `DatabaseStartup` | upgrade suite (no backup created on update) | Verified by review |
| Member images and server configuration stay outside the backup. IDs and associations are kept. The guide says to keep config separately (52) | `BackupTables.Excluded` (`object_storage_state`…); `Deployment.md` step 3 | M3-17/M3-20 `M3ImageRestoreTests` (no credentials in file); M3-21 | Verified by test |
| Writes into `/data/backups` and reports name, size and checksum. The share stays online. The file is owner-only and unencrypted. The guide treats it as a secret. `verify` checks checksums and readability (54) | `BackupCommands.Create/Verify` (`UnixCreateMode` 0600), `Dockerfile` (dir 0700) | ops `backup.sh` ("600 1654", traffic during backup); `CliTests.Backup_help_says_the_file_is_a_secret`; `BackupSealTests` | Verified by test |
| A restore replaces everything and never merges. A non-empty target needs confirmation. No requests are served during restore. Same or older version accepted, newer rejected. Warn that deleted accounts and revoked keys may reappear (56) | `BackupCommands.Restore`, `BackupRestorer.cs` (exit 10, exit 11 while running, exit 9) | `M3BackupRestoreTests.A_target_that_is_not_empty_needs_confirmation_and_a_running_server_blocks_the_restore` (also asserts the warning), `A_backup_from_a_newer_version…`; `M3RestoreDowntimeTests.An_older_backup_restores_migrates_forward…` | Verified by test (timing differences: see [Other findings](#other-findings)) |
| After a restore: sessions end, keys are revoked by default, `--keep-api-keys` keeps them, only Administrators can sign in, an Administrator reopens the share in the web app (58) | `BackupRestorer`, `Features/Backup/RestoreReview.cs`, `BackupModule.cs` (`/admin/restore-review/reopen`), web banner | M3-17 tests; `Kept_keys_survive_a_planned_move…`; Vitest `profile.test.tsx` (Reopen share); e2e `m3-17-restore-review.spec.ts`; ops `backup.sh` | Verified by test |
| Verify on a fresh deployment: setup closed, 2FA works, profile ID and publisher revision, catalog and image links match, old session and restored key fail (60) | same | M3-17 (setup init exits 3, 2FA, table digests); M3-21; ops `backup.sh` | Verified by test |
| The web app handles member management. MCP and user/role management are outside the CLI. Deployment and recovery work without MCP (62) | `web/src/screens/admin`; no MCP code (grep `mcp` empty) | `CliTests.Registers_exactly_the_eight_commands…`; ops `cli` | Verified by test (MCP: Outside the agreed release, nothing built) |

### One catalog, one profile

Vision: [One catalog, one profile](../../Vision.md#one-catalog-one-profile)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Uses the pacanido model: fields, relationships, validation (66) | `src/Metashare.Core/Catalog/RecordFields.cs`, `RecordValidator.cs` | M3-01, `CompleteRecordValidationTests` (Core) | Verified by test |
| Members browse and search videos, see versions and OSHashes, follow links to people, credits, studios, categories, genres, tags, sources (66) | `web/src/screens/record/RecordPage.tsx`, `VersionList.tsx`, `web/src/screens/browse/` | M5-02/M5-03, `M3RecordViewTests`, `catalog.test.tsx`, `m5-02-search.spec.ts` | Verified by test |
| A studio page shows its details and its linked videos (66) | `web/src/screens/record/LinkedVideos.tsx` (people, studios, categories, genres, tags, sources; 12 shown plus "Show all N videos") | `catalog.test.tsx` "lists the videos that link a studio…"; `m5-02-search.spec.ts` (person page shows "Videos (1)") | Verified by test |
| Exactly one active profile. Standard `org.pacanido.standard` has no custom fields, ID mappings or codes (68) | `src/Metashare.Core/Profiles/StandardProfile.cs`, `ProfileStore.cs` | M3-03, `M3ProfileTests.Customizing_standard…` | Verified by test |
| Forms, validation, review and both APIs use the same published definition (68) | `ProposalEvaluator.cs` (shared by web and Contribution API), `ProfileEditorService.GetActiveAsync` | M3-03 (a draft changes neither validation nor discovery), `M3ProfileTests` | Verified by test |
| Editor lives under **Administration → Metadata Profile** (70) | `web/src/screens/admin/catalog/ProfilePage.tsx`. The real path is Administration → **Catalog** → Metadata profile (`/admin/catalog/profile`); `/admin/metadata-profile` redirects there | `m3-03-profile-editor.spec.ts` | Built, no dedicated test (label differs, see [Other findings](#other-findings)) |
| Built-in profile is read-only. Customize gives a new stable ID. Editing a custom profile keeps its ID (70) | `ProfileEditorService.StartAsync` (`metashare.` + 16 characters) | M3-03, `M3ProfileTests.Customizing_standard…`, `ProfileRulesTests.Profile_ids_follow_the_pacanido_pattern` | Verified by test |
| No profile import by file, pasted JSON, URL, CLI or API (70) | `ProfileModule.cs` (no accepting route), `src/Metashare.Server/Cli/` (no profile command) | M3-03, `M3ProfileTests` (import-like routes fail), `m3-03-profile-editor.spec.ts` (no import or upload control) | Outside the agreed release (confirmed nothing was built) |
| Editor: name and description, settings grouped by record type, labels for fields and credit roles, custom slots, external ID sources, code tables (value, meaning, active or deprecated), free slots, inline validation, preview of the resulting forms (72) | `DefinitionEditor.tsx`, `ProfilePreviewPanel.tsx` (FormsPreview), `profileModel.ts` | M3-03, `m3-03-profile-editor.spec.ts`, `M3ProfileTests` (forms in the preview) | Verified by test |
| Profiles cannot add record types or credit roles (72) | `ProfileRules.Parse` (`unknown_profile_field`) | `ProfileRulesTests.Reports_every_format_problem_by_path` (unknown field; no case for a new role key) | Verified by test |
| Save, resume, discard, impact preview, explicit publish (74) | `ProfileModule` draft routes, `ProfilePage.tsx` | M3-03, `M3ProfileTests` | Verified by test |
| Drafts affect nothing: catalog, forms, downloads, APIs (74) | `ProfileEditorService` | `M3ProfileTests.Customizing…`, `…export…ignores_an_unpublished_changed_draft` | Verified by test |
| A second Administrator cannot overwrite a newer draft or publish an outdated preview (74) | `profile_draft_conflict`, `preview_outdated` | `M3ProfileTests`, `m3-03` (two Administrators' conflicting drafts) | Verified by test |
| Members inspect the active profile and download the pacanido JSON from the published definition (76) | `GET /api/web/profile`, `/profile/export`, `web/src/screens/account/ConnectionProfile.tsx`. Members see name, ID, revision and the download; the field definition shows only in the file | `M3ProfileTests` (Reader downloads), `apiAccess.test.tsx`, `m4-api-access.spec.ts` | Verified by test |
| Connection page explains Standard (works with every library profile) and how to install a custom file (76) | `ConnectionProfile.tsx` (API access page and Help → Connect pacanido) | `apiAccess.test.tsx`, `m4-api-access.spec.ts` | Verified by test |
| Export excludes share requirements (76) | `ProfileEditorService.ExportAsync` | M3-03, `M3ProfileTests.The_export_of_a_custom_profile_holds_no_share_requirements…` | Verified by test |

### Catalog records and relationships

Vision: [Catalog records and relationships](../../Vision.md#catalog-records-and-relationships)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Stable, opaque ID unique across the share. Labels can change without changing it (80) | `RecordIdSource.cs` (random 16 characters), `PublicationService.RecordIdLength` | `M4SourceApiTests.A_video_document_follows_changes…` (renamed person keeps its ID) | Verified by test |
| Never reuse a retired or deleted ID (80) | Deleted records stay as tombstone rows (`state = 'deleted'`); merges keep redirects (`RecordRedirects.cs`) | `M3ArchiveRetentionTests` (deleted state), `M3MergeTests` (retired ID resolves to the survivor). No test tries to reuse an ID | Built, no dedicated test |
| Catalog person and member account are separate identities (80) | Separate tables `records` and `members` | none | Verified by review |
| New video needs only a title, other types only a name. All 7 types have a description (82) | `RecordFields.cs` | `CompleteRecordValidationTests.The_default_minimum…`, `m3-01-record-editor.spec.ts` | Verified by test |
| Fields are optional unless the share requires them for new records (82) | `CatalogRequirements.cs`, `CatalogRequirementsService.cs`, `RequirementsPage.tsx` | M3-02, `CatalogRequirementsTests`, `M3CatalogRulesTests.A_newly_required_studio…` | Verified by test |
| Video fields: one source, source URL, studios, credits, classifications, artwork, versions (86) | `RecordFields.Video` | M3-01, `A_video_has_at_most_one_source_and_both_ordered_credit_roles` | Verified by test |
| Person fields: up to 3 social links, coded gender, country, orientation (87) | `RecordFields.Person`, `CatalogLimits.SocialLinks = 3` | `Each_type_offers_exactly_its_slot_counts`, `m3-01` | Verified by test |
| Studio: at most one owner (a person); a person can own several studios (88) | `ownerPersonId` Reference; no uniqueness rule on owners | `M4SourceApiTests` (owner) | Built, no dedicated test (no test gives one person two studios) |
| Category: top level or child of a top-level category (89) | `CategoryHierarchy.cs` | `CategoryHierarchyTests`, `M3CatalogRulesTests.Names_are_unique…hierarchy…` | Verified by test |
| Category parent shown in selectors and search results (89) | `LinkSearchService.cs` ("In {parent}"), `browse/CatalogViews.tsx` (Parent category column). Header search suggestions show no parent | none | Partly built |
| Genre, tag, source; a source has an optional website; each video has its own source URL (90–92) | `RecordFields.Source`, `Plain` | M3-01 | Verified by test |
| Credits: Actor and Director stored whatever the profile label (Standard labels Actor "Cast"). Each role at most once per person (94) | `CreditRoles`, `RecordValidator.Credits` | `RelatedRecordTests.Credits_are_unique_per_person_and_role…`, `M2RelatedRecordTests` | Verified by test |
| Contributors reorder credits within a role. Order kept in reviews and published documents (94) | `RecordForm.tsx` Move up/down, `lib/proposal.ts moveCredit`, `RecordValidator.Credits` | Order: `RelatedRecordTests` (Core), `ContributionMergeTests` (M2-09). The reorder UI has no test | Built, no dedicated test (UI part) |
| Owning a studio never creates a credit (94) | Separate `owner` link kind | `M4SourceApiTests.A_video_document_follows…` (owner in `people`, not in credits) | Verified by test |
| Links: each direct relationship stored once; a child category adds no link to its parent (96) | `RecordLinks.cs`, `record_links` | `M4SourceApiTests` (`associatedIds` = studio + child) | Verified by test |
| Category searches can include children (96) | `Features/Search/CatalogFilter.cs` (`categoryChildren=true`), `CatalogSearch.cs` (any, all, and exclusion), `web/src/screens/browse/FilterPanel.tsx` ("Include child categories"), `ActiveFilters.tsx` | M5-02: `M5SearchTests.A_category_filter_can_include_the_child_categories`; Vitest `catalog.test.tsx` "lets a category filter include its child categories…" | Verified by test (built in this review, `9aa1a29`) |
| Reject self-links, cycles, a third level, including after a move or merge (96) | `RecordLinks.SelfLink`, `CategoryHierarchy`; merges go through `ProposalEvaluator` (`MergeRewrite`) | `M2RelatedRecordTests.One_invalid_part…` (`self_link`), `M3CatalogRulesTests` (depth, cycle, move), `CategoryHierarchyTests`. No test for after a merge | Verified by test (merge part: Built, no dedicated test) |
| Records in one proposal can refer to each other (96) | `ProposalEvaluator.cs` | `M2RelatedRecordTests.A_new_video_with_linked_new_records…` | Verified by test |
| Removing a link leaves the linked record intact (96) | By design | Covered only indirectly (`M5ReviewComparisonTests`, removed credit) | Built, no dedicated test |
| **Shared edits: show how many published videos use the record, with a list, before submission and during review** (98) | Count and list exist only on the record page (`LinkedVideos.tsx`), reached through "Open the published record" in the preview and review. The editor dialog says only "The change applies everywhere this {type} is used" (`ProposalEditor.tsx:406`). The standalone Edit page and the review show nothing | none | Partly built |
| A shared change applies everywhere; later reads show the latest linked fields and artwork (98) | `SourceDocuments.cs`, `PublicationService.CheckVideoSizesAsync` | M4-07, `M4SourceApiTests.A_video_document_follows_changes_of_linked_records…` | Verified by test |
| One video's link can change without editing the shared record (98) | Video link fields | Implicit in many tests | Built, no dedicated test |
| Complete video responses: every referenced record once, including the studio owner and category parent; only direct links in `credits` and `associatedIds` (100) | `SourceDocuments.CompleteVideo` | `RelatedRecordTests.A_complete_video_document…`, `M4SourceApiTests` | Verified by test |
| At most 300 credits plus direct links per video, checked before publication, never silently dropped (100) | `RecordValidator` (`too_many_links`), `CatalogLimits.MaxVideoAssociations` | `Direct_associations_and_credits_are_capped_at_300`, `M3MergeIntegrationTests.A_merge_beyond_300_links…` | Verified by test |

### Field validation and duplicate prevention

Vision: [Field validation and duplicate prevention](../../Vision.md#field-validation-and-duplicate-prevention)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Names and titles trimmed, 1–255 characters, spelling kept; alternatives compared ignoring case, including the primary value (104) | `RecordValidator`, `NameNormalizer.CaseKey` | `Trims_values…`, `Requires_the_primary_label_and_counts_characters…`, `RelatedRecordTests.Alternatives_are_unique…` | Verified by test |
| A primary name change can explicitly keep the old name as an alternative (104) | `web/src/screens/editor/RecordForm.tsx` (`KeepPreviousName`: "Keep “old” as an alternative title/name" for videos, people, and studios); merges keep the checkbox in `MergePage.tsx` | Vitest `editor.test.tsx` "offers to keep the published name as an alternative name"; M3-13 merge tests | Verified by test (built in this review, `9ff3095`) |
| People may share names, videos titles. Studios, genres, tags, sources unique ignoring case; categories unique among siblings including top level (106) | `UniqueNames.cs`, unique index | `UniqueNameTests`, `M3CatalogRulesTests.Names_are_unique…` | Verified by test |
| Similar spellings, alternatives and accent matches trigger the duplicate check; only exact conflicts block regardless of explanation (106) | `NameMatching.cs`, `ProposalEvaluator` | M2-11, `M2RelatedRecordTests.A_published_match_needs_an_explanation…`, `NameMatchingTests`, `M3CatalogRulesTests` (`name_taken` versus `explanation_required`) | Verified by test |
| Real `YYYY-MM-DD` dates; unknown dates stay empty (108) | `RecordValidator.TryParseDate` | `Dates_are_strict_and_real` | Verified by test |
| Recording date after release date gives a warning and keeps the values (108) | `RecordValidator` `recorded_after_published` | `RecordValidatorTests.Warns_when_the_recording_date…`, `ContributionRulesTests.Preview_reports_field_errors_and_warnings…` | Verified by test |
| Links must be absolute HTTP or HTTPS (108) | `RecordValidator.IsHttpUrl` | `Links_are_absolute_http_or_https` | Verified by test |
| **Links are metadata and are never fetched** (108) | No outbound HTTP client except S3 storage and the CLI status check; record links render as `rel="noopener noreferrer nofollow"` anchors (`ProfileDetails.tsx`, `RecordPage.tsx`) | none | Verified by review |
| Unsupported fields, wrong types and unknown references rejected per field (108) | `RecordValidator`, `RecordLinks` | `Reports_every_field_rule`, `RelatedRecordTests.Links_must_point…` | Verified by test |
| Explicit `false` or `0` counts as supplied (108) | `CatalogRequirements.IsSupplied`, `RecordValidator.Boolean` | `False_and_zero_count_as_supplied` | Verified by test |
| Characters counted after trimming; longer input rejected per field, never truncated (110) | `AccountRules.CountCharacters` (text elements) | `Every_text_limit_rejects_without_truncating`, `m3-01` (5,001-character description kept). Some web fields use HTML `maxLength` (see [Other findings](#other-findings)) | Verified by test (server); web partly |
| Description 5,000 (114) | `CatalogLimits.DescriptionMaxLength` | `Every_text_limit…`, `ContributionRulesTests`, `m3-01` | Verified by test |
| Handle and version label 100 (115) | `HandleMaxLength`, `VersionLabelMaxLength` | `Every_text_limit…`, `VersionCorrectionTests`, `M3VersionCorrectionTests` | Verified by test |
| Website, social and source links 2,000 (116) | `LinkMaxLength` | `Every_text_limit…` (2,001 per M3 row) | Verified by test |
| 50 alternatives per record (117) | `MaxAlternativeNames` | `The_51st_alternative_name_or_title_fails`, `m3-01` | Verified by test |
| Share name 100 (118) | `ShareSettings.ShareNameMaxLength`; the setup field no longer cuts input at 80 characters (`89c8393`) | `SetupAndSettingsTests.Rejects_a_share_name_longer_than_100_characters`, `membershipHelpers.test.tsx` | Verified by test |
| Reasons, comments, duplicate explanations, report texts 2,000 (119) | `CatalogLimits.ReasonMaxLength` / `ExplanationMaxLength`, `ContentReviewService.MaxReasonLength`, `ShareLogoAndModeration.MaxReasonLength` | Rejection reason: `ContributionRulesTests.Authors_cannot_decide_their_own_submission_and_a_rejection_needs_a_reason`; `archive.test.tsx` `reasonProblem`. No test for comments, duplicate explanations, content or match report texts, moderation reasons | Verified by test (reasons); rest Built, no dedicated test |
| Announcements and administrative messages 5,000 (120) | `AnnouncementService.BodyMaxLength`, `AdminMessageService.BodyMaxLength` | none | Built, no dedicated test |
| Community documents 100,000 (121) | `DocumentRules.MaxBodyLength` | `MembershipRulesTests.Bodies_are_limited_to_100000_characters_and_never_truncated` | Verified by test |
| Username 3–32 (122) | `AccountRules.UsernameMinLength` / `MaxLength` | `AccountRulesTests.Rejects_invalid_usernames` ("ab", 33 characters) | Verified by test |
| Display name 64 (123) | `AccountRules.DisplayNameMaxLength` | `AccountRulesTests.Display_name_is_optional_and_limited_to_64_characters` | Verified by test |
| Member bio 500 (124) | `MemberProfileService.BioMaxLength` | `M5CommunicationTests.Profiles_show_only_public_parts…` (501 refused) | Verified by test |
| API key and saved search names 100 (125) | `ApiKeyService.NameMaxLength`, `SavedSearches.MaxNameLength` | API key: `ApiKeyAndInvitationTests.Key_input_is_validated`. Saved search: none | Verified by test (keys); saved searches Built, no dedicated test |
| Size check of published documents stays as the final check (127) | `PublicationService.CheckVideoSizesAsync` | `WriteGuardAndCatalogTests.A_shared_record_change_that_would_push_a_video_past_two_mebibytes…` | Verified by test |
| Profile fields: typed slots shown only when the profile enables them; codes from code tables; custom strings 255; signed 32-bit integers; boolean unknown versus false; social links standard (129) | `RecordFields.Slots`, `RecordValidator.Integer` / `Boolean` / `Code` | `Profile_fields_need_the_profile_to_enable_them`, `Integers_booleans_and_codes_are_typed`, `Every_text_limit…` (custom string 256) | Verified by test |
| Slot counts: Person 15/5/5/2, Video and studio 5/5/5/2, Category 0/0/0/2, others 0 (131–136) | `SlotCounts.For` | `Each_type_offers_exactly_its_slot_counts` | Verified by test |
| External IDs: labelled with the profile's source system, exact and case-sensitive, at most 36, no blanks, leading zeros and whitespace kept; search uses the same exact match (138) | `RecordValidator.ExternalId`, `record_external_ids` (`COLLATE "C"`) | `External_ids_are_exact_never_trimmed…`, `ExternalIdClaimTests`, `M5SearchTests.External_ids_match_only_exactly…` | Verified by test |
| One record per type, system and ID across slots; checks proposal, pending claims, published and archived records; links the holder or reactivation; private rule for pending claims; no automatic transfer (140) | `ExternalIdClaimService.cs`, `ClaimHolder.tsx` | M3-02, `M3CatalogRulesTests.Open_proposals_and_records_claim…`, `Concurrent_proposals_cannot_claim_the_same_id` | Verified by test |
| Reservation lifecycle: accepted submission claims, revisions move claims, rejection, withdrawal and closure release, archival keeps, correction or deletion releases, merges need a choice (142) | `ExternalIdClaimService`, `SubmissionCloser`, `ArchivedCorrectionService`, `MergeService` | M3-02 and M3-13: `M3CatalogRulesTests` (4 tests), `M3ArchivedCorrectionTests` (3), `M3MergeTests.Conflicting_external_ids_need_a_choice…` | Verified by test |
| A private draft reserves nothing (142) | Claims are made only at submission | Implicit (`M3ProfileTests`, Cleo's draft) | Built, no dedicated test |

### Profile changes

Vision: [Profile changes](../../Vision.md#profile-changes)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Preview: format validation, old and new IDs and revisions, changed definitions, affected published, archived and proposal records, requirements; library warnings; leaving-Standard warning; recheck at publish; atomic; draft kept on failure (146) | `ProfileEditorService.PreviewAsync` / `PublishAsync`, `ProfilePreviewPanel.tsx` | M3-03/M3-04, `M3ProfileTests` (both warnings asserted, `profile_change_blocked` at commit, draft kept), `m3-03` | Verified by test |
| Link to affected records where permitted (146) | `ProfilePreviewPanel.DependentLinks` links only published records; archived records and open proposals show as counts although the server returns up to 50 IDs | `m3-04` (published person linked) | Partly built |
| Publisher revision 1 on first publish, +1 per changed definition; drafts, previews, downloads and name-only changes keep it; never entered by hand (148) | `ProfileEditorService.PublishAsync` | `M3ProfileTests.Customizing…`, `…export…` | Verified by test |
| Allow corrected labels, new slots, new codes, deprecation; codes keep meanings, slots keep systems (148) | `ProfileRules.CheckCompatible` | `ProfileRulesTests.A_revision_keeps_external_systems…`, `M3ProfileTests.Reinterpreted_codes…` | Verified by test |
| Deprecated values show their meaning with a warning, survive unrelated edits; new assignments need an active code; may be replaced or cleared; never deleted by a profile update (150) | `RecordValidator.Code`, `ProfileFields.tsx`, `profileForms.ts` | `M3ProfileTests.A_deprecated_code_survives…`, `CompleteRecordValidationTests.A_deprecated_code…`, `m3-04` | Verified by test |
| Switch blocked while published or archived records or open proposals hold old-profile values; requirements never silently dropped (152) | `ProfileDependencies.cs`, `requirement_unsupported` | `M3ProfileTests.A_profile_switch_is_blocked…`, `Coded_values_block_a_switch…`, `Requirements_the_next_profile_cannot_offer…` | Verified by test |
| Standard fields including social links carry over a switch (152) | Social links are not profile-dependent | none | Built, no dedicated test |
| Archived corrections: Moderator or Administrator removes obsolete values or fixes an external ID without republishing; affected fields shown; reason required; direct; respects locks and history; keeps archive date, reason, reservations (154) | `ArchivedCorrectionService.cs`, `ArchivedCorrectionDialog.tsx`, `archivedCorrection.ts` | M3-02/M3-18, `M3ArchivedCorrectionTests` (3), `m3-18-sole-administrator.spec.ts` | Verified by test |
| A profile switch alone never changes archived metadata (154) | Switch blocked while archived values exist | `M3ProfileTests` (archived record blocks) | Verified by test |
| Work in progress: drafts keep their profile context and never block a switch; incompatible values exposed (156) | `DraftService` (`profile_id`), `ProposalEvaluator` `profile_context_changed` | `M3ProfileTests.A_profile_switch_is_blocked…` (Cleo's draft) | Verified by test |
| Retained submissions keep their context when reused (156) | `ContributionService.CopyToDraftAsync` copies `submission_revisions.profile_id` | none | Built, no dedicated test |
| **Historical revisions keep their profile context; restoration exposes incompatible fields; never interpret by slot number alone** (156) | `record_revisions` has no `profile_id` column. `RestorationService.PlanAsync` evaluates the old document against the active profile with no `ProfileContext` | none | Partly built |
| Open proposals rechecked after a profile update; manual review rule; outdated previews invalidated (156) | `OpenSubmissionRecheck.cs`; `ComparisonDigest` includes ProfileId and Revision | `M3ProfileTests.Coded_values_block_a_switch_and_open_proposals_are_rechecked…`. No test for a contributor's preview going stale | Verified by test (recheck); preview invalidation Built, no dedicated test |

### Web interface and navigation

Vision: [Web interface and navigation](../../Vision.md#web-interface-and-navigation)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| First-time Reader can find, check and confirm a video. First-time Contributor can suggest a correction from the record page (160) | `web/src/screens/identify/`, `screens/record/RecordPage.tsx`, `screens/browse/` | M5-05 review; `m5-05-first-time-tasks.spec.ts` tasks 1–2; `catalog.test.tsx` "offers Edit and Add version to a Contributor" | Verified by test |
| The share's name and logo identify the community (160) | `components/ShareLogo.tsx`, `app/shell/AppShell.tsx` | `navigation.test.tsx` "shows the share name…"; M3-16 `m3-images.spec.ts` (logo) | Verified by test |
| Custom themes, translations and dedicated accessibility work are out of scope; English only (160) | No i18n library in `web/package.json`. No theme code in `web/src` or the server | grep only | Outside the agreed release (nothing built) |

### Device priorities and visual design

Vision: [Device priorities and visual design](../../Vision.md#device-priorities-and-visual-design)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Desktop is the primary target: persistent nav, tables, grouped fields, side-by-side comparisons | `app/shell/Navigation.tsx`, `components/Table.tsx`, `screens/contributions/ImageComparison.tsx` | M5-05 at 1360 px; M5-07 `m5-07-review-comparison.spec.ts` | Verified by review |
| Keep the main action in reach on long pages | `screens/editor/ProposalEditor.css` `.editor-bar` (sticky bottom) | none | Built, no dedicated test |
| Tablet: sidebar collapses, filters in a panel, field groups stack | `AppShell.css`/`tokens.css` (940 px), `browse/FilterPanel.tsx` (toggle panel) | M5-06 `m5-06-devices.spec.ts` (tablet, folded menu) | Verified by test |
| Phone: sign in, search, browse, details, notifications, submission status | as above (690 px) | M5-06 `m5-06-devices.spec.ts` phone test; `phone-reading.spec.ts` (2) | Verified by test |
| Screen size never changes a member's permissions (170) | Server authorizes by role only. Phone CSS hides columns only (`hideOnPhone`, `cell-phone-only`) | none | Verified by review |
| Visual hierarchy: compact cards, secondary actions in one menu, strongest accent on the main action | `components/RecordCard.tsx` (link only, no buttons), `Button` variants | M5-05 review | Verified by review |
| 13 colors (see [Number checks](#number-checks)) | `web/src/styles/tokens.css` | none | Built, no dedicated test |
| System font, 16 px, tabular numbers | `tokens.css` `--font-sans`, `--font-size-base: 16px`; `base.css:14` `tabular-nums` | none | Built, no dedicated test |
| One icon set; icon-only actions have tooltips and hover/selected/disabled states | `lucide-react` only; `components/IconButton.tsx` | `m5-01-navigation.spec.ts` (bell tooltip) | Verified by test |
| Explicit verbs **Publish now**, **Reject**, **Archive** | `PreviewPage.tsx`, `review/DecisionPanel.tsx`, `record/RecordManagement.tsx` ("Archive…") | `contributions.test.tsx` "offers Publish now…", "requires a reason to reject"; `corrections.test.tsx` archival preview | Verified by test |
| Concise copy; guidance behind a help icon or expandable section | `components/HelpTip.tsx` (used in only 3 screens) | M5-05 review | Verified by review |

### Navigation

Vision: [Navigation](../../Vision.md#navigation)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Header has global search, the bell and the account menu | `app/shell/AppShell.tsx`, `SearchBox.tsx`, `AccountMenu.tsx` | `navigation.test.tsx` "shows the share name, the notification bell, and the account menu" | Verified by test |
| Main nav is Home, Browse, Identify; Contributors add My contributions and **Add**; Review and Administration are separate groups; only reachable destinations shown | `app/navigation.ts` `navigationFor`, `canAdd` | `navigation.test.tsx` (navigationFor ×4, app shell); M5-01 `m5-01-navigation.spec.ts` | Verified by test |
| API access is in the account menu and linked from the connection guide | `AccountMenu.tsx:52`; `help/ConnectPacanidoGuide.tsx:32` | `apiAccess.test.tsx` (guide link href); `m4-api-access.spec.ts` (opens via Account menu) | Verified by test |
| Persistent **Help & community rules** link | `navigation.ts` `HELP_ITEM` | `navigation.test.tsx` "shows a Reader no Add action…" | Verified by test |
| Browse table row: Videos, People, Studios, plus a **More** menu (Categories, Genres, Tags, Sources) | `lib/records.ts` PRIMARY/MORE_COLLECTIONS; `BrowsePage.tsx` CollectionTabs | `catalog.test.tsx` "opens the other record types from the tabs and the More menu" | Verified by test |
| My contributions tabs: Changes requested, Drafts, Pending, History | `contributions/ContributionsPage.tsx:95-100` | `m5-01-navigation.spec.ts` (opens on Changes requested) | Verified by test |
| Review: six queues; Administration: dashboard, audit log, members, profile reports, profile editor, settings | `navigation.ts` | `navigation.test.tsx`; M5-01 spec (six queues) | Verified by test |
| Phones: search, browse and notifications first; secondary destinations in a compact menu | `AppShell.tsx` menu button (<940 px) | M5-06 phone test | Verified by test |
| Opening an admin page never changes the account's default landing page (211) | Nothing stores a last page. The index route is always `HomePage` | none | Built, no dedicated test |
| Members with extra roles keep the same community experience | `navigationFor` keeps the main group | `navigation.test.tsx` (administrator gets main+review+administration) | Verified by test |
| Stable links for records, submissions and review items; they work in a new tab and after sign-in; a shared link grants no access | `routes.tsx` (`SignedOutRoutes` renders sign-in at any path) | `App.test.tsx` "returns to the requested page after sign-in"; M5-03 `M5ListViewTests.A_shared_record_link_is_authorized_again_after_sign_in`; `m5-03-list-views.spec.ts` | Verified by test |
| Return to previous results with search, scroll position and focus | URL + `browse/resultPosition.ts` (sessionStorage) | M5-02 `m5-02-search.spec.ts` "returning from a record restores the place…" (q, scrollY>200, focus, Back button) | Verified by test |
| …with filters, sorting and page intact | All three live in the URL (`BrowsePage.tsx` `update`/`setFilters`) | `m5-02-search.spec.ts` "returning from a record restores the filters, the sort, and the page" | Verified by test |
| Temporary browsing context is separate from saved searches | sessionStorage vs `saved_searches` table | none | Verified by review |
| **Never** put a lookup hash or local file info in a URL, browser history or persistent search history (213) | `SearchBox.tsx` OSHASH_PATTERN; `BrowsePage.tsx` ListSearch `looksLikeOshash`; POST `/api/web/identify`; `identifyHandoff.ts` (memory only); `RequestLogging.cs` logs the route pattern only; `SavedSearches.cs` `lookup_not_saved` | M5-02 `m5-02-search.spec.ts` (header and list search: `url()` lacks hash), `catalog.test.tsx` "never puts an OSHash… into the address", `searchSuggestions.test.tsx` "never asks for suggestions for an OSHash"; M5-04 `m5-04-identify.spec.ts` (no file name, folder or marker in any URL or body), `identify.test.tsx`; `M5SearchTests.A_lookup_never_creates_a_saved_search_and_leaves_no_trace_of_the_hash` (every table scanned) | Verified by test |

### Browsing and reading records

Vision: [Browsing and reading records](../../Vision.md#browsing-and-reading-records)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Browse opens Videos | `routes.tsx` `browse` → `/browse/videos` | `catalog.test.tsx` "lists videos…" (`/browse` → `/browse/videos`) | Verified by test |
| With artwork on, videos, people and studios start as a grid; without it, a table; choice kept per member per type (server side); other types use compact lists | `BrowsePage.tsx` `hasViewChoice`; `Search/ListPreferences.cs` | M5-03 `M5ListViewTests.List_preferences_are_kept_per_member_and_record_type_and_default_by_artwork`; `m5-03-list-views.spec.ts` | Verified by test |
| Name first; videos show release date, studio and version count | `browse/CatalogViews.tsx` | `catalog.test.tsx` table test and "shows release date, studio, and version count on each grid card" | Verified by test |
| Searching, filtering and sorting run on the server | `Search/CatalogSearch.cs`, `CatalogFilter.cs` | M5-02 `M5SearchTests` | Verified by test |
| Result count, visible range, explicit paging | `components/Pagination.tsx`, `BrowsePage` count | `components.test.tsx` "shows the range and total…"; `catalog.test.tsx` ("60 videos", "1–50 of 60") | Verified by test |
| Page size 50 by default; 25, 50 or 100 offered; remembered | `CatalogReadService.PageSizes/DefaultPageSize`; `lib/paging.ts`; `list_preferences` | M5-03 `M5ListViewTests.Page_sizes_of_25_50_and_100_show_one_consistent_order`; `catalog.test.tsx` "remembers the page size for the member on the server" | Verified by test |
| Thumbnails load as they near the viewport, with reserved space | `components/ArtworkImage.tsx` (`loading="lazy"`, `--artwork-ratio`), `ListThumbnail.tsx`, `RecordCard.css` aspect-ratio | none | Built, no dedicated test |
| Grid and table use the same result order | Same query feeds both views | `m5-03-list-views.spec.ts` "changing the view keeps the first visible result in sight and the same order" | Verified by test |
| Changing the view keeps the first visible result in sight | `BrowsePage.tsx` `keepInSight`/`firstVisibleResult` | `m5-03-list-views.spec.ts` (same test) | Verified by test |
| Record page in reading mode: header (title, cover, release date, studios), then description, people by role, classifications, gallery, versions; **More details** for rare profile fields and external IDs | `record/RecordPage.tsx` VideoRecord, `MoreDetails` | `editor.test.tsx` "record page shows studios, people by role in order, classifications…"; `catalog.test.tsx` "shows the video, its versions…" | Verified by test |
| Related records have their own pages, linking back to their videos | `record/LinkedVideos.tsx` | `catalog.test.tsx` "lists the videos that link a studio and opens the full filtered list"; `m5-02-search.spec.ts` (person page "Videos (1)") | Verified by test |
| Empty optional sections are hidden; **Add first version** for Contributors | `DetailSection` returns null; `RecordPage.tsx:397` | none for "Add first version" label | Built, no dedicated test |
| Version row: **Confirm match**, copy icon beside the OSHash, **Report incorrect match** in the overflow menu | `record/VersionList.tsx` | `corrections.test.tsx` "shows N of M…"; `identify.test.tsx` (Confirm/Report buttons) | Verified by test |
| Explain a temporary lock and keep hash actions available | `RecordPage.tsx` LockNotice | `catalog.test.tsx` "explains a lock and keeps hash actions available" | Verified by test |
| Keep submission details private; Moderators open history and management separately | `record/RecordManagement.tsx` | M2-10/M3-12 suites (outside range) | Verified by test (History list is shown to every member, see [Other findings](#other-findings)) |
| Lightbox: arrow and close icons, position, cover indicator, arrow keys, Escape, focus returns to the same thumbnail | `record/RecordArtwork.tsx` `ImageViewer`, `useGalleryViewer.ts` | M3-15 `m3-images.spec.ts` (dialog "image 1 of 3", "Cover", ArrowRight, Escape, `toBeFocused` on "Open image 2 of 3") | Verified by test |
| A missing image leaves the record readable… | `ArtworkImage.tsx` placeholder on error | M3-21 `m3-21-missing-images.spec.ts` | Verified by test |
| …and never removes its text link | `RecordCard.tsx`/`CatalogViews.tsx` keep the link | none (no list or grid check with a failed image) | Built, no dedicated test |

### Identifying and contributing

Vision: [Identifying and contributing](../../Vision.md#identifying-and-contributing)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Leads with **Choose a video file** and the exact reassurance line; offers **Paste an OSHash** | `identify/IdentifyPage.tsx:82,285,323` | `identify.test.tsx` "leads with the file chooser and the reassurance line" | Verified by test |
| Drag-and-drop | `IdentifyPage.tsx` `onDrop` | `identify.test.tsx` (M5 follow-up) | Verified by test |
| OSHash explanation behind a help icon | `HelpTip` "What is an OSHash?" (inside the collapsed paste section only) | `identify.test.tsx` (M5 follow-up) | Verified by test (the help icon stays inside the collapsed paste section) |
| Progress and cancel during calculation | `IdentifyPage.tsx` `<progress>` + Cancel; `lib/oshash.ts` | `identify.test.tsx` (M5 follow-up); `oshash.test.ts` | Verified by test |
| Unreadable file or one under 131,072 bytes: explain and offer catalog search | `UnusableFile`, `OSHASH_MIN_BYTES` | `identify.test.tsx` "explains a file that is too small…"; `m5-04-identify.spec.ts` (unreadable simulated) | Verified by test |
| **Never** treat a failed calculation or request as an unknown hash | step `lookup-failed` | `identify.test.tsx` "treats an unreachable share as a failed check…"; `m5-04-identify.spec.ts` second test | Verified by test |
| Match: video, version, confidence, confirmation count; compare first; explain "already confirmed" / "supplied it" | `MatchResult`, `VersionList` | `identify.test.tsx` "…shows the match with its confirmation state" (compare table); supplied/confirmed only on the record page in `corrections.test.tsx` | Verified by test (supplied/confirmed notice in Identify unasserted) |
| No match: title search for everyone; Contributors pick an existing video or propose a new one with the OSHash; hash kept only in memory | `NoMatchResult`, `identifyHandoff.ts` | `identify.test.tsx` (3 tests); `m5-04-identify.spec.ts` third test | Verified by test |
| Lookup failed: explain, retry, keep the input | `lookup-failed` step | `identify.test.tsx` "keeps the fingerprint after a network failure…"; e2e (counts reads) | Verified by test |
| Add starts with record type and a search for existing matches; reuses the search text | `editor/AddPages.tsx` | `contributions.test.tsx` "searches existing videos first and reuses the search text as the title" | Verified by test |
| Creating a video without a file gets equal access | `AddPages.tsx` | `home.test.tsx` "offers a Contributor the first video without a file…"; `m5-04` third test; M5-05 task 3 | Verified by test |
| Required and common fields first; groups by purpose | `editor/RecordForm.tsx` groups | none dedicated | Built, no dedicated test |
| Jump directly to a section | `ProposalEditor.tsx:201-222` jump links | `editor.test.tsx` "jumps to a section, explains versions, and opens guides and rules in a new tab" | Verified by test |
| Newly required fields easy to find, including profile fields | `REQUIRED_HINT` in `RecordForm.tsx` / `ProfileFields.tsx` | `profile.test.tsx` "marks a share requirement…" | Verified by test |
| Link search for people, studios and classifications with context (portrait, alternative name, parent) | `editor/LinkPicker.tsx`, `Catalog/LinkSearchService.cs` | `editor.test.tsx` "requires choosing one of several matches…" ("Owned by…"); `M5SearchTests.The_editors_link_search…`; portrait unasserted | Verified by test (portrait: no test) |
| Explicit selection when several match; propose a missing record in a short form and return to the same place | `LinkPicker.tsx` | `editor.test.tsx` same test; `m5-04-identify.spec.ts` "adds a missing person…same place" | Verified by test |
| New, Edited and Reactivated badges | `LinkPicker`/proposal panel | `editor.test.tsx` "marks linked records that are new, edited, or proposed for reactivation" | Verified by test |
| Creating a linked record in the editor **never** publishes it on its own | proposal model (M2-11) | `M2RelatedRecordTests.A_new_video_with_linked_new_records_is_reviewed_and_published_as_a_whole`; `m2-11-linked-records.spec.ts` | Verified by test |
| Save status, **Save as Draft**, **Preview changes** stay visible | `DraftEditor.tsx:225-241` sticky `.editor-bar` | `contributions.test.tsx` (status "Unsaved changes", Save as Draft) | Verified by test (sticky position unasserted) |
| Ctrl+S / Command+S saves a draft | `DraftEditor.tsx:76` | `contributions.test.tsx` "saves with Ctrl+S…", "saves with Command+S on a Mac" | Verified by test |
| Warns before leaving with unsaved changes (brief) | `DraftEditor.tsx` `useBlocker`+`useBeforeUnload`; `RevisionPage.tsx` | `contributions.test.tsx` "asks before leaving with unsaved changes"; `m5-04` "returns from reviewer feedback…" | Verified by test |
| Preview names the affected records; button is **Submit for review** or **Publish now** by actual outcome | `contributions/PreviewPage.tsx` | `contributions.test.tsx` "shows the new record in full…", "offers Publish now…" | Verified by test |
| After success: link to the submission or record | `PreviewPage.tsx:407-460` | same tests assert "View the submission" and "Open the published record" hrefs | Verified by test |
| …and explain what happens next | same | `contributions.test.tsx` "shows the new record in full with text labels and submits it for review" | Verified by test |
| Failed submission keeps the work and leads to the affected fields | `PreviewPage.tsx` focusField | `contributions.test.tsx` "links errors back to the field…", "keeps the draft when the records are locked" | Verified by test |
| Correction requests first, with reason, due time and **Continue editing** | `home/HomePage.tsx`, `ContributionsPage.tsx:407` | `home.test.tsx` order test; `m5-01-navigation.spec.ts` (Continue editing → revision) | Verified by test |
| Drafts separate from submissions awaiting review | ContributionsPage tabs | `m5-01` spec; `contributions.test.tsx` "lists drafts…" | Verified by test |
| Each item shows affected records, last activity, status and next action | `ContributionsPage.tsx` (`lastActivity`, "Last saved…", Resume/Revise) | `contributions.test.tsx` "names affected records, last activity, status, and the next step of each submission" | Verified by test |
| A notification about a correction opens the feedback | `notifications/NotificationsPage.tsx` | `review.test.tsx` "opens the subject of a notification…"; M5-05 task 2 | Verified by test |
| Deadlines in local time with exact date, time and time zone next to a relative countdown | `lib/format.ts` `formatDeadline` (`timeZoneName:'short'`) | `review.test.tsx` "names the next relevant deadline…" (date + "in 2 days"); time zone never asserted | Verified by test (time zone part unasserted) |
| Reviewer queue with counts, filters and a decision summary | `review/ReviewQueuePage.tsx`, `RequestSummary.tsx` | `contributions.test.tsx` "lists the queue with its count"; `community.test.tsx` "review queue view"; M5-07 | Verified by test |
| **Next in queue** and **Back to results** keep filters; a decision **never** applies to the next item automatically | `ReviewSubmissionPage.tsx` (label is "Back to the queue") | `contributions.test.tsx` "approves… and offers the next submission" (link only); M5-07 `m5-07-review-comparison.spec.ts`; M5-05 task 4 | Verified by test |
| Admin settings grouped by task; health, usage charts and configuration on admin pages | `admin/settings/SettingsPage.tsx`, `admin/dashboard/` | `m2-settings-audit.spec.ts`; M5-09 `M5StatisticsTests`, `m5-dashboards.spec.ts` | Verified by test |

### Feedback and usability checks

Vision: [Feedback and usability checks](../../Vision.md#feedback-and-usability-checks)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Distinguish empty catalog, no results, loading, permission restriction, service failure | `components/States.tsx`, `EmptyState`, `app/shell/AccessNotice.tsx` | `catalog.test.tsx` "distinguishes an empty share from a search without results"; `navigation.test.tsx` permission test; `App.test.tsx` service failure | Verified by test |
| Errors beside fields, with a linked summary in long forms | `components/ErrorSummary.tsx`, `Field.tsx` | `screens.test.tsx` "places server field errors beside the fields"; `contributions.test.tsx` "links errors back to the field…" | Verified by test |
| Errors and decisions stay visible until resolved or dismissed | `Toast.tsx` (successes only, auto-dismiss); errors inline in `Notice` | none | Built, no dedicated test |
| Confirm destructive actions with names and consequences | `components/Dialog.tsx` ConfirmDialog | `components.test.tsx` "names the consequence…"; `corrections.test.tsx` ("Archive “Harbor Lights”?") | Verified by test |
| Prevent duplicate submissions while a request runs | `components/Button.tsx` loading | `components.test.tsx` "prevents duplicate submission while loading" | Verified by test |
| Short explanations beside unfamiliar terms; help icon beside **Version** | `HelpTip` "File versions" in `RecordPage.tsx:384` | `editor.test.tsx` "jumps to a section, explains versions, …" (help beside **File versions**, built in `d09daaa`) | Verified by test |
| Help links walkthroughs: identify, correction, feedback, connect pacanido | `help/HelpPage.tsx`, `TaskGuidePages.tsx` | `help.test.tsx` "links the walkthroughs…" | Verified by test |
| Open a guide or the rules and return to the same form without losing work | `documents/GuidelinesLink.tsx` (new tab); editor blocker + autosave | `editor.test.tsx` (guides and rules open in a new tab); Vitest `catalog.test.tsx` guidelines link | Verified by test |
| Usability walk of the 4 tasks as a first-time desktop user, no participants | — | M5-05 review section in `docs/verification/M5.md` | Verified by review |
| The 4 workflows run in the nightly desktop suite; tablet browse+correction; phone checks | `m5-05-first-time-tasks.spec.ts`, `m5-06-devices.spec.ts`, `phone-reading.spec.ts`; `.github/workflows/nightly.yml` | `WorkflowScheduleTests` (matrix) | Verified by test |

### Catalog search and saved searches

Vision: [Catalog search and saved searches](../../Vision.md#catalog-search-and-saved-searches)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| One search box across 7 published types; find by external ID; OSHash lookup through Identify | `SearchBox.tsx`, `Search/SearchModule.cs` (suggestions), `CatalogSearch.cs` rank 0 | `catalog.test.tsx` "shows how many records of each type match…"; `M5SearchTests.External_ids_match_only_exactly…` | Verified by test |
| Alternative names: multiple for people and studios, alternative titles for videos; one primary and one stable ID; edited through review; no alternatives on other types | `Core/Catalog/RecordFields.cs` (Person/Studio `alternativeNames`, Video `alternativeTitles`) | `RelatedRecordTests.Alternatives_are_unique…` (Genre → `unknown_field`); M2 suites | Verified by test |
| Suggestions while typing; exact first; primary+alt; case, accents, umlauts, typos ("Mueller"/"Muller"→"Müller"); one result with matched alternative; exact external ID/OSHash | `CatalogSearch.cs` (ranks 0–6, `FuzzyMinimumLength=5`) | `M5SearchTests.Search_finds_records_by_alias_accent_umlaut_spelling_and_typo…`; `m5-02-search.spec.ts` | Verified by test |
| Suggestions grouped by type with **Show all results**; keyboard select or submit text; late answers ignored | `useSuggestionOptions.ts`, `SearchSuggestions.tsx` | `searchSuggestions.test.tsx` (4); `m5-02` spec (visible, ArrowDown+Enter) | Verified by test ("Show all results" target unasserted) |
| A complete OSHash is offered as a lookup through **Identify a video** | `SearchBox.tsx` hint with link to `/identify` | `m5-02-search.spec.ts` ("That looks like an OSHash.") | Verified by test (hash not handed over, see [Other findings](#other-findings)) |
| Lookup input kept out of saved searches and history-based suggestions | No search history stored; `lookup_not_saved` | `M5SearchTests.A_lookup_never_creates…`; `m5-02` "a lookup never creates a saved search" | Verified by test |
| Common filters first; advanced under **More filters** | `FilterPanel.tsx` (studios, people, tags, release date common) | `m5-02-search.spec.ts` | Verified by test |
| Active-filter summary in plain words: "Any of these studios", "Exclude these tags"; each condition removable | `browse/ActiveFilters.tsx` | `m5-02` spec: "Any of these studios: Amberline, Bluecrest", "Exclude this tag: Trailer", removal button | Verified by test (plural "Exclude these tags" form unasserted) |
| No results: clear filters but keep text; a separate reset clears everything | `BrowsePage.tsx` ResultsState ("Clear filters, keep the search", "Reset search") | `m5-02` spec | Verified by test |
| Filters: studio, people + credit role, date range, tags, resolution, duration, file versions, missing metadata, custom fields | `CatalogFilter.cs`, `CatalogSearch.cs` AddFiltersAsync | `M5SearchTests.Filters_combine_any_all_and_exclusion…`, `External_ids…custom_fields…` | Verified by test |
| Filters: categories, genres (and sources) | same | `M5SearchTests.Filters_combine_any_all_and_exclusion_and_every_order_pages_without_overlap` | Verified by test |
| Filter: artwork availability | same (`VisibleImage`) | `M5ListViewTests.Artwork_filters_and_the_built_in_views_count_only_images_members_can_see` | Verified by test |
| AND/OR/exclude in a multi-select; every filter must hold; the Vision example | `CatalogSearch.cs` | `M5SearchTests.Filters_combine…:114` (exact example); `m5-02` spec | Verified by test |
| Nested filter groups out of scope | flat `CatalogFilter` | — | Outside the agreed release (nothing built) |
| Built-in views: recently added, incomplete, videos without OSHash, videos without studio | `browse/filters.ts` BUILT_IN_VIEWS (Views menu) | `M5SearchTests` (`incomplete`, `missing=studioIds`); `m5-01` spec (`versions=without` via Home link); `home.test.tsx` hrefs | Partly built (videos only; other types have no built-in view, see [the gaps list](#requirements-not-built-or-partly-built)) |
| Built-in views with artwork: videos without covers, people without portraits | `filters.ts` `no-cover`, `no-portrait` (`artworkOnly`) | `M5ListViewTests.Artwork_filters…`; `home.test.tsx` "adds the lists of videos without a cover and people without a portrait while artwork is on" | Verified by test |
| Personal saved searches: name, rerun, edit, delete; saved only on explicit request; run against the current catalog (shrinking list); private; unknown OSHashes never saved | `Search/SavedSearches.cs`, `browse/SavedSearchControls.tsx` | `M5SearchTests.Saved_searches_are_private_and_reopen_against_the_current_catalog` (exact "without a studio" shrink example, rename, delete, 404 for others); `m5-02` spec; `A_lookup_never_creates…` | Verified by test (editing filters is not exercised) |

### Videos and file versions

Vision: [Videos and file versions](../../Vision.md#videos-and-file-versions)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| A video holds the shared metadata. Each distinct file is its own version, with an ID that stays stable within the video and an optional label (280) | `Features/Catalog/VersionService.cs` (`VersionIdLength` 10), `Core/Catalog/ProposedVersions.cs` (`VersionRules`) | M1-05, M3-05: `M3VersionLimitTests.The_hundred_and_first_version…` (100 distinct versions on one video, with labels) | Verified by test |
| At most 100 published versions, checked for additions, reactivations, reassignments and merges (282) | `Core/Catalog/ProposedVersions.cs` `VersionLimit.Fits`, `VersionService.cs:71`, `ProposalEvaluator.cs:1069` (edits and reactivations), `HashReviewService.cs:280`, `ReservedHashTransfer.cs:44`, `RequestEvaluator.cs:142`, `Merges/MergeService.cs:271` | M3-05: `M3VersionLimitTests` (both tests: standalone, proposal, report reassignment, reassignment request), `HashRulesTests.A_video_holds_at_most_one_hundred_versions…`, `M3MergeTests`, `M3MergeIntegrationTests` | Verified by test. A reactivation that adds versions past 100: Built, no dedicated test |
| Concurrent submissions respect the limit (282) | Video row locked `FOR UPDATE` in `VersionService` and `PublicationService` (`LockRowsAsync`) | `Foundation/ConcurrencyTests.The_version_limit_holds_under_concurrent_additions` (6 parallel additions at 97 versions, 3 succeed) | Verified by test for parallel standalone additions. A proposal approval racing a standalone addition: Built, no dedicated test |
| Above 100: name the video, apply nothing, never truncate or split (282) | `version_limit_reached` with `details.videoId` (`VersionService`, `HashGuard.VersionLimitError`); preview issue on the item | `M3VersionLimitTests` (nothing stored), `M3MergeTests` (oversized merge refused) | Verified by test |
| Confirming an existing match still works at the limit (282) | `VersionService.ExistingAsync` runs before the count check | `M3VersionLimitTests`; e2e `m3-05-version-limit.spec.ts` | Verified by test |
| A video can be published without a file. The first version is added later under the same ID, through the web or the Contribution API (284) | `ProposalEvaluator` (versions optional), `VersionService` | M1-03/04/05 (`m1-catalog-scenario.spec.ts`, M1 cases); `M3ArchivalTests` (visible in all 6 reads); e2e `m5-04-identify.spec.ts` (video without a file); M4-11 title-only video is a Client case | Verified by test |
| Exactly one valid, unblocked OSHash of 16 lowercase hexadecimal digits (286) | `Core/Catalog/OsHash.cs` `IsValid`, `VersionRules.Validate`, `HashGuard.BlockedAmongAsync` | `HashRulesTests.Leading_zeros…`; `M3VersionLimitTests` (uppercase, short and non-hex get 422); `M3HashModerationTests` (`hash_blocked`) | Verified by test |
| Another encode gets its own version. Resubmitting a match changes nothing (286) | `VersionService` outcome `exists`; `ProposalEvaluator` status `already_live` | M1-05; `M3VersionLimitTests`; `M3HashModerationTests.A_pending_proposal_reuses…` | Verified by test |
| A lookup returns the shared metadata and only the matching version. Videos without versions never match (286) | `SourceApi/SourceServices.cs:171-193`, `Catalog/IdentifyService.cs` | M4-07 (`M4SourceApiTests`), M1-04 | Verified by test |
| Size, resolution and duration are optional. An OSHash alone is enough (288) | `VersionRules.ValidateDetails` | `HashRulesTests.Technical_details_are_optional…`; `M3VersionLimitTests` (additions with only a hash) | Verified by test |
| Administrators cannot make these details mandatory (288) | `Core/Catalog/CatalogRequirements.cs` accepts only `RecordFields`; versions are not a record field (`unknown_field`) | none | Built, no dedicated test |
| The version page shows the available values (288) | `web/src/screens/record/VersionList.tsx` (`VersionSummary`), `web/src/lib/records.ts` | e2e `m5-04-identify.spec.ts` ("Compare before confirming"), `m3-05-*` | Verified by test |
| Type or paste the hash, pick a local file, or drag it in. The browser computes the OSHash and prefills details, which can be edited or cleared. Missing resolution or duration does not block. File, name and path stay on the device (290) | `web/src/lib/oshash.ts`, `screens/identify/LocalFileHash.tsx`, `record/AddVersionDialog.tsx`, `editor/RecordForm.tsx` | M5-04 `m5-04-identify.spec.ts` (no file name, folder or content in any request); `lib/oshash.test.ts` | Verified by test. Drag and drop: Built, no dedicated test |
| Supplied versions are validated at submission and at publication, including direct publication. A video with no versions is valid. Required metadata never covers versions (292) | `ProposalEvaluator.CheckVersionsAsync`, `PublicationService.PublishVersionsAsync` (rechecks blocks) | `M3HashModerationTests.A_block_is_checked_again_at_publication…`; M3-02 requirement tests | Verified by test |
| A new version goes live at once, skips review, and leaves the metadata unchanged, even while the video is locked. Versions sent with edits publish together with them (294) | `VersionService`, `PublicationService` | M1-05; `M3HashModerationTests.A_version_added_while_the_metadata_is_locked…`; e2e `m5-04` | Verified by test |
| A hash already known on this video shows the existing version and offers **Confirm match** (296) | `VersionService` `exists`; `AddVersionDialog` "Already known — nothing was added" | M1-05; `catalog.test.tsx`; `m1-catalog-scenario.spec.ts` | Verified by test |
| An explicit claim of the hash for another video or version is flagged for reviewers, and the published match stays (296) | `VersionService.HashConflict` (409); `ProposalEvaluator` `hash_conflict`; `OpenSubmissionRecheck.AfterPublicationAsync` | `M3HashModerationTests.A_pending_proposal_reuses…_a_different_target_blocks_it` | Partly built |
| Corrections and deletions of versions follow the review policy. Losing the last valid association always needs manual review (296) | `Core/Catalog/VersionCorrections.cs`, `ReviewActionKinds.LossOfLastValidVersion` | M3-08: `M3VersionCorrectionTests` (4), `M3ArchivalTests`, `HashRulesTests.Contributors_and_trusted…` | Verified by test |
| Any signed-in member, Readers included, can **Confirm match** in the web or the API (298) | `HashModeration/MatchService.ConfirmAsync`; `Permission.ConfirmMatches` (Reader); `ContributionApiModule` confirmations route | M3-06 `M3ConfirmationTests`; `M4ContributionMatchTests` | Verified by test |
| Lookups, imports and duplicate submissions never count as confirmations (298) | The only `INSERT INTO hash_confirmations` is in `MatchService` | `M3ConfirmationTests` (lookups never confirm); `M4ContributionMatchTests` (a repeated addition never confirms) | Verified by test (no import exists) |
| Technical details are sent only with explicit consent. Confirming without them is possible (300) | `MatchService.ValidateDetails` (`consent_required`); `record/confirmation.ts`; `ConfirmMatchDialog.tsx` | `M3ConfirmationTests.Consented_technical_details…`; `M4ContributionOperationsTests`; `m5-04` (body `{}`) | Verified by test |
| Only empty fields are filled, at once, with a conditional write. Corrections go through review (302) | `MatchService` (`UPDATE … WHERE field IS NULL`) | `M3ConfirmationTests.Consented_technical_details_fill_only…` (race writes one value); `M3VersionCorrectionTests` | Verified by test |
| The count of other members is shown. The supplier cannot confirm. One count per account across clients and keys. Counts belong to the association, do not survive reassignment, and resolve no conflict (304) | Partial unique index on `hash_confirmations`; `own_match`; `VersionList.tsx` | `M3ConfirmationTests` (`Each_member…`, `Two_api_keys…`); `M4ContributionMatchTests`; `M3HashModerationTests` (reassignment starts at 0); e2e `m3-06` | Verified by test |
| Minimum confirmations: any nonnegative integer, default 0, applied at each lookup (306) | `ShareSettings.MinimumConfirmations`, `MatchConfidenceRules.For`, `CatalogQueries.MinimumConfirmationsAsync` | `M3ConfirmationTests.Each_member…` (threshold 2 turns probable into exact; 3 makes it probable again) | Verified by test |
| Open registration or a Contributor default role recommends at least 1 in guided setup, the settings page, and unattended setup. The setting stays unchanged (308) | `Core/Settings/ShareSettingsRules.cs` `ConfirmationRecommendationRule`; `setup/SetupStepForms.tsx`; `admin/settings/SettingsPage.tsx`; `Cli/SetupCommands.cs` | M2-01: `M2RegistrationTests.Open_registration_or_a_Contributor_default…`, `…Unattended_setup_reports…`; `MembershipRulesTests`; `screens.test.tsx` | Verified by test |
| Matches from Trusted Contributors and above are exact at once. The role at submission counts. An approver does not become the submitter (310) | `hash_associations.supplier_role`, `MatchConfidenceRules` | `M3ConfirmationTests.Trusted_matches…`, `…Matches_published_through_review…` | Verified by test |
| Confidence leaves publication and review rules unchanged (310) | By design | — | Verified by review |
| **Report incorrect match** in the web or the API, with an explanation and an optional suggestion. Reviewers see reports grouped with the supplier, the association, the counts and each explanation (312) | `MatchService.ReportAsync`, `HashReviewService.GetAsync`, `record/ReportMatchDialog.tsx`, `hashes/MatchReportPage.tsx` | M3-07 `M3HashModerationTests.Racing_reports…` (supplier, role, counts); `M4ContributionOperationsTests` | Verified by test (the suggestion can only name a video) |
| Pending reports change neither availability nor confidence. Only Moderators and Administrators resolve them. The timer never decides them (314) | `HashReviewService.RequireReviewer`; reports are not submissions | `M3HashModerationTests.Racing_reports…` (lookup stays `exact`), `Dismissal…` (403s) | Verified by test (confidence is only checked at threshold 0, see [the gaps list](#requirements-not-built-or-partly-built)) |
| One open report per member and association. Repeats update it. One decision resolves all of them, with a required reason. Reporters learn the outcome without other reporters (316) | Partial unique index on `hash_reports`; `HashReviewService.Resolve`; `OwnReportView` | `M3HashModerationTests.Racing_reports…`; `M4ContributionMatchTests`; e2e `m3-07` | Verified by test |
| The association is rechecked before a decision. Obsolete reports close and reporters are told. Any replacement stays untouched (318) | `HashReviewService.DecideAsync` (`report_obsolete`), `AssociationLifecycle.EndAsync` | `M3HashModerationTests.Reports_on_a_match_that_ends_another_way…` | Verified by test |
| Archival keeps reports on a reserved association. Reviewers see the video is archived. A decision cannot republish it (318) | `VideoRef.State`; `ArchiveLostAsync` only acts on published videos | `M3HashModerationTests.Deciding_a_report_on_an_archived_video…` | Verified by test |
| Review actions: Dismiss, Remove, Reassign (one transaction, zero confirmations), Block (320–325) | `HashReviewService.DecideAsync` | `M3HashModerationTests.Dismissal_removal_reassignment_blocking…`; e2e `m3-07-hash-reports` | Verified by test |
| A block lasts until a Moderator or Administrator lifts it. Web and API explain the refusal. The block is rechecked at publication (327) | `HashReviewService.LiftAsync`, `HashGuard.BlockedError`, `PublicationService.cs:277` | `M3HashModerationTests` (lift, `block_already_lifted`, `A_block_is_checked_again…`) | Verified by test (no API test of the block message) |
| History records each decision, including who lifted a block and when (327) | Rows in `hash_reports` (`decided_*`), `hash_blocks` (`lifted_*`), `hash_associations` (`ended_*`); `hashes/HashBlocksPage.tsx` | `M3HashModerationTests.Dismissal…` (DB rows, `liftedBy`) | Partly built |
| Cleanup after misuse (329) | `HashModeration/MisuseCleanupService.cs`, `hashes/MatchCleanupPage.tsx` | M3-19 `M3CleanupTests`; e2e `m3-19-match-cleanup` | Verified by test |

### Catalog archival and reactivation

Vision: [Catalog archival and reactivation](../../Vision.md#catalog-archival-and-reactivation)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Removing, blocking or reassigning the last valid version always needs a Moderator or Administrator decision, also for Trusted Contributors. Whoever carries out the change decides. Preview and decision screen show the archival. Rechecked at publication (333) | `ReviewActionKinds`, `ModerationService.RemoveVersionAsync`, `consequence_changed` in `ReviewService` and `HashReviewService`; `contributions/comparison.tsx`; `archive/RemoveVersionDialog.tsx` | M3-08 `M3ArchivalTests` (8); `HashRulesTests.A_moderator_carrying_out…`; e2e `m3-08` | Verified by test |
| The whole operation is evaluated. Archival happens in the same transaction. A replacement keeps the video visible. A video awaiting its first version stays published. Deciding a report keeps the archival reason and date (335) | `PublicationService`, `AssociationLifecycle.ArchiveLostAsync` | `M3ArchivalTests`; `M3HashModerationTests.Deciding_a_report_on_an_archived_video…` | Verified by test |
| Moderators and Administrators archive directly with a reason, including videos that never had an OSHash (337) | `Archive/ModerationService.ArchiveAsync`, `DirectModeration`; `record/RecordManagement.tsx` | M3-09 `M3ManualArchivalTests.A_moderator_archives_directly…`; e2e `m3-09` | Verified by test |
| **Request archival** in the web or the API needs an explanation, goes to the queue, leaves the record published, and always needs a manual decision (337) | `ArchiveRequestService`, `RequestEvaluator`, `ReviewService` (`manual_decision_required`) | `M3ManualArchivalTests.Archival_requests_wait…`; `ArchivalRulesTests.Requests_and_reactivations…`; `M4ContributionOperationsTests` | Verified by test |
| One open archival request per record. Both entry points show it without revealing the author. Edits stay possible. An independent archival closes the request and notifies its author (339) | `request_claims` index, `GetArchivalRequestAsync`, `RequestClaims.CloseForRecordAsync` | `M3ManualArchivalTests` (`archival_request_open`, closure plus notice); `M4ContributionOperationsTests` (`archivalRequest.open/yours`) | Verified by test |
| Published incoming links block archival of non-video records, also on approval. Outgoing links and links from archived records do not. Archived links are kept. Losing the last link never archives (341) | `ArchiveService.PublishedReferrersAsync`, `RequestEvaluator` | M3-10 `M3ArchiveLinkTests` (2 tests); `M3ManualArchivalTests.The_approval_of_an_archival_request_rechecks…`; `M3ArchivalPreviewTests.The_direct_archive_rechecks…` | Verified by test ("never archives" is shown only indirectly) |
| Every archival path removes the record from catalog, search and Source API. The archive keeps ID, metadata, artwork and relationships. History retention is unchanged (343) | `state` filter; `ArchiveQueries.GetAsync` | `M3ArchivalTests` (6 reads); `M3ManualArchivalTests` (archive detail); `M3HistoryTests` | Verified by test |
| After manual archival the OSHashes stay reserved with their confirmations: 404 for a single lookup, `missing` in a batch. Reactivation restores them (345) | Associations stay live; Source API filters on published records | `M3ManualArchivalTests` (reservation, batch `missing`, reactivation); M4-05 `M4SourceApiTests` | Verified by test |
| Assigning a reserved hash elsewhere names the reservation and offers **Request reassignment**. Only Moderators and Administrators approve or transfer it, with a reason. Neither direct publication nor automatic approval moves it. Pending or rejected requests keep the reservation (347) | `HashGuard.ReservedError` (`nextStep`), `AddVersionDialog`, `ReservedHashTransfer`, `ModerationService.TransferReservedHashAsync` | `M3ManualArchivalTests`; `M4ContributionMatchTests.A_reassignment_request_through_the_api…`; `M3SoleAdministratorModerationTests` | Verified by test |
| Approval rechecks and moves the hash in one transaction. The new match starts at zero. The old video stays archived and cannot reclaim the hash (349) | `RequestPublisher`, `ReservedHashTransfer.MoveLockedAsync` | `M3ManualArchivalTests.An_approved_reassignment_moves…` | Verified by test |
| A reassignment request needs a published target and a reason, is reviewed alone, is limited to one per hash, takes no locks, and closes when obsolete (351) | `RequestEvaluator.EvaluateReassignmentAsync`, `RequestClaims.CloseForHashesAsync`/`CloseForRecordAsync` | `M3ManualArchivalTests` (`reassignment_request_open`, target leaves, reactivation closes it); `M4ContributionMatchTests` | Verified by test |
| One retention period in days, default 0 (unlimited), measured from the most recent archival (353) | `ShareSettings.ArchiveRetentionDays`, `Core/Catalog/ArchiveRetention.DeadlineFor` | M3-11 `M3ArchiveRetentionTests` (`Zero_keeps…`, `The_deadline_runs_from_the_most_recent…`); `ArchivalRulesTests`; e2e `m3-11` | Verified by test |
| Open reactivation and reassignment requests defer deletion without moving the deadline. An approved reactivation cancels deletion. The next run deletes (355) | `ArchiveRetentionHandler`, `ArchiveQueries.HasDeferringRequestAsync`, `ArchiveService.EndCurrentAsync` | `M3ArchiveRetentionTests.Open_reactivation_and_reassignment_requests_defer…`, `An_approved_reactivation_racing…` | Verified by test |
| Deletion releases reservations and their confirmations. Hashes can be resubmitted from zero. Blocks stay. Already reassigned matches stay (357) | `ArchiveRetentionHandler` | `M3ArchiveRetentionTests.Zero_keeps…` | Verified by test |
| The 30-day revision rule applies while archived. Deletion removes metadata, revisions and links; linked records stay. Image references are released with the delay (359) | `History/HistoryRetention.Period`, `ArchiveRetentionHandler`, `Images/ArchivedRecordImages.cs`, `ImageCleanup.DeletionDelay` | `M3HistoryTests`; `M3ArchiveRetentionTests`; `M3ImageHistoryTests` | Verified by test |
| Archiving closes other open edits in the same transaction: nothing published, locks released, timers cancelled. The causing submission completes as approved. Its author gets a notice naming the record (361) | `ArchiveService.ArchiveLockedAsync`, `SubmissionCloser` | `M3ManualArchivalTests.Archival_closes_edits_in_every_phase…`; `M3ArchivalTests.Archival_by_a_report_decision…` | Verified by test |
| The closed submission and its feedback stay available for 30 days (363) | `Retention.DeleteAt` (30 days) in `SubmissionCloser.cs:92` | M2-16 `M2RetentionTests` | Verified by test |
| The closed work can be reused in a new reactivation request (363) | `ContributionService.CopyToDraftAsync` copies items with action unchanged | none | Partly built |
| Reactivation never reopens the closed submission (363) | — | `M3ManualArchivalTests` (`Archival_closes_edits…`, around line 261) | Verified by test |
| Duplicate checks mark archived matches (web and API) and say for videos whether an OSHash is needed. Contributors see permitted details and choose **Request reactivation** without retyping. Only Moderators and Administrators browse the archive (365) | `ProposalEvaluator` (`DuplicateKinds.Archived`, `requiresOshash`), `ArchiveQueries.GetForContributorAsync`, `lib/reactivation.ts`, `contributions/DuplicateReview.tsx` | `M3ArchiveLinkTests.One_reactivation…` (asserts only `name_taken`/`explanation_required`); `M3ManualArchivalTests` (Contributor gets 403 on the list, permitted details); `archive.test.tsx` | Verified by test for permitted details and archive access. The duplicate-match fields themselves: Built, no dedicated test |
| The latest archival cause decides the OSHash rule. Lifting a block alone leaves the video archived. Manual archival needs no OSHash (367–370) | `ArchivalState.RequiresOshash`; `oshash_required` in `ProposalEvaluator` | `M3ArchiveLinkTests.Only_the_most_recent…`, `A_video_archived_after_losing…`; `M3ArchivalPreviewTests` (lift) | Verified by test |
| Every reactivation needs a manual decision, also for Trusted Contributors. Direct reactivation takes a reason. The record stays archived until approval. Current rules and hash checks apply. History is kept (372) | `ReviewActionKinds.Reactivation`, `ModerationService.ReactivateAsync`, `PublicationService` | `ArchivalRulesTests`; `M3ArchivalPreviewTests`; `M3SoleAdministratorModerationTests` | Verified by test |
| One submission can combine reactivations, new records and edits, labelled New, Edit or Reactivate. Reviewers see the archived record and the changes. Locks and deferral apply (374) | `web/src/lib/actions.ts`, `review/RequestSummary.tsx` | `M3ArchiveLinkTests.One_reactivation_request_brings_back…`; e2e `m3-10-reactivation` | Verified by test |
| One decision covers everything. Records are validated together and published in one transaction. Any failure changes nothing (376) | `PublicationService` | `M3ArchiveLinkTests.An_owner_stays…_and_a_failed_combined_reactivation_changes_nothing` | Verified by test |
| Archived links must be resolved explicitly: include, replace, or remove. Every kept link must end up published. A link alone never reactivates (378) | `ProposalEvaluator` `archived_reference`; `contributions/Reactivation.tsx`; `OpenSubmissionRecheck.AfterArchivalAsync` | `M3ArchivalPreviewTests.An_archived_reference_names…`; `M3ArchiveLinkTests` (race); `ArchivalRulesTests.Links_to_archived…`; e2e `m3-10` | Verified by test |

### Community content reports

Vision: [Community content reports](../../Vision.md#community-content-reports)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Signed-in members, Readers included, report a record, a field, an image or a profile with an explanation. Catalog reports go to Moderators and Administrators in Review; profile reports only to Administrators in Administration. OSHash matches keep their own workflow (382) | `ContentReports/ContentReportService.cs`, `ContentReviewService.cs`; `reports/ReportContentDialog.tsx`, `ContentReportsPage.tsx` | M3-15 `M3ContentReportTests` (`A_reported_cover…`, `Dismissed_reports…`); `M3ContentRestrictionIntegrationTests.Version_labels_are_not_reportable…`; e2e `m3-15`, `m5-08` | Verified by test |
| A report alone changes nothing. Dismiss or hide with a reason. Decision, reviewer, time and reason are kept, and a hide can be reversed. The reporter is notified. A profile restriction keeps role and sign-in (384) | `content_decisions`; reversal in `ContentReviewService` | `M3ContentReportTests` (`A_reported_cover…`, `Dismissed…`, `Two_reviewers…`) | Verified by test |
| Hidden content is left out of pages, search, duplicate previews and both APIs. Linked records stay usable. A hidden title withholds the record. Hidden image uses answer 404 by ID, thumbnail and link. Only reviewers inspect (386) | `ContentRestrictions.cs`, `ContributionRedaction.cs`, `Images/ImageDelivery.cs`, `Core/Catalog/RestrictedContent.cs` | `M3ContentRestrictionSweepTests`; `M3ContentReportTests.A_record_withheld…`; `RestrictedContentTests` | Verified by test |
| Restrictions are rechecked on publication, reactivation and restoration, and none of these lifts them (386) | `content_restricted` in `ProposalEvaluator`; `ContentRestorationCheck` | `M3ContentReportTests.A_hidden_field_survives_edits_restoration_merge_and_reactivation…`, `A_hide_racing_a_publication…`; M3-12 restoration tests | Verified by test |
| A hidden cover leaves the video and the gallery visible. The cover reference is removed, the old link gives 404, and the same file still serves another use (388) | Read-time filter; `image_uses.hidden_at` | `M3ContentReportTests.A_reported_cover_shared_with_another_use…`; `M3ImageUseTests`; e2e `m3-15` | Verified by test |

### Membership and permissions

Vision: [Membership and permissions](../../Vision.md#membership-and-permissions)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Two registration modes (invitation only is the default, plus open). Both need sign-in before the catalog (392–397) | `Core/Settings/ShareSettings.cs` (`registration.mode`), `Features/Invitations/RegistrationService.cs`, `Features/Access/MemberAccessGate.cs` | M1-01, M2-01, M5-01: `M1SetupTests.Setup_creates_one_administrator…`, `M2RegistrationTests` (9), `m5-01-navigation.spec.ts` (catalog answers 401) | Verified by test |
| Landing page shows only name, optional logo, sign-in form, and a registration link only when open. A valid invitation link opens registration directly (399) | `Features/Sessions/SessionModule.cs` (bootstrap), `LandingService.cs`, `web/src/screens/signin/SignInPage.tsx`, `screens/join/JoinPage.tsx` | `SettingsAndAuditTests.The_landing_page_is_minimal_until…`, `membership.test.tsx` "landing page" (2), `App.test.tsx`, `m1-02-membership.spec.ts` | Verified by test |
| Description, selected documents, and public counts (videos, people, studios, members) each switch on separately. Counts use the same totals as the dashboard. Records and profiles still need sign-in (401) | `ShareSettings.Membership.cs` (`landing.*`), `LandingService.cs` → `CommunityStatisticsService.TotalsAsync` | Same landing test. `M5StatisticsTests.Community_totals_equal_the_published_catalog_in_every_record_state` (landing equals Home) | Verified by test |
| Anyone registering can read the required documents, even ones not on the landing page (403) | `LandingView.RegistrationDocuments`, `DocumentService` | M2-05: `M2DocumentTests.Registration_requires_reading_and_acknowledging_the_required_documents` | Verified by test |
| Members who join without an invitation get the default role (Reader on new shares). It can be set to Contributor only. An invitation gives its own role (405) | `ShareSettings.DefaultRole` (validator allows Reader or Contributor), `RegistrationService.cs:63` | M2-01: `M2RegistrationTests.Open_registration_defaults_to_Reader…`, `.The_registration_body_cannot_choose_the_role`, `MembershipRulesTests.The_default_role_cannot_be_privileged` | Verified by test |
| Username and password required. Display name and picture optional. Pseudonyms allowed (407) | `RegistrationRequest`, `AccountRules` | `ApiKeyAndInvitationTests.Registration_validates_passwords_and_unique_usernames`. The picture is offered only later on Account, not in the registration form | Verified by test (pseudonym: Verified by review) |
| Three email policies (Disabled, Optional as default, Required and verified), set independently of the registration mode (409–413) | `ShareSettings.EmailPolicy`, `RegistrationService.cs:77-84`, `EmailVerificationService.cs` | M2-01: `M2RegistrationTests.Disabled_and_optional_email_policies_work_without_smtp`, `.Required_verification_needs_working_delivery_and_limits_access_until_verified`, `EmailDeliveryTests` (Mailpit) | Verified by test |
| Required needs a successful SMTP test first. Delivery cannot be switched off while Required. Same checks in guided setup, unattended setup, and later changes (415) | `Core/Settings/ShareSettingsRules.cs` (`VerifiedEmailRule`), `Features/Setup/SetupService.cs:191-215` (shared by web and `setup init`) | `MembershipRulesTests` (Required_email_needs_*, Delivery_cannot_be_turned_off…), `M2RegistrationTests.Setup_can_require_verified_email_only_after_a_successful_test_delivery` (web path only), `m2-registration.spec.ts` | Verified by test. The unattended path has no dedicated test |
| Role table: Reader, Contributor, Trusted, Moderator, Administrator permissions (417–423) | `Core/Members/Permission.cs` (`RolePermissions`), plus the checks in each feature | `PermissionModelTests` (Each_role_includes…, Roles_grant_the_documented_permissions). Behaviour: M2-12 `ContributionRulesTests.Trusted_roles_publish_directly…`, M1-05, M3-06 `M3ConfirmationTests`, M3-15 `M3ContentReportTests.Dismissed_reports…only_administrators_decide_profile_reports`, M3-18/M3-19, M4-02 | Verified by test |
| Every member manages their own keys. Only Administrators grant Trusted, Moderator, or Administrator. No automatic promotion (425) | `Permission.ManageOwnApiKeys` (Reader), `MembershipRules.MayAssign`, `MemberAdminService.ChangeRoleAsync` | M1-02 (Reader key), `M2SuspensionTests` (Moderator gets 403 on role and suspension). Searched for `autopromot`, `approval rate`, `approvalRate`: no code | Verified by test (no auto-promotion: Verified by review) |
| Keep an active Administrator: checked when the change takes effect and under concurrency. Mutual suspension leaves at least one (427) | `AdministratorGuard` (`pg_advisory_xact_lock`), `AccountSecurityRules.KeepsActiveAdministrator`, used by ChangeRole, Suspend, and deletion Request | M2-04: `M2AdministratorTests` (4), `m2-members.spec.ts` | Verified by test |

### Invitations

Vision: [Invitations](../../Vision.md#invitations)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Only Administrators invite. The role is Reader, Contributor, or Trusted only. Moderator and Administrator only through member management (431) | `Roles.Invitable`, `InvitationService`, `Permission.ManageInvitations` | `ApiKeyAndInvitationTests.Invitations_offer_only_the_three_invitable_roles`, `M2RegistrationTests.Invitations_expire_after_seven_days…`, `M1MembershipTests` (Reader gets 403) | Verified by test |
| Unique single-use link. Validity configurable with a 7-day default. Copy, or email when SMTP is set. Optional address restriction when emails are collected. Email and acknowledgment policies still apply (433) | `InvitationService.cs:84-160`, `InvitationRules.DefaultValidityDays`, `ShareSettings.InvitationValidityDays` | M2-01: `M2RegistrationTests.Invitations_expire_after_seven_days…`, `EmailDeliveryTests` (sendEmail), `m2-registration.spec.ts` (restricted and emailed) | Verified by test |
| List shows role, expiry, and status. Revoke takes effect at once. Concurrent redemption registers once (435) | `InvitationService.ListAsync`/`RevokeAsync`, `RegistrationService.cs:147` (conditional update), `web/src/screens/admin/InvitationsPage.tsx` | `ApiKeyAndInvitationTests.Revoked_and_expired_invitations_cannot_be_redeemed`, `M1MembershipTests.Concurrent_redemption_of_one_invitation_registers_one_account` | Verified by test |

### API key permissions

Vision: [API key permissions](../../Vision.md#api-key-permissions)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Permissions chosen per named key, optional expiry, only Read preselected (439–446) | `Core/ApiKeys/ApiKeyScope.cs` (`Default = Read`), `Features/ApiKeys/ApiKeyService.cs`, `web/src/screens/account/CreateApiKeyDialog.tsx` | M4-02: `M4ContributionPermissionTests.Each_permission_alone_and_in_combination…`, `m1-02-membership.spec.ts` (Read checked), `apiAccess.test.tsx` | Verified by test |
| Bearer key required on both APIs. Every request is checked against the current role and restrictions. Demotion applies at once, promotion never widens a key. Expired and revoked keys stop at once (448) | `ApiKeyAuthenticator.cs`, `ApiKeyScopes.Effective` | `PermissionModelTests.A_demotion_removes…`, `.A_promotion_never_adds…`, `ApiKeyAndInvitationTests.Revoked_keys…`, `.Expired_keys_stop_working`, `M4ContributionPermissionTests.Expiry_revocation_and_demotion…`, `M2SourceApiAccessTests` | Verified by test |
| Keys never reach review, reports, merges, or administration, even for Administrators (450) | No web-only permission is in any scope (`ScopePermissions`). Keys are refused on `/api/web` | `PermissionModelTests.Keys_never_reach_web_only_permissions_even_for_administrators`, `ApiKeyAndInvitationTests.Keys_never_open_the_web_api` | Verified by test |

### Daily API request limit

Vision: [Daily API request limit](../../Vision.md#daily-api-request-limit)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| One limit per role. One counter per member across keys and both APIs. Every authenticated request counts, including discovery, artwork, misses, and retries. A batch counts once (454) | `Features/ApiAllowance/ApiAllowanceModule.cs` (`DailyApiAllowance`, `api_request_allowance`) | M4-03: `M4DailyLimitTests.Every_authenticated_request_costs_one…`, `.Parallel_requests_through_two_keys_on_both_apis_never_exceed_the_limit` | Verified by test |
| Atomic check and increment. Role change and key replacement keep the day's usage. 429 with Retry-After until midnight UTC. No other quotas and no individual overrides (456) | Single `INSERT … ON CONFLICT … WHERE requests < limit` statement, `SecondsUntil(now, NextReset)` | Same tests (role change at line 111, new key gets 429, Retry-After equals time until midnight) | Verified by test |
| 10,000 per member per day by default. 0 gives 403. A change applies at once. The web app stays usable, and web sessions use no allowance (458) | `ShareSettings.DefaultDailyApiRequests`, `api_access_disabled` | `M4DailyLimitTests` (10,000 asserted for the Contributor only, 0 gives 403, lowering applies, web stays usable) | Verified by test |
| API access page shows usage, limit, remaining, and reset. Headers on every authenticated response, including 429 (460) | `/account/api-usage`, `X-RateLimit-Limit/Remaining/Reset`, `web/src/screens/account/ApiUsagePanel.tsx` | `M4DailyLimitTests` (`AssertAllowance` on 200, 403, 429), `apiAccess.test.tsx` "API access page", `m4-api-access.spec.ts` | Verified by test |

### Community documents and acknowledgments

Vision: [Community documents and acknowledgments](../../Vision.md#community-documents-and-acknowledgments)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Five documents in a Markdown editor (464) | `Core/Documents/CommunityDocuments.cs`, `Features/Documents/DocumentService.cs`, `web/src/screens/admin/documents/DocumentEditorPage.tsx` | M2-05 `M2DocumentTests`, `m2-documents.spec.ts` | Verified by test |
| Contributors open the current guidelines from any catalog editing form without losing their work (464) | `web/src/screens/documents/GuidelinesLink.tsx` (new tab) in `DraftEditor.tsx`, and since this review in `record/AddVersionDialog.tsx` and the Request archival dialog (`ceab5eb`) | Vitest `catalog.test.tsx` "opens the published Contribution Guidelines in a new tab…" | Verified by test |
| Each document can be required at registration (both modes) and readable before joining. Informational documents need no acknowledgment (466) | `CommunityDocumentEntity.RequiredForRegistration`, `RegistrationService.CheckAcknowledgments` | `M2DocumentTests.Registration_requires_reading…`, `membership.test.tsx` "open registration with required documents" | Verified by test |
| A revision can require a new acknowledgment. Members are notified. Revision and time are recorded. An older acknowledgment does not satisfy a newer request (468) | `DocumentService` publish, `document_acknowledgments`, `DocumentRules.Pending` | `MembershipRulesTests.An_older_acknowledgment_never_satisfies…`, `M2DocumentTests.The_strictest_pending_restriction_wins…`, `M2SourceApiAccessTests.Membership_notices_are_stored_by_the_real_notifier` | Verified by test |
| Restriction per revision: read-only (default) keeps Source API reads. Full blocks the web catalog and both APIs but allows sign-in, reading, and acknowledging (470–475) | `AcknowledgmentRestriction`, `AcknowledgmentState`, limited sessions (`AllowWhileRestricted`) | `M2SourceApiAccessTests.Each_account_restriction_stops_or_keeps_the_source_api…`, `membership.test.tsx` "limited sessions" | Verified by test |
| Strictest pending restriction applies. No key replacement needed. Writes blocked on both interfaces. Rechecked before automatic approval, and conditions rechecked when access returns (477) | `IMemberWriteCheck`, review timer handlers | `M2DocumentTests.Writes_through_every_web_endpoint…`, `.Every_contribution_and_review_write…`, `.Automatic_approval_stays_blocked…`, `.Full_restriction_postpones_a_due_approval…`, `m2-12-automatic-approval.spec.ts` | Verified by test |

### Community profiles

Vision: [Community profiles](../../Vision.md#community-profiles)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| `Enable community profiles` switch (on by default). Only signed-in members see profiles and pictures (481) | `ShareSettings.CommunityProfilesEnabled`, `Community/MemberProfileService.cs`, image delivery `RequireWeb` | M5-08: `M5CommunicationTests.Profiles_show_only_public_parts_to_signed_in_members_and_follow_the_share_switch` | Verified by test |
| Enabled: username, role, join date, display name, picture, bio, and three counts (483) | `MemberProfileService`, `web/src/screens/community/MemberProfilePage.tsx` | Same test plus `community.test.tsx`; picture: `M5ProfilePictureTests` | Verified by test |
| Disabled: others see only username, optional picture, and role wherever the member is credited. Profile pages and statistics are unavailable (484) | 404 `profiles_disabled`. `web/src/components/MemberName.tsx` shows avatar and username, **with no role** | 404 is tested. Credits with profiles off are untested (M5 open point) | Partly built |
| Never shows email, library details, API usage, rejected submissions, or hash lists (486) | `MemberProfileService` view | Same M5 test (response has no extra fields) | Verified by test |

### Password recovery

Vision: [Password recovery](../../Vision.md#password-recovery)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Reset by verified email (when delivery is available) or by an unused personal code. 2FA kept. Restrictions still apply (490) | `Account/PasswordRecoveryService.cs`, `ShareSettings.EmailRecoveryAvailable` | M2-03: `M2RecoveryTests.Recovery_through_a_verified_email_address…`, `.The_bootstrap_tells_signed_out_visitors…`, `M2TwoFactorTests.A_password_reset_keeps_2FA…` | Verified by test |
| Personal codes any time, shown once, single use, a new set replaces the old (492) | `AccountCodeStore`, `GenerateRecoveryCodesAsync` | `M2RecoveryTests.Personal_recovery_codes_work_once_even_concurrently…` | Verified by test |
| Username plus code. Administrator-issued time-limited single-use code only after identity verification, otherwise denied. Issuance and use audited without the code (494) | `MemberAdminService.IssueRecoveryCodeAsync` (24 h, `identityVerified`), `ResetWithCodeAsync` | `M2RecoveryTests.An_Administrator_issues_a_temporary_code_only_after_identity_verification`, `M5AuditLogTests.Credential_recovery_and_setting_changes…`, `m2-recovery.spec.ts` | Verified by test. The "neither method available" precondition is not enforced (see [Other findings](#other-findings)) |
| Lost second factor: separate logged decision, factor and backup codes invalidated, re-enrollment where the policy requires it, console recovery stays available (496) | `MemberAdminService.ResetTwoFactorAsync`, `Cli/AdminCommands.cs` | `M2RecoveryTests.A_2FA_reset_is_a_separate_logged_decision…`, `.A_web_reset_forces_a_new_enrollment_only_while…`, `M6AdminRecoverTests` (3) | Verified by test |

### Two-factor authentication

Vision: [Two-factor authentication](../../Vision.md#two-factor-authentication)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| TOTP for every member. Four policies. Opting in is always possible (500–507) | `Core/Accounts/Totp.cs`, `TwoFactorService.cs`, `security.two_factor_policy` | M2-02: `M2TwoFactorTests.Each_policy_requires_enrollment_for_exactly_its_roles…`, `AccountSecurityRulesTests` (RFC vectors), `AccountSecurityTests.A_member_disables_2FA_only_where_the_policy_allows…` | Verified by test |
| Separate single-use backup codes complete sign-in but cannot reset a password (509) | `account_codes` kind `backup` | `M2TwoFactorTests.Sign_in_takes_the_password_then_a_fresh_code…`, `.A_password_reset_keeps_2FA_and_a_backup_code_cannot_reset_a_password` | Verified by test |
| Registration, policy change, or role change forces enrollment, including existing sessions and keys. Enrollment and recovery stay reachable (511) | `TwoFactorEnrollmentCheck` (limited denial) | `M2TwoFactorTests` (role change, registration under all_accounts), `security.test.tsx` "limited session steps", `m2-two-factor.spec.ts` | Verified by test |

### Staying signed in

Vision: [Staying signed in](../../Vision.md#staying-signed-in)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Session survives browser restarts (persistent cookie) (515) | `SessionCookies.Write` (`Expires`), refreshed in `SurfaceFilters.cs:40` | M6-03 e2e `session-expiry.spec.ts` (browser restart, 29 idle days, expiry after 30); `M6SecurityTests.The_session_survives_a_browser_restart_and_ends_after_30_days_without_activity` | Verified by test |
| Expires after 30 idle days, each visit extends it, sign-out at any time (515) | `SessionService.IdleTimeout`, `TouchInterval` (5 min) | `SessionTests.Sessions_slide_with_activity_and_expire_after_30_idle_days`, `.Sign_out_ends_the_session_on_the_server`, `session-expiry.spec.ts` | Verified by test |
| Changing or resetting a password ends the other sessions (515) | `ChangePasswordAsync` → `EndAllAsync(except current)`, `ApplyResetAsync` → `EndAllAsync(all)` | `AccountSecurityTests.Changing_the_password_needs_the_current_one_and_ends_only_the_other_sessions`. Reset: `M2RecoveryTests` | Verified by test |

### Account suspension

Vision: [Account suspension](../../Vision.md#account-suspension)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Suspend until a time or until lifted. Sessions end and keys are blocked at once. Keys work again afterwards. Optional permanent revocation, never preselected (519) | `MemberAdminService.SuspendAsync`, `SuspensionEndHandler`, `web/src/screens/admin/members/SuspendDialog.tsx` | M2-06: `M2SuspensionTests.Suspension_stops_sessions_and_keys…`, `.Permanent_revocation_keeps_keys_invalid…`, `security.test.tsx` "preselects closing… never preselects key revocation", `m2-members.spec.ts` | Verified by test |
| Published work stays. Matches and confirmations keep counting until cleanup (519) | No change on suspend | M3-19: `M3CleanupTests.A_suspended_members_matches_and_confirmations…` | Verified by test |
| Close (preselected) or keep for manual review. Neither lets a scheduled approval publish. Lifting changes nothing (521–528) | `SuspensionWorkPolicy`, `ReviewAccountHandlers.cs` | `M2SuspensionTests.Default_closure_on_suspension…`, `.Keeping_submissions_for_manual_review…`, `M3AccountLifecycleTests.Suspension_keeps_or_closes_open_requests…` | Verified by test |

### Account deletion

Vision: [Account deletion](../../Vision.md#account-deletion)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Request after re-authentication. Grace period default 14 days, 0 means immediate. Preview shows the final date and what remains. The last active Administrator is blocked (532) | `Account/AccountDeletionService.cs`, `accounts.deletion_grace_days` | M2-07: `M2DeletionTests.Deletion_with_the_default_grace_period…` (14 days, invalid_password), `.A_zero_day_grace_period…`, `M2AdministratorTests.The_last_active_Administrator…` (Blocked), `AccountSecurityRulesTests` (default 14) | Verified by test |
| On confirmation: deactivate, end sessions and keys, close submissions, release locks. Cancel by signing in during the grace period, even without email. Suspension still applies. Keys and submissions are not revived (534) | `RequestAsync`/`CancelAsync`, `deletion_pending` exclusive restriction | `M2DeletionTests.Cancellation_while_suspended…`, `.Cancellation_restores_access_but_revives_neither…`, `security.test.tsx`, `m2-deletion.spec.ts` | Verified by test |
| At the deadline: erase personal data, saved searches, credentials, and drafts. History shows **Deleted User**. Confirmations survive unlinked. Notifications and admin messages deleted. Moderation records anonymized (536) | `Members/MemberLifecycle.cs` (`MemberErasure`), every `IMemberLifecycleHandler` | `M2DeletionTests.Final_deletion_removes_every_personal_row…`, `.Every_member_reference_in_the_schema_has_a_deletion_treatment`, `M3AccountLifecycleTests.Final_deletion_shows_…Deleted_User…`, `M5CommunicationTests.Administrative_messages…` | Verified by test (security audit IP exception: see Not built) |
| No self-service export of personal data. The operator answers from the database (538) | No export route (only `/admin/profile/export`, the metadata profile) | Searched `export`, `personal data`, `data access` in Features, web, and docs: nothing. No operator procedure in `docs/Deployment.md` | Outside the agreed release (nothing built by accident). The operator procedure is undocumented |

### Contributing and reviewing

Vision: [Contributing and reviewing](../../Vision.md#contributing-and-reviewing)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Contributors create and edit all 7 record types, including standalone people and studios (L542) | `Features/Contributions/ContributionService.cs`, `web/src/screens/editor/AddPages.tsx`, `EditPages.tsx` | M3-01; `M3CatalogRulesTests`, `m3-01-record-editor.spec.ts` | Verified by test |
| The editor finds existing records first; a missing studio can be proposed without losing the video edit; reviewers see related changes together (L542) | `editor/LinkPicker.tsx`, `RecordForm.tsx`, `Catalog/LinkSearchService.cs` | M2-11, M5-04; `contributions.test.tsx` "searches existing videos first", `editor.test.tsx` "proposes a missing record in place", `M2RelatedRecordTests`, `m2-11-linked-records.spec.ts` | Verified by test |
| The Contribution API offers the same workflow: submit local metadata and related records, OSHash optional, file stays local (L544) | `Features/ContributionApi/*` | M4-08; `M4ContributionWorkflowTests`; M4-11 is client work | Verified by test (Metashare side); pacanido side is a Client dependency |
| Attributed to the member; same permissions, profile, validation, conflicts, publication on both entry points; one shared queue; follow status and feedback on both (L546) | `ContributionService.cs`, `ContributionApi/ContributionOperations.cs`, `SubmissionFeed.cs`, `MemberWriteGuard.cs` | M4-02, M4-08; `M4ContributionPermissionTests`, `M4ContributionWorkflowTests` | Verified by test |
| One setting, **Allow direct publication for trusted roles**, covers own edits on both entry points (L548) | `Core/Settings/ShareSettings.cs` (`contributions.direct_publication`), `Core/Catalog/ReviewPolicy.cs` | M2-12; `ReviewPolicyTests.Trusted_roles_publish_directly_only_while_the_setting_allows_it` | Verified by test |
| Standalone OSHash matches, versions added by hash, and confirmations ignore this setting (L548) | `Catalog/VersionService.cs`, `HashModeration/MatchService.cs` (never read the setting) | `M3SoleAdministratorModerationTests` adds versions with the setting off, but only as a Contributor | Built, no dedicated test (no test with a Trusted Contributor and the setting off) |
| Enabled by default; locks, validation, duplicates, and mandatory review still apply; promotion cannot bypass Request Changes (L550) | `ReviewPolicy.Decide` | M2-12; `ReviewPolicyTests.Promotion_never_publishes_queued_work_and_cannot_bypass_a_request_for_changes`, `Actions_that_always_need_a_decision_win_over_every_setting` | Verified by test |
| Disabled: trusted edits need approval by another Moderator or Administrator, never a timer; moderation stays direct (L551) | `ReviewPolicy.cs` (`trusted_review_required`) | M3-18; `M3SoleAdministratorModerationTests`, `M2SoleAdministratorTests`, `m3-18-sole-administrator.spec.ts` | Verified by test |
| Save as Draft: private, out of the queue, no deadline; requirements apply at submission (L555) | `Contributions/DraftService.cs` | M1-03, M2-08; `M2DraftTests.An_incomplete_draft_is_kept...` | Verified by test |
| Edit a pending submission: same checks, a timestamped revision, the timer restarts, manual review stays sticky (L556) | `ContributionService` revise, `SubmissionTimers.cs` | M2-13; `ReviewWorkflowTests` (due time changes after a revision), `M2ReviewDecisionTests.Require_manual_review_cancels_the_timer_for_this_and_all_later_revisions` | Verified by test |
| Withdraw while pending or awaiting corrections: timers cancelled, catalog unchanged (L557) | `ContributionService.WithdrawAsync`, `SubmissionCloser.cs` | M2-10; `M2LockTests.Withdrawal_rejection_approval_and_closure...`, `M2CorrectionTests.Recovery_after_both_deadlines...` (withdraws an awaiting-corrections submission) | Verified by test |
| One private draft per record: Resume or Discard and start over, discard needs confirmation, the API names the draft and needs an explicit discard (L559) | `editor/EditPages.tsx`, `DraftService.ClaimRecordsAsync` (`draft_exists`, `replaceDraftId`) | M2-08; `M2DraftTests.An_overlapping_draft...`, `M4ContributionAccountTests.An_overlapping_draft_is_named...`, `m2-08-drafts.spec.ts` | Verified by test |
| The rule covers each edited record; a link does not claim one; the discard dialog lists every affected record; others' drafts are unaffected (L561) | `DraftService.ClaimRecordsAsync` (claims only `Edit` items), `EditPages.tsx` dialog | The overlap test covers multi-record drafts; the link-only case has no test | Built, no dedicated test for the link-only case |
| Autosave 5 s after the last change, timer restarts on each change, Save now, four states, saved only after the server confirms, warns before leaving, no local copy (L563) | `editor/useAutosave.ts`, `DraftEditor.tsx` | M2-08; `editor.test.tsx` "autosave" (4 tests), `contributions.test.tsx` "asks before leaving", `m2-08-drafts.spec.ts` | Verified by test |
| A save never submits, publishes, changes locks, or resets deadlines; 30-day retention restarts only on content changes (L565) | `DraftService.cs` | M2-08, M2-14; `M2DraftTests` (an unchanged save keeps the expiry), `M2CorrectionTests` (saving keeps the deadline) | Verified by test |
| Concurrent saves are checked against a base version; a stale save cannot overwrite; the API reports a conflict; the web pauses and keeps local text; three-way merge; resumes once conflict-free (L567-569) | `DraftService.cs`, `Core/Catalog/ProposalMerge.cs`, `editor/useDraftSession.ts` | M2-08, M2-09; `M2DraftTests.Concurrent_saves...`, `RecordMergeTests.Concurrent_saves_of_a_draft...`, `contributions.test.tsx` "pauses on a conflicting change", `m2-08-drafts.spec.ts` | Verified by test |
| Drafts and intervening catalog changes: field merge, identical changes once, only the remaining differences count, resuming keeps retention (L571) | `Core/Catalog/RecordMerge.cs`, `DraftBases.cs` | M2-08, M2-09; `M2DraftTests.A_resumed_draft...`, `RecordMergeTests.Independent_field_edits...` | Verified by test |
| Keep only the base values the draft changes; unsafe comparison needs explicit resolution (L573) | `drafts.bases`, `RecordMerge` (`base_unavailable`) | M2-09; `RecordMergeTests.An_expired_base_requires_explicit_resolution...`, `A_draft_keeps_only_the_base_values...` | Verified by test |
| Saving a draft never extends the 30-day history window (L573) | `History/HistoryRetention.cs` (postpones only for open submissions) | none | Built, no dedicated test |
| Collections compared item by item; identical changes once; untouched removals stay removed; the source link behaves as a single field (L575) | `RecordMerge`, `MergeSchema.cs` | M2-09; `RecordMergeTests.Collections_combine...`, `A_single_source_link_behaves_like_a_field` | Verified by test |
| Author resolves remove-versus-edit, conflicting covers, and incompatible orders; a merge never reassigns an OSHash (L577) | `RecordMerge` | M2-09; `Deletion_against_modification...`, `Conflicting_cover_choices...`, `Reordered_lists...`, `A_merge_never_reassigns_an_oshash` | Verified by test |
| A merge over 20 images makes the author choose which to keep (L577) | Only through validation (`RecordValidator` `too_many_items`, `CatalogLimits.MaxImagesPerVideo`); no keep-images step in `ConflictResolver.tsx` | none for a draft merge (`M3ImageHistoryTests` covers duplicate merges only) | Built, no dedicated test (indirect) |
| Conflict resolution: shows record, item, current and proposed values; keep, use mine, or correct; unresolved conflicts block everything; rechecked at submission even without a preview; the web asks to confirm a changed preview (L579) | `contributions/ConflictResolver.tsx`, `ContributionService` | M2-08, M2-09; `editor.test.tsx` "conflict resolution", `M2DraftTests.A_resumed_draft...` (`merge_conflicts`, `preview_outdated`) | Verified by test |
| Required web preview: whole proposal, same comparison as review, linked records, before and after artwork, says submit or publish, a further edit needs a fresh preview (L581) | `contributions/PreviewPage.tsx`, `PreviewBody.tsx`, `ImageComparison.tsx` | M2-12, M5-07; `contributions.test.tsx` "preview" (6 tests), `ReviewPolicyTests.The_web_preview_needs_a_fresh_confirmation...`, `m5-07-review-comparison.spec.ts` | Verified by test |
| API preview optional; previews change nothing; everything is rechecked on acceptance (L583) | `ContributionApi/ContributionOperations.cs` | M2-12, M4-08/09; `ReviewPolicyTests` (same test), `M4ContributionWorkflowTests`, `M4ContributionRetryTests` | Verified by test |
| One open submission per record; submission locks edited records, not linked ones; the editor shows the lock first; the API exposes it; still readable and linkable (L585) | `Contributions/RecordLockService.cs`, `EditPages.tsx`, `ContributionApi/ContributionRecords.cs` (`locked`, `lockYours`) | M2-10; `M2LockTests` (5), `m2-10-locks.spec.ts` | Verified by test |
| During a lock: a new valid OSHash goes live; confirm, supply technical details, report; the pending submission and locks stay unchanged (L587) | `VersionService.cs`, `MatchService.cs` | M3-07; `M3HashModerationTests.A_version_added_while_the_metadata_is_locked...` (add and confirm only), `M2LockTests` (standalone versions go live) | Verified by test (adding and confirming); reporting and technical details during a lock: Built, no dedicated test |
| First published match wins: reuse an identical live association, keep submitter and confirmations, a different target keeps the whole proposal open (L589) | `PublicationService.cs`, `ProposedVersions.cs` | M3-07; `M3HashModerationTests.A_pending_proposal_reuses...`, `M2RelatedRecordTests.File_versions_in_a_proposal...` | Verified by test |
| All locks checked together; blocked records named; locks follow revisions; released on approval, rejection, withdrawal, or closure (L591) | `RecordLockService.cs`, `SubmissionCloser.cs` | M2-10; `M2LockTests.Racing_proposals...`, `A_revision_moves_the_locks...` | Verified by test |
| Limits: 20 open submissions (admin sets 1 or more), 100 records, 50 drafts, 1 GB images; every role and both entry points (L593-600) | `Core/Catalog/WorkLimits.cs`, `ShareSettings.Contributions.cs`, `CatalogLimits.MaxProposalItems` | M2-17; `M2LimitTests` (3), `M4ContributionAccountTests` (3), `M3ImageBudgetTests`, `m2-17-limits.spec.ts` | Verified by test |
| Links not counted; identical images once; direct and standalone work not counted; refusal names limit, usage, and remedy; work intact; capacity returns; a lowered limit affects new submissions only (L602) | `WorkLimits.Message`, `UnpublishedImageAccounting` | M2-17; `M2LimitTests.Links_do_not_count...`, `RelatedRecordTests.Byte_identical_images_count_once...` | Verified by test |
| Admin minimum requirements per type, from profile-supported fields; belong to the share, not the profile (L604) | `Core/Catalog/CatalogRequirements.cs`, `Profiles/CatalogRequirementsService.cs`, `admin/catalog/RequirementsPage.tsx` | M3-02, M3-03; `M3CatalogRulesTests.A_newly_required_studio...`, `m3-02-external-ids.spec.ts` | Verified by test |
| All start disabled; multi-value needs one entry; impossible settings refused (category parent, artwork while off); versions outside the settings (L606) | `CatalogRequirements.Parse` and `CheckRequirable` | `CatalogProfileRulesTests` (impossible_requirement, `Artwork_can_be_required_only_while_artwork_is_turned_on`) | Verified by test |
| Before tightening, show the published records that would be incomplete; old records stay editable; an edit cannot clear a met requirement (L608) | `CatalogRequirementsService` preview, `CatalogRequirements.CheckEdit` | M3-02; `M3CatalogRulesTests.A_newly_required_studio...`, `CatalogProfileRulesTests.A_newly_required_studio...` | Verified by test |
| Reactivation requires every current minimum field and relationship (L608) | `Features/Contributions/ProposalEvaluator.cs` (a reactivation is checked like a new record, `requirement_missing` per field; the direct path uses the same evaluator) | M3-10: `M3ArchivalPreviewTests.A_reactivation_must_meet_the_minimum_requirements_in_force_now` (request preview and direct reactivation refused, then published with the field) | Verified by test (built in this review, `8675060`) |
| **Incomplete records** view: shows the missing requirements on each record, filters by type and missing field, recalculates, separates optional improvements (L610) | `Search/CatalogSearch.cs` (`incomplete`, `missing`), `browse/filters.ts` built-in views | M5-02; `M5SearchTests` (`incomplete=true`) | Partly built |
| The editor marks required fields; the API returns them; every new record is checked before queueing; all missing items reported in one pass; the whole submission stays out (L612) | `RecordForm.tsx`, `CapabilitiesService.RecordTypeOf` (`requiredBy`), `ProposalEvaluator` | M2-11, M3-02; `M2RelatedRecordTests.One_invalid_part_stops_the_whole_proposal...`, `profile.test.tsx` "marks a share requirement", `m3-02` spec | Verified by test, except the API `requiredBy` (Built, no dedicated test) |
| Duplicate check of all types against published, pending, and archived records; names and alternatives both ways; never auto-merges; link, edit, reactivate, or explain (L614) | `Core/Catalog/NameMatching.cs`, `ProposalEvaluator` (`DuplicateKinds`), `DuplicateReview.tsx` | M2-11; `RelatedRecordTests.Compares_primary_and_alternative_names...`, `M2RelatedRecordTests`, `editor.test.tsx` "duplicates", `m3-10-reactivation.spec.ts` | Verified by test (archived match: weak, see [Other findings](#other-findings)) |
| Private conflicts: only the kind and next step; never author, fields, artwork, comments; includes pending external IDs (L616) | `ProposalEvaluator` (`pending_submission` / `retry_after_review`), `ExternalIdClaims.cs` | M2-11, M3-02; `M2RelatedRecordTests.A_pending_match_discloses_only...`, `M3CatalogRulesTests` (`external_id_pending`) | Verified by test |
| Explanation required per accessible match; blank keeps it out of the queue; reviewers see it; cannot override unique name, external ID, or OSHash; rename and alias rechecks exclude self (L618) | `ProposalEvaluator`, `CatalogLimits.ExplanationMaxLength` | M2-11; `M2RelatedRecordTests.A_published_match_needs_an_explanation_and_renames...`, `editor.test.tsx` "shows reviewers the explanation" | Verified by test |
| One submission, one decision; queue shows contributor, time, records, comparison; no partial approval; return with a pointer (L620-622) | `ReviewQueueService.cs`, `ReviewService.cs` | M2-11; `M2RelatedRecordTests.A_new_video_with_linked_new_records...` | Verified by test |
| Moderation actions are direct, with a written reason, for all eight listed actions; restoration follows the direct publication setting (L624) | `Archive/ModerationService.cs`, `DirectModeration`, `Merges/MergeService.cs`, `History/RestorationService.cs` | M3-18, M3-19, M3-15, M3-12; `M3SoleAdministratorModerationTests` (3), `M3HistoryTests.Restoration_follows_the_review_rules...` | Verified by test |
| Independent review: authors, including a sole Administrator, never decide their own work; the reviewer's permission is checked at decision time (L626) | `ReviewService.RequireReviewer`, `ReviewPolicyService.EligibleReviewersAsync` | M2-04; `M2SoleAdministratorTests`, `M2AdministratorTests`, `M5ReviewComparisonTests` (demoted reviewer 403), `review.test.tsx` | Verified by test |
| No eligible reviewer: warn before submission and offer a draft; stays pending; Administrators warned; promotion fixes it; author can withdraw (L628) | `ContributionService.WithRouteAsync` (`no_eligible_reviewer`), `ReviewQueueService` queue warning, `ReviewQueuePage.tsx` L202, `ReviewSubmissionPage.tsx` L450, `CapabilitiesService` `eligibleReviewerAvailable` | M2-04; `M2SoleAdministratorTests.A_sole_Administrator_reviews_others...` (preview warning, pending without timer, queue warning, cleared by a new Moderator) | Verified by test (server); the web display of either warning has no Vitest or e2e test |
| Reasons required for rejection, request for changes, early closure, visible on both entry points; approval comment optional; copy a rejected proposal to a draft for fresh manual review (L630) | `ReviewService`, `ContributionService` copy (`reuses_submission_id`) | M2-14, M2-16; `M2CorrectionTests` (422 without a reason), `M2RetentionTests.Unsuccessful_submissions_expire_reuse_needs...`, `review.test.tsx` "copies a rejected submission", `contributions.test.tsx` "shows the reviewer and comment of an approval" | Verified by test |
| Queue: manual first then timer, oldest first; sort by date; filters by contributor, type, date, duplicates, resubmission, manual; each reviewer saves their own view (L632) | `ReviewQueueService` (`QueuePreferences`, `review_queue_preferences`), `review/queueFilters.ts`, `ReviewQueuePage.tsx` "Save as my default view" | M5-07; `ReviewWorkflowTests.The_queue_puts_manual_work_first_filters_saves_preferences_and_shows_presence`, `M2CorrectionTests` (`?resubmission=true`), `review.test.tsx` "queue filters", `community.test.tsx` | Verified by test, except the potential-duplicates filter (no server assertion) and Save in the browser (no e2e) |
| Presence: queue and review page show current reviewers; others can still decide; clears on leave, inactivity, or new revision; no effect on locks (L634) | `ReviewQueueService.HeartbeatAsync` (2-minute timeout), `review/usePresence.ts` | M2-13; `ReviewWorkflowTests` (presence block), `review.test.tsx`, `m2-13-competing-review.spec.ts` | Verified by test |
| Comparison: changes only by default, grouped by record, expand to unchanged, **New record**; Added (green), Changed (yellow), Removed (red); before and after artwork (L636-638) | `components/Comparison.tsx`, `StatusLabel.tsx`, `ImageComparison.tsx`, `FullRecord.tsx` | M5-07; `components.test.tsx` StatusLabel, `contributions.test.tsx` "shows the new record in full with text labels", `m5-07-review-comparison.spec.ts` | Verified by test |
| General and targeted comments (field, image, relationship); the editor shows each beside its item; read and reply on both entry points; the API names record, item, revision (L640) | `SubmissionCommentService.cs` (`CommentTarget` Ref/Field/Item), `CommentThread.tsx` (record and changed-field selects only) | M5-07; `M5ReviewComparisonTests.Comments_on_a_multi_record_submission...` (ref and field only) | Partly built |
| Comments stay with their revision; only Request Changes starts the correction deadline (L642) | `submission_comments.revision` | M5-07, M2-13; `M5ReviewComparisonTests`, `M2ReviewDecisionTests.Stale_decisions_fail_and_viewing_or_commenting_leaves_the_timer_intact` | Verified by test |
| Request Changes cancels the timer and notifies the reason (L644) | `ReviewService` | M2-14; `M2CorrectionTests.Resubmission_cancels_the_timers...` | Verified by test |
| Resubmit without acknowledging comments (L646) | `RevisionPage.tsx`, the API revise route | M5-07; `M5ReviewComparisonTests` (revises without answering) | Verified by test |
| Reviewers can compare revisions (L646) | Missing: `ReviewDetail.Revisions` is a list of `RevisionSummary(Revision, CreatedAt)`; no endpoint returns an earlier revision | none | Not built |
| After the first Request Changes only a reviewer can approve; the queue says why; settings cannot restore the timer (L648) | `ReviewPolicy` (`changes_requested`), `QueueItem.ReviewReason` | M2-14; `M2CorrectionTests`, `ReviewPolicyTests.Manual_intervention_and_requested_corrections_stick...` | Verified by test |
| Preferred reviewer: personal notice while eligible, back in the shared queue at once, anyone eligible decides (L650) | `ReviewPolicyService.NotifyReviewersAsync` | M5-07; `M5ReviewComparisonTests.Resubmission_notifies_the_preferred_reviewer...` | Verified by test |
| Manual review has no deadline: no reminder, escalation, approval, or closure; locks kept; withdrawal possible (L652) | design (no timer) | M2-14; `M2CorrectionTests` (8 weeks) | Verified by test |
| Correction limits in hours, 24/48 by default, reminder before closure (for example 2/6), one reminder with remaining time, closure releases locks (L654-659) | `ShareSettings.Review.cs` (`CorrectionOrderRule`), `ReviewScheduledHandlers.cs` | M2-14; `M2CorrectionTests.Request_changes_reminds_once...`, `ReviewPolicyTests.The_correction_reminder_must_come_before_closure`, `m2-14-correction-deadline.spec.ts` | Verified by test |
| Only while awaiting corrections; saving keeps the deadline; resubmission cancels; each request restarts both; early closure by a Moderator (L661) | `SubmissionTimers.cs`, `ReviewService` close | M2-14, M2-15; `M2CorrectionTests` (both tests) | Verified by test |
| After closure, reuse without reserving records; resubmitting needs validation, locks, manual approval (L663) | `ContributionService` copy | M2-16; `M2RetentionTests`, `m2-14-correction-deadline.spec.ts` | Verified by test |
| 30-day retention from the last content change or final event; open work never removed; 7-day reminder; a change resets both; images released (L665-667) | `Core/Catalog/ReviewPolicy.cs` `Retention`, `ReviewScheduledHandlers` retention handlers | M2-16; `M2RetentionTests` (2), `ReviewPolicyTests.Retention_deletes_after_thirty_days...`, `M3ArtworkLifecycleTests.Retained_revisions_keep_replaced_images_and_drafts_keep_their_images` | Verified by test (image release for an expired unsuccessful submission is listed as untested in M2 Remaining work) |
| Automatic approval off by default, positive hours, queue shows the deadline, never for rejected, changes-requested, or conflicting work (L669) | `ShareSettings.Review.cs`, `ReviewScheduledHandlers` | M2-12; `ReviewWorkflowTests` (deadline), `M2SettingsTests` (0 refused), `m2-12-automatic-approval.spec.ts` | Verified by test |
| Delay changes apply to future work; disabling cancels timers at once; re-enabling never restarts a cancelled timer; a stricter policy cancels timers (L671) | `ReviewSettingsChangeHandler` → `CancelIneligibleTimersAsync` | Only the sticky case (`M2ReviewDecisionTests` L190-194) | Built, no dedicated test |
| Role changes: promotion never publishes; demotion to Reader closes work, releases locks, notifies, keeps hash reports; suspension policy (L673) | `ReviewAccountHandlers.cs` | M2-06; `M2SuspensionTests` (6), `M3HashModerationTests.Hash_reports_survive...` | Verified by test |
| Require Manual Review: viewing keeps the countdown; cancels it, marks the item, sticky across revisions and settings; races are first-wins (L675-677) | `ReviewService` require-manual-review | M2-13; `M2ReviewDecisionTests.Require_manual_review_cancels...`, `m2-13-competing-review.spec.ts` | Verified by test |
| Potential duplicates force manual review unless the admin allows the timer; queue shows the reason; rechecked before auto-publication (L679) | `ReviewPolicy`, `ReviewScheduledHandlers` L72-80 | M2-12; `ReviewPolicyTests.Potential_duplicates_rule_out_the_timer...` | Verified by test (Core); the recheck in the timer handler has no integration test |
| Only the first valid decision on the current revision counts; stale actions refused with the latest status (L681) | `ReviewService`, `SubmissionTimers` subject revision | M2-13; `M2ReviewDecisionTests` (4) | Verified by test |
| Revalidate at publication; one transaction; history tells direct, manual, and automatic apart and names the reviewer (L683) | `PublicationService.cs`, `RevisionKinds` | M2-11, M2-13, M3-12; `M2ReviewDecisionTests` (`decision_kind`), `M3HistoryTests` (kind, reviewer) | Verified by test |
| Conflicts found during review (archived reference, hash moved, new duplicate, changed requirements): recheck, cancel timer, flag manual, private cause for author, records for reviewers (L685) | `OpenSubmissionRecheck.cs` (publication, hash, archival, `RecheckAllOpenAsync` from requirements and profile) | `ReviewWorkflowTests.A_conflict_found_during_review...`, `A_standalone_hash_that_takes_a_proposed_hash...`, M3-02 requirement flagging | Verified by test |

### Record history and restoration

Vision: [Record history and restoration](../../Vision.md#record-history-and-restoration)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Each change creates a full revision with artwork, cover, and gallery order; exact images kept; restore reuses files; separate from file versions (L689) | `Catalog/PublicationService.cs`, `record_revisions` | M3-12, M3-16; `M3ArtworkLifecycleTests.Retained_revisions_keep_replaced_images...`, `M3ImageHistoryTests.A_revision_whose_artwork_a_reviewer_hid...` | Verified by test |
| Keep the latest revision forever and others 30 days from their own publication (L691) | `History/HistoryRetention.cs` | M3-12; `M3HistoryTests.History_shows_who_and_when...`, `Older_revisions_keep_expiring_while_the_record_is_archived...` | Verified by test |
| Minimal attribution after 30 days; Deleted User; remove comparisons, feedback, approval and merge copies; keep open-submission context (L693) | `HistoryRetention` (`history.approval_details`, `history.merge_details`, 6-hour postponement) | M3-12; `M3HistoryTests`, `M3MergeTests.Merge_details_expire...`, `M3AccountLifecycleTests` | Verified by test, except keeping a revision alive while it is an open submission's base (Built, no dedicated test) |
| Restore metadata, links, and artwork together; reviewers only; merged links substituted and shown; blocked by missing, archived, or restricted items; normal rules; new revision (L695) | `History/RestorationService.cs`, `archive/RecordHistoryPage.tsx` | M3-12; `M3HistoryTests`, `M3RestorationBoundaryTests` (3), `m3-12-restoration-obstacles.spec.ts` | Verified by test |
| Restoration keeps versions, hashes, confirmations, blocks, reports; never revives a blocked hash (L697) | `RestorationService` | M3-12; `M3HistoryTests.Restoring_a_previous_title_after_a_version_was_added...`, `M3RestorationBoundaryTests.Restoring_an_earlier_revision_neither_revives...` | Verified by test |

### Merging published duplicates

Vision: [Merging published duplicates](../../Vision.md#merging-published-duplicates)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Only reviewers merge same-type records; separate action; respects locks (L701) | `Merges/MergeService.cs`, `archive/MergePage.tsx` | M3-13; `M3MergeTests.Stale_locked_mismatched...`, `m3-13-merge.spec.ts` | Verified by test |
| Choose survivor, field-by-field comparison, side by side on wide screens, fill empty fields, keep the other name, explicit conflict choices (L703) | `Core/Catalog/DuplicateMerge.cs`, `MergePage.tsx`, `Archive.css` `.merge-sides` | M3-13; `DuplicateMergeTests` (8), `m3-13-merge.spec.ts` | Verified by test (side-by-side layout: Verified by review) |
| Gallery combined, cover choices, choose to keep at 20, never silent discard, stale preview refused (L705) | `DuplicateMerge` (`keepRequired`), `MergePage.KeepItems` | M3-13; `M3ImageHistoryTests.Merging_videos_with_overlapping_galleries...`, `M3MergeTests` (`merge_outdated`) | Verified by test |
| Transfer links without duplicates, preserve hash evidence, atomic, 30-day merge history (L707) | `MergeService` | M3-13; `M3MergeTests.Merging_two_videos...`, `Racing_merges...` | Verified by test |
| Link-only drafts and submissions resolve to the survivor; archival request on the retired record closes with a notice (L709) | `ProposalEvaluator` (`reference_merged`), `SubmissionCloser` (`record_merged`) | M3-13; `M3MergeTests.Merging_people_repoints...`, `M3MergeIntegrationTests.A_merge_closes_requests...` | Verified by test |
| Survivor keeps its ID; the retired ID resolves; single search result (L711) | `Merges/RecordRedirects.cs` | M3-13; `M3MergeTests.Conflicting_external_ids...chained_merges...` | Verified by test |
| Libraries must tell a confirmed merge from a hash reassignment (L711) | Decision 0020: the pinned protocol has no merge signal | M4-13 | Client dependency |

### Dashboards

Vision: [Dashboards](../../Vision.md#dashboards)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Home is the default after sign-in unless a link was followed. It leads with search (in the header) and Identify, then corrections with deadlines, announcements, recently added, recently updated, and a compact totals summary of 9 types (715) | `web/src/screens/home/HomePage.tsx`, `CommunityStatistics.tsx`, `Features/Statistics/CommunityStatistics.cs` | M5-01/M5-03: `home.test.tsx` (order), `M5HomeTests`, `m5-01-navigation.spec.ts`, `m5-03-list-views.spec.ts` (shared link after sign-in) | Verified by test |
| Archived records and unpublished proposals stay out of totals and activity (715) | `TotalsAsync` ("listed" means published and not withheld) | M5-09: `M5StatisticsTests.Community_totals_equal_the_published_catalog_in_every_record_state`, `M5HomeTests` | Verified by test |
| Help improve the catalog: all members get videos awaiting a first version. Contributors get missing-info and artwork lists. Links filter and explain (717) | `HomePage.tsx` (`HELP_VIEWS`) | `home.test.tsx` (2 tests) | Verified by test |
| Drafts private to the author. Submissions visible to the author and reviewers (717) | Contribution services | M1-03: `M1CatalogWorkflowTests.A_draft_stays_private…` | Verified by test |
| Empty share: explanation, Reader guidance, **Add the first video**, another record type, invite shortcut for Administrators, empty lists and zero totals hidden (719) | `HomePage.tsx` (`EmptyShareWelcome`), `CommunityStatistics.tsx` | `home.test.tsx` (3 empty-share tests), `statistics.test.tsx` "stays hidden until the first publication", `m5-05-first-time-tasks.spec.ts` | Verified by test |
| Onboarding checklist: optional, permanent dismissal, saved per member, steps filtered by role and settings (721–727) | `Community/OnboardingService.cs`, `web/src/screens/community/HomeCommunity.tsx`, `communityText.ts` | M5-08: `M5CommunicationTests.Onboarding_is_optional_saved_per_member…`, `community.test.tsx` "onboarding", `m5-08-communication.spec.ts` | Verified by test |
| Each item links to a screen or instructions (721) | `communityText.ts` (`/account`, `/help`, `/help/connect-pacanido`, `/add`) | `community.test.tsx` "links each open step to the place where the member completes it" | Verified by test |
| Dismissing never waives mandatory 2FA or required acknowledgments. Using the web app needs no key (729) | Enforcement is independent (`TwoFactorEnrollmentCheck`, ack checks) | The M5 onboarding test in `M5CommunicationTests` (acknowledgments and mandatory 2FA) | Verified by test |
| Admin dashboard (Administrators only): 7/30/365-day charts of growth, registrations, active members, API requests, hashes checked, hit rate. Also backlog, database and image storage, health, background tasks (731) | `Statistics/AdminDashboard.cs` (`Ranges = [7,30,365]`), `web/src/screens/admin/dashboard/*` (`TrendChart.tsx`) | M5-09: `M5StatisticsTests.Only_Administrators_read_the_dashboard…`, `.Charts_cover_7_30_and_365_days…`, `.The_dashboard_reports_backlog_storage_health…`, `statistics.test.tsx`, `m5-dashboards.spec.ts` | Verified by test |
| A batch is one request, each item one check. Hit rate is matches ÷ (matches + misses), failures excluded. Only aggregates, no hashes (733) | `Statistics/UsageCounters.cs` (`api_usage_totals_daily`) | `M5StatisticsTests.One_batch_of_80_matches_and_20_misses…`, `statistics.test.tsx` "computes the hit rate…", M1-08 `M1PrivacyTests` | Verified by test |

### Administration audit log

Vision: [Administration audit log](../../Vision.md#administration-audit-log)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Administrators only. Security events and all administrative changes (737–740) | `Features/Audit/AuditLog.cs` (`AuditActions` registry), `AuditModule.cs`, `web/src/screens/admin/audit/AuditLogPage.tsx` | M5-10: `M5AuditLogTests.Only_Administrators_read_the_audit_log`, `SettingsAndAuditTests.Security_and_administration_events…`, `M2SuspensionTests` (member.suspended, lifted, ended), `AuditActionLabelTests` | Verified by test |
| Entry has time, action, outcome, subject, and actor. Failed sign-in has no actor. CLI source is the console. Deleted members show **Deleted User** (742) | `AuditActor`, `AuditSources.Cli` | `SettingsAndAuditTests` (failed sign-in actor is null), `M6AdminRecoverTests`, `M5AuditLogTests.Entries_about_a_deleted_member_show_Deleted_User…` | Verified by test |
| IP only on security events, visible to Administrators, nowhere else. Throttle counters short-lived. No address on API, lookups, or catalog (744) | `audit_log.client_address` with CHECK constraint, in-memory `AttemptThrottle` | `M5AuditLogTests.The_client_address_is_stored_on_security_events_and_in_no_other_column_or_record` | Verified by test |
| IP "deleted with the entry", and deleted members "retain no personal identifiers" (742/744) | The address stays on a deleted member's security entries until retention ends | Not asserted (0027 proposed decision 1) | Partly built |
| Before and after values. Documents and profiles record only revision numbers (746) | `AuditChange` | `M5AuditLogTests.Credential_recovery_and_setting_changes…` (the 1,000 → 2,000 example), `M3ProfileTests`, `M2SettingsTests` | Verified by test |
| Secrets recorded as events only. No passwords, keys, or codes. No routine activity, API requests, searches, or hashes (748) | SMTP password logged as "changed" only | `SettingsAndAuditTests.Setting_changes_are_audited…secrets_never_leave_the_server`, `M5AuditLogTests` (no secrets or lookup hashes) | Verified by test |
| Retention default 90 days, configurable, automatic deletion per event, no per-entry edit or delete, retention changes logged (750) | `audit.retention_days`, `audit_retention` scheduled action, UPDATE trigger | `M5AuditLogTests.Retention_defaults_to_90_days…`, `.No_web_API_or_CLI_entry_point_edits_or_deletes_a_single_entry`, `SettingsAndAuditTests.Entries_cannot_be_edited_or_deleted…` | Verified by test |

### Community communication

Vision: [Community communication](../../Vision.md#community-communication)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Submission comments private to contributor, Moderators, and Administrators. Kept across revisions. Request Changes (754) | `Contributions/SubmissionCommentService`, `ContributionApiModule` comments | M5-07/M5-08: `M5CommunicationTests.Submission_threads_stay_private…`, `M5ReviewComparisonTests.Comments_on_a_multi_record_submission…`, M2-14 `M2CorrectionTests` | Verified by test |
| Private administrative messages (755) | `Community/AdminMessageService.cs`, `MessagesPages.tsx` | `M5CommunicationTests.Administrative_messages_stay_between…` | Verified by test |
| Announcements to all signed-in members (756) | `AnnouncementService.cs`, `AnnouncementsPage.tsx` | `M5CommunicationTests.Announcements_reach_every_signed_in_member…` | Verified by test |
| No member-to-member messaging and no public discussions on records (758) | Searched routes for `comment` and `messages`: only submission threads and admin conversations (members cannot start one, 0028 proposed decision 3) | — | Outside the agreed release (nothing built) |

### Notifications

Vision: [Notifications](../../Vision.md#notifications)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| In-app at once without SMTP. Bell with unread count. Notification center with mark-read and links (762) | `Notifications/Notifications.cs`, `NotificationsModule.cs`, `web/src/screens/notifications/*` | `M5NotificationDeliveryTests.Without_smtp_every_notice_arrives_in_the_app…`, `ReviewWorkflowTests.Notifications_page_count_unread_and_mark_read…`, `notifications.spec.ts` | Verified by test |
| Member notice kinds (comments, decisions, change requests, reminders, closures, deletion reminders, report outcomes, role changes, messages, announcements) (764) | `NotificationTypes.All` | Kinds asserted across `M5CommunicationTests`, `M2CorrectionTests`, `M2RetentionTests`, `M3HashModerationTests`, `M3ContentReportTests`, `M2SuspensionTests` | Verified by test |
| Reviewer notices (new, revised, replies, hash conflicts, content reports, duplicates). Profile reports go to Administrators only. The preferred reviewer gets the personal notice on resubmission (765) | Same, with `NotificationAudience` | `ReviewWorkflowTests` (duplicates), `M5NotificationDeliveryTests.Moderators_and_Administrators_learn_of_a_reported_OSHash_conflict…`, `M3ContentReportTests`, `M5ReviewComparisonTests.Resubmission_notifies_the_preferred_reviewer…` | Verified by test |
| `admin recover` notifies other Administrators and states whether 2FA was reset (766) | `AdministratorRecovery.cs`, kind `administrator_recovered` | `M6AdminRecoverTests.Resetting_2FA_needs_the_flag…notifies_the_other_Administrators` | Verified by test |
| Per-type In-app / Immediate / Daily digest, only with SMTP and a verified address (768) | `NotificationPreferences.cs`, `NotificationSettingsPage.tsx` | `M5NotificationDeliveryTests.Each_type_follows_the_members_choice…`, `community.test.tsx` | Verified by test |
| One digest per day. Empty ones skipped. Immediate items excluded. Permissions rechecked. Reminders show the deadline and are dropped once resolved. Warning about short deadlines (770) | `NotificationEmailDispatcher.cs` (07:00 UTC), `NotificationRelevance.cs` | `M5NotificationDeliveryTests.Permissions_and_deadlines_are_rechecked…`, `.A_correction_reminder_in_the_daily_summary…`, `M5NotificationSmtpTests` (2), `community.test.tsx` "warns when a deadline type goes to the digest" | Verified by test |

### Connecting a library

Vision: [Connecting a library](../../Vision.md#connecting-a-library)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| **Connecting a library** | | | |
| API access page: copyable HTTPS base URL, active profile, endpoint list, pacanido menu path | `web/src/screens/account/ApiAccessPage.tsx`, `ConnectionProfile.tsx`, `apiDocs.ts` | M4-01; Vitest `apiAccess.test.tsx` "gives the connection details…"; `m4-api-access.spec.ts` | Verified by test (endpoints table has one inline example, the discovery curl; the rest are links to `/api-docs/`) |
| Named key per connection, created and last-used times, immediate revoke without affecting other keys, secret shown once | `Features/ApiKeys/*`, `CreateApiKeyDialog.tsx` | M1-02/M1-06; `M1MembershipTests` (LastUsedAt), `M1ScenarioTests`, `M4ContributionPermissionTests.Expiry_revocation…`, `M4ContributionRetryTests` (the other key works after revoke) | Verified by test |
| Rotate by verifying a replacement before revoking | Replace button in `ApiAccessPage.tsx`; 0024 PD3 | Vitest "replaces a key…"; `m4-api-access.spec.ts` | Verified by test |
| Recommended permissions: library needs Read; editor needs Read+Contribute+Manage submissions; Confirm for matches; members choose explicitly | `permissions.ts` RECOMMENDATIONS | M4-02; Vitest "recommends permissions per application…" | Verified by test (the dialog preselects Read, see [Other findings](#other-findings)) |
| Check access and profile without sending library data | `Discovery/DiscoveryModule.cs` | M4-04; `M4SourceApiTests.Discovery_and_artwork_require…` | Verified by test |
| **Metadata Source API** | | | |
| Baseline 1.0.0-draft.8 / rc.29, contracts vendored | `docs/api/vendor/pacanido-daa6dab…` | `VendoredContractTests` | Verified by test |
| Paths relative to base URL; no redirects, no browser session | `SourceApiModule.cs` | M4-04 (401/403 without redirects); `M1CatalogWorkflowTests` route list | Verified by test |
| Five operations (capabilities, lookup, batch, catalog/search, artwork) | `SourceApiModule.cs`, `SourceServices.cs`, `SourceArtwork.cs` | M4-04..07; `PacanidoConformanceTests` | Verified by test |
| Read-only; Read required on every operation including discovery and artwork | `actor.RequireScope(Read)` in every service | M4-04 `M4SourceApiTests` (401/401/403 on all paths) | Verified by test |
| Lookup never adds a hash, creates a submission, or confirms | `LookupService` (read-only) | M1-08 `M1PrivacyTests` (every non-usage table unchanged) | Verified by test |
| Discovery: apiVersion "1", bearer, profiles, only enabled capabilities, oshash | `DiscoveryService`, `ArtworkCapability` | M4-04 `M4SourceApiTests` | Verified by test |
| Standard gives `["*"]`; custom profile gives exactly its ID; documents carry `profileId` | `DiscoveryModule.cs`, `SourceDocuments.WithProfile` | M3-03/M4-04; `M3ProfileTests` (lines 58, 86, 143–147) | Verified by test |
| **Remote lookup only** | | | |
| Clients send no names, paths, bytes, or library IDs; unknown members are rejected | `SourceRequests.RequireOnly` | M1-08 `M1PrivacyTests` (path/fileName give 400) | Verified by test |
| No sync, hash index, or offline copy; discovery omits sync, syncCollections, videoFetch | absent | M4-04 `M4SourceApiTests` (absent, routes 404) | Verified by test / Outside the agreed release (nothing built: grep for sync/webhook/offline in src and web found nothing) |
| Any Read member can page the full catalog with all versions and OSHashes | `SourceDocuments.CatalogVideo` | M4-06 | Verified by test |
| **No hash history** | | | |
| Unknown hashes discarded; single, batch, and failed requests; no logs, caches, statistics, or counts per value; counters and timestamps hold no hashes | `LookupService`, `LookupBoundary`, `UsageRecorder` (aggregates only), `IdentifyService` | M1-08 `M1PrivacyTests`, `M1PrivacyFailureTests` (incl. PostgreSQL server log), `LookupBoundaryTests`, `M4SourceFailureTests` | Verified by test |
| Administrators cannot enable tracking | no setting exists | review | Verified by review |
| Explicit contribution still possible | web plus `POST contributions/v1/videos/{id}/versions` | M1-05, `M4ContributionMatchTests` | Verified by test |
| **Single and batch results** | | | |
| hashLookup/batchLookup, maxBatchSize 100; 1–100 items within 64 KiB; IDs 0–99 unique; duplicate IDs give 400; repeated hash allowed | `SourceRequests.ParseBatch`, `HashLookupCapability` | M1-06, M4-05; `M4SourceApiTests.Lookups_distinguish…`, `CatalogRulesTests` | Verified by test |
| Outcome table: 200/match, 404/missing (unknown, blocked, reserved), 503/retry, client error/error | `LookupService`, `FindAsync` | M4-05; `M4SourceApiTests`, `M4SourceFailureTests`, `M1PrivacyFailureTests` | Verified by test |
| 2 MiB single and 8 MiB batch; reserve status room; overflow becomes `retry`; failure never a miss | `BatchBudget` (Core), `SourceServices.cs` | M4-05/M4-12; `M4BatchBudgetTests` | Verified by test |
| **Large batch limitation** | | | |
| Keep 100; client splitting is client work; document the limitation; test 100 near-2 MiB matches | `docs/api/metadata-source.md` §Large batches, `integration-guide.md` §Client limitations | M4-12; `M4BatchBudgetTests`, `M4ClientBatchTests` | Client dependency (server side Verified by test) |
| **Live browsing and search** | | | |
| catalog/search for 7 collections; limit 1–100; query 1–200 chars | `LiveCatalogCapability`, `SourceRequests.ParseQuery` | M4-06; `CatalogRulesTests` (limit 0/101, query 201) | Verified by test |
| Exact record ID search | `CatalogQueries.SearchAsync` | M4-06 (exact ID in all 7) | Verified by test |
| Catalog order: release date asc, undated last, title, ID; others by name and ID | `SourceCatalogService.BrowseAsync` SQL | M4-06 (Signal before Relay; people p2,p1) | Verified by test |
| Search ranked by relevance, ID tie-break | `CatalogQueries.SearchAsync` | only through web search `M5SearchTests` | Built, no dedicated test (source path) |
| 2 MiB page, short page with nextCursor, bound cursor, reject mismatch, no cursor on last page | `SourceCatalogService`, `SourceCursor` | M4-06/M4-07; `M4SourceApiTests`, `M4BatchBudgetTests` | Verified by test |
| **Release dates** | | | |
| filters `publishedOn`; inclusive from/to; equal dates = one day; filter before paging; undated excluded; 400 on bad input | `SourceRequests.ParseFilterDate`, BrowseAsync SQL | M4-06 `M4SourceApiTests` (lines 298–330), `CatalogRulesTests` | Verified by test |
| **Published artwork** | | | |
| Opaque ID per approved use; ID changes when the optimized image changes | `image_uses` (22-char ID per upload); 0023 PD6 | M3-15 `M3ImageUseTests` | Partly built (a reused published image shares the use ID across records, see [the gaps list](#requirements-not-built-or-partly-built)) |
| WebP or 404; recheck use, publication, and setting on every request; draft, archive, old revision give no access | `SourceArtworkService.AuthorizeAsync` | M4-04 (replaced and archived give 404, reactivation restores) | Verified by test |
| **Validation before commit** | | | |
| Every record fits a page, every match fits a lookup; shared-record changes check affected videos; offending record named | `PublicationService.CheckSourceSizesAsync/CheckVideoSizesAsync`, `BatchBudget.DocumentLimit` | M4-07 `M4SourceApiTests.A_video_document_follows…` (422 `document_too_large` with recordId) | Verified by test |
| Validate against pacanido's schema; each artwork file ≤16 MiB; identify offending image | none (relies on construction) | none | Partly built |
| **Versions in documents** | | | |
| Catalog carries all versions with IDs; lookup carries only the matched hash and label, no version ID; no size, resolution, or duration | `SourceDocuments.CatalogVideo/MatchOf` | M4-07 (line 393, 402) | Verified by test |
| Search finds by alternative name and returns primary; aliases omitted from responses | `IndexRows.Names` + `SearchAsync`; aliases not in sidecar | omission: M4-07; alias search via source: none (web `M5SearchTests` only) | Built, no dedicated test (alias search through v1/search) |
| Videos without a version: empty `versions`; first version keeps the ID; lookup needs a version | `CompleteVideo`, `FindAsync` | M1-04, M1-05, M4-06 | Verified by test |
| **Weekly recheck** | | | |
| Connection guide recommends weekly and explains the delay | `docs/api/metadata-source.md:155-157`, `integration-guide.md:111`, `ConnectPacanidoGuide.tsx:64-70`, `ApiAccessPage.tsx` step 4 | M6-09 review; `m4-api-access.spec.ts:460` | Verified by test / review |
| **Conformance** | | | |
| Nightly pinned conformance suite; omit empty optional fields | `.github/workflows/nightly.yml` (`conformance`), `SourceDocuments` | M4-04 `PacanidoConformanceTests`; `WorkflowScheduleTests` | Verified by test (nightly on GitHub still Pending) |
| End-to-end with a real pacanido; ordering with and without filter | client suite | M4-11 `M4ClientProfileTests`; M4-06 | Verified by test / Client dependency |
| Standalone live results (owner, parent) | server returns `ownerPersonId`, `parentId`, exact-ID lookup | M4-11 (502 in rc.29 recorded) | Client dependency |

### Keeping imported metadata current

Vision: [Keeping imported metadata current](../../Vision.md#keeping-imported-metadata-current)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Latest published data on demand, pending edits private, stable IDs; never schedules scans or asks for inventory | `LookupService`, `SourceCatalogService`; no scan or inventory endpoint | M4-13 `M4ClientRefreshTests` (server data checked first), M1-03 | Verified by test (server); refresh, local protection, notices, merge recognition: Client dependency (recorded in M4 open points, 0023) |

### Profile compatibility across installations

Vision: [Profile compatibility across installations](../../Vision.md#profile-compatibility-across-installations)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Revision 3 works on a fresh install; publisherRevision kept in downloads; same revision in discovery and documents | `ProfileStore`, `DiscoveryService.ProfileRevisions`, `WithProfile` | M3-03 `M3ProfileTests`; M4-11 `M4ClientProfileTests` | Verified by test |

### Contribution API for external applications

Vision: [Contribution API for external applications](../../Vision.md#contribution-api-for-external-applications)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| **Contribution API** | | | |
| `contributions/v1/`, own discovery and contract; source independent; lookups never submit | `ContributionApiModule.cs`, `CapabilitiesService.cs` | M4-01 `M4ContributionDiscoveryTests`, M1-08 | Verified by test |
| 1.0.0-draft.1, discovery reports draft; incompatible changes announced; becomes 1.0.0 after a real client | `contribution-v1.openapi.json`, `contribution-v1.md#release-notes` | M4-01 `ContributionContractTests` | Verified by test; 1.0.0 = Client dependency |
| **Connect and check permissions** | | | |
| Effective permissions, profile and revision, actions, requirements, review policy, upload limits, capacity; role, key, and restrictions; acknowledgment error points to the web app | `CapabilitiesService.cs` | M4-01/M2-05; `M4ContributionDiscoveryTests`, `M4ContributionAccountTests.A_full_restriction…` | Verified by test |
| **Member action table** | | | |
| Prepare (record, revision, lock, duplicates, archived via workflow) | `ContributionRecords.cs`, `/archived-records` | `M4ContributionOperationsTests` | Verified by test |
| Related records by temporary refs, mapped to permanent IDs | `ApiProposals.cs` | M4-08 `M4ContributionWorkflowTests` | Verified by test |
| Attach artwork, preview optimized result, private, retention | `/images` routes, `ImageDelivery.AuthorizeOwnWorkAsync` | `M4ContributionOperationsTests`, `M4ContributionAccountTests` | Verified by test |
| Preview or submit; follow; correct or withdraw | module routes, `SubmissionFeed.cs` | M4-02, M4-08 | Verified by test |
| Contribute a match; repeated addition never confirms | `/versions`, `/confirmations`, `/reports` | `M4ContributionMatchTests` | Verified by test |
| **Limited disclosure** | | | |
| Only chosen data; unknown members rejected; omitted fields unchanged; explicit removals; client preserves unknown profile fields | `ApiProposals.CheckMembers`, patch semantics | M4-08 `An_edit_through_the_api_changes_only…`; M4-10 (unknown member 400) | Verified by test (client preservation: Client dependency) |
| **Safe retries** | | | |
| Operation ID; 24 h per member, action, and payload, also after key rotation; permissions rechecked; one effect when concurrent; reuse gives 409; each attempt counts; minimal receipt | `OperationReceipts.cs` (Window 24 h, digest only), `ContributionApiCleanup.cs` | M4-09 `M4ContributionRetryTests`; M4-03 `M4DailyLimitTests` | Verified by test |
| **Concurrent changes** | | | |
| Base revision; stale write cannot overwrite; conflicts by record and field; current revisions returned | `ContributionService`, merge rules | M4-09 `Stale_revisions_merge…`, `Outdated_catalog_edits…` | Verified by test |
| **Status updates** | | | |
| Paged changes, opaque token, comments and decisions, checkpoint, expired gives fresh list; counts against allowance; no webhook, feed, or bulk | `SubmissionFeed.cs` (7-day checkpoint, 0022 PD3) | M4-08, M4-03 | Verified by test; webhook, feed, bulk: none built |

### API errors, documentation, and compatibility

Vision: [API errors, documentation, and compatibility](../../Vision.md#api-errors-documentation-and-compatibility)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| 401/403/429/503 on both; 400/409/413/422; all validation failures together; no foreign private data | `ErrorResults`, `ApiJson`, `ServiceOutage` | M4-10 `M4ContributionFailureTests`, `M4ContributionOutageTests`, `M4SourceFailureTests`; M4-09 | Verified by test |
| OpenAPI 3.1, examples, guide shipped per release; permissions per action | `docs/api/*`, `x-metashare-permissions`; `/api-docs/` | `ContributionContractTests`, `ApiDocumentationTests`, `tests/ops/image.sh`, `caddy.sh` | Verified by test |
| Six required examples, placeholder credentials | `docs/api/examples/source/01,02,03`, `contribution/08,01,02` | `ApiDocumentationTests.The_integration_guide_names_every_required_example…`, `…Owned_documentation_holds_placeholder_keys…` | Verified by test |
| Versioning policy, draft exception, deprecations announced | `integration-guide.md#versions-and-deprecation` | M4-01/M6-09 review | Verified by review (0024 PD4: no minimum period) |
| Nightly coverage list | `nightly.yml` matrix | M4 record "Nightly coverage" table | Verified by test locally; nightly Pending |

### Identity and images

Vision: [Identity and images](../../Vision.md#identity-and-images)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| **Identity and images** | | | |
| Name and logo on sign-in and header; admin-only upload, replace, remove; works with artwork off; logo stored in DB and backed up | `ShareLogoAndModeration.cs` (`share_logo` bytea), `ShareLogo.tsx`, `SignInPage.tsx`, `AppShell.tsx` | M3-20 `M3StorageConnectionTests.Without_storage…` (contributor 403), `m3-20-without-storage.spec.ts`; M3-16; `M3ImageRestoreTests` | Verified by test |
| Member images only in object storage, none on disk | `ImageStore`, `ImageProcessor` (in memory), `ApiJson.ReadBytesAsync` | M3-20 `Uploads_are_processed_in_memory_and_never_written_to_disk` (web upload only) | Verified by test (web catalog upload); API, profile, logo paths: Built, no dedicated test |
| Disabled / Object storage policy table | `ArtworkSettings.cs`, `ArtworkCapability`, `PublishedArtwork` | M3-16, M3-20, M4-04 | Verified by test |
| **Storage connection** | | | |
| Env/secret-file config; never in DB, backup, web, logs; status and test; artwork only while verified; setup enables when verified | `ObjectStorageOptions.cs`, `ObjectStorageService.cs`, `SetupService.cs:131` | M3-20 (8 tests), `M1SetupTests`, `tests/ops/guide.sh:424` | Verified by test |
| Profile pictures whenever verified, independent of artwork | separate setting `profiles.pictures_enabled` (0017 PD1) | M3-20 | Partly built |
| **Provider** | | | |
| Basic S3 ops only; Bunny reference; guide documents setup and 2-region replication | `S3ObjectStorage.cs`, `docs/Deployment.md:200-225` | M6-10 `ReferenceProviderTests` (opt-in), `ObjectStorageClientTests` | Verified by test / review |
| **Private delivery** | | | |
| Private bucket, authorize then stream, no public links, redirects, or CDN; outage keeps records, clear upload error, dashboard | `ImageDelivery`, `StoredImageResult`, `StorageErrors`, `ObjectStorageHealth` | M3-20 `A_verified_connection…`, `Unreachable_storage…_dashboard` | Verified by test |
| **Uploads and previews** | | | |
| Multi-select | `ArtworkSection.tsx` DropZone `multiple` | `m3-images.spec.ts` chooseImages | Verified by test |
| Drop and paste from clipboard | DropZone `onDrop` / `onPaste` | none | Built, no dedicated test |
| Preview before submission | `useImageUploads` previewUrl, tiles | `images.test.tsx`, `m3-images.spec.ts` | Verified by test |
| Flag duplicates in the gallery | `useImageUploads.ts` digest map | none | Partly built |
| Reorder by drag and by arrow icons | `draggable` tiles; ArrowLeft/ArrowRight IconButtons | arrows: Vitest "chooses the cover, moves images…", `m3-images.spec.ts:177`; drag: none | Verified by test (arrows) / Built, no dedicated test (drag) |
| No manual crop, rotate, mirror, or color | none present | review | Verified by review |
| **20 images** | | | |
| Max 20 incl. cover; cover choice; full-gallery swap; thumbnails and old revisions don't count; not configurable | `CatalogLimits.MaxImagesPerVideo`, `RecordValidator` | M3-14 `M3ImageProcessingTests.A_video_holds_at_most_20…`, `m3-images.spec.ts` | Verified by test (web); Contribution API: Built, no dedicated test |
| One portrait, one logo; no artwork on categories, genres, tags; gallery in order + `primaryPreviewImageId`; logos stay in Metashare | `RecordFields.cs`, `SourceDocuments.CompleteVideo` | M4-07 (line 387–392, 402) | Verified by test |
| **Optimization** | | | |
| 20 MB input; orientation, then strip EXIF/GPS; WebP q85; not configurable; bounding boxes; no crop or upscale; 3840×2160 gives 2560×1440 + 400×225 | `ImageRules`, `ImageProcessor` | M3-14 `M3ImageProcessingTests`, `ImageProcessingTests` (Server) | Verified by test |
| **Originals and failures** | | | |
| Original discarded; reviewers see optimized; failure rejects and leaves published image | in-memory pipeline, two objects per file | M3-14 (two objects), `Oversized_uploads_and_files_that_are_not_images_are_refused`, e2e (draft kept) | Verified by test |
| DB holds IDs and associations, storage holds files; profile pictures same checks | `image_files/uses/references` | M3-14 (profile bounds) | Verified by test |
| Validate type, dimensions, size; logo public; authorize artwork and pictures; artwork off stops delivery at once | `ImageProcessor`, `ImageDelivery` | M3-14, M3-16, M3-20 | Verified by test |
| Bulk purge needs a separate decision, logo untouched | none built (correct) | review | Verified by review |
| **Turning off artwork** | | | |
| Preview of requirements and open image changes; requirements resolved first; flag and cancel auto-approval; keep files; re-enable respects restrictions | `ArtworkSwitch`, `ArtworkSettingsChangeHandler` | M3-16 `M3ArtworkLifecycleTests.Switching_artwork_off_and_on…`, `M3ImageIntegrationTests`, Vitest "previews what turning artwork off affects…" | Verified by test |
| **Keep published image until live** | | | |
| Old image stays through review, rejection, withdrawal, failure; approval updates; previous kept while a revision references it; restoration rechecks visibility | document model + `image_references` revision holder, `ImageRestorationCheck` | approval and revision retention: `Retained_revisions_keep_replaced_images…`; restoration: M3-12 `M3ImageHistoryTests`; during review or after rejection: none | Built, no dedicated test (pending or rejected part) |
| **Dedupe once per share** | | | |
| Byte-identical stored once; separate association and status per use; reuse never bypasses review; references released; cleanup checks all holders | `ImageStore.StoreFileAsync`, triggers, `ImageCleanup.cs` | M3-15 `M3ImageUseTests`, M3-16, `M3ImageHistoryTests.Archive_retention…` | Verified by test (see the image use ID in [the gaps list](#requirements-not-built-or-partly-built)) |
| **Delayed deletion** | | | |
| 30 days after the last reference; new reference keeps the file; profile pictures removed at once (replace, remove, final deletion) | `ImageCleanupHandler.DeletionDelay`, `ProfilePictures.cs` | M3-16 `A_file_is_deleted_only_30_days…`, `Replaced_and_removed_profile_pictures…`, `Final_account_deletion…` | Verified by test |
| **Images after restore** | | | |
| Missing files listed, records readable; unknown files removed after the delay | `ImagesAfterRestore.cs`, `ImageInventory.cs`, `GET admin/images/missing` | M3-21 `M3ImageRestoreTests` (3), `m3-21-missing-images.spec.ts` | Verified by test |

### Releases and updates

Vision: [Releases and updates](../../Vision.md#releases-and-updates)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| SemVer with numbered RCs. Git tag has `v`. Image tag and `version` do not (938) | `scripts/ci/release-tags.mjs`, `release.yml` (`metashare version` check) | M6-05 `release-tags.test.mjs` (15 tests, 21 malformed tags) | Verified by test |
| Each release ships a GHCR image. Compose uses it by default. Local build from the tag is possible. The guide documents both, version selection and version check (940) | `deploy/compose.yaml` (`metashare-image-pin`), `Deployment.md` "Building the image locally from a tag", `Releases.md` | M6-06 review; M6-09 | Verified by review (never ran on GitHub) |
| Exact tags are kept. `latest` and `rc` never move backward. Each release's Compose file pins its exact version (942) | `release-tags.mjs`, `pin-compose.mjs`, `package-deploy.sh` | M6-05 `release-tags.test.mjs`, `pin-compose.test.mjs` | Verified by test |
| Only `linux/amd64` (944) | `release.yml` `--platform linux/amd64` | `WorkflowScheduleTests.A_release_publishes_the_amd64_image…` | Verified by test |
| Pushes, PRs, merges and releases run only build, format, analysis and unit tests (946) | `ci.yml` → `scripts/check.sh` | `WorkflowScheduleTests.Fast_checks_run_on_pushes…`, `No_other_workflow_runs_an_extended_suite` | Verified by test |
| A pushed tag starts a release. Only stable/rc tags publish. Fast checks first, then image, then GitHub Release with generated notes. RCs are pre-releases (948) | `release.yml` (`needs: [plan, fast-checks]`, `--generate-notes`, `--prerelease`) | `WorkflowScheduleTests.The_release_workflow_starts_only_on_stable_and_numbered_release_candidate_tags`, `A_release_publishes…` | Verified by test |
| Extended suites only in one scheduled nightly run, including load tests (950) | `nightly.yml` matrix `[integration, e2e, ops, upgrade, conformance, client, reference-provider]`. `load` is listed in `PLANNED_SUITES` in `scripts/extended-tests.sh` | `WorkflowScheduleTests.The_nightly_matrix_runs_every_available_and_opt_in_suite…`, `The_nightly_workflow_starts_only_on_its_schedule_or_by_hand` | Verified by test (load: Not built here) |
| Manual nightly run on request. An agent starts it only when asked. A manual run never touches the issue (952) | `nightly.yml` (`workflow_dispatch`, `if: … == 'schedule'`), `AGENTS.md:26` | M6-07 `nightly-issue.test.mjs`; `WorkflowScheduleTests.Only_scheduled_nightly_runs_may_change_the_failure_issue` | Verified by test |
| Every extended suite runs locally with Docker. HTTPS uses a local CA. Images use an S3 container. No VPS, domain, account or people needed (954) | `scripts/extended-tests.sh`, `tests/ops/*`, RustFS | README; ops/e2e runs in M3/M6 records | Verified by review |
| Optional Bunny check: put/read/list/replace/delete. Runs only with credentials (file or repo secret). Otherwise pending. Never blocks (956) | `extended-tests.sh reference-provider`, `nightly.yml` secrets step | M6-10 `ReferenceProviderTests.The_reference_provider_supports_the_basic_operations` | Verified by test (local) |
| At most one open nightly issue. First failure opens it, each later failure adds one comment, success closes it with commit and link, cancel leaves it open, a later failure opens a new one. No secrets in reports. Never blocks (958–960) | `scripts/ci/nightly-issue.mjs`, `nightly.yml` `failure-issue` | M6-07 `nightly-issue.test.mjs` (9 tests, secret poisoning) | Verified by test |
| No update check, notifications or auto-install. `version` reports locally. The operator updates through Compose (962) | no outbound HTTP except `S3ObjectStorage` (grep `github`/`HttpClient`) | M6-04 upgrade; `Releases.md` "What does not exist" | Verified by review |
| Pending migrations are applied at startup before readiness or requests. No separate command, no automatic backup (964) | `Data/DatabaseStartup.cs` (`StartingAsync`), `MigrationRunner.cs` | M6-04 upgrade (lock held → status 4, 502; backup dir unchanged); `SchemaAndMigrationTests.Concurrent_runners_apply_each_migration_once` | Verified by test |
| A failed migration stops startup with nonzero exit and logs the migration and cause without credentials. The app stays unavailable (966) | `Program.cs`, `MigrationRunner` | M6-04 upgrade (42P07 named, no secrets, 502); `MigrationPlannerTests` | Verified by test |
| No in-place downgrade. Rollback means deploy plus a compatible backup. The guide recommends create and verify first (968) | `MigrationPlanner.cs:82`, `Deployment.md` Updates/Rollback | M6-04 upgrade (downgrade refused, rollback block); `MigrationPlannerTests.A_migration_unknown_to_this_version_stops_startup` | Verified by test |
| Compose pins the PostgreSQL major version. A release that changes it says so in the notes. Backup, fresh volume, restore (970) | `deploy/compose.yaml` `postgres:18-alpine`; guide "Moving to a new PostgreSQL major version or a new server"; `docs/Releases.md` maintainer step 4 (added in this review, `ceab5eb`) | M6-04 `pgmajor`; review | Verified by review (the release-note statement is a maintainer step; the generated notes cannot know it) |

### Deadlines and recovery after downtime

Vision: [Deadlines and recovery after downtime](../../Vision.md#deadlines-and-recovery-after-downtime)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| Each deadline is stored when its event occurs. Duration changes affect future cases only. Manual review has no limit (974) | `Features/Scheduling/ScheduledActions.cs`, `Contributions/SubmissionTimers.cs` | M2-14 `M2CorrectionTests`, `M2SettingsTests` | Verified by test |
| Deadlines are kept unless an action cancels them: resubmission, or turning automatic approval off (974) | `SubmissionTimers.CancelAsync`; `ReviewSettingsChangeHandler` in `ReviewAccountHandlers.cs` | Resubmission: `M2CorrectionTests.Resubmission_cancels_the_timers…`. Switching off with a pending timer: no test found | Verified by test / Built, no dedicated test (switch-off part) |
| After downtime each event is processed once. Permissions, restrictions and revision are rechecked. Expiries apply before cleanup. Obsolete reminders are skipped, locks and claims released. 24 h + 48 h example (976) | `ScheduledActionRunner.cs` (`SKIP LOCKED`, `Obsolete`) | M2-15 `M2CorrectionTests.Recovery_after_both_deadlines_closes_once…`; M3-02 (claim released once); `M2DocumentTests` (recheck at due time); `M2RetentionTests`/`M2SuspensionTests` (expiry before cleanup); `M3RestoreDowntimeTests` | Verified by test |

### Operating a public share

Vision: [Operating a public share](../../Vision.md#operating-a-public-share)

| Requirement | Implementation | Case and test | Status |
|---|---|---|---|
| ASP.NET Core .NET 10, React, PostgreSQL. App and PostgreSQL are separate services. PostgreSQL has its own volume and only the private network. Images live in S3 (980) | `deploy/compose.yaml` (`backend: internal`, `pgdata`) | ops `check_postgres_private`, `check_published_ports`; M3-20 | Verified by test |
| Bundled Caddy is the default and the only service with public ports. Existing-proxy mode leaves 80/443 free. The guide documents both (982–985) | `compose.caddy.yaml`, `compose.proxy.yaml`, `Deployment.md` §4 | M6-01 ops `caddy`, `proxy`, `guide` (both modes) | Verified by test |
| Domain root only. Path prefix unsupported (987) | `MetashareOptions` site-root check | `OptionsAndThrottleTests.Rejects_public_urls_that_are_not_a_site_root` | Verified by test |
| Invitation links, redirects and API base URL use the public HTTPS address. The guide explains how to verify them (989) | `MetashareOptions.PublicUrl/ApiBaseUrl`; guide `verify-urls` | ops `guide` (`verify-urls`, both modes); `OptionsAndThrottleTests.Public_url_defines_the_api_base…` | Verified by test |
| Concurrency: one lock winner, all locks or none, no double publication by moderator and timer, one consistent match under concurrent hashes, using DB constraints and transactions (991) | `Contributions`, `Catalog/PublicationService.cs`, unique constraints | M2-10 `M2LockTests.Racing_proposals_over_overlapping_records…`; M2-13 `M2ReviewDecisionTests`; `ConcurrencyTests.Simultaneous_approvals_publish_exactly_once`, `Simultaneous_additions_of_one_hash_leave_exactly_one_association` | Verified by test |
| Design for 10,000 members. Validate capacity nightly with 100,000 videos, 100 active sessions, parallel batch lookups, sign-ins, searches, submissions and reviews. Record latency, errors, storage, concurrency, hardware. Report capacity separately (991) | `tests/Metashare.Extended.Tests/Load` (`M6LoadTests`, `CatalogGenerator`), `METASHARE_DATABASE_MAX_CONNECTIONS` (decision 0031) | M6-08 `M6LoadTests` in the `load` suite and the nightly matrix; report in [M6.md](M6.md#m6-08) | Verified by test (one development machine; 10,000 members not simulated; open observation on connections above the pool limit) |
| Protect first-admin setup. Invitations expire and are single-use (995) | `SetupModule.cs` (`SetupPerAddress`), `Features/Invitations` | M1-07 throttle test; M1-02 `Concurrent_redemption_of_one_invitation_registers_one_account`; M2-01 (7-day expiry) | Verified by test |
| Bundled blocklist with no external call. Long passphrases and password managers work. Salted adaptive hash (996) | `Core/Accounts/PasswordPolicy.cs` + embedded `common-passwords.txt`; `Members/MemberPasswords.cs` (PBKDF2-SHA512) | `AccountRulesTests.Rejects_weak_passwords`, `Accepts_long_unusual_passwords`, `Embedded_blocklist_is_loaded`; `MemberPasswordsTests.Hashes_use_pbkdf2_sha512_with_at_least_210000_iterations_and_a_salt` | Verified by test ("no outbound request" asserted only by in-memory design; an offline ops test is on the other branch) |
| The server enforces the 2FA policy (996) | `Features/Account/TwoFactorService.cs`, `Access/MemberAccessGate.cs` | M2-02 `M2TwoFactorTests` | Verified by test |
| Throttle sign-in (997) | `Access/AttemptThrottle.cs` (per account, address, username), `Sessions/SessionService.cs` | `SessionTests.Sign_in_is_throttled_after_repeated_failures`; `MembershipHardeningTests.Parallel_wrong_passwords…`, `Guesses_against_one_username…` | Verified by test |
| Limit registration (997) | `AttemptThrottle.RegistrationPerAddress/PerInvitation`, `Invitations/RegistrationService.cs` | `MembershipHardeningTests.One_invitation_cannot_probe_usernames…` (per invitation). Per address untested | Verified by test (per invitation) / Built, no dedicated test (per address) |
| Enforce the daily API limit (997) | `Features/ApiAllowance` | M4-03 `M4DailyLimitTests` | Verified by test |
| Protect browser sessions against forgery (997) | `Access/SurfaceFilters.cs` (`X-Metashare-CSRF`), `SessionCookies.cs` (`SameSite=Lax`, `__Host-`) | `SessionTests.Unsafe_web_requests_need_the_forgery_token`, `Session_cookie_is_host_only_http_only_and_secure` | Verified by test |
| Enforce permissions on the server (997) | `Access/MemberAccessGate.cs`, per-feature checks | M1-06, M4-02, M3-15 `M3ContentRestrictionSweepTests`, M3-19 etc. No sweep over all routes yet (M6-03 pending) | Verified by test (per feature; full route sweep on another branch) |
| Client address only from the configured proxy. Other forwarded headers ignored. Guide explains both modes. Bundled Caddy writes no access log (998) | `Hosting/MetashareHost.cs` (`KnownProxies` cleared, `ForwardLimit=1`), `METASHARE_TRUSTED_PROXIES` in both compose files, `deploy/Caddyfile` (no `log`) | ops `caddy.sh` (forged XFF → 31st attempt 429; "Caddy writes no access log by default"), `proxy.sh` (untrusted and trusted sender); `OptionsAndThrottleTests.Parses_trusted_proxies_and_networks` | Verified by test |
| Throttle unusually rapid web writes, lookups and uploads per member, separate from the daily allowance. A throttled lookup is a temporary failure, never an unknown hash (999) | `Features/Access/MemberActionThrottle.cs` (decision 0031) | M6-03 `M6SecurityTests.Rapid_web_writes_are_throttled_per_member…`, `Rapid_uploads_are_throttled_per_member…`, `A_throttled_web_lookup_is_a_temporary_failure_never_an_unknown_hash…` | Verified by test (merged from the security and load strand) |
| Only verifiers are stored for API keys, recovery codes and backup codes (1000) | `Features/ApiKeys`, `Account/AccountCodeStore.cs` | M1-08 `M1CredentialPrivacyTests.Passwords_recovery_codes_tokens_sessions_and_api_keys_leave_no_trace…` | Verified by test |
| Throttle recovery attempts (1000) | `Account/PasswordRecoveryService.cs` (RecoveryPerAddress/PerUsername, EmailRequestsPer…), `TwoFactorService` codes | `M6SecurityTests.Password_recovery_attempts_are_throttled_per_address_and_per_username`; 2FA codes: `AccountSecurityTests.A_member_disables_2FA_only_where_the_policy_allows_and_wrong_codes_are_throttled`. Email request limits: no test | Verified by test (email request limits: Built, no dedicated test) |
| A used code is invalidated atomically (1000) | `AccountCodeStore` | M2-03 `M2RecoveryTests.Personal_recovery_codes_work_once_even_concurrently…` | Verified by test |
| Secrets stay out of URLs and logs (1000) | `RequestLogging.cs` (route template only), invitation token in `#` fragment | M1-08 privacy tests; ops `guide` (link printed without token) | Verified by test |
| Disabling an account ends its sessions and blocks its keys (1000) | `Features/Members` suspension | M2-06 `M2SuspensionTests` | Verified by test |
| 30-day session expiry (from M6-03) | `SessionService.IdleTimeout = 30 days`, persistent cookie `Expires` | `SessionTests.Sessions_slide_with_activity_and_expire_after_30_idle_days`; e2e `session-expiry.spec.ts` | Verified by test (a browser-restart spec exists only on the other branch) |

