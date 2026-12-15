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

    /// <summary>The unsuccessful submission this draft was copied from. Submitting it needs a manual decision.</summary>
    public Guid? SourceSubmissionId { get; set; }

    /// <summary>The profile the draft's profile-dependent values were written under. Null means the active profile.</summary>
    public string? ProfileId { get; set; }

    public long? ProfileRevision { get; set; }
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

    /// <summary><c>awaiting_review</c> in the queue, or <c>awaiting_corrections</c> after Request Changes.</summary>
    public string Phase { get; set; } = SubmissionPhases.AwaitingReview;

    /// <summary>Why the current revision needs a manual decision, or <c>automatic_approval</c> while a timer runs.</summary>
    public string? ReviewReason { get; set; }

    /// <summary>A requirement for a manual decision that holds for all later revisions (see <c>ReviewReasons.Sticky</c>).</summary>
    public string? ManualReviewRequirement { get; set; }

    /// <summary>The stored deadline of the current revision's automatic approval, or null when no timer runs.</summary>
    public DateTimeOffset? AutoApproveAt { get; set; }

    /// <summary>How often a reviewer requested changes. Also the subject revision of the correction timers.</summary>
    public int ChangesRequestedCount { get; set; }

    public DateTimeOffset? ChangesRequestedAt { get; set; }

    public Guid? ChangesRequestedBy { get; set; }

    public string? ChangesRequestedReason { get; set; }

    public DateTimeOffset? CorrectionRemindAt { get; set; }

    public DateTimeOffset? CorrectionCloseAt { get; set; }

    /// <summary>The reviewer who last requested changes, preferred for the next revision.</summary>
    public Guid? PreferredReviewerId { get; set; }

    /// <summary>Problems found when the catalog changed under the open submission, as JSON.</summary>
    public string? ReviewIssues { get; set; }

    /// <summary>When an unsuccessful submission is deleted. Reads hide it from then on.</summary>
    public DateTimeOffset? RetainedUntil { get; set; }

    /// <summary>The unsuccessful submission whose work this submission reuses.</summary>
    public Guid? ReusesSubmissionId { get; set; }

    /// <summary>When an approved submission's detailed comparison, proposal content, and feedback were removed, 30 days after the decision.</summary>
    public DateTimeOffset? DetailsExpiredAt { get; set; }
}

public static class SubmissionPhases
{
    public const string AwaitingReview = "awaiting_review";
    public const string AwaitingCorrections = "awaiting_corrections";
}

public static class CommentKinds
{
    public const string Comment = "comment";
    public const string ChangesRequested = "changes_requested";
    public const string Closure = "closure";
}

/// <summary>A comment in a submission's private thread, tied to the revision it was written on.</summary>
public sealed class SubmissionCommentEntity
{
    public Guid Id { get; set; }

    public Guid SubmissionId { get; set; }

    public int Revision { get; set; }

    /// <summary>Null once the author's account is deleted.</summary>
    public Guid? AuthorId { get; set; }

    public string Kind { get; set; } = CommentKinds.Comment;

    public Guid? ParentId { get; set; }

    /// <summary>The proposal reference of the affected record the comment targets, or null for a general comment.</summary>
    public string? TargetRef { get; set; }

    public string? TargetField { get; set; }

    public string? TargetItem { get; set; }

    public string Body { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ReviewQueuePreferencesEntity
{
    public Guid MemberId { get; set; }

    public string Preferences { get; set; } = "{}";

    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ReviewPresenceEntity
{
    public Guid SubmissionId { get; set; }

    public Guid MemberId { get; set; }

    public int Revision { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }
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

    /// <summary>The profile the revision was validated against.</summary>
    public string? ProfileId { get; set; }

    public long? ProfileRevision { get; set; }

    /// <summary>The entry point that wrote the revision: <c>web</c> or <c>api</c>; null for revisions written before it was recorded.</summary>
    public string? Source { get; set; }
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
    IEntityTypeConfiguration<SubmissionNameEntity>,
    IEntityTypeConfiguration<SubmissionCommentEntity>,
    IEntityTypeConfiguration<ReviewQueuePreferencesEntity>,
    IEntityTypeConfiguration<ReviewPresenceEntity>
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
        builder.Property(s => s.ReviewIssues).HasColumnType("jsonb");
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

    public void Configure(EntityTypeBuilder<SubmissionCommentEntity> builder)
    {
        builder.ToTable("submission_comments");
        builder.HasKey(c => c.Id);
    }

    public void Configure(EntityTypeBuilder<ReviewQueuePreferencesEntity> builder)
    {
        builder.ToTable("review_queue_preferences");
        builder.HasKey(p => p.MemberId);
        builder.Property(p => p.Preferences).HasColumnType("jsonb");
    }

    public void Configure(EntityTypeBuilder<ReviewPresenceEntity> builder)
    {
        builder.ToTable("review_presence");
        builder.HasKey(p => new { p.SubmissionId, p.MemberId });
    }
}
