# Acceptance criteria

Use these cases with the [product vision](../Vision.md) and [implementation plan](Implementation-Plan.md). The IDs are stable references for tests, reviews, and progress reports. Each case describes an observable outcome. All cases start unverified.

| Method | When to collect evidence |
|---|---|
| Fast | Build, formatting, static analysis, and isolated unit tests during development and in fast CI |
| Nightly | The one scheduled run for PostgreSQL, API conformance, Docker build tests, browser and end-to-end flows, installation, migration, backup, restore, and load tests |
| Review | Inspect documentation, design, or workflow configuration. Record the observed result and any limitation |
| Client | Record the pacanido version and the observed behavior during nightly interoperability tests. Separate a client limitation from the Metashare result |

Implement fast tests for individual rules even when the complete scenario needs a nightly test. For a state change, check the affected record, visible API result, permissions, locks, claims, scheduled actions, and notices where applicable. Use synthetic users, a controllable clock, and disposable data. Keep evidence free of secrets, private payloads, and lookup hashes.

Record each result in the [progress table](Implementation-Plan.md#progress) or link a test report from it. Include the case ID, tested revision, test name or review evidence, outcome, and remaining work. Distinguish passed, failed, pending nightly, and blocked by an external dependency. Nightly outcomes never gate merges or releases.

## M1 First community workflow

Run M1-01 through M1-06 in order using a fresh share. Use separate sessions for the Administrator, Contributor, and Reader. Use a disposable Read key and a known OSHash from the [pinned fixture](Implementation-Plan.md#pacanido-compatibility). Create catalog data through normal member actions.

| ID | Exercise and expected outcome | Method |
|---|---|---|
| M1-01 | Complete setup on an empty database. One Administrator exists, Standard is active, registration is invitation only, email is optional, SMTP is unnecessary, local artwork is enabled, and the catalog is empty. Restart and replay setup. No account or setting changes. | Nightly |
| M1-02 | Invite a Contributor and a Reader. Each redeems the assigned role once. The Reader creates a named Read key, sees its secret once, and can call discovery. Anonymous discovery fails. | Nightly |
| M1-03 | Save a title-only video draft. Only its author can see it. Preview and submit it. The Administrator sees one review item. Neither stage appears in the Reader's catalog, search, or source API. | Nightly |
| M1-04 | Approve the proposal once. Browse and search return the same published video ID and an empty `versions` array. The author sees approval. The test file still has no match. | Nightly |
| M1-05 | Add the first valid OSHash separately as the Contributor. It is published immediately under the original video ID. The Reader gets one matching version with `exact` confidence at the default threshold. A repeat creates neither a second version nor a confirmation. | Nightly |
| M1-06 | Query a batch containing the known file twice under different IDs and an unknown file. Each ID has one result, two matches and one miss. A single lookup for the miss returns 404. The Read key cannot write. Revoke it and verify that the next request fails. | Nightly |
| M1-07 | Repeat initialization separately through the guided and unattended paths with equivalent inputs. Invalid codes fail. Two competing valid attempts produce one configured share, invalidate the setup code, and leave the same defaults in effect. | Nightly |
| M1-08 | Inspect logs, error traces, metrics, and caches after successful, unknown, and malformed lookups. No private file data, credential, or unknown lookup hash survives. Only the agreed usage counters and aggregates change. | Nightly |

## M2 Membership and review

Use the [membership](../Vision.md#membership-and-permissions), [review](../Vision.md#contributing-and-reviewing), and [deadline](../Vision.md#deadlines-and-recovery-after-downtime) rules. Add another Contributor and two eligible reviewers for competing actions.

| ID | Exercise and expected outcome | Method |
|---|---|---|
| M2-01 | Check both registration modes, all three email policies, and invitation role restrictions. Open registration defaults to Reader. An invitation expires after seven days by default. A revoked, expired, mismatched, or already redeemed invitation cannot register an account. Required verification needs working delivery. | Nightly |
| M2-02 | Exercise the four 2FA policies across all five roles. A newly covered account must enroll before ordinary web or API use, including existing sessions. A password reset preserves 2FA. A 2FA backup code cannot reset a password. | Nightly |
| M2-03 | Recover via verified email, a personal code, and an administrator-issued temporary code after identity verification. Reuse fails, including concurrent redemption. Unverified identity prevents assisted recovery. A separate 2FA reset is logged without secrets. | Nightly |
| M2-04 | Race two Administrators attempting to disable each other. At least one remains active. Deleting, suspending, or demoting the last active Administrator fails. A sole Administrator can review another member's proposal and cannot approve their own queued work. | Nightly |
| M2-05 | Publish two document revisions with different acknowledgment requirements. The strictest pending restriction wins. Read-only preserves source reads. Full restriction blocks both APIs. Writes and automatic approvals stay blocked until acknowledgment. Recheck eligibility on return. | Nightly |
| M2-06 | Suspend an author. Sessions and keys stop working immediately. Default closure releases locks. The alternative retains manual review and correction deadlines. Demotion to Reader closes open catalog work and preserves hash reports. Promotion never publishes queued work. | Nightly |
| M2-07 | Request deletion with the default 14-day grace period and with zero days. Cancellation within the grace period restores eligible access without reviving keys or submissions. Final deletion removes personal data, notifications, and private messages. Published work and anonymous hash confirmations survive. | Nightly |
| M2-08 | After five seconds without a change, autosave preserves an incomplete draft. Unchanged saves do not extend expiry. Starting an overlapping draft offers resume or confirmed discard. Concurrent saves combine independent changes and pause on unresolved conflicts. | Nightly |
| M2-09 | Compare independent field edits, identical edits, deletion versus modification, conflicting cover choices, reordered lists, and an expired base revision. Preserve independent work. Require explicit resolution whenever comparison is unsafe. | Fast |
| M2-10 | Race two proposals touching an overlapping set of records. The winner acquires all required locks and claims. The loser acquires none. Merely referencing a record leaves it editable. Withdrawal, closure, rejection, and approval release all applicable locks. | Nightly |
| M2-11 | Submit a new video, linked records, and artwork. An invalid part stops the entire proposal. Reviewers cannot edit or approve a subset. Renaming or adding aliases repeats duplicate checks. Inaccessible matches expose only the conflict and next step. Accessible matches require explanations. | Nightly |
| M2-12 | Exercise trusted direct publication on and off, duplicate policy, optional timed approval, manual intervention, requested corrections, and promotion. Mandatory human review always wins. The web preview requires fresh confirmation after edits. API preview is optional. | Fast |
| M2-13 | Race two reviewers and a due approval against one revision. Only the first valid action takes effect. Stale decisions fail. Viewing or commenting leaves the timer intact. **Require Manual Review** cancels it across revisions. | Nightly |
| M2-14 | Request changes with a reason. At 24 hours remind once and at 48 hours close and unlock by default. Saving leaves the deadline intact. Resubmission cancels the timers and requires manual review. New intervals affect future cases. Manual review itself has no timeout. | Nightly |
| M2-15 | Resume service after both correction deadlines. Send only the closure notice, release pending claims once, and leave already resolved work untouched. Repeating recovery creates no duplicate events. | Nightly |
| M2-16 | Check 30-day draft and unsuccessful submission retention with the seven-day deletion reminder. Reuse after rejection or closure requires a new manual decision. Open reviews and requested corrections survive routine cleanup. | Nightly |

## M3 Catalog lifecycle and recovery

Check [catalog rules](../Vision.md#one-catalog-one-profile), [archival](../Vision.md#catalog-archival-and-reactivation), [content reports](../Vision.md#community-content-reports), [artwork](../Vision.md#identity-and-images), and [recovery](../Vision.md#command-line-setup-and-recovery).

| ID | Exercise and expected outcome | Method |
|---|---|---|
| M3-01 | Create all seven types with their default minimum data. Check field types, slot counts, name uniqueness by type and parent, two category levels, one video source, and both ordered credit roles. Reject cycles, duplicate roles, and more than 300 direct associations plus credits. | Fast |
| M3-02 | Distinguish external IDs by source, type, case, and leading zeros. Concurrent proposals cannot claim the same unique ID. Archival retains the claim. An unsuccessful proposal releases it. A newly required studio leaves older incomplete videos editable and prevents clearing an existing last studio. | Nightly |
| M3-03 | Customize Standard using the graphical editor. Preview and save privately, then publish. The custom ID stays stable. Definition revisions start at 1 and advance only on publication of changed definitions. The JSON export contains the publisher revision and excludes share requirements. Metashare offers no profile import. | Nightly |
| M3-04 | Try conflicting profile edits, code reinterpretation, a changed external system, and an incompatible profile switch. Reject each atomically. Deprecated codes survive unrelated edits. Dependent published or archived records and open proposals block a switch. Private drafts retain context for correction. | Nightly |
| M3-05 | Test valid and malformed OSHashes, leading zeros, files below 131,072 bytes, optional technical fields, and the boundary of 100 versions. Block the 101st addition and an oversized merge. Confirming an existing match remains possible. | Fast |
| M3-06 | At threshold two, an ordinary match starts probable and becomes exact after two independent confirmations. The supplier cannot confirm it. One member using two keys counts once. Trusted matches use the original submitter's role. Only consented, previously empty technical fields can be filled. | Nightly |
| M3-07 | Add a version while metadata is locked. Later publication keeps it and its confirmations. A matching pending association reuses it. A different target blocks the whole proposal. Several reports on one association produce one decision. Test dismissal, removal, reassignment, blocking, and lifting a block. | Nightly |
| M3-08 | A video without its first version remains visible. Losing the last valid association requires manual review and archival in the same transaction. An approved same-operation replacement keeps the video visible. The preview reflects the final consequence. | Nightly |
| M3-09 | Archive a video manually with a reason. Other open edits close and unlock. Its hashes remain reserved and invisible to lookups. Reactivation preserves unchanged confirmations. An approved reassignment resets them and a later reactivation cannot reclaim the hash. | Nightly |
| M3-10 | A published incoming link blocks archival. A studio with only archived videos can be archived while its owner remains published. Reactivate it together with a new video and an edit. One manual decision covers all changes. Unresolved archived links block publication. Automatic last-version archival requires a new valid hash for reactivation. | Nightly |
| M3-11 | Check unlimited archive retention at zero and a positive deadline. Open reactivation, archived correction, and applicable reassignment requests defer deletion without resetting the date. Cleanup frees only still-reserved hashes, preserves blocks, and respects remaining image references. | Nightly |
| M3-12 | Retain the latest revision regardless of age and expire older revisions after 30 days from publication. Remove detailed comparisons and completed feedback. Restore a previous title after adding another version. Both versions, confirmations, blocks, and reports survive. Unresolved references or restricted artwork prevent restoration. | Nightly |
| M3-13 | Merge published duplicates with overlapping roles, images, and IDs. Preview choices, reject stale or locked changes, preserve distinct associations and hash evidence, and resolve retired IDs to the survivor. An open archival request on the retired ID closes without archiving the survivor. | Nightly |
| M3-14 | Process a 3840 × 2160 cover into 2560 × 1440 and a 400 × 225 thumbnail. Check static WebP quality 85, orientation, metadata removal, no upscaling, portrait and logo bounds, the 20 MB input limit, and 20 images including the cover. | Nightly |
| M3-15 | Share a byte-identical optimized file across two uses. Hide one reported cover. The old URL fails, duplicate previews and restoration cannot reveal it, and the other use still works. Verify reversal, report dismissal, and administrator-only routing for member profiles. | Nightly |
| M3-16 | Disable artwork after resolving image requirements. Pending image edits lose automatic approval. Stored images and the public logo survive. Re-enable delivery and check restrictions. Cleanup deletes a file only after the final live, archived, draft, submission, or revision reference expires. | Nightly |
| M3-17 | Back up an active share, verify it, and restore into a fresh environment. Setup stays closed. Verify 2FA, profile revision, records, and images. Restored sessions fail, keys are blocked by default, and operator review precedes reopening. | Nightly |

## M4 External applications

Use the [pinned contracts and fixtures](Implementation-Plan.md#pacanido-compatibility), [source requirements](../Vision.md#connecting-a-library), and [Contribution API requirements](../Vision.md#contribution-api-for-external-applications).

| ID | Exercise and expected outcome | Method |
|---|---|---|
| M4-01 | Before contribution endpoints are implemented, inspect the versioned contract, permissions per operation, failure codes, and examples. Verify separate source and contribution discovery, profile information, effective rights, and an explanation of how to clear account restrictions. | Review |
| M4-02 | Exercise Read, Confirm, Contribute, and Manage submissions separately and in combination. Revised proposals require Contribute and Manage submissions. Expiry, revocation, and demotion take effect immediately. No personal key grants moderation or administration. | Nightly |
| M4-03 | Start with 10,000 requests per member per day for each role. Lower a role's limit during use and exercise two keys across both APIs. Each authenticated request costs one, including retries, misses, images, and a 100-item batch. At exhaustion return 429 with reset guidance. Zero disables access with 403. Midnight UTC resets usage. Web sessions remain usable. | Nightly |
| M4-04 | Run the pinned conformance suite with an authenticated test share. Require bearer access for discovery and artwork. Advertise only supported capabilities, the active profile, and OSHash. Keep sync, offline indexes, and selective video fetch absent. | Nightly |
| M4-05 | Exercise a single miss, unknown, blocked and reserved hashes, duplicate item IDs, repeated hashes under different IDs, and a mixed batch. Check HTTP 404 versus item missing, HTTP 400 for malformed batches, and distinct temporary and permanent errors. Check the 64 KiB request and 8 MiB batch response bounds. | Nightly |
| M4-06 | Search and browse all seven collections. Check stable IDs, cursors, exact ID lookup, empty versions, and inclusive date ranges before paging. Reject invalid dates and incompatible cursors. Catalog videos sort by ascending release date, undated last, then title and ID. Signal precedes Relay in the fixture. | Nightly |
| M4-07 | Change a linked person or studio, then fetch the video again. Return current approved data and complete linked dependencies. Enforce page and single-result size limits on shared edits. Lookup returns only the matching version. Unsupported aliases, technical fields, and studio logos stay out of source v1 payloads. | Nightly |
| M4-08 | Submit a related video, studio, and person with temporary references through the API. Correct the proposal in the web app. Follow feedback, deadlines, and final IDs from the original client with paged status changes. An expired checkpoint prompts a fresh list. Omitted fields survive edits. | Nightly |
| M4-09 | Retry a write concurrently and after key rotation under the same member within 24 hours. Return the original outcome once authorized. A different payload under the same operation ID conflicts. Reject stale, unresolved revisions and disclose no other author's private data. | Nightly |
| M4-10 | Check missing credentials, insufficient rights, bad input, conflicts, large uploads, field errors, exhausted allowance, and outages. Expect 401, 403, 400, 409, 413, 422, 429, and 503 respectively, with safe actionable contribution errors. | Nightly |
| M4-11 | Use a fresh compatible pacanido installation and an exported custom profile at revision 3. Verify first import, upgrades, matching profile checks, remote lookup, and a title-only catalog video. Test a standalone studio owner and category parent without a synchronized copy. Record unresolved dependencies. | Client |
| M4-12 | Send 100 matches with 500 KiB descriptions. The server stays within 8 MiB, preserves completed items, and marks deferred results for retry. Record the client's ability to finish smaller groups and its three-attempt limitation. No failed item becomes a miss. | Client |
| M4-13 | Change credits for two imported videos, one locally edited. Check current server data separately from client updates. A compatible client updates only untouched eligible records. Edited, ambiguous, missing, or reassigned matches preserve local changes. Record client support for refresh, merge recognition, and aliases. | Client |

## M5 Community experience

Use the [interface](../Vision.md#web-interface-and-navigation), [search](../Vision.md#catalog-search-and-saved-searches), [dashboards](../Vision.md#dashboards), and [notifications](../Vision.md#notifications) sections.

| ID | Exercise and expected outcome | Method |
|---|---|---|
| M5-01 | Compare signed-out, invited, Reader, Contributor, reviewer, and Administrator navigation. Public sections follow share settings. A new empty share offers useful actions per role. Personal tasks and requested corrections precede statistics. Administrative data stays restricted. | Nightly |
| M5-02 | Find a record by alias, accent variant, umlaut spelling, and minor typo. Display one primary result. Apply combined and excluded filters, save privately, reopen after a catalog change, and restore the previous result position. A lookup never creates a saved search. | Nightly |
| M5-03 | Verify grid and table preferences by member and record type, artwork-dependent defaults, 25/50/100 page sizes, and consistent ordering. Open a shared record link after sign-in and verify authorization again. | Nightly |
| M5-04 | Identify a file, confirm a match, and handle an unreadable file and a network failure. Check the file stays local. Create a video without a file, add a missing person from the editor, and return from reviewer feedback without losing work. | Nightly |
| M5-05 | Inspect desktop task flows for concise labels, useful icons and tooltips, clear publication consequences, and uncluttered controls. Check the four first-time user tasks described in the vision. Record observations separately from automated test results. | Review |
| M5-06 | On a tablet browse and correct a field. On a phone sign in, search, open details, read notifications, and check submission status. Full phone data entry and moderation are outside this check. | Nightly |
| M5-07 | Review a multi-record change. Show changed fields first, full context on request, and before/after images. Comments stay attached to the original revision. Resubmission notifies the eligible preferred reviewer while others remain able to act. Preserve filters between queue items. | Nightly |
| M5-08 | Test optional onboarding dismissal, private submission threads, announcements, profile visibility, and private administrative messages. With SMTP off, in-app notices still arrive. With verified email, respect per-type delivery settings, skip empty digests, and recheck permissions and deadlines before sending. | Nightly |
| M5-09 | Compare community totals with published data. Check administrator charts at 7, 30, and 365 days. One batch with 80 matches and 20 misses adds one request, 100 checks, and an 80 percent hit rate for that sample. Failures stay out of the denominator. | Nightly |
| M5-10 | Inspect administrator-only audit events, including credential recovery and setting changes. Exclude secrets, document bodies, and lookup histories. Anonymize deleted members. Verify configurable 90-day default retention and absence of per-entry edit or delete actions. | Nightly |

## M6 Operations and releases

Check [deployment](../Vision.md#deployment-by-an-ai-agent), [release policy](../Vision.md#releases-and-updates), and [operating requirements](../Vision.md#operating-a-public-share).

| ID | Exercise and expected outcome | Method |
|---|---|---|
| M6-01 | From repository instructions alone, install an empty share noninteractively. Verify bundled Caddy and an existing proxy at a domain root, private PostgreSQL, persistent images, correct HTTPS invitation and API URLs, and safe reruns. | Nightly |
| M6-02 | Check exactly the eight documented CLI commands, help, unattended inputs, status and exit codes. Normal output excludes secrets. Explicit setup code retrieval works only before completion. Emergency recovery affects an existing Administrator, ends sessions, invalidates recovery codes, logs the event, and requires explicit 2FA reset. | Nightly |
| M6-03 | Verify server-side permission checks, sign-in and recovery throttling, password policy, session request protection, and one-time credential handling against the vision. Check disabled accounts lose sessions and keys. No credential appears in logs or examples. | Nightly |
| M6-04 | Apply an upgrade to a populated share. Migrations finish before readiness. A failed migration exits nonzero and keeps the service unavailable. Verify recovery with a matching older release and compatible backup. No automatic backup or in-place downgrade is offered. | Nightly |
| M6-05 | Check SemVer selection for stable and numbered release candidate tags, including out-of-order publication. Exact tags stay pinned. Only the newest version of each group can advance its moving tag. | Fast |
| M6-06 | Inspect workflows for fast checks on pushes, pull requests, merges, and releases. Only the single nightly schedule invokes extended suites. Release tags publish the AMD64 GHCR image, pinned Compose configuration, and GitHub release after fast checks. Release candidates are marked as pre-releases. | Review |
| M6-07 | Simulate first and repeated nightly failures, cancellation, full success, and a later new failure. Expect one open issue, comments on repeats, no closure on cancellation, closure on full success, and a new issue later. Reports omit secrets. Test the decision logic without contacting GitHub. | Fast |
| M6-08 | Run the initial load scenario with 100,000 videos, 100 active sessions, and parallel batch lookups. Report actual concurrency, search latency, error rate, storage, and hardware. Check that races leave no duplicate match, partial publication, or stranded lock. | Nightly |
| M6-09 | Review the README, deployment and recovery guide, contribution and source contracts, examples, UI text, and release instructions against the shipped behavior. Document observed client limitations and the evidence still pending. | Review |
