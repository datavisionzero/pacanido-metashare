using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.HashModeration;

/// <summary>
/// One member's confirmation of one OSHash association. At most one counts per member and association across all
/// clients and keys (a partial unique index). A removed confirmation stays as history and no longer counts. After the
/// member's final deletion <see cref="MemberId"/> is cleared and the confirmation keeps counting anonymously.
/// </summary>
public sealed class HashConfirmationEntity
{
    public long Id { get; set; }

    public long AssociationId { get; set; }

    public Guid? MemberId { get; set; }

    public bool Automatic { get; set; }

    public DateTimeOffset ConfirmedAt { get; set; }

    public DateTimeOffset? RemovedAt { get; set; }

    public Guid? RemovedBy { get; set; }

    public string? RemovalReason { get; set; }
}

public static class HashReportStatuses
{
    public const string Open = "open";
    public const string Dismissed = "dismissed";
    public const string Removed = "removed";
    public const string Reassigned = "reassigned";
    public const string Blocked = "blocked";

    /// <summary>The association ended in another way before a decision; the reporters were informed.</summary>
    public const string Obsolete = "obsolete";
}

public static class HashReportKinds
{
    /// <summary>A member's report with an explanation and an optional suggestion.</summary>
    public const string Report = "report";

    /// <summary>
    /// A member tried to add the OSHash to another video. The conflict was refused, the published match stayed, and the
    /// claim was flagged for reviewers without an explanation; the suggestion is the video the member claimed it for.
    /// </summary>
    public const string Claim = "claim";
}

/// <summary>
/// A member's report that an OSHash identifies the wrong video or version, with an optional suggestion, or a flagged
/// conflicting claim (<see cref="HashReportKinds.Claim"/>). One open row per member and association: a report replaces
/// the member's open claim.
/// </summary>
public sealed class HashReportEntity
{
    public Guid Id { get; set; }

    public long AssociationId { get; set; }

    public Guid? ReporterId { get; set; }

    public string Kind { get; set; } = HashReportKinds.Report;

    /// <summary>The reporter's explanation; null for a claim.</summary>
    public string? Explanation { get; set; }

    public string? SuggestedVideoId { get; set; }

    public string Status { get; set; } = HashReportStatuses.Open;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    public Guid? DecidedBy { get; set; }

    public string? DecisionReason { get; set; }
}

/// <summary>A share-wide block of an OSHash as a known collision. Active while <see cref="LiftedAt"/> is null.</summary>
public sealed class HashBlockEntity
{
    public long Id { get; set; }

    public string Algorithm { get; set; } = "oshash";

    public string Hash { get; set; } = "";

    public string Reason { get; set; } = "";

    public DateTimeOffset BlockedAt { get; set; }

    public Guid? BlockedBy { get; set; }

    /// <summary>The association the block ended, when it was blocked through a report decision.</summary>
    public long? AssociationId { get; set; }

    public DateTimeOffset? LiftedAt { get; set; }

    public Guid? LiftedBy { get; set; }

    public string? LiftReason { get; set; }
}

internal sealed class HashModerationEntityConfiguration :
    IEntityTypeConfiguration<HashConfirmationEntity>,
    IEntityTypeConfiguration<HashReportEntity>,
    IEntityTypeConfiguration<HashBlockEntity>
{
    public void Configure(EntityTypeBuilder<HashConfirmationEntity> builder)
    {
        builder.ToTable("hash_confirmations");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).UseIdentityAlwaysColumn();
    }

    public void Configure(EntityTypeBuilder<HashReportEntity> builder)
    {
        builder.ToTable("hash_reports");
        builder.HasKey(r => r.Id);
    }

    public void Configure(EntityTypeBuilder<HashBlockEntity> builder)
    {
        builder.ToTable("hash_blocks");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).UseIdentityAlwaysColumn();
    }
}
