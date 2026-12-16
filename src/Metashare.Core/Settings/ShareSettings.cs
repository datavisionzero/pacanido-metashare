using System.Text.Json.Nodes;
using Metashare.Core.Invitations;
using Metashare.Core.Members;
using Metashare.Core.Profiles;

namespace Metashare.Core.Settings;

public enum RegistrationMode
{
    Invitation,
    Open,
}

public enum EmailPolicy
{
    Disabled,
    Optional,
    Required,
}

/// <summary>
/// The catalog of share settings. Add a new setting as a static field and list it in <see cref="All"/>. Setup stores
/// every setting explicitly, so a later change of a default in code never changes a configured share.
/// </summary>
public static partial class ShareSettings
{
    public const int ShareNameMaxLength = 100;

    public static readonly ShareSetting<string?> ShareName = new(
        "share.name", null, "The share's name, shown to members and in discovery.",
        // Unset only before setup. Once named, a share cannot lose its name: an empty value is refused.
        v => v is not null && v.Trim().Length > 0 && Accounts.AccountRules.CountCharacters(v.Trim()) <= ShareNameMaxLength
            ? null
            : $"Use 1 to {ShareNameMaxLength} characters for the share name.");

    public static readonly ShareSetting<RegistrationMode> Registration = new(
        "registration.mode", RegistrationMode.Invitation, "How new members join.");

    public static readonly ShareSetting<EmailPolicy> EmailPolicy = new(
        "registration.email_policy", Settings.EmailPolicy.Optional, "Whether registration collects an email address.");

    public static readonly ShareSetting<Role> DefaultRole = new(
        "registration.default_role", Role.Reader, "The role of members who join without an invitation.",
        v => v is Role.Reader or Role.Contributor ? null : "Choose Reader or Contributor as the default role.");

    public static readonly ShareSetting<int> InvitationValidityDays = new(
        "invitations.validity_days", InvitationRules.DefaultValidityDays, "Default validity of a new invitation in days.",
        v => v is >= InvitationRules.MinValidityDays and <= InvitationRules.MaxValidityDays
            ? null
            : $"Choose {InvitationRules.MinValidityDays} to {InvitationRules.MaxValidityDays} days.");

    public static readonly ShareSetting<bool> ArtworkEnabled = new(
        "artwork.enabled", false,
        "Whether members can upload catalog artwork. Needs a verified object storage connection; disabling it stops artwork delivery at once and keeps stored images.");

    public static readonly ShareSetting<string> ActiveProfileId = new(
        "profile.active_id", StandardProfile.Id, "The ID of the active metadata profile.");

    public static readonly ShareSetting<bool> DirectPublicationForTrustedRoles = new(
        "contributions.direct_publication", true,
        "Allow direct publication for trusted roles: Trusted Contributors, Moderators, and Administrators publish their own catalog edits without review.");

    public static readonly ShareSetting<int> MinimumConfirmations = new(
        "matches.minimum_confirmations", 0,
        "Independent confirmations a match from a regular Contributor needs before lookups report it as exact.",
        v => v >= 0 ? null : "Choose zero or a positive number of confirmations.");

    public static readonly IReadOnlyList<ShareSetting> All =
    [
        ShareName,
        Registration,
        EmailPolicy,
        DefaultRole,
        InvitationValidityDays,
        ArtworkEnabled,
        ActiveProfileId,
        DirectPublicationForTrustedRoles,
        MinimumConfirmations,

        // Membership: email delivery, audit log, and landing page (ShareSettings.Membership.cs).
        SmtpEnabled,
        SmtpHost,
        SmtpPort,
        SmtpSecurity,
        SmtpUsername,
        SmtpPassword,
        SmtpSender,
        SmtpTestedFingerprint,
        AuditRetentionDays,
        LandingShowDescription,
        LandingDocuments,
        LandingCounts,

        // Contributions (ShareSettings.Contributions.cs)
        MaxOpenSubmissions,

        // Catalog rules owned by the share (ShareSettings.Catalog.cs)
        CatalogRequirements,

        // Images in object storage (ShareSettings.Images.cs)
        ProfilePicturesEnabled,
        CommunityProfilesEnabled,

        // Account security: 2FA policy and deletion grace period (ShareSettings.Security.cs).
        TwoFactorPolicy,
        DeletionGraceDays,

        // Review policy (ShareSettings.Review.cs)
        AutomaticApprovalEnabled,
        AutomaticApprovalHours,
        AutomaticApprovalWithDuplicates,
        CorrectionReminderHours,
        CorrectionCloseHours,

        // Archive retention (ShareSettings.Archive.cs)
        ArchiveRetentionDays,

        // Daily API request limits per role (ShareSettings.Api.cs)
        .. DailyApiLimits,
    ];

    public static ShareSetting? Find(string key) => All.FirstOrDefault(s => s.Key == key);
}

/// <summary>A consistent read of all settings. Settings without a stored value report their default.</summary>
public sealed class ShareSettingsSnapshot(IReadOnlyDictionary<string, JsonNode?> stored)
{
    public static ShareSettingsSnapshot Defaults { get; } = new(new Dictionary<string, JsonNode?>());

    public T Get<T>(ShareSetting<T> setting) =>
        stored.TryGetValue(setting.Key, out var node) ? setting.FromJson(node) : setting.Default;

    public JsonNode? GetJson(ShareSetting setting) =>
        stored.TryGetValue(setting.Key, out var node) ? node?.DeepClone() : setting.DefaultJson;
}

/// <summary>A set of validated changes to apply in one transaction.</summary>
public sealed class ShareSettingsChanges
{
    private readonly Dictionary<string, JsonNode?> _values = [];

    public IReadOnlyDictionary<string, JsonNode?> Values => _values;

    /// <summary>Adds a change. Throws <see cref="ArgumentException"/> when the value fails the setting's validation.</summary>
    public ShareSettingsChanges Set<T>(ShareSetting<T> setting, T value)
    {
        var error = setting.Validate(value);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(value));
        }
        _values[setting.Key] = setting.ToJson(value);
        return this;
    }

    /// <summary>Adds every setting at its default unless a change for it exists already.</summary>
    public ShareSettingsChanges FillDefaults()
    {
        foreach (var setting in ShareSettings.All)
        {
            _values.TryAdd(setting.Key, setting.DefaultJson);
        }
        return this;
    }
}
