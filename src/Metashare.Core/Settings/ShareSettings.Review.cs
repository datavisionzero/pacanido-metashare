namespace Metashare.Core.Settings;

/// <summary>
/// Settings of the review policy: automatic approval and the time limits for requested corrections. Like the
/// contribution settings they live in a nested class, so their initialization order never depends on other partial files.
/// </summary>
public static partial class ShareSettings
{
    public const int MaxReviewHours = 8760;

    public static ShareSetting<bool> AutomaticApprovalEnabled => ReviewSettings.AutomaticApprovalEnabled;

    public static ShareSetting<int> AutomaticApprovalHours => ReviewSettings.AutomaticApprovalHours;

    public static ShareSetting<bool> AutomaticApprovalWithDuplicates => ReviewSettings.AutomaticApprovalWithDuplicates;

    public static ShareSetting<int> CorrectionReminderHours => ReviewSettings.CorrectionReminderHours;

    public static ShareSetting<int> CorrectionCloseHours => ReviewSettings.CorrectionCloseHours;

    private static class ReviewSettings
    {
        public static readonly ShareSetting<bool> AutomaticApprovalEnabled = new(
            "review.automatic_approval.enabled", false,
            "Publish eligible submissions automatically when the waiting period ends without a reviewer intervening. Switching it off cancels pending timers at once.");

        public static readonly ShareSetting<int> AutomaticApprovalHours = new(
            "review.automatic_approval.hours", 24,
            "The waiting period of automatic approval in hours. A change applies to future submissions and revisions.",
            v => v is >= 1 and <= MaxReviewHours ? null : $"Choose 1 to {MaxReviewHours:D} hours.");

        public static readonly ShareSetting<bool> AutomaticApprovalWithDuplicates = new(
            "review.automatic_approval.allow_potential_duplicates", false,
            "Allow automatic approval of submissions with potential duplicates. By default they always need a manual decision.");

        public static readonly ShareSetting<int> CorrectionReminderHours = new(
            "review.corrections.reminder_hours", 24,
            "Remind the contributor this many hours after a reviewer requests changes. A change applies to future requests.",
            v => v is >= 1 and <= MaxReviewHours ? null : $"Choose 1 to {MaxReviewHours:D} hours.");

        public static readonly ShareSetting<int> CorrectionCloseHours = new(
            "review.corrections.close_hours", 48,
            "Close a submission this many hours after a reviewer requests changes if no corrections arrive. A change applies to future requests.",
            v => v is >= 1 and <= MaxReviewHours ? null : $"Choose 1 to {MaxReviewHours:D} hours.");
    }
}

/// <summary>The rules across the review settings.</summary>
public static class ReviewSettingsRules
{
    public static readonly IReadOnlyList<IShareSettingsRule> All = [new CorrectionOrderRule()];

    /// <summary>The correction reminder must come before closure.</summary>
    private sealed class CorrectionOrderRule : IShareSettingsRule
    {
        public void Check(ShareSettingsSnapshot current, ShareSettingsSnapshot proposed, SettingsEnvironment environment, SettingsCheck check)
        {
            if (proposed.Get(ShareSettings.CorrectionReminderHours) >= proposed.Get(ShareSettings.CorrectionCloseHours))
            {
                check.Errors.Add(ShareSettings.CorrectionReminderHours.Key, "reminder_after_closure",
                    "The correction reminder must come before the submission closes. Choose fewer hours for the reminder or more for closure.");
            }
        }
    }
}
