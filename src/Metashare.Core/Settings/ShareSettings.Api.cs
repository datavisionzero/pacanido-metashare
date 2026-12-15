using Metashare.Core.Members;

namespace Metashare.Core.Settings;

/// <summary>
/// The daily API request limit of each role (vision: daily API request limit). Each member has one counter per UTC day,
/// shared by all their keys and both bearer APIs. Zero disables API access for the role. A change applies to the next
/// request, against the counter as it stands.
/// </summary>
public static partial class ShareSettings
{
    public const int DefaultDailyApiRequests = 10_000;
    public const int MaxDailyApiRequests = 10_000_000;

    /// <summary>The daily limit setting of a role, for example <c>api.daily_limit.reader</c>.</summary>
    public static ShareSetting<int> DailyApiLimit(Role role) => ApiSettings.ByRole[role];

    public static IReadOnlyList<ShareSetting<int>> DailyApiLimits => ApiSettings.All;

    private static class ApiSettings
    {
        public static readonly IReadOnlyList<ShareSetting<int>> All =
        [
            Limit(Role.Reader, "Readers"),
            Limit(Role.Contributor, "Contributors"),
            Limit(Role.TrustedContributor, "Trusted Contributors"),
            Limit(Role.Moderator, "Moderators"),
            Limit(Role.Administrator, "Administrators"),
        ];

        public static readonly IReadOnlyDictionary<Role, ShareSetting<int>> ByRole = new Dictionary<Role, ShareSetting<int>>
        {
            [Role.Reader] = All[0],
            [Role.Contributor] = All[1],
            [Role.TrustedContributor] = All[2],
            [Role.Moderator] = All[3],
            [Role.Administrator] = All[4],
        };

        private static ShareSetting<int> Limit(Role role, string members) => new(
            "api.daily_limit." + role.ToWire(), DefaultDailyApiRequests,
            $"API requests each of the {members} can make per day (UTC), shared by all their keys and both APIs. Zero disables API access for the role.",
            v => v is >= 0 and <= MaxDailyApiRequests ? null : $"Choose 0 to {MaxDailyApiRequests:N0} requests per day.");
    }
}
