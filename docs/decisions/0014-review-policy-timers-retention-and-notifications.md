# 0014 Review policy, timers, retention, and notifications

**Status** — Accepted

**Date** — 2026-12-15

## Context

M2 adds the [review policy](../../Vision.md#contributing-and-reviewing): direct publication, timed automatic approval, and manual decisions, Request Changes with correction deadlines, Require Manual Review, retention of drafts and unsuccessful submissions, private feedback threads, the shared queue, and in-app notifications. Record [0005](0005-scheduled-actions-and-clock.md) provides durable scheduled actions. Record [0012](0012-multi-record-contributions.md) provides the lock order, `MemberWriteGuard`, and `SubmissionCloser`.

## Decision

**One policy function.** `ReviewPolicy.Decide` in Core takes the author role, the settings, the earlier review state, conflicts, restrictions, and the action kinds. It returns `publish_directly`, `timed_approval`, or `manual_decision` with a reason. The order is fixed: always-manual action kinds (`ReviewActionKinds`, extended in M3), an earlier request for changes, a sticky manual requirement, unresolved conflicts, a restricted author, trusted roles, potential duplicates, and finally the timer. Queued work never publishes directly, so a promotion cannot publish it. Previews, submission, revision, the timer handler, and settings changes all call the same function. Potential duplicates that were explained do not block direct publication for trusted roles. They only rule out the timer unless an Administrator allows it.

**Submission state.** `submissions.phase` (`awaiting_review` or `awaiting_corrections`) stays separate from `status`. `manual_review_requirement` holds the sticky reason (`manual_review_required`, `author_suspended`, `conflict_found`, or `resubmitted_work`). `changes_requested_count` and `preferred_reviewer_id` record the earlier request for changes. `auto_approve_at`, `correction_remind_at`, and `correction_close_at` store each deadline when it is set. Check constraints tie the timers to the open phase. A copy of a rejected, closed, or withdrawn submission records `reuses_submission_id` and always needs a manual decision. A withdrawn copy is treated the same way, because withdrawal can also follow a request for changes.

**Timers.** Each deadline is a scheduled action under the `submission.` or `retention.` prefix. The subject revision is the submission revision for approval, the request count for corrections, and the draft version for draft retention. A replaced timer can therefore never act. The priorities are closure 20, reminder 10, deletion 5, and retention reminder 4. When both correction deadlines are due after downtime, the closure runs first and the reminder becomes obsolete. Cancellations update only the pending rows they can lock (`FOR UPDATE SKIP LOCKED`). A handler that is already running rechecks the stored deadline and revision, so a skipped cancellation is harmless.

**Rechecks in the transaction.** The automatic approval handler takes the locks in the usual order: settings `FOR SHARE`, the author's member row `FOR NO KEY UPDATE`, and the submission row. Inside the transaction it rechecks the policy, the account state, `IMemberWriteCheck`, the access gate, validation, duplicates, and conflicts. It then publishes through the same `ApproveLockedAsync` path a reviewer uses. A restricted author's approval returns the new `Postponed` outcome. The runner keeps the action pending and checks it again in 15 minutes, so access that returns is rechecked and nothing publishes while the author is restricted. A late publication failure rolls back to a savepoint and flags the submission for manual review.

**Shared seams outside this feature.** `ScheduledActionOutcome.Postponed` was added to the scheduling feature. `IShareSettingsChangeHandler` is a hook called by `AdminSettingsService` after it stores changed settings in the same transaction. The review handler uses it to cancel timers at once when automatic approval is switched off, the duplicate allowance is withdrawn, or direct publication for trusted roles is switched off. Account changes reach the review policy through `IMemberLifecycleHandler`. The membership feature calls these handlers, and the extended tests drive them directly until it does.

**Conflicts discovered during review.** After every publication and every standalone hash, `OpenSubmissionRecheck` rechecks the open submissions that share a name match, a unique key, or a hash. [0031](0031-security-verification-and-load-suite.md), proposed decision 5, bounds the work: the triggering transaction rechecks up to 10 of them, and a durable `submission.recheck` action covers the rest and any rows that are locked. A finding cancels the timer, sets the sticky `conflict_found` requirement, and stores the issues on the submission. The author gets one notice per new finding with the cause and the next steps. Reviewers see the affected record IDs. A revision clears the issues, but the work stays with a reviewer. Only Request Changes starts correction deadlines.

**Notifications.** The `notifications` table is written in the caller's unit of work, so a notice exists only if the change it reports commits. Recipients are resolved at send time. The payload holds IDs, kinds, times, and counts, never proposal content. The list pages by keyset (`created_at`, `id`). Email delivery can later read the same rows as an outbox.

**Retention.** Drafts expire 30 days after the last content change. Unsuccessful submissions expire 30 days after their final event. Reads treat expired work as gone before cleanup runs. Deletion removes revisions, comments, presence, and the notifications that link to the submission, and it releases image references through `UnpublishedImageUsage`. Open submissions and submissions awaiting corrections have no retention timer.

**Account deletion.** Final deletion closes open work, removes drafts and unsuccessful submissions, and sets comment authors to `NULL`. Readers then see "Deleted User". This assumes that the membership feature keeps a tombstone member row for published history.

## Consequences

Every route decision is a pure function with fast tests, and every entry point shares it. Scheduled work is idempotent across restarts and competing workers because each handler rechecks the stored state under row locks. Adding the M3 always-manual action kinds needs only a new `ReviewActionKinds` value and its caller. Changing the retention period or the correction defaults is a settings or constant change, and timers that are already stored keep their old deadlines.
