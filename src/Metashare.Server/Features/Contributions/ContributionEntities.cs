using Metashare.Core.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Contributions;

public sealed class DraftEntity
{
    public Guid Id { get; set; }

    public Guid AuthorId { get; set; }

    /// <summary>Optimistic concurrency token, raised by every content change.</summary>
    public int Version { get; set; }

    /// <summary>The proposal document as JSON, stored as <c>jsonb</c>.</summary>
    public string Proposal { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The last content change.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>
    /// The comparison data per edited record as JSON: <c>{ "ref": { "revision": 3, "fields": { ... } } }</c> with the
    /// base values of the fields the draft changes (see <c>DraftBases</c>).
    /// </summary>
    public string Bases { get; set; } = "{}";
}

public sealed class DraftRecordEntity
{
    public Guid DraftId { get; set; }

    public Guid AuthorId { get; set; }

    public string RecordId { get; set; } = "";
}

public static class SubmissionStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";
    public const string Closed = "closed";

    public static bool IsKnown(string? status) => status is Pending or Approved or Rejected or Withdrawn or Closed;
}

public sealed class SubmissionEntity
{
    public Guid Id { get; set; }

    public Guid AuthorId { get; set; }

    public Role AuthorRole { get; set; }

    public string Status { get; set; } = SubmissionStatuses.Pending;

    public int CurrentRevision { get; set; }

    public DateTimeOffset SubmittedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    public Guid? DecidedBy { get; set; }

    public string? DecisionKind { get; set; }

    public string? DecisionReason { get; set; }

    public string? DecisionComment { get; set; }

    public int? DecidedRevision { get; set; }

    /// <summary>Proposal references mapped to published record IDs after approval, as JSON.</summary>
    public string? RecordIds { get; set; }

    /// <summary>Why a withdrawn or closed submission ended, such as <c>withdrawn</c> or <c>correction_deadline</c>.</summary>
    public string? ClosedReason { get; set; }

    /// <summary>Whether the current revision carries potential duplicates for reviewers.</summary>
    public bool HasPotentialDuplicates { get; set; }
}

public sealed class SubmissionRevisionEntity
{
    public Guid SubmissionId { get; set; }

    public int Revision { get; set; }

    public string Proposal { get; set; } = "{}";

    /// <summary>The comparison the author confirmed, as JSON.</summary>
    public string Comparison { get; set; } = "[]";

    /// <summary>The potential duplicates found for this revision, as JSON, with the author's explanations.</summary>
    public string Duplicates { get; set; } = "[]";

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A name of a record an open submission creates or renames, for duplicate checks against pending work.</summary>
public sealed class SubmissionNameEntity
{
    public Guid SubmissionId { get; set; }

    public string Ref { get; set; } = "";

    public short Position { get; set; }

    public string RecordType { get; set; } = "";

    public string Name { get; set; } = "";

    public string NameKey { get; set; } = "";

    public string MatchKey { get; set; } = "";

    public string? UniqueScope { get; set; }

    public string? UniqueKey { get; set; }
}

public sealed class RecordLockEntity
{
    public string RecordId { get; set; } = "";

    public Guid SubmissionId { get; set; }

    public DateTimeOffset AcquiredAt { get; set; }
}

internal sealed class ContributionEntityConfiguration :
    IEntityTypeConfiguration<DraftEntity>,
    IEntityTypeConfiguration<DraftRecordEntity>,
    IEntityTypeConfiguration<SubmissionEntity>,
    IEntityTypeConfiguration<SubmissionRevisionEntity>,
    IEntityTypeConfiguration<RecordLockEntity>,
    IEntityTypeConfiguration<SubmissionNameEntity>
{
    public void Configure(EntityTypeBuilder<DraftEntity> builder)
    {
        builder.ToTable("drafts");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Proposal).HasColumnType("jsonb");
        builder.Property(d => d.Bases).HasColumnType("jsonb");
    }

    public void Configure(EntityTypeBuilder<DraftRecordEntity> builder)
    {
        builder.ToTable("draft_records");
        builder.HasKey(d => new { d.DraftId, d.RecordId });
    }

    public void Configure(EntityTypeBuilder<SubmissionEntity> builder)
    {
        builder.ToTable("submissions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.AuthorRole).HasConversion(r => r.ToWire(), s => Roles.Parse(s));
        builder.Property(s => s.RecordIds).HasColumnType("jsonb");
    }

    public void Configure(EntityTypeBuilder<SubmissionRevisionEntity> builder)
    {
        builder.ToTable("submission_revisions");
        builder.HasKey(r => new { r.SubmissionId, r.Revision });
        builder.Property(r => r.Proposal).HasColumnType("jsonb");
        builder.Property(r => r.Comparison).HasColumnType("jsonb");
        builder.Property(r => r.Duplicates).HasColumnType("jsonb");
    }

    public void Configure(EntityTypeBuilder<SubmissionNameEntity> builder)
    {
        builder.ToTable("submission_names");
        builder.HasKey(n => new { n.SubmissionId, n.Ref, n.Position });
    }

    public void Configure(EntityTypeBuilder<RecordLockEntity> builder)
    {
        builder.ToTable("record_locks");
        builder.HasKey(l => l.RecordId);
    }
}
