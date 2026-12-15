using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.ContentReports;

/// <summary>What a content report or decision is about (vision: community content reports).</summary>
public static class ContentSubjectKinds
{
    public const string Record = "record";
    public const string Field = "field";
    public const string Image = "image";
    public const string Profile = "profile";

    public static bool IsCatalog(string kind) => kind is Record or Field or Image;
}

public static class ContentReportStatuses
{
    public const string Open = "open";
    public const string Dismissed = "dismissed";
    public const string Hidden = "hidden";

    /// <summary>The subject disappeared before a decision, for example a deleted member; the reporters were informed.</summary>
    public const string Closed = "closed";
}

public static class ContentDecisionOutcomes
{
    public const string Dismissed = "dismissed";
    public const string Hidden = "hidden";
}

/// <summary>A member's report of catalog content or a member profile, with a short explanation.</summary>
public sealed class ContentReportEntity
{
    public Guid Id { get; set; }

    public Guid? ReporterId { get; set; }

    public string SubjectKind { get; set; } = "";

    public string SubjectKey { get; set; } = "";

    public string? RecordId { get; set; }

    /// <summary>The record revision the reporter saw, so reviewers know exactly which content was reported.</summary>
    public int? RecordRevision { get; set; }

    public string? Field { get; set; }

    public string? ImageUseId { get; set; }

    public Guid? MemberId { get; set; }

    public string Explanation { get; set; } = "";

    public string Status { get; set; } = ContentReportStatuses.Open;

    public string? ClosedReason { get; set; }

    public Guid? DecisionId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }
}

/// <summary>One decision on every open report of a subject: dismissal, or a restriction. A restriction can be reversed.</summary>
public sealed class ContentDecisionEntity
{
    public Guid Id { get; set; }

    public string SubjectKind { get; set; } = "";

    public string SubjectKey { get; set; } = "";

    public string? RecordId { get; set; }

    public int? RecordRevision { get; set; }

    public string? Field { get; set; }

    public string? ImageUseId { get; set; }

    public Guid? MemberId { get; set; }

    public string Outcome { get; set; } = ContentDecisionOutcomes.Dismissed;

    public string Reason { get; set; } = "";

    public Guid? DecidedBy { get; set; }

    public DateTimeOffset DecidedAt { get; set; }

    public DateTimeOffset? ReversedAt { get; set; }

    public Guid? ReversedBy { get; set; }

    public string? ReversalReason { get; set; }
}

public static class RestrictionScopes
{
    public const string Record = "record";
    public const string Field = "field";
    public const string Image = "image";
    public const string Profile = "profile";
}

/// <summary>
/// What a hidden decision restricts: a whole record, the digests of hidden values in one field, one image use, or the
/// display name of a member profile. Active while <see cref="LiftedAt"/> is null.
/// </summary>
public sealed class ContentRestrictionEntity
{
    public long Id { get; set; }

    public Guid DecisionId { get; set; }

    public string Scope { get; set; } = "";

    public string? RecordId { get; set; }

    public string? Field { get; set; }

    public string[] ValueDigests { get; set; } = [];

    public string? ImageUseId { get; set; }

    /// <summary>Whether this restriction hid the image use. A reversal reveals only what it hid itself.</summary>
    public bool HidImage { get; set; }

    public Guid? MemberId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LiftedAt { get; set; }

    public Guid? LiftedBy { get; set; }
}

public sealed class ContentReportConfiguration :
    IEntityTypeConfiguration<ContentReportEntity>,
    IEntityTypeConfiguration<ContentDecisionEntity>,
    IEntityTypeConfiguration<ContentRestrictionEntity>
{
    public void Configure(EntityTypeBuilder<ContentReportEntity> builder)
    {
        builder.ToTable("content_reports");
        builder.HasKey(r => r.Id);
    }

    public void Configure(EntityTypeBuilder<ContentDecisionEntity> builder)
    {
        builder.ToTable("content_decisions");
        builder.HasKey(d => d.Id);
    }

    public void Configure(EntityTypeBuilder<ContentRestrictionEntity> builder)
    {
        builder.ToTable("content_restrictions");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedOnAdd();
    }
}
