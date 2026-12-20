using System.Data.Common;
using System.Runtime.CompilerServices;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Npgsql;

namespace Metashare.Server.Features.Contributions;

/// <summary>One entry of the submission event journal behind the Contribution API status feed (decision record 0022).</summary>
public sealed class SubmissionEventEntity
{
    public long Seq { get; set; }

    /// <summary>The submission's author, whose feed shows the event.</summary>
    public Guid MemberId { get; set; }

    public Guid SubmissionId { get; set; }

    public string Kind { get; set; } = "";

    public int? Revision { get; set; }

    public Guid? CommentId { get; set; }

    public DateTimeOffset At { get; set; }
}

internal sealed class SubmissionEventEntityConfiguration : IEntityTypeConfiguration<SubmissionEventEntity>
{
    public void Configure(EntityTypeBuilder<SubmissionEventEntity> builder)
    {
        builder.ToTable("submission_events");
        builder.HasKey(e => e.Seq);
        builder.Property(e => e.Seq).ValueGeneratedOnAdd();
    }
}

/// <summary>
/// The kinds of submission events. The contract reserves <c>published</c> and nothing emits it: a direct publication
/// creates no submission, so it has no events and appears in neither the submission list nor the status feed.
/// </summary>
public static class SubmissionEventKinds
{
    public const string Submitted = "submitted";
    public const string Revised = "revised";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string ChangesRequested = "changes_requested";
    public const string ManualReviewRequired = "manual_review_required";
    public const string IssuesFound = "issues_found";
    public const string CorrectionReminder = "correction_reminder";
    public const string Withdrawn = "withdrawn";
    public const string Closed = "closed";
    public const string CommentAdded = "comment_added";
    public const string Deleted = "deleted";
}

/// <summary>
/// Records what happens to a member's submissions for the status feed. Callers record an event inside the write's
/// transaction; the entries are written when that transaction commits, after taking one transaction-level advisory
/// lock, so the journal's sequence follows commit order and a feed reader never skips an entry that commits late.
/// A rolled-back write leaves no entry. Only identifiers, the kind, the revision, and a comment ID are kept.
/// </summary>
public sealed class SubmissionEvents(MetashareDbContext db, TimeProvider clock)
{
    /// <summary>The advisory lock key that serializes journal writers at commit.</summary>
    internal const long JournalLock = 0x4d53_4a52_4e4c_0001;

    private static readonly ConditionalWeakTable<DbContext, List<SubmissionEventEntity>> Pending = new();

    public void Record(Guid memberId, Guid submissionId, string kind, int? revision = null, Guid? commentId = null)
    {
        var entry = new SubmissionEventEntity
        {
            MemberId = memberId,
            SubmissionId = submissionId,
            Kind = kind,
            Revision = revision,
            CommentId = commentId,
            At = clock.GetUtcNow(),
        };
        // Inside a transaction the entry is written at commit; otherwise with the next saved change.
        Pending.GetOrCreateValue(db).Add(entry);
    }

    /// <summary>
    /// Writes the pending entries of a context: inside its committing transaction, or without a transaction as one
    /// statement of its own after a saved change.
    /// </summary>
    internal static async Task FlushAsync(DbContext context, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        if (!Pending.TryGetValue(context, out var entries) || entries.Count == 0)
        {
            return;
        }
        var batch = entries.ToList();
        entries.Clear();
        var connection = (NpgsqlConnection)(transaction?.Connection ?? context.Database.GetDbConnection());
        var opened = false;
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
            opened = true;
        }
        await using var command = connection.CreateCommand();
        command.Transaction = (NpgsqlTransaction?)transaction;
        var values = new List<string>();
        command.Parameters.Add(new NpgsqlParameter("lock", JournalLock));
        for (var i = 0; i < batch.Count; i++)
        {
            var e = batch[i];
            values.Add($"(@m{i}, @s{i}, @k{i}, @r{i}, @c{i}, @a{i})");
            command.Parameters.Add(new NpgsqlParameter($"m{i}", e.MemberId));
            command.Parameters.Add(new NpgsqlParameter($"s{i}", e.SubmissionId));
            command.Parameters.Add(new NpgsqlParameter($"k{i}", e.Kind));
            command.Parameters.Add(new NpgsqlParameter($"r{i}", (object?)e.Revision ?? DBNull.Value) { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer });
            command.Parameters.Add(new NpgsqlParameter($"c{i}", (object?)e.CommentId ?? DBNull.Value) { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid });
            command.Parameters.Add(new NpgsqlParameter($"a{i}", e.At));
        }
        // The lock is held until the commit that follows, so later writers wait and get higher sequence numbers.
        command.CommandText = $"""
            WITH l AS (SELECT pg_advisory_xact_lock(@lock))
            INSERT INTO submission_events (member_id, submission_id, kind, revision, comment_id, at)
            SELECT v.* FROM (VALUES {string.Join(", ", values)}) AS v(member_id, submission_id, kind, revision, comment_id, at), l
            """;
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync();
            }
        }
    }

    internal static void Discard(DbContext context)
    {
        if (Pending.TryGetValue(context, out var entries))
        {
            entries.Clear();
        }
    }
}

/// <summary>Writes the pending submission events of a transaction right before it commits, and drops them on rollback.</summary>
public sealed class SubmissionEventInterceptor : DbTransactionInterceptor, ISaveChangesInterceptor
{
    public async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context && context.Database.CurrentTransaction is null)
        {
            await SubmissionEvents.FlushAsync(context, null, cancellationToken);
        }
        return result;
    }

    public int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (eventData.Context is { } context && context.Database.CurrentTransaction is null)
        {
            SubmissionEvents.FlushAsync(context, null, CancellationToken.None).GetAwaiter().GetResult();
        }
        return result;
    }

    /// <summary>A transaction disposed without commit or rollback leaves nothing behind for the next one.</summary>
    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        if (eventData.Context is { } context)
        {
            SubmissionEvents.Discard(context);
        }
        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        TransactionStarted(connection, eventData, result);
        return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context)
        {
            await SubmissionEvents.FlushAsync(context, transaction, cancellationToken);
        }
        return result;
    }

    public override InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        if (eventData.Context is { } context)
        {
            SubmissionEvents.FlushAsync(context, transaction, CancellationToken.None).GetAwaiter().GetResult();
        }
        return result;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (eventData.Context is { } context)
        {
            SubmissionEvents.Discard(context);
        }
    }

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        TransactionRolledBack(transaction, eventData);
        return Task.CompletedTask;
    }

    public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData)
    {
        if (eventData.Context is { } context)
        {
            SubmissionEvents.Discard(context);
        }
    }

    public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        TransactionFailed(transaction, eventData);
        return Task.CompletedTask;
    }
}
