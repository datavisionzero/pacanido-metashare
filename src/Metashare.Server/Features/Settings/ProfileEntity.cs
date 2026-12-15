using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Settings;

/// <summary>A metadata profile known to the share. The active one is named by the <c>profile.active_id</c> setting.</summary>
public sealed class ProfileEntity
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public long? PublisherRevision { get; set; }

    /// <summary>The profile definition as JSON text, stored as <c>jsonb</c>.</summary>
    public string Definition { get; set; } = "{}";

    public string Source { get; set; } = "builtin";

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the current definition, name, or description was published. Null for the built-in profile.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    public Guid? PublishedBy { get; set; }
}

internal sealed class ProfileEntityConfiguration : IEntityTypeConfiguration<ProfileEntity>
{
    public void Configure(EntityTypeBuilder<ProfileEntity> builder)
    {
        builder.ToTable("profiles");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Definition).HasColumnType("jsonb");
    }
}
