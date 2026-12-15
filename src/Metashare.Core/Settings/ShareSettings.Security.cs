using Metashare.Core.Accounts;

namespace Metashare.Core.Settings;

/// <summary>
/// The account security settings: the share's 2FA policy and the grace period of account deletion. They live in their
/// own class so their initialization never depends on the order of the partial declarations of <see cref="ShareSettings"/>.
/// </summary>
internal static class SecuritySettingDefinitions
{
    public const int MaxDeletionGraceDays = 365;

    public static readonly ShareSetting<TwoFactorPolicy> TwoFactorPolicy = new(
        "security.two_factor_policy", Accounts.TwoFactorPolicy.Optional,
        "Which members must use two-factor authentication: optional, privileged_accounts (Moderators and Administrators), "
        + "trusted_accounts (Trusted Contributors and above), or all_accounts.");

    public static readonly ShareSetting<int> DeletionGraceDays = new(
        "accounts.deletion_grace_days", 14,
        "Days between a member's deletion request and final deletion. During this time the member can cancel. 0 deletes immediately and irreversibly.",
        v => v is >= 0 and <= MaxDeletionGraceDays ? null : $"Choose 0 to {MaxDeletionGraceDays} days.");
}

public static partial class ShareSettings
{
    public const int MaxDeletionGraceDays = SecuritySettingDefinitions.MaxDeletionGraceDays;

    public static ShareSetting<TwoFactorPolicy> TwoFactorPolicy => SecuritySettingDefinitions.TwoFactorPolicy;

    public static ShareSetting<int> DeletionGraceDays => SecuritySettingDefinitions.DeletionGraceDays;
}
