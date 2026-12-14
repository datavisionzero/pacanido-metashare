using Metashare.Core.Settings;

namespace Metashare.Server.Features.Settings;

/// <summary>
/// A group of settings an Administrator edits together under Administration. Features register their own groups as
/// singletons in their module, so a new group edits no shared file. Settings that are in no group cannot be changed
/// through the settings endpoint.
/// </summary>
/// <param name="Id">A stable snake_case identifier.</param>
/// <param name="Title">The heading in the web app.</param>
/// <param name="Order">Lower groups come first.</param>
/// <param name="Settings">The settings in display order.</param>
/// <param name="SecretKeys">Settings whose value is a secret: never returned, stored encrypted, audited without values.</param>
public sealed record SettingsGroup(string Id, string Title, int Order, IReadOnlyList<ShareSetting> Settings, IReadOnlySet<string>? SecretKeys = null)
{
    public bool IsSecret(string key) => SecretKeys?.Contains(key) == true;
}

/// <summary>The groups of the membership settings and the existing catalog settings.</summary>
public static class MembershipSettingsGroups
{
    public static readonly IReadOnlyList<SettingsGroup> All =
    [
        new("general", "General", 10, [ShareSettings.ShareName]),
        new("registration", "Registration", 20,
            [ShareSettings.Registration, ShareSettings.DefaultRole, ShareSettings.EmailPolicy, ShareSettings.InvitationValidityDays]),
        new("email", "Email delivery", 30,
            [
                ShareSettings.SmtpEnabled, ShareSettings.SmtpHost, ShareSettings.SmtpPort, ShareSettings.SmtpSecurity,
                ShareSettings.SmtpUsername, ShareSettings.SmtpPassword, ShareSettings.SmtpSender,
            ],
            new HashSet<string>(StringComparer.Ordinal) { ShareSettings.SmtpPassword.Key }),
        new("landing", "Public landing page", 40,
            [ShareSettings.LandingShowDescription, ShareSettings.LandingDocuments, ShareSettings.LandingCounts]),
        new("moderation", "Catalog and moderation", 50,
            [ShareSettings.DirectPublicationForTrustedRoles, ShareSettings.MinimumConfirmations, ShareSettings.ArtworkEnabled]),
        new("audit", "Audit log", 90, [ShareSettings.AuditRetentionDays]),
    ];
}
