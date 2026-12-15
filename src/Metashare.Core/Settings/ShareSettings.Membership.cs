using System.Security.Cryptography;
using System.Text;
using Metashare.Core.Accounts;
using Metashare.Core.Documents;
using Metashare.Core.Errors;

namespace Metashare.Core.Settings;

/// <summary>How the SMTP connection is secured.</summary>
public enum SmtpSecurity
{
    /// <summary>Plain connection, for a relay on a private network.</summary>
    None,

    /// <summary>Upgrade with STARTTLS, usually on port 587.</summary>
    StartTls,

    /// <summary>Implicit TLS, usually on port 465.</summary>
    Tls,
}

/// <summary>A public total that Administrators can show on the landing page.</summary>
public static class LandingCounts
{
    public const string Videos = "videos";
    public const string People = "people";
    public const string Studios = "studios";
    public const string Members = "members";

    public static readonly IReadOnlyList<string> All = [Videos, People, Studios, Members];
}

/// <summary>
/// The membership settings. They live in their own class so their initialization never depends on the order of the
/// partial declarations of <see cref="ShareSettings"/>, whose <see cref="ShareSettings.All"/> reads them.
/// </summary>
internal static class MembershipSettingDefinitions
{
    public const int SmtpHostMaxLength = 253;
    public const int SmtpUsernameMaxLength = 256;
    public const int MinAuditRetentionDays = 1;
    public const int MaxAuditRetentionDays = 3650;

    public static readonly ShareSetting<bool> SmtpEnabled = new(
        "email.smtp.enabled", false, "Deliver email through the configured SMTP server.");

    public static readonly ShareSetting<string?> SmtpHost = new(
        "email.smtp.host", null, "The SMTP server's host name or address.",
        v => v is null || (v.Length is > 0 and <= SmtpHostMaxLength && !v.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            ? null
            : $"Enter a host name of at most {SmtpHostMaxLength} characters without spaces.");

    public static readonly ShareSetting<int> SmtpPort = new(
        "email.smtp.port", 587, "The SMTP server's port.",
        v => v is >= 1 and <= 65535 ? null : "Choose a port from 1 to 65535.");

    public static readonly ShareSetting<SmtpSecurity> SmtpSecurity = new(
        "email.smtp.security", Settings.SmtpSecurity.StartTls, "How the SMTP connection is secured: none, start_tls, or tls.");

    public static readonly ShareSetting<string?> SmtpUsername = new(
        "email.smtp.username", null, "The SMTP user name, or empty for a server without authentication.",
        v => v is null || (v.Length is > 0 and <= SmtpUsernameMaxLength && !v.Any(char.IsControl))
            ? null
            : $"Use at most {SmtpUsernameMaxLength} characters for the user name.");

    /// <summary>The SMTP password, stored only encrypted with the Data Protection key ring. Never shown or logged.</summary>
    public static readonly ShareSetting<string?> SmtpPassword = new(
        "email.smtp.password", null, "The SMTP password. Stored encrypted and never shown again.");

    public static readonly ShareSetting<string?> SmtpSender = new(
        "email.smtp.sender", null, "The sender address of email from this share.",
        v => v is null || ShareSettings.IsEmail(v) ? null : "Enter a valid sender email address.");

    /// <summary>
    /// The fingerprint of the SMTP settings that last delivered a test message. Internal: written only by a successful
    /// test delivery, never through the settings form.
    /// </summary>
    public static readonly ShareSetting<string?> SmtpTestedFingerprint = new(
        "email.smtp.tested_fingerprint", null, "The SMTP settings that last passed a test delivery.");

    public static readonly ShareSetting<int> AuditRetentionDays = new(
        "audit.retention_days", 90, "How many days the administration audit log keeps each entry.",
        v => v is >= MinAuditRetentionDays and <= MaxAuditRetentionDays
            ? null
            : $"Choose {MinAuditRetentionDays} to {MaxAuditRetentionDays} days.");

    public static readonly ShareSetting<bool> LandingShowDescription = new(
        "landing.show_description", false, "Show the published Community Description to signed-out visitors.");

    public static readonly ShareSetting<string[]> LandingDocuments = new(
        "landing.documents", [], "Published community documents that signed-out visitors can read.",
        v => v.All(k => DocumentKinds.TryParse(k, out _)) && v.Distinct(StringComparer.Ordinal).Count() == v.Length
            ? null
            : "Choose each community document at most once.");

    public static readonly ShareSetting<string[]> LandingCounts = new(
        "landing.counts", [], "Public totals on the landing page: videos, people, studios, and members.",
        v => v.All(Settings.LandingCounts.All.Contains) && v.Distinct(StringComparer.Ordinal).Count() == v.Length
            ? null
            : "Choose from videos, people, studios, and members, each at most once.");
}

public static partial class ShareSettings
{
    public const int SmtpHostMaxLength = MembershipSettingDefinitions.SmtpHostMaxLength;
    public const int SmtpUsernameMaxLength = MembershipSettingDefinitions.SmtpUsernameMaxLength;
    public const int MinAuditRetentionDays = MembershipSettingDefinitions.MinAuditRetentionDays;
    public const int MaxAuditRetentionDays = MembershipSettingDefinitions.MaxAuditRetentionDays;

    public static ShareSetting<bool> SmtpEnabled => MembershipSettingDefinitions.SmtpEnabled;

    public static ShareSetting<string?> SmtpHost => MembershipSettingDefinitions.SmtpHost;

    public static ShareSetting<int> SmtpPort => MembershipSettingDefinitions.SmtpPort;

    public static ShareSetting<SmtpSecurity> SmtpSecurity => MembershipSettingDefinitions.SmtpSecurity;

    public static ShareSetting<string?> SmtpUsername => MembershipSettingDefinitions.SmtpUsername;

    public static ShareSetting<string?> SmtpPassword => MembershipSettingDefinitions.SmtpPassword;

    public static ShareSetting<string?> SmtpSender => MembershipSettingDefinitions.SmtpSender;

    public static ShareSetting<string?> SmtpTestedFingerprint => MembershipSettingDefinitions.SmtpTestedFingerprint;

    public static ShareSetting<int> AuditRetentionDays => MembershipSettingDefinitions.AuditRetentionDays;

    public static ShareSetting<bool> LandingShowDescription => MembershipSettingDefinitions.LandingShowDescription;

    public static ShareSetting<string[]> LandingDocuments => MembershipSettingDefinitions.LandingDocuments;

    public static ShareSetting<string[]> LandingCounts => MembershipSettingDefinitions.LandingCounts;

    /// <summary>
    /// A fingerprint of the stored SMTP settings, including the encrypted password. A test delivery records it, and
    /// any later change of the settings no longer matches, so the test must be repeated.
    /// </summary>
    public static string SmtpFingerprint(ShareSettingsSnapshot settings)
    {
        var text = string.Join('\u001f',
            settings.Get(SmtpHost) ?? "",
            settings.Get(SmtpPort).ToString(System.Globalization.CultureInfo.InvariantCulture),
            settings.Get(SmtpSecurity).ToString(),
            settings.Get(SmtpUsername) ?? "",
            settings.Get(SmtpPassword) ?? "",
            settings.Get(SmtpSender) ?? "");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Whether email delivery is switched on and has a host and a sender.</summary>
    public static bool EmailDeliveryConfigured(ShareSettingsSnapshot settings) =>
        settings.Get(SmtpEnabled) && settings.Get(SmtpHost) is not null && settings.Get(SmtpSender) is not null;

    /// <summary>
    /// Whether members can reset a forgotten password through a verified email address: delivery is configured and the
    /// email policy collects addresses. The sign-in and recovery pages offer the email method only then.
    /// </summary>
    public static bool EmailRecoveryAvailable(ShareSettingsSnapshot settings) =>
        EmailDeliveryConfigured(settings) && settings.Get(EmailPolicy) != global::Metashare.Core.Settings.EmailPolicy.Disabled;

    /// <summary>Whether the current SMTP settings delivered a test message.</summary>
    public static bool EmailDeliveryTested(ShareSettingsSnapshot settings) =>
        EmailDeliveryConfigured(settings) && settings.Get(SmtpTestedFingerprint) == SmtpFingerprint(settings);

    internal static bool IsEmail(string value)
    {
        var errors = new FieldErrors();
        return AccountRules.ValidateEmail(value, "email", errors) is not null && !errors.Any;
    }
}
