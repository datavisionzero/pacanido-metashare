using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Profiles;

/// <summary>A published definition of a custom profile by publisher revision.</summary>
public sealed class ProfileRevisionEntity
{
    public string ProfileId { get; set; } = "";

    public long PublisherRevision { get; set; }

    public string Definition { get; set; } = "{}";

    public DateTimeOffset PublishedAt { get; set; }

    public Guid? PublishedBy { get; set; }
}

/// <summary>The Administrators' single working copy of the next profile definition (row ID 1).</summary>
public sealed class ProfileDraftEntity
{
    public const short SingletonId = 1;

    public short Id { get; set; } = SingletonId;

    /// <summary>The ID the profile will have: a new ID when customizing, the active ID when editing, or Standard.</summary>
    public string ProfileId { get; set; } = "";

    /// <summary><c>edit</c>, <c>customize</c>, or <c>standard</c>.</summary>
    public string Mode { get; set; } = "";

    public string BaseProfileId { get; set; } = "";

    public long? BasePublisherRevision { get; set; }

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>The working definition as JSON. It may be incomplete; publication requires a valid one.</summary>
    public string Definition { get; set; } = "{}";

    public int Version { get; set; }

    public Guid? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>An external ID held by a published or archived record, or claimed by an open submission.</summary>
public sealed class ExternalIdClaimEntity
{
    public string RecordType { get; set; } = "";

    public string System { get; set; } = "";

    public string ExternalId { get; set; } = "";

    public string Slot { get; set; } = "";

    /// <summary>The record ID, or the temporary reference of a record the submission creates.</summary>
    public string Ref { get; set; } = "";

    public string? RecordId { get; set; }

    public Guid? SubmissionId { get; set; }

    public DateTimeOffset ClaimedAt { get; set; }
}

internal sealed class ProfileRevisionEntityConfiguration : IEntityTypeConfiguration<ProfileRevisionEntity>
{
    public void Configure(EntityTypeBuilder<ProfileRevisionEntity> builder)
    {
        builder.ToTable("profile_revisions");
        builder.HasKey(r => new { r.ProfileId, r.PublisherRevision });
        builder.Property(r => r.Definition).HasColumnType("jsonb");
    }
}

internal sealed class ProfileDraftEntityConfiguration : IEntityTypeConfiguration<ProfileDraftEntity>
{
    public void Configure(EntityTypeBuilder<ProfileDraftEntity> builder)
    {
        builder.ToTable("profile_drafts");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Definition).HasColumnType("jsonb");
    }
}

internal sealed class ExternalIdClaimEntityConfiguration : IEntityTypeConfiguration<ExternalIdClaimEntity>
{
    public void Configure(EntityTypeBuilder<ExternalIdClaimEntity> builder)
    {
        builder.ToTable("record_external_ids");
        builder.HasKey(c => new { c.RecordType, c.System, c.ExternalId });
    }
}
