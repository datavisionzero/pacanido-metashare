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

    public string? Email { get; set; }

    public string? EmailNormalized { get; set; }

    /// <summary>When the current address was verified. Changing the address requires verifying the new one.</summary>
    public DateTimeOffset? EmailVerifiedAt { get; set; }

    public string PasswordHash { get; set; } = "";

    public Role Role { get; set; }

    /// <summary>Account state. Only <c>active</c> exists so far; suspension and deletion add states later.</summary>
    public string Status { get; set; } = MemberStatus.Active;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastSignInAt { get; set; }

    public DateTimeOffset PasswordChangedAt { get; set; }
}

public static class MemberStatus
{
    public const string Active = "active";
}

internal sealed class MemberEntityConfiguration : IEntityTypeConfiguration<MemberEntity>
{
    public void Configure(EntityTypeBuilder<MemberEntity> builder)
    {
        builder.ToTable("members");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Role).HasConversion(r => r.ToWire(), s => Roles.Parse(s));
    }
}
