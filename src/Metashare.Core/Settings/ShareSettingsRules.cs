using System.Text.Json.Nodes;
using Metashare.Core.Errors;
using Metashare.Core.Members;

namespace Metashare.Core.Settings;

/// <summary>What the installation offers, which limits the settings an Administrator may choose.</summary>
/// <param name="ObjectStorageConfigured">Whether object storage is configured and its connection is verified.</param>
public sealed record SettingsEnvironment(bool ObjectStorageConfigured);

/// <summary>A recommendation that never changes a setting, for example a higher confirmation threshold.</summary>
public sealed record SettingWarning(string Code, string Message, IReadOnlyList<string> Keys);

/// <summary>The outcome of checking a proposed set of settings: field errors by setting key, and warnings.</summary>
public sealed class SettingsCheck
{
    public FieldErrors Errors { get; } = new();

    public List<SettingWarning> Warnings { get; } = [];
}

/// <summary>
/// A rule across several settings. The administration settings and both setup paths run every rule against the
/// complete proposed settings. Features add their own rules by registering an implementation in their module.
/// </summary>
public interface IShareSettingsRule
{
    /// <param name="current">The stored settings before the change (defaults during setup).</param>
    /// <param name="proposed">The settings as they would be after the change.</param>
    /// <param name="environment">What the installation offers.</param>
    /// <param name="check">Collects errors keyed by setting and warnings.</param>
    void Check(ShareSettingsSnapshot current, ShareSettingsSnapshot proposed, SettingsEnvironment environment, SettingsCheck check);
}

public static class ShareSettingsRules
{
    /// <summary>The rules of the membership settings: email delivery, verified email, artwork, and recommendations.</summary>
    public static readonly IReadOnlyList<IShareSettingsRule> Membership =
    [
        new EmailDeliveryRule(),
        new VerifiedEmailRule(),
        new ArtworkStorageRule(),
        new ConfirmationRecommendationRule(),
    ];

    /// <summary>The settings after applying changes to a snapshot.</summary>
    public static ShareSettingsSnapshot Apply(ShareSettingsSnapshot current, IReadOnlyDictionary<string, JsonNode?> changes)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var setting in ShareSettings.All)
        {
            values[setting.Key] = current.GetJson(setting);
        }
        foreach (var (key, value) in changes)
        {
            values[key] = value?.DeepClone();
        }
        return new ShareSettingsSnapshot(values);
    }

    /// <summary>Runs the rules and returns errors and warnings.</summary>
    public static SettingsCheck Run(
        IEnumerable<IShareSettingsRule> rules, ShareSettingsSnapshot current, ShareSettingsSnapshot proposed, SettingsEnvironment environment)
    {
        var check = new SettingsCheck();
        foreach (var rule in rules)
        {
            rule.Check(current, proposed, environment, check);
        }
        return check;
    }

    public const string ConfirmationWarningCode = "minimum_confirmations_recommended";

    /// <summary>Delivery that is switched on needs a host and a sender address.</summary>
    private sealed class EmailDeliveryRule : IShareSettingsRule
    {
        public void Check(ShareSettingsSnapshot current, ShareSettingsSnapshot proposed, SettingsEnvironment environment, SettingsCheck check)
        {
            if (!proposed.Get(ShareSettings.SmtpEnabled))
            {
                return;
            }
            if (proposed.Get(ShareSettings.SmtpHost) is null)
            {
                check.Errors.Add(ShareSettings.SmtpHost.Key, "required", "Enter the SMTP server to turn on email delivery.");
            }
            if (proposed.Get(ShareSettings.SmtpSender) is null)
            {
                check.Errors.Add(ShareSettings.SmtpSender.Key, "required", "Enter a sender address to turn on email delivery.");
            }
        }
    }

    /// <summary>
    /// Requiring verified addresses needs working delivery: switching to it needs a successful test delivery with the
    /// current SMTP settings, and delivery cannot be switched off while it stays required.
    /// </summary>
    private sealed class VerifiedEmailRule : IShareSettingsRule
    {
        public void Check(ShareSettingsSnapshot current, ShareSettingsSnapshot proposed, SettingsEnvironment environment, SettingsCheck check)
        {
            if (proposed.Get(ShareSettings.EmailPolicy) != EmailPolicy.Required)
            {
                return;
            }
            var wasRequired = current.Get(ShareSettings.EmailPolicy) == EmailPolicy.Required;
            if (!ShareSettings.EmailDeliveryConfigured(proposed))
            {
                if (wasRequired)
                {
                    check.Errors.Add(ShareSettings.SmtpEnabled.Key, "email_required",
                        "Email delivery cannot be turned off while members must verify their email address. Change the email policy first.");
                }
                else
                {
                    check.Errors.Add(ShareSettings.EmailPolicy.Key, "smtp_required",
                        "Configure working email delivery before requiring verified email addresses.");
                }
                return;
            }
            if (!wasRequired && !ShareSettings.EmailDeliveryTested(proposed))
            {
                check.Errors.Add(ShareSettings.EmailPolicy.Key, "smtp_test_required",
                    "Send a successful test message with the current SMTP settings before requiring verified email addresses.");
            }
            else if (wasRequired && !ShareSettings.EmailDeliveryTested(proposed)
                && ShareSettings.SmtpFingerprint(proposed) != ShareSettings.SmtpFingerprint(current))
            {
                // A later SMTP change gets the same check as switching to required: the new settings must deliver.
                check.Errors.Add(ShareSettings.SmtpHost.Key, "smtp_test_required",
                    "While members must verify their email address, new SMTP settings must deliver a test message before they are saved.");
            }
        }
    }

    /// <summary>
    /// Artwork and profile pictures can be switched on only while the object storage connection is verified
    /// (<see cref="SettingsEnvironment.ObjectStorageConfigured"/>). Switching them off is always possible.
    /// </summary>
    private sealed class ArtworkStorageRule : IShareSettingsRule
    {
        public void Check(ShareSettingsSnapshot current, ShareSettingsSnapshot proposed, SettingsEnvironment environment, SettingsCheck check)
        {
            if (proposed.Get(ShareSettings.ArtworkEnabled) && !current.Get(ShareSettings.ArtworkEnabled) && !environment.ObjectStorageConfigured)
            {
                check.Errors.Add(ShareSettings.ArtworkEnabled.Key, "object_storage_required",
                    "Connect and verify object storage before enabling artwork.");
            }
            if (proposed.Get(ShareSettings.ProfilePicturesEnabled) && !current.Get(ShareSettings.ProfilePicturesEnabled) && !environment.ObjectStorageConfigured)
            {
                check.Errors.Add(ShareSettings.ProfilePicturesEnabled.Key, "object_storage_required",
                    "Connect and verify object storage before enabling profile pictures.");
            }
        }
    }

    /// <summary>
    /// When strangers can join or new members contribute by default, a single unconfirmed match should not count as
    /// exact. This is a recommendation only and never changes the setting.
    /// </summary>
    private sealed class ConfirmationRecommendationRule : IShareSettingsRule
    {
        public void Check(ShareSettingsSnapshot current, ShareSettingsSnapshot proposed, SettingsEnvironment environment, SettingsCheck check)
        {
            var open = proposed.Get(ShareSettings.Registration) == RegistrationMode.Open;
            var contributorDefault = proposed.Get(ShareSettings.DefaultRole) == Role.Contributor;
            if ((open || contributorDefault) && proposed.Get(ShareSettings.MinimumConfirmations) < 1)
            {
                var reason = open ? "registration is open" : "new members join as Contributors";
                check.Warnings.Add(new SettingWarning(ConfirmationWarningCode,
                    $"Because {reason}, consider requiring at least 1 independent confirmation before lookups report a match as exact.",
                    [ShareSettings.MinimumConfirmations.Key]));
            }
        }
    }
}
