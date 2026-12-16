using System.Globalization;

namespace Metashare.Server.Features.Notifications;

/// <summary>
/// The words of a notice in an email. Like the in-app text, it names the event and links to the page with the details.
/// It never contains comment or message bodies, proposal content, other members' private work, secrets, or lookup
/// hashes: the member reads those after signing in (decision record 0028).
/// </summary>
public static class NotificationEmailText
{
    public static string Title(string kind) => kind switch
    {
        NotificationKinds.SubmissionComment => "A reviewer commented on your submission",
        NotificationKinds.SubmissionApproved => "Your submission was approved",
        NotificationKinds.SubmissionRejected => "Your submission was rejected",
        NotificationKinds.ChangesRequested => "A reviewer requested changes to your submission",
        NotificationKinds.CorrectionReminder => "Corrections to your submission are due soon",
        NotificationKinds.SubmissionClosed => "Your submission was closed",
        NotificationKinds.SubmissionConflict => "The catalog changed under your submission",
        NotificationKinds.DraftDeletionReminder => "Your draft will be deleted soon",
        NotificationKinds.SubmissionDeletionReminder => "An unsuccessful submission will be deleted soon",
        NotificationKinds.HashReportDecided => "A reviewer decided your match report",
        NotificationKinds.HashReportClosed => "Your match report was closed",
        "content_report_decided" => "A reviewer decided your content report",
        "content_report_closed" => "Your content report was closed",
        NotificationKinds.ReviewSubmitted => "New submission to review",
        NotificationKinds.ReviewRevised => "A submission in the queue was revised",
        NotificationKinds.ReviewResubmittedToYou => "A submission you returned was resubmitted",
        NotificationKinds.ReviewContributorReply => "A contributor replied in a submission thread",
        NotificationKinds.ReviewPotentialDuplicates => "A submission has new potential duplicates",
        NotificationKinds.ReviewHashReport => "New match report to review",
        "content_report_received" => "New content report to review",
        "profile_report_received" => "New profile report to review",
        "document_acknowledgment_required" => "A community document needs your acknowledgment",
        "role_changed" => "Your role changed",
        "account_suspended" => "Your account was suspended",
        "account_suspension_lifted" => "Your account suspension ended",
        "two_factor_reset" => "An Administrator reset your two-factor authentication",
        "administrator_recovered" => "Access to an Administrator account was restored",
        NotificationKinds.Announcement => "New announcement",
        NotificationKinds.AdminMessage => "New message from the administrators",
        NotificationKinds.AdminMessageReply => "A member replied to an administrative message",
        _ => "New notification",
    };

    /// <summary>A line with the deadline the notice reports, in UTC with the exact date and time.</summary>
    public static string? DeadlineLine(string kind, DateTimeOffset? deadline) => deadline is not { } at ? null : kind switch
    {
        NotificationKinds.ChangesRequested or NotificationKinds.CorrectionReminder =>
            $"Resubmit by {Format(at)}, or the submission closes without publishing anything.",
        NotificationKinds.DraftDeletionReminder or NotificationKinds.SubmissionDeletionReminder => $"It is deleted on {Format(at)}.",
        _ => null,
    };

    public static string Format(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("dddd, d MMMM yyyy 'at' HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
