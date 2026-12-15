namespace Metashare.Core.Settings;

/// <summary>
/// The archive retention setting (decision record 0019). Like the other feature settings it lives in a nested class,
/// so its initialization order never depends on other partial files.
/// </summary>
public static partial class ShareSettings
{
    /// <summary>One hundred years: a positive period beyond this is a typing error rather than a policy.</summary>
    public const int MaxArchiveRetentionDays = 36500;

    public static ShareSetting<int> ArchiveRetentionDays => ArchiveSettings.ArchiveRetentionDays;

    private static class ArchiveSettings
    {
        public static readonly ShareSetting<int> ArchiveRetentionDays = new(
            "archive.retention_days", 0,
            "Days an archived catalog record is kept before cleanup deletes it, counted from its most recent archival. 0 keeps archived records without limit. A change applies to records archived afterwards.",
            v => v is >= 0 and <= MaxArchiveRetentionDays ? null : $"Choose 0 (unlimited) to {MaxArchiveRetentionDays:D} days.");
    }
}
