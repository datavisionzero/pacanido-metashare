namespace Metashare.Core.Invitations;

public enum InvitationStatus
{
    Pending,
    Redeemed,
    Expired,
    Revoked,
}

/// <summary>Invitation rules. Status is computed from stored timestamps, so expiry never depends on cleanup.</summary>
public static class InvitationRules
{
    public const int DefaultValidityDays = 7;
    public const int MinValidityDays = 1;
    public const int MaxValidityDays = 90;

    public static InvitationStatus StatusAt(DateTimeOffset expiresAt, DateTimeOffset? redeemedAt, DateTimeOffset? revokedAt, DateTimeOffset now)
    {
        if (redeemedAt is not null)
        {
            return InvitationStatus.Redeemed;
        }
        if (revokedAt is not null)
        {
            return InvitationStatus.Revoked;
        }
        return now >= expiresAt ? InvitationStatus.Expired : InvitationStatus.Pending;
    }

    public static string ToWire(this InvitationStatus status) => status switch
    {
        InvitationStatus.Pending => "pending",
        InvitationStatus.Redeemed => "redeemed",
        InvitationStatus.Expired => "expired",
        InvitationStatus.Revoked => "revoked",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };
}
