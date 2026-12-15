using Metashare.Core.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Members;

public sealed class MemberEntity
{
    public Guid Id { get; set; }

    public string Username { get; set; } = "";

    public string UsernameNormalized { get; set; } = "";

    public string? DisplayName { get; set; }

    /// <summary>The short bio of the community profile (decision record 0028).</summary>
    public string? Bio { get; set; }

    public string? Email { get; set; }

    public string? EmailNormalized { get; set; }

    /// <summary>When the current address was verified. Changing the address requires verifying the new one.</summary>
    public DateTimeOffset? EmailVerifiedAt { get; set; }

    public string PasswordHash { get; set; } = "";

    public Role Role { get; set; }

    /// <summary>
    /// Account state: <c>active</c>, <c>deletion_pending</c> during the grace period, or <c>deleted</c> for a tombstone
    /// without personal data. A suspension is a time range on top of the state, see <see cref="IsSuspendedAt"/>.
    /// </summary>
    public string Status { get; set; } = MemberStatus.Active;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastSignInAt { get; set; }

    public DateTimeOffset PasswordChangedAt { get; set; }

    /// <summary>When the current suspension started, or null. A suspension without an end lasts until lifted.</summary>
    public DateTimeOffset? SuspendedAt { get; set; }

    public DateTimeOffset? SuspendedUntil { get; set; }

    public Guid? SuspendedBy { get; set; }

    public DateTimeOffset? DeletionRequestedAt { get; set; }

    /// <summary>When a pending deletion becomes final. Set exactly while the state is <c>deletion_pending</c>.</summary>
    public DateTimeOffset? DeletionDueAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>The active authenticator secret, encrypted with the Data Protection key ring.</summary>
    public string? TotpSecret { get; set; }

    public DateTimeOffset? TotpEnabledAt { get; set; }

    /// <summary>The last accepted TOTP time step. Codes of this or an earlier step are refused.</summary>
    public long? TotpLastStep { get; set; }

    /// <summary>A secret awaiting its first code during enrollment, encrypted like <see cref="TotpSecret"/>.</summary>
    public string? TotpPendingSecret { get; set; }

    public DateTimeOffset? TotpPendingAt { get; set; }

    /// <summary>Set by an emergency recovery that reset the authenticator: enrollment is required under any policy.</summary>
    public bool TwoFactorResetRequired { get; set; }

    public bool TwoFactorEnabled => TotpSecret is not null;

    public bool IsDeleted => Status == MemberStatus.Deleted;

    /// <summary>Whether a suspension applies at the given time. A timed suspension ends by the clock alone.</summary>
    public bool IsSuspendedAt(DateTimeOffset now) => SuspendedAt is not null && (SuspendedUntil is null || SuspendedUntil > now);

    /// <summary>Whether the account can be used at the given time: active state and not suspended.</summary>
    public bool IsActiveAt(DateTimeOffset now) => Status == MemberStatus.Active && !IsSuspendedAt(now);

    /// <summary>The name to show for this account. A deleted account shows as <c>Deleted User</c>.</summary>
    public string PublicName => IsDeleted ? MemberStatus.DeletedUserName : Username;
}

public static class MemberStatus
{
    public const string Active = "active";

    /// <summary>The member confirmed deletion. They can authenticate only to cancel until the deadline.</summary>
    public const string DeletionPending = "deletion_pending";

    /// <summary>A tombstone: the account's personal data is gone, its ID stays for attribution.</summary>
    public const string Deleted = "deleted";

    /// <summary>How every view shows a deleted account. Tombstones also store it as their username.</summary>
    public const string DeletedUserName = "Deleted User";
}

internal sealed class MemberEntityConfiguration : IEntityTypeConfiguration<MemberEntity>
{
    public void Configure(EntityTypeBuilder<MemberEntity> builder)
    {
        builder.ToTable("members");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Role).HasConversion(r => r.ToWire(), s => Roles.Parse(s));
        builder.Ignore(m => m.TwoFactorEnabled);
        builder.Ignore(m => m.IsDeleted);
        builder.Ignore(m => m.PublicName);
    }
}
