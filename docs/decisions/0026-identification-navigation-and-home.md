# 0026 Identification in the browser, navigation, and Home

**Status** — Accepted, with proposed product decisions at the end. The maintainer accepted the open items for 0.1.0-rc.1 on 2026-12-17, see [0033](0033-maintainer-decisions-for-the-first-release-candidate.md). Items #6, #7, #8, #9, #11, #12, and #13 are built in M7 on 2026-12-17, with the icons and the Add entry chosen in [0034](0034-maintainer-decisions-for-m7.md) #4 and #5. Item #10 needs no change.

**Date** — 2026-12-15

## Context

The vision asks members to [identify a video](../../Vision.md#identifying-and-contributing) from a local file. The browser calculates the OSHash. The file and its path stay on the device. The page explains a file that is too small, an unreadable file, and a network failure, and never shows a failure as "no match". The vision also asks for [navigation per role](../../Vision.md#device-priorities-and-visual-design) and a Home that puts personal tasks and requested corrections before statistics. It asks for guided contribution paths: a video without a file, a missing linked record from the editor, and a return from reviewer feedback without lost work. Tablets get browsing and small corrections. Phones get reading, notifications, and submission status.

Before this work, navigation per role, the signed-out landing page with its public sections, and the join page already existed. Identify a video was a planned placeholder. The web app had no lookup endpoint and could not calculate an OSHash. Home did not show requested corrections. The author's list of submissions did not carry the reviewer's reason, and the editor could not read a version's OSHash from a file.

## Decision

### The OSHash is calculated in the browser

`web/src/lib/oshash.ts` reads two slices of the chosen `File`: the first 64 KiB and the last 64 KiB. It never reads the rest. It adds the file size and the little-endian 64-bit words of both blocks modulo 2^64. The result is written as 16 lowercase hexadecimal digits. This is the same rule as `HashRules` in Core.

- A file under 131,072 bytes is refused locally as `too_small`, without a request to the share.
- A read failure (`NotReadableError`, a file that changed or vanished) becomes `unreadable`. Cancelling raises an `AbortError`.
- Width, height, and duration come from a `<video>` element with an object URL, when the browser can decode the container. A 4 second timeout covers files it cannot decode. The object URL is revoked afterwards. These details stay in the page and are sent only with the member's consent (below).
- The vitest vectors and the Core theory `The_reference_computation_matches_the_browser_vectors` use the same five vectors. They include the 131,072-byte boundary, so the browser and the server cannot drift apart. The vectors were checked with an independent Python implementation.

### The web lookup: `POST /api/web/identify`

- The request body is exactly `{"oshash": "<16 lowercase hex digits>"}`, read by the strict 64 KiB JSON reader of the Metadata Source API. Any other shape, including an extra `path` property, gets `400 invalid_oshash` with a fixed text that never repeats the value.
- The method is POST so that the hash stays out of URLs, browser history, proxy logs, and request logs. The page keeps the hash only in component state. It never writes the hash to the address bar, the history state, or the stored search history.
- The endpoint requires a session with `BrowseCatalog`, so every member role can use it. Signed-out requests get 401.
- The answer is `{"outcome":"match","videoId":…,"versionId":…}` or `{"outcome":"no_match"}`. Only a live, unblocked association of a published version of a published video matches. Blocked hashes, archived videos, and withheld records (decision 0021) answer exactly like an unknown hash.
- The query runs inside `LookupBoundary.RunAsync`, like the Metadata Source API. A database failure or timeout becomes `503 temporarily_unavailable` with `Retry-After: 5`, and exception messages are dropped. Nothing about the lookup is stored. The integration test inspects logs, exception traces, metrics, cache keys, every table, and the responses for an unknown hash and a private path.
- `IdentifyService` is the shared service behind the route. The route is a read that uses POST, so it is registered in the restriction sweep test `M3ContentRestrictionSweepTests`, as decision 0021 requires.

### The Identify page

The page is a small state machine: start, unusable file, reading, looking up, lookup failed, match, and no match.

- **Start.** It leads with "Choose a video file" and a drop zone, with the reassurance "Your file stays on this device. Only its fingerprint is sent." A collapsed "Paste an OSHash" section checks a pasted value, and validates it locally first.
- **Lookup failed.** The page shows "The check did not finish" with Try again. Try again sends the kept hash again without reading the file again. "Choose another file" starts over. A failure never shows "No published match".
- **Match.** The page shows the title, the version, and a comparison of the local file with the version. A member can confirm the match, report an incorrect match, or open the video. The confirmation dialog can prefill the local details. Nothing is sent until the member gives consent in that dialog.
- **No match.** The page offers a title search. A Contributor can add the file to an existing video found by title, or propose a new video with the file. Only the OSHash, the size, and the details the member chose to include are sent. A Reader sees the title search only.

### Handing a file to Add → Video stays in memory

"Propose a new video with this file" stores the version (OSHash, size, and the details the member chose to include) in a module variable (`identifyHandoff.ts`). It then navigates to `/add/video`. The editor takes it once and clears it. It shows "Your file is included" and creates the video with that file version. The URL, the history state, `sessionStorage`, and drafts never see it before the member saves. A reload loses the handoff (proposed decision 4).

The OSHash hint of the header search and of Browse's list search hands the typed hash to Identify a video the same way (`handOffHash`). Identify takes it once, checks it at once, and clears it; the header search field is emptied. The URL, the router's history state, and browser storage never see it.

### The editor reads a version's OSHash from a file

`LocalFileHash` adds "Read from a file" (with a drop area) to the Add version dialog and to each version row of the record editor. It fills the OSHash, size, and the decoded details through the same `computeOshash`. The member can still type or correct each value.

### Home: corrections, then tasks, then the catalog, then statistics

- **Changes requested.** This region comes first. It lists each submission awaiting the author's corrections with the reviewer's reason, the deadline (relative and exact), "Continue editing" to the revision page, and a link to the feedback. `SubmissionItem` gains `changesRequestedReason`. It is set only while the submission is pending and awaiting corrections, so the list needs no extra request. The Contribution API maps its own summary and is unchanged.
- **Your tasks.** Then come drafts to finish, the member's own submissions awaiting review, and the reviewer queue count. A submission awaiting the author's corrections is no longer counted as "awaiting review", because it already appears above and waits for the member, not for a reviewer.
- **Catalog.** Then come the empty-share welcome with a first action per role, or Recently added.
- **Statistics.** `CommunityStatistics.tsx` is the mount point for community statistics. It shows only the totals for now, and is hidden on an empty catalog. The dashboards and statistics strand replaces its body. It takes no props, so that replacement touches one file.
- **My contributions.** The page opens on Changes requested when there are any. Otherwise it opens on drafts. Every tab change writes `?tab=` so a reload keeps the tab.

### Navigation

The existing role-based navigation stays. Identify a video moved from the planned placeholder to a real route, and `PLANNED_ROUTES` is now empty. Every role, from Reader up, has Home, Browse, Identify a video, and Help. Contributors add My contributions and the Add action. Moderators get a separate Review group, and Administrators get a separate Administration group. Below 940 px the navigation folds into the menu button. Below 690 px the header search gets its own row.

### The editor keeps the member's place after proposing a linked record

The link search moves focus to its own input before it opens the propose dialog. The "Propose a new …" button disappears with the search text. Without this change, the dialog's focus return would fall back to the page body, and the member would lose their place.

### Testing approach

- The browser specs generate synthetic media files with random bytes and a text marker in a temporary folder, and remove them afterwards. They record every request of the page and assert that no URL or body contains the file name, the folder, or the marker, and that the hash appears only in request bodies.
- Chromium cannot be made to fail a file read on demand. The unreadable case uses an init script that makes `Blob.prototype.slice` reject with `NotReadableError` for one file name. The same script counts reads, which proves that Try again does not read the file again.
- The network failure uses `route.abort("internetdisconnected")` on the identify request only.
- The device spec saves a screenshot of every screen at 820 px and 390 px. It fails when anything scrolls sideways, and names the widest elements.

## Proposed product decisions

1. **Web identification does not count toward the daily API allowance.** Example: a Reader checks 30 files on Identify a video. The Reader's API access page still shows the same usage, and API statistics do not include these checks. *Assumption:* the vision counts API requests made with keys, and web sessions never count (decision 0024). *Recommendation:* keep. A separate web rate limit can follow if abuse appears.
   *Settled by [0031](0031-security-verification-and-load-suite.md#per-member-limits-for-rapid-web-actions):* web identification still does not count toward the daily API allowance. Rapid web lookups now meet the separate per-member web limit of 30 a minute and 600 an hour (`lookup_throttled`).
2. **"Help improve the catalog" links on Home wait for built-in Browse views.** Example: Home would link "Videos without a file version" to a Browse view. Browse has no such filters or built-in views yet, because the search and browse strand owns them. *Assumption:* Home already leads with corrections and tasks, which are the most common actions. *Recommendation:* add the links once the built-in views exist, between Your tasks and Recently added.
   *Settled in the M5 audit (`4a9847d`):* the built-in Browse views exist, so Home links them under **Help improve the catalog**. The section sits after requested corrections, Your tasks, onboarding, and the announcement, and before Recently added. Every member sees "Videos without an OSHash" (the hashes and shared records closure renamed it from "Videos awaiting a first file version" so Home and Browse use the vision's label for `versions=without`). Contributors also see incomplete videos and videos without a studio. With artwork on, they also see the views without a cover or portrait. `home.test.tsx` checks the order, that the artwork views are absent while artwork is off, and that Contributors get both artwork views with their addresses while it is on. `M5ListViewTests.Artwork_filters_and_the_built_in_views_count_only_images_members_can_see` runs both views against the server.
3. **Readers get no add-file actions after a missed lookup.** Example: a Reader's file has no match. The page offers a title search, but neither "Add my file here" nor "Propose a new video". *Assumption:* adding a version is a contribution and needs the Contributor role. Confirming an existing match stays open to Readers. *Recommendation:* keep. Readers who want to contribute ask an Administrator for the role.
4. **The handoff to Add → Video does not survive a reload.** Example: a Contributor chooses "Propose a new video with this file", then reloads the editor. The file version is gone, and the Contributor reads the file again with "Read from a file". *Assumption:* keeping the hash out of storage is worth a lost step in a rare case. *Recommendation:* keep.
5. **Pasting an OSHash is offered but collapsed.** Example: a member who has the OSHash from another tool opens "Paste an OSHash" and checks it without a file. *Assumption:* the vision names files first, but some members already have hashes from their media tools. *Recommendation:* keep it collapsed so the file chooser stays the main action.

The [M5-05 review](../verification/M5.md#observations-that-need-a-product-decision) of the first-time tasks at 1360 px raised the following points. The behaviour stays as described until a maintainer decides.

6. **"Your tasks" lists a Contributor's own submissions that wait for review.** Example: a Contributor with two pending submissions sees "2 submissions awaiting review" with an hourglass under **Your tasks**, although nothing is theirs to do. *Assumption:* the Vision's personal work on Home separates drafts from submissions awaiting review, so Home shows both, and a count reminds the member where to follow them. *Recommendation:* label the line "Waiting for review" and place it after the tasks the member can act on. Leave it out of the task count.
7. **"Add my file here" publishes the version at once, with no hint before the click.** Example: a Contributor's file has no match. The Contributor searches "Saltwater Road" and chooses **Add my file to Saltwater Road**. The version is published, and only the result says "The next lookup of this file finds the video." *Assumption:* the Vision lets a standalone version skip review, and the result explains what happened. *Recommendation:* add one line under the title search: "Adding your file publishes it as a new version right away."
8. **"Exact match" beside each version reads like the member's own check.** Example: a Reader opens a record page and sees "Exact match" beside the 1080p version without having checked a file. It is the version's confidence level. *Assumption:* the label comes from the confidence values the Contribution API uses. *Recommendation:* label it "Confidence: exact" on record pages, and keep "Exact match" for Identify results.
9. **Some icons look alike at 16 px.** Example: Browse (grid) and Overview (dashboard grid) look alike, and so do Catalog (file with sliders) and Community documents (file with text). The dashboard's Lookups card uses the flag that marks reports. *Assumption:* the labels beside the icons carry the meaning. *Recommendation:* choose more distinct icons in a design pass. Behaviour does not change.
10. **The defaults for sharing file details differ by design.** Example: adding a version prefills the file size, resolution, and duration read from the file. Confirming a match shares nothing unless the member turns on sharing. *Assumption:* the Vision requires an explicit choice before a confirmation shares file details. A new version needs those details to be useful. *Recommendation:* no change. The help text beside each control explains the default.
11. **"Propose a new person" shows every person field.** Example: at a window height of 900 px, **Add to proposal** sits below the fold of the dialog, under fields most members leave empty. *Assumption:* showing every field lets a member complete the record in one place. *Recommendation:* show only the name, with the other fields under a collapsed **More details**.
12. **"Reactivate an archived record" sits in the In this proposal panel of every edit.** Example: a Contributor fixing one credit sees the reactivation form beside the edit. *Assumption:* reactivation belongs to proposals, and the panel holds the proposal's records. *Recommendation:* move it to **Add**, or behind a less prominent link in the panel.
13. **"You already confirmed this match" appears right after the first confirmation.** Example: a Reader confirms a match on Identify a video, and the page at once says "You already confirmed this match". *Assumption:* the page shows the stored state, which is the same after the first confirmation and on a later visit. *Recommendation:* say "You confirmed this match" when the confirmation happened during this visit.
