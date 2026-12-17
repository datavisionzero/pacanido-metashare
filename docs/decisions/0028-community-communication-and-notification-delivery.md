# 0028 Community communication, member profiles, and notification delivery

**Status** — Accepted, with proposed product decisions at the end. The maintainer accepted the open items for 0.1.0-rc.1 on 2026-12-17, see [0033](0033-maintainer-decisions-for-the-first-release-candidate.md). Items #7, #8, and #9 are built in M7 on 2026-12-17: notices name their first record in the app as [0034](0034-maintainer-decisions-for-m7.md) #6 decided, the notice for requested changes offers "Continue editing", and the queue says "You are reviewing this".

**Date** — 2026-12-15

## Context

The vision asks for [onboarding](../../Vision.md), private submission threads, announcements, private administrative messages, member profiles, and notifications that arrive in the app and, for members who want it, by email. Acceptance cases M5-07 (review comparison) and M5-08 (communication and delivery) illustrate them. In-app notices already exist: `INotifier` writes them in the caller's unit of work ([0014](0014-review-policy-timers-retention-and-notifications.md)). Submission threads, revision-tied and targeted comments, the preferred reviewer, and the comparison with images already exist ([0012](0012-multi-record-contributions.md), [0014](0014-review-policy-timers-retention-and-notifications.md), [0017](0017-image-storage-and-artwork.md)). Profile restrictions use value digests ([0021](0021-content-reports-and-restrictions.md)). Members are tombstoned at deletion, so cascades do not fire and `IMemberLifecycleHandler` removes personal rows explicitly ([0013](0013-account-security-roles-suspension-and-deletion.md)).

## Decision

### Schema (migration `202612152500_community_communication.sql`)

- `members.bio`: an optional short bio, 1–500 characters. Account deletion clears it with the display name.
- `notifications` gains the email delivery state: `email_state` (`pending`, `digest`, `sending`, `digest_sending`, `sent`, `skipped`, `failed`, `unknown`), `email_attempts`, `email_claimed_at`, `email_retry_at`, `emailed_at`, and `email_skip_reason`, with a partial index on the states the dispatcher reads.
- `notification_preferences(member_id, type, delivery)`: one row per type the member changed. A missing row means the type's default.
- `notification_digests(member_id, digest_day, state, item_count, …)`: the primary key makes one daily summary per member and day.
- `announcements`, `admin_conversations`, `admin_messages`, and `onboarding_progress`.
- Every new table is in `BackupTables.Included`, and the M2-07 schema test classifies every member column. Announcements keep their author as **Deleted User**. A member's conversations, preferences, digests, and onboarding go with the account. Messages an Administrator wrote go with that Administrator's account, and `started_by` is cleared.

### Notification types and delivery

Notification kinds are grouped into types that members choose a delivery for (`NotificationTypes`). Each type states its audience: members, reviewers, or Administrators. A choice applies only while the member belongs to that audience.

- **In the app only** is the default for most types.
- **Email at once** is the default for types that usually need action soon: requests for changes, correction reminders, messages from the Administrators, member replies (Administrators), and security notices (Administrators).
- **Daily email summary** collects the type's notices into one email at 07:00 UTC.

Every notice always appears in the app, whatever the choice. Email reaches only a verified address and only while email delivery works on the share (SMTP configured and the email policy not disabled). The settings page refuses an email choice otherwise (`email_unavailable`, `email_not_verified`) and says why. With SMTP off, notices are marked `skipped` once and never sent later.

### Exactly once, and the latest state at send time

PostgreSQL decides who sends. A dispatcher claims due notices into `sending` with `UPDATE … WHERE id IN (SELECT … FOR UPDATE SKIP LOCKED) AND email_state = 'pending'` in its own committed statement, then sends. A competing worker cannot claim the same rows. A daily summary is claimed by inserting the `(member, day)` row with `ON CONFLICT DO NOTHING`; only the inserting worker builds it.

Delivery is at most once. A claim that never finished (the process stopped between claim and result) becomes `unknown` after 15 minutes and is never sent again: a duplicate email is worse than a missing one, because the notice is still in the app. A delivery failure the server sees is retried up to three attempts, then marked `failed`.

Before each email and each summary item the dispatcher rechecks relevance (`NotificationRelevance`) against current data:

- The recipient must be active and still in the type's audience (`permission_changed`).
- The subject must still exist and still need the recipient: a review notice needs a pending submission, the reviewer role, and the same revision (`already_decided`, `superseded`); a request for changes or correction reminder needs the submission still waiting for corrections with the same deadline in the future (`action_no_longer_pending`); a deletion reminder needs its deadline still ahead.
- Private subjects are rechecked like the pages they link to: a message only for its member, an administrative conversation only for Administrators.

Irrelevant notices are `skipped` with the reason. A summary whose items are all irrelevant is recorded as `empty` and no email goes out. After downtime, the first run sends each still relevant notice once and skips the obsolete ones.

### What an email contains

An email holds the share name, a fixed title per kind, a deadline line where the kind has one, a sign-in link to the page of the subject, and a link to the delivery settings. It never contains comment, message, or announcement text, proposal content, recovery codes, tokens, or the conversation subject. The page behind the link applies the usual permission checks.

### Announcements and administrative messages

Administrators (`ManageShareSettings`) publish, edit, and delete announcements. Every active member except the author gets a notice. Publishing, editing, and deleting are audited without the text. Deleting removes the notices.

Administrators (`ManageMembers`) start a conversation with one member. The member and every Administrator can read and answer it. Nobody else can open it: other members get 404, Moderators get 403 on the administrative routes. A member's reply notifies the Administrators who wrote in the conversation, or every active Administrator when none of them is active. Messages are not audited, because the audit log is visible to every Administrator anyway and would duplicate private text.

Submission threads stay as they were: only the author, Moderators, and Administrators see them, in the web app and the Contribution API, through the same services. Notices about a thread carry IDs and the revision only.

### Member profiles

`GET /api/web/members/{username}/profile` returns, to signed-in members, the username, visible display name, role, join date, current picture, bio, and three counts: published contributions (record revisions authored), OSHashes submitted (distinct live associations supplied), and matches confirmed. Email, sign-in, moderation, and API details are never part of it.

A share setting, `profiles.community_enabled` (on by default), turns profile pages on or off. While off, every profile request answers 404 `profiles_disabled`, member names are plain text, and the bio editor is hidden. Profile pictures follow both this setting and the existing picture setting.

A hidden profile (0021) now also hides the bio: the decision digests the display name and the bio, and the profile view leaves out a hidden bio. The profile page offers **Report**, which opens the existing profile report. The new read routes are registered with the content restriction sweep test.

### Onboarding

`GET /api/web/onboarding` lists only the steps that apply to the member's role and the share: profile (while profiles are on), security, community rules (while rules or contributor guidelines are published), an API key (while the role has a daily allowance), and a first contribution (contributors). Steps complete from what the member did; only the rules step is marked by hand. Dismissing hides the checklist for good. Neither dismissing nor completing waives two-factor enrollment or a required acknowledgment.

### Review comparison (M5-07)

The server already returns changed fields only, the whole proposed record on request, image IDs for before/after, comments tied to the revision and optional record and field, and the preferred reviewer's notice only while that reviewer is still eligible (active, unsuspended Moderator or Administrator, not the author); every other eligible reviewer can decide. This record adds the browser side:

- The queue keeps its view in the address (`phase` always, other filters only when set, `mine=1` for "Returned to me"). Links from the queue carry it. A submission page reads it to choose **Next in queue** (the next decidable item after the current one in the filtered order) and to link **Back to the queue**. Without a view in the address, the saved preferences apply as before.
- A reviewer's new comment can name a record of the submission and one of its changed fields.
- Member names link to profile pages while profiles are on.
- Second closure round: the server chooses **Next in queue** (`GET /api/web/review/submissions/{id}/next` with the queue's filters). It applies the same filters, order, and permission check as the list and finds the next decidable submission after the current one across every page, wrapping to the first. A browser that holds only the current page of the list can no longer stop at the page's end or skip filtered items.
- Second closure round: a comment can name one item of a field (an image, a linked record, a credit, a file version, a deleted version, or a version correction), and the server refuses an item the field of that revision does not hold (`unknown_item`). Comparisons and the contributor's editor show such a comment beside that item. While community profiles are off, every web credit shows the member's role through `MemberName` or `creditedName`; the lint rule `metashare/credited-member` reports any other use of a credited member's username.

## Consequences

- One dispatcher type serves the hosted worker and the tests. The tests run it on the fixture clock with a recording transport and once against Mailpit over real SMTP.
- Email volume is bounded by type choices and one summary per member and day.
- A crash between claim and send can lose one email for a notice, never duplicate it. The notice stays in the app.
- Adding a notification kind needs a type entry; an unmapped kind stays in the app only.

## Proposed product decisions

These follow the vision's intent but are not spelled out there. Work continues on the stated assumption.

1. **Daily summary time.** Example: a member in UTC+9 gets the summary at 16:00 local time. Assumption: one fixed time, 07:00 UTC, shown on the settings page. Recommendation: keep it fixed for this release; a per-member time needs a time zone setting first.
2. **At most once rather than at least once.** Example: the server stops after claiming an email for a request for changes but before the SMTP server accepts it. Assumption: the email is not retried (`unknown`), because the notice is in the app and a duplicate after recovery would mislead. Recommendation: accept.
3. **Members cannot start administrative conversations.** Example: a member wants to ask the Administrators something privately. Assumption: members answer conversations but do not start them; content reports and community documents cover the other paths. Recommendation: accept for this release and revisit with real use.
4. **All Administrators read every administrative conversation.** Example: two Administrators share the work. Assumption: every Administrator reads and answers; replies notify those who wrote. Recommendation: accept; per-Administrator privacy would need assignment rules.
5. **Credits while profiles are off.** Example: with profiles off, a credited username shows no link. *Original assumption:* names stay plain text; roles are not added to credits. Superseded below.
   *Checked in the M5 audit:* with community profiles off, a credit keeps the username and the current profile picture, and a hidden picture drops out (`M5ProfilePictureTests`). No credit shows the role, with profiles on or off. The Vision says that, with profiles disabled, other members see "the username, optional profile picture, and role wherever the member is credited". Example: a Moderator reviews a submission by "carla" and sees "carla" and the profile picture, but not the Contributor role. *Recommendation:* add the role to credits in both modes, because reviewers use it to judge a submission. Until a maintainer decides, credits stay as they are.
   *Settled by the Vision (closure, 2026-12-16):* with community profiles off, every credit carries the member's current role next to the username and picture, in the web app and in the Contribution API (`MemberRef.role`, optional in the contract). With profiles on, the profile page shows the role and credits stay as they were, because the Vision asks for the role in credits only when profiles are disabled. Tests: `CreditRoleTests`, the `MemberName` Vitest.
6. **Accounts pending deletion have no profile page.** Example: a member asked for deletion and is inside the grace period. Assumption: their profile answers 404 like a deleted one. Recommendation: accept, because the member chose to leave.

The [M5-05 review](../verification/M5.md#observations-that-need-a-product-decision) raised the following points. The behaviour stays as described until a maintainer decides.

7. **Notifications do not name their subject.** Example: three rows read "Your submission was approved", and "A reviewer requested changes" does not say which submission. The member opens each to find out. *Assumption:* a notice stores only kinds and IDs, so it never holds text that a later content restriction would have to remove. *Recommendation:* show the first affected record's title in the notice, read when the list is shown, so restrictions apply at that moment. Store nothing more in the notice.
8. **Home says "Continue editing", while the submission and the notice say "Revise and resubmit".** Example: a Contributor clicks **Continue editing** on Home, and the submission page offers **Revise and resubmit** for the same step. *Assumption:* the Vision names **Continue editing** for Home. "Revise and resubmit" describes the result of the step. *Recommendation:* use "Continue editing" in the notice as well, and keep "Revise and resubmit" on the submission page, where the member is about to send it again.
9. **A Moderator sees their own presence in the queue.** Example: Moira opens a submission, returns to the queue, and reads "Being reviewed by moira" on the item she has open. *Assumption:* the presence line shows every active reviewer the same way. *Recommendation:* say "You are reviewing this" for the viewer's own presence.
