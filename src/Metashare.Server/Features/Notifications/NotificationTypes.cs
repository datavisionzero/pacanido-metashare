using Metashare.Core.Members;

namespace Metashare.Server.Features.Notifications;

/// <summary>How a member receives one type of notification by email. In-app notices always arrive.</summary>
public static class NotificationDelivery
{
    public const string InApp = "in_app";
    public const string Immediate = "immediate";
    public const string Digest = "digest";

    public static readonly IReadOnlyList<string> All = [InApp, Immediate, Digest];

    public static bool IsValid(string? value) => value is InApp or Immediate or Digest;
}

/// <summary>Who can receive a notification type: every member, reviewers (Moderators and Administrators), or Administrators.</summary>
public enum NotificationAudience
{
    Members,
    Reviewers,
    Administrators,
}

/// <param name="Key">A stable snake_case type, stored in <c>notification_preferences.type</c>. Never renamed.</param>
/// <param name="Label">The label on the settings page.</param>
/// <param name="Audience">Who can receive notices of this type.</param>
/// <param name="Kinds">The notification kinds of this type.</param>
/// <param name="DefaultDelivery">The delivery while the member has not chosen one.</param>
/// <param name="HasDeadline">Whether notices of this type carry a deadline that can pass before the next digest.</param>
public sealed record NotificationType(
    string Key,
    string Label,
    NotificationAudience Audience,
    IReadOnlyList<string> Kinds,
    string DefaultDelivery = NotificationDelivery.InApp,
    bool HasDeadline = false)
{
    public bool AppliesTo(Role role) => Audience switch
    {
        NotificationAudience.Members => true,
        NotificationAudience.Reviewers => RolePermissions.Has(role, Permission.ReviewSubmissions),
        _ => RolePermissions.Has(role, Permission.ManageMembers),
    };
}

/// <summary>
/// The notification types members choose a delivery for (decision record 0028). Every stable kind belongs to exactly
/// one type; a kind without a type is delivered in the app only.
/// </summary>
public static class NotificationTypes
{
    public static readonly IReadOnlyList<NotificationType> All =
    [
        new("submission_comments", "Comments on my submissions", NotificationAudience.Members, [NotificationKinds.SubmissionComment]),
        new("submission_decisions", "Decisions on my submissions", NotificationAudience.Members,
            [NotificationKinds.SubmissionApproved, NotificationKinds.SubmissionRejected, NotificationKinds.SubmissionClosed, NotificationKinds.SubmissionConflict]),
        new("changes_requested", "Requests for changes", NotificationAudience.Members, [NotificationKinds.ChangesRequested],
            NotificationDelivery.Immediate, HasDeadline: true),
        new("correction_reminders", "Correction reminders", NotificationAudience.Members, [NotificationKinds.CorrectionReminder],
            NotificationDelivery.Immediate, HasDeadline: true),
        new("deletion_reminders", "Reminders before drafts and submissions are deleted", NotificationAudience.Members,
            [NotificationKinds.DraftDeletionReminder, NotificationKinds.SubmissionDeletionReminder], HasDeadline: true),
        new("report_outcomes", "Outcomes of my reports", NotificationAudience.Members,
            [NotificationKinds.HashReportDecided, NotificationKinds.HashReportClosed, "content_report_decided", "content_report_closed"]),
        new("account", "Role changes and account notices", NotificationAudience.Members,
            ["role_changed", "account_suspended", "account_suspension_lifted", "two_factor_reset", "document_acknowledgment_required"]),
        new("admin_messages", "Messages from the administrators", NotificationAudience.Members, [NotificationKinds.AdminMessage],
            NotificationDelivery.Immediate),
        new("announcements", "Announcements", NotificationAudience.Members, [NotificationKinds.Announcement]),
        new("review_new", "New submissions to review", NotificationAudience.Reviewers, [NotificationKinds.ReviewSubmitted]),
        new("review_revised", "Revised submissions and resubmissions to me", NotificationAudience.Reviewers,
            [NotificationKinds.ReviewRevised, NotificationKinds.ReviewResubmittedToYou]),
        new("review_replies", "Contributor replies", NotificationAudience.Reviewers, [NotificationKinds.ReviewContributorReply]),
        new("review_duplicates", "Potential duplicates", NotificationAudience.Reviewers, [NotificationKinds.ReviewPotentialDuplicates]),
        new("hash_reports", "Reported OSHash conflicts", NotificationAudience.Reviewers, [NotificationKinds.ReviewHashReport]),
        new("content_reports", "Catalog content reports", NotificationAudience.Reviewers, ["content_report_received"]),
        new("profile_reports", "Member profile reports", NotificationAudience.Administrators, ["profile_report_received"]),
        new("member_replies", "Member replies to administrative messages", NotificationAudience.Administrators,
            [NotificationKinds.AdminMessageReply], NotificationDelivery.Immediate),
        new("security", "Administrator recovery", NotificationAudience.Administrators, ["administrator_recovered"], NotificationDelivery.Immediate),
    ];

    private static readonly Dictionary<string, NotificationType> ByKind =
        All.SelectMany(t => t.Kinds.Select(k => (k, t))).ToDictionary(x => x.k, x => x.t, StringComparer.Ordinal);

    private static readonly Dictionary<string, NotificationType> ByKey = All.ToDictionary(t => t.Key, StringComparer.Ordinal);

    public static NotificationType? OfKind(string kind) => ByKind.GetValueOrDefault(kind);

    public static NotificationType? Find(string key) => ByKey.GetValueOrDefault(key);
}
