using Metashare.Core.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Catalog;

public static class RecordStates
{
    public const string Published = "published";

    /// <summary>Removed from the published catalog, search, and the Metadata Source API; see <c>ArchiveService</c>.</summary>
    public const string Archived = "archived";

    /// <summary>Permanently deleted by archive retention. The row stays so the ID is never reused; nothing else remains.</summary>
    public const string Deleted = "deleted";

    /// <summary>Merged into another record of the same type. The ID resolves to the survivor through <c>record_merges</c>.</summary>
    public const string Retired = "retired";
}

public static class RevisionKinds
{
    public const string Direct = "direct";
    public const string Manual = "manual";
    public const string Automatic = "automatic";

    /// <summary>Written by a merge of published duplicates: the survivor and each record whose link was repointed.</summary>
    public const string Merge = "merge";
}

public sealed class RecordEntity
{
    public string Id { get; set; } = "";

    /// <summary>The record type wire name, for example <c>video</c>.</summary>
    public string Type { get; set; } = "";

    public string State { get; set; } = RecordStates.Published;

    public int Revision { get; set; }

    /// <summary>The current document as JSON, stored as <c>jsonb</c>.</summary>
    public string Document { get; set; } = "{}";

    public string SortKey { get; set; } = "";

    public DateOnly? PublishedOn { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class RecordRevisionEntity
{
    public string RecordId { get; set; } = "";

    public int Revision { get; set; }

    /// <summary>The complete snapshot, or null once the revision expired and keeps only its minimal attribution.</summary>
    public string? Document { get; set; } = "{}";

    /// <summary>One of <see cref="RevisionKinds"/>, or null once the revision expired.</summary>
    public string? Kind { get; set; } = RevisionKinds.Direct;

    public Guid? AuthorId { get; set; }

    public Guid? ReviewerId { get; set; }

    public Guid? SubmissionId { get; set; }

    public int? SubmissionRevision { get; set; }

    public DateTimeOffset PublishedAt { get; set; }

    /// <summary>When the detailed data was removed, 30 days after publication once the revision was no longer current.</summary>
    public DateTimeOffset? ExpiredAt { get; set; }

    /// <summary>
    /// What the change did to the video's file versions (<see cref="VersionChanges"/>), or null. Detailed data that
    /// expires with the document.
    /// </summary>
    public string? VersionChanges { get; set; }

    /// <summary>
    /// The metadata profile the document was written under, or null for a revision published before the share recorded
    /// it and before its last profile switch, whose profile is unknown. A database trigger fills in the active profile
    /// when a writer leaves it empty.
    /// </summary>
    public string? ProfileId { get; set; }

    /// <summary>The publisher revision of <see cref="ProfileId"/> when known; null for Standard and for backfilled revisions.</summary>
    public long? ProfileRevision { get; set; }
}

public sealed class RecordNameEntity
{
    public string RecordId { get; set; } = "";

    public short Position { get; set; }

    public string RecordType { get; set; } = "";

    public string Name { get; set; } = "";

    public string NameKey { get; set; } = "";

    /// <summary>The matching key of the shared name rules (<c>NameNormalizer.MatchKey</c>).</summary>
    public string MatchKey { get; set; } = "";

    public string? UniqueScope { get; set; }

    public string? UniqueKey { get; set; }
}

public sealed class RecordLinkEntity
{
    public string RecordId { get; set; } = "";

    public string Kind { get; set; } = "";

    public string TargetId { get; set; } = "";

    public int Position { get; set; }
}

public static class VersionStates
{
    public const string Published = "published";

    /// <summary>The version's OSHash association ended, so the version no longer counts or appears.</summary>
    public const string Removed = "removed";
}

public sealed class VideoVersionEntity
{
    public string VideoId { get; set; } = "";

    public string Id { get; set; } = "";

    public string? Label { get; set; }

    public long? FileSize { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    public double? DurationSeconds { get; set; }

    public string State { get; set; } = VersionStates.Published;

    public Guid? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public static class AssociationStates
{
    /// <summary>Answers lookups while the video is published and reserves the hash while it is archived.</summary>
    public const string Live = "live";

    public const string Removed = "removed";
}

/// <summary>How an association ended: removed (a report decision, a deleted version, cleanup), reassigned, or blocked.</summary>
public static class AssociationEndKinds
{
    public const string Removed = "removed";
    public const string Reassigned = "reassigned";
    public const string Blocked = "blocked";

    /// <summary>Archive retention deleted the archived video and released the reservation.</summary>
    public const string Released = "released";
}

public sealed class HashAssociationEntity
{
    public long Id { get; set; }

    public string Algorithm { get; set; } = "oshash";

    public string Hash { get; set; } = "";

    public string VideoId { get; set; } = "";

    public string VersionId { get; set; } = "";

    public string State { get; set; } = AssociationStates.Live;

    public Guid? SuppliedBy { get; set; }

    public Role SupplierRole { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>The Moderator, Administrator, or author whose decision ended the association.</summary>
    public Guid? EndedBy { get; set; }

    /// <summary>One of <see cref="AssociationEndKinds"/> once the association ended.</summary>
    public string? EndedKind { get; set; }

    /// <summary>The reviewer's written reason, when the association ended through a moderation decision.</summary>
    public string? EndedReason { get; set; }
}

internal sealed class CatalogEntityConfiguration :
    IEntityTypeConfiguration<RecordEntity>,
    IEntityTypeConfiguration<RecordRevisionEntity>,
    IEntityTypeConfiguration<RecordNameEntity>,
    IEntityTypeConfiguration<RecordLinkEntity>,
    IEntityTypeConfiguration<VideoVersionEntity>,
    IEntityTypeConfiguration<HashAssociationEntity>
{
    public void Configure(EntityTypeBuilder<RecordEntity> builder)
    {
        builder.ToTable("records");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Document).HasColumnType("jsonb");
    }

    public void Configure(EntityTypeBuilder<RecordRevisionEntity> builder)
    {
        builder.ToTable("record_revisions");
        builder.HasKey(r => new { r.RecordId, r.Revision });
        builder.Property(r => r.Document).HasColumnType("jsonb");
        builder.Property(r => r.VersionChanges).HasColumnType("jsonb");
    }

    public void Configure(EntityTypeBuilder<RecordNameEntity> builder)
    {
        builder.ToTable("record_names");
        builder.HasKey(n => new { n.RecordId, n.Position });
    }

    public void Configure(EntityTypeBuilder<RecordLinkEntity> builder)
    {
        builder.ToTable("record_links");
        builder.HasKey(l => new { l.RecordId, l.Kind, l.TargetId });
    }

    public void Configure(EntityTypeBuilder<VideoVersionEntity> builder)
    {
        builder.ToTable("video_versions");
        builder.HasKey(v => new { v.VideoId, v.Id });
    }

    public void Configure(EntityTypeBuilder<HashAssociationEntity> builder)
    {
        builder.ToTable("hash_associations");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).UseIdentityAlwaysColumn();
        builder.Property(a => a.SupplierRole).HasConversion(r => r.ToWire(), s => Roles.Parse(s));
    }
}
