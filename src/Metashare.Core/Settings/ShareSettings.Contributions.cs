using Metashare.Core.Catalog;

namespace Metashare.Core.Settings;

/// <summary>
/// Settings of the contribution workflow. They live in a nested class, so their initialization never depends on the
/// unspecified order of static initializers across the partial files of <see cref="ShareSettings"/>.
/// </summary>
public static partial class ShareSettings
{
    public static ShareSetting<int> MaxOpenSubmissions => ContributionSettings.MaxOpenSubmissions;

    private static class ContributionSettings
    {
        public static readonly ShareSetting<int> MaxOpenSubmissions = new(
            "contributions.max_open_submissions", WorkLimits.DefaultMaxOpenSubmissions,
            "Open submissions awaiting review or corrections that one member can hold. Lowering it affects new submissions only.",
            v => v >= 1 ? null : "Choose at least 1 open submission per member.");
    }
}
