using Metashare.Core.Errors;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// Acquisition, replacement, transfer, and release of record locks, used by submission, revision, withdrawal,
/// closure, and publication. <c>record_locks</c> has the record ID as primary key, so two open submissions can never
/// lock the same record. Callers lock the affected record rows <c>FOR UPDATE</c> in ID order first; the insert with
/// <c>ON CONFLICT DO NOTHING</c> then detects every lock held elsewhere, and a shortfall rolls back the caller's
/// transaction, so locks are acquired all together or not at all.
/// </summary>
public sealed class RecordLockService(MetashareDbContext db, TimeProvider clock)
{
    /// <summary>Locks the record rows in a fixed order, so concurrent writers serialize without deadlocks.</summary>
    public async Task LockRowsAsync(IEnumerable<string> recordIds, CancellationToken cancellationToken)
    {
        var ids = recordIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (ids.Length > 0)
        {
            await db.Database.ExecuteSqlAsync($"SELECT id FROM records WHERE id = ANY({ids}) ORDER BY id FOR UPDATE", cancellationToken);
        }
    }

    /// <summary>
    /// Locks <paramref name="updateIds"/> <c>FOR UPDATE</c> and <paramref name="shareIds"/> <c>FOR SHARE</c>, one row at a
    /// time in one global ID order, so a publication that links to a record serializes with its archival (which locks
    /// it <c>FOR UPDATE</c>) and concurrent writers still cannot deadlock. A record in both sets is locked for update.
    /// </summary>
    public async Task LockRowsAsync(IEnumerable<string> updateIds, IEnumerable<string> shareIds, CancellationToken cancellationToken)
    {
        var update = updateIds.ToHashSet(StringComparer.Ordinal);
        var share = shareIds.Where(id => !update.Contains(id)).ToHashSet(StringComparer.Ordinal);
        if (share.Count == 0)
        {
            await LockRowsAsync(update, cancellationToken);
            return;
        }
        foreach (var id in update.Concat(share).Order(StringComparer.Ordinal))
        {
            if (update.Contains(id))
            {
                await db.Database.ExecuteSqlAsync($"SELECT id FROM records WHERE id = {id} FOR UPDATE", cancellationToken);
            }
            else
            {
                await db.Database.ExecuteSqlAsync($"SELECT id FROM records WHERE id = {id} FOR SHARE", cancellationToken);
            }
        }
    }

    /// <summary>
    /// Makes the submission hold exactly <paramref name="recordIds"/>: releases locks it no longer needs and acquires
    /// the new ones. Throws <c>records_locked</c> with the blocked record IDs, never naming the other submission.
    /// </summary>
    public async Task SetAsync(Guid submissionId, IReadOnlyCollection<string> recordIds, CancellationToken cancellationToken)
    {
        var wanted = recordIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        await db.Set<RecordLockEntity>()
            .Where(l => l.SubmissionId == submissionId && !wanted.Contains(l.RecordId))
            .ExecuteDeleteAsync(cancellationToken);
        var now = clock.GetUtcNow();
        foreach (var id in wanted)
        {
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO record_locks (record_id, submission_id, acquired_at) VALUES ({id}, {submissionId}, {now}) ON CONFLICT (record_id) DO NOTHING",
                cancellationToken);
        }
        var blocked = await db.Set<RecordLockEntity>().AsNoTracking()
            .Where(l => wanted.Contains(l.RecordId) && l.SubmissionId != submissionId)
            .Select(l => l.RecordId)
            .ToListAsync(cancellationToken);
        if (blocked.Count > 0)
        {
            throw Locked(blocked.Order(StringComparer.Ordinal).ToList());
        }
    }

    /// <summary>Releases every lock of the submission.</summary>
    public Task<int> ReleaseAsync(Guid submissionId, CancellationToken cancellationToken) =>
        db.Set<RecordLockEntity>().Where(l => l.SubmissionId == submissionId).ExecuteDeleteAsync(cancellationToken);

    /// <summary>Moves every lock of one submission to another, for later workflows that replace a submission.</summary>
    public Task<int> TransferAsync(Guid fromSubmissionId, Guid toSubmissionId, CancellationToken cancellationToken) =>
        db.Set<RecordLockEntity>().Where(l => l.SubmissionId == fromSubmissionId)
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.SubmissionId, toSubmissionId), cancellationToken);

    public static MetashareException Locked(IReadOnlyList<string?> recordIds) =>
        new(ErrorKind.Conflict, "records_locked",
            "Another open submission is changing one or more of these records. Try again after it is decided.")
        {
            Details = new Dictionary<string, object?> { ["recordIds"] = recordIds },
        };
}
