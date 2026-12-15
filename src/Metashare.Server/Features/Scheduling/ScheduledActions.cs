using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Scheduling;

public sealed class ScheduledActionEntity
{
    public long Id { get; set; }

    public string Kind { get; set; } = "";

    public string SubjectId { get; set; } = "";

    public long SubjectRevision { get; set; }

    /// <summary>Among overdue actions, higher priority runs first, so a closure runs before the reminder it makes obsolete.</summary>
    public short Priority { get; set; }

    public DateTimeOffset DueAt { get; set; }

    public string State { get; set; } = ScheduledActionState.Pending;

    /// <summary>For finished rows: <c>done</c> or <c>obsolete</c> as reported by the handler.</summary>
    public string? Outcome { get; set; }

    /// <summary>Optional JSON with details the handler needs, stored as <c>jsonb</c>.</summary>
    public string? Payload { get; set; }

    public int Attempts { get; set; }

    /// <summary>The exception type of the last failure. Never a message with data.</summary>
    public string? LastError { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}

internal sealed class ScheduledActionEntityConfiguration : IEntityTypeConfiguration<ScheduledActionEntity>
{
    public void Configure(EntityTypeBuilder<ScheduledActionEntity> builder)
    {
        builder.ToTable("scheduled_actions");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedOnAdd();
        builder.Property(a => a.Payload).HasColumnType("jsonb");
    }
}

public static class ScheduledActionState
{
    public const string Pending = "pending";
    public const string Done = "done";
    public const string Cancelled = "cancelled";
}

public enum ScheduledActionOutcome
{
    /// <summary>The handler acted.</summary>
    Done,

    /// <summary>The handler rechecked the subject and found nothing to do, for example after a resubmission.</summary>
    Obsolete,

    /// <summary>
    /// The action cannot run yet, for example because its author is restricted. The handler moved
    /// <see cref="ScheduledActionEntity.DueAt"/> to the next check, and the action stays pending.
    /// </summary>
    Postponed,
}

/// <summary>
/// Handles one kind of scheduled action. The runner calls it inside a transaction with the row locked. The handler
/// must reload the subject, recheck state, revision, permissions, and restrictions, and be idempotent.
/// </summary>
public interface IScheduledActionHandler
{
    string Kind { get; }

    Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken);
}

/// <summary>Schedules and cancels actions inside the caller's transaction (decision record 0005).</summary>
public sealed class ScheduledActionScheduler(MetashareDbContext db, TimeProvider clock)
{
    /// <summary>Inserts a pending action. A second schedule for the same kind and subject revision is ignored.</summary>
    public Task<int> ScheduleAsync(string kind, string subjectId, long subjectRevision, DateTimeOffset dueAt, short priority = 0, string? payloadJson = null, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO scheduled_actions (kind, subject_id, subject_revision, priority, due_at, payload, created_at)
            VALUES ({kind}, {subjectId}, {subjectRevision}, {priority}, {dueAt}, {payloadJson}::jsonb, {now})
            ON CONFLICT (kind, subject_id, subject_revision) DO NOTHING
            """, cancellationToken);
    }

    /// <summary>Cancels pending actions of a kind for a subject, for example when a resubmission makes a deadline obsolete.</summary>
    public Task<int> CancelAsync(string kind, string subjectId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        return db.Set<ScheduledActionEntity>()
            .Where(a => a.Kind == kind && a.SubjectId == subjectId && a.State == ScheduledActionState.Pending)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.State, ScheduledActionState.Cancelled).SetProperty(a => a.CompletedAt, now), cancellationToken);
    }
}
