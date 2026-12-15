using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// The scheduled actions of the review policy and retention (decision records 0005 and 0013). Every deadline is
/// stored when its trigger happens, in the triggering transaction. Timers of an open submission use the
/// <c>submission.</c> kind prefix, so closing the submission cancels them; retention timers start at closure and use
/// their own prefix. Cancelling skips action rows the worker is processing right now: that handler rechecks the
/// subject after the canceller commits and finds nothing to do, and no transaction ever waits on a running handler.
/// </summary>
public sealed class SubmissionTimers(MetashareDbContext db, ScheduledActionScheduler scheduler, TimeProvider clock)
{
    public const string AutomaticApproval = "submission.automatic_approval";
    public const string CorrectionReminder = "submission.correction_reminder";
    public const string CorrectionClosure = "submission.correction_closure";
    public const string DraftReminder = "retention.draft_reminder";
    public const string DraftDeletion = "retention.draft_delete";
    public const string SubmissionReminder = "retention.submission_reminder";
    public const string SubmissionDeletion = "retention.submission_delete";

    // Among overdue actions higher priorities run first: a closure before the reminder it makes obsolete, and a
    // deletion before its reminder.
    public const short ClosurePriority = 20;
    public const short ReminderPriority = 10;
    public const short DeletionPriority = 5;
    public const short RetentionReminderPriority = 4;

    public static string Subject(Guid id) => id.ToString("D");

    /// <summary>Schedules the automatic approval of the submission's current revision at its stored deadline.</summary>
    public Task ScheduleApprovalAsync(SubmissionEntity submission, CancellationToken cancellationToken) =>
        scheduler.ScheduleAsync(AutomaticApproval, Subject(submission.Id), submission.CurrentRevision, submission.AutoApproveAt!.Value, cancellationToken: cancellationToken);

    /// <summary>Schedules both correction timers of the latest request for changes.</summary>
    public async Task ScheduleCorrectionsAsync(SubmissionEntity submission, CancellationToken cancellationToken)
    {
        var subject = Subject(submission.Id);
        await scheduler.ScheduleAsync(CorrectionReminder, subject, submission.ChangesRequestedCount, submission.CorrectionRemindAt!.Value, ReminderPriority, cancellationToken: cancellationToken);
        await scheduler.ScheduleAsync(CorrectionClosure, subject, submission.ChangesRequestedCount, submission.CorrectionCloseAt!.Value, ClosurePriority, cancellationToken: cancellationToken);
    }

    /// <summary>Schedules the reminder and deletion of an unsuccessful submission, counted from its end.</summary>
    public async Task ScheduleSubmissionRetentionAsync(Guid submissionId, DateTimeOffset endedAt, CancellationToken cancellationToken)
    {
        var subject = Subject(submissionId);
        await scheduler.ScheduleAsync(SubmissionReminder, subject, 0, Retention.RemindAt(endedAt), RetentionReminderPriority, cancellationToken: cancellationToken);
        await scheduler.ScheduleAsync(SubmissionDeletion, subject, 0, Retention.DeleteAt(endedAt), DeletionPriority, cancellationToken: cancellationToken);
    }

    /// <summary>Replaces the retention timers of a draft after a content change: the version is the subject revision.</summary>
    public async Task ScheduleDraftRetentionAsync(Guid draftId, int version, DateTimeOffset lastChange, CancellationToken cancellationToken)
    {
        var subject = Subject(draftId);
        await CancelAsync(subject, [DraftReminder, DraftDeletion], cancellationToken);
        await scheduler.ScheduleAsync(DraftReminder, subject, version, Retention.RemindAt(lastChange), RetentionReminderPriority, cancellationToken: cancellationToken);
        await scheduler.ScheduleAsync(DraftDeletion, subject, version, Retention.DeleteAt(lastChange), DeletionPriority, cancellationToken: cancellationToken);
    }

    public Task<int> CancelApprovalAsync(Guid submissionId, CancellationToken cancellationToken) =>
        CancelAsync(Subject(submissionId), [AutomaticApproval], cancellationToken);

    public Task<int> CancelCorrectionsAsync(Guid submissionId, CancellationToken cancellationToken) =>
        CancelAsync(Subject(submissionId), [CorrectionReminder, CorrectionClosure], cancellationToken);

    /// <summary>Cancels pending actions of the kinds for a subject, skipping rows the worker holds right now.</summary>
    public Task<int> CancelAsync(string subjectId, string[] kinds, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return db.Database.ExecuteSqlAsync($"""
            UPDATE scheduled_actions SET state = 'cancelled', completed_at = {now}
            WHERE id IN (
                SELECT id FROM scheduled_actions
                WHERE subject_id = {subjectId} AND kind = ANY({kinds}) AND state = 'pending'
                FOR UPDATE SKIP LOCKED)
            """, cancellationToken);
    }

    /// <summary>Cancels every pending action of the subject whose kind starts with the prefix, skipping rows in progress.</summary>
    public Task<int> CancelByPrefixAsync(string subjectId, string prefix, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var pattern = prefix.Replace("_", "\\_", StringComparison.Ordinal) + "%";
        return db.Database.ExecuteSqlAsync($"""
            UPDATE scheduled_actions SET state = 'cancelled', completed_at = {now}
            WHERE id IN (
                SELECT id FROM scheduled_actions
                WHERE subject_id = {subjectId} AND kind LIKE {pattern} AND state = 'pending'
                FOR UPDATE SKIP LOCKED)
            """, cancellationToken);
    }
}
