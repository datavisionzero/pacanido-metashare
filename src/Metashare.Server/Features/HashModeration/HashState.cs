using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Archive;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.HashModeration;

/// <summary>
/// Shared checks of OSHash state for every entry point that can make a hash live or end an association: standalone
/// versions, publication of proposals, report decisions, block changes, and the cleanup after misuse. A transaction
/// advisory lock per hash serializes those writers, so a block and an assignment of the same hash can never both
/// commit, and each writer rechecks blocks and live associations after taking it. Lock order: member row, open
/// submissions holding record locks, record rows, hash locks (sorted), association rows, and last, at commit, the lock
/// of the hash index journal (<see cref="HashIndex.HashIndexJournal"/>), under which no other lock is taken.
/// </summary>
public sealed class HashGuard(MetashareDbContext db)
{
    public const string Blocked = "hash_blocked";
    public const string Reserved = "hash_reserved";

    /// <summary>The advisory lock namespace of OSHash writers (the first key of the two-key form).</summary>
    private const int LockNamespace = 1600;

    /// <summary>Takes the transaction advisory lock of each hash in a fixed order. Requires the caller's transaction.</summary>
    public async Task LockAsync(IEnumerable<string> hashes, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Hash locks are held for the caller's transaction.");
        }
        foreach (var hash in hashes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var key = $"{OsHash.Algorithm}:{hash}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockNamespace}, hashtext({key}))", cancellationToken);
        }
    }

    /// <summary>The hashes among <paramref name="hashes"/> that an active block covers.</summary>
    public async Task<IReadOnlySet<string>> BlockedAmongAsync(IReadOnlyCollection<string> hashes, CancellationToken cancellationToken)
    {
        if (hashes.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
        var values = hashes.ToArray();
        var blocked = await db.Set<HashBlockEntity>().AsNoTracking()
            .Where(b => b.Algorithm == OsHash.Algorithm && b.LiftedAt == null && values.Contains(b.Hash))
            .Select(b => b.Hash).ToListAsync(cancellationToken);
        return blocked.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Live associations per video, which is the number of valid versions of each video.</summary>
    public async Task<Dictionary<string, int>> LiveCountsAsync(IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        var ids = videoIds.Distinct(StringComparer.Ordinal).ToArray();
        var counts = await db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => ids.Contains(a.VideoId) && a.State == AssociationStates.Live)
            .GroupBy(a => a.VideoId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, StringComparer.Ordinal, cancellationToken);
        foreach (var id in ids)
        {
            counts.TryAdd(id, 0);
        }
        return counts;
    }

    public static MetashareException BlockedError() =>
        new(ErrorKind.Conflict, Blocked,
            "A Moderator blocked this OSHash as a known collision. It cannot be assigned to any video while the block is active.");

    public static MetashareException ReservedError() =>
        new(ErrorKind.Conflict, Reserved,
            "This OSHash is reserved for a file version of an archived video. Request a reassignment; a Moderator or Administrator decides it.")
        {
            Details = new Dictionary<string, object?> { ["nextStep"] = "request_reassignment" },
        };

    public static MetashareException VersionLimitError(string videoId) =>
        new(ErrorKind.Conflict, "version_limit_reached",
            $"This change would give the video more than {VersionLimit.Maximum} file versions, the most a video can have. Nothing was changed.")
        {
            Details = new Dictionary<string, object?> { ["videoId"] = videoId },
        };
}

/// <summary>
/// Ends OSHash associations for every path (a deleted version, Remove Match, Reassign Match, Block Hash, and the cleanup
/// after misuse) and applies the consequences in the caller's transaction: the version leaves the video, open reports
/// on the association close as obsolete with a notice to each reporter (a decision resolves its own reports first),
/// open requests to reassign the ended hashes close as obsolete, and a published video that lost its last valid version
/// is archived with the cause <c>last_version_lost</c>.
/// </summary>
public sealed class AssociationLifecycle(
    MetashareDbContext db, TimeProvider clock, INotifier notifier, ArchiveService archive, HashGuard guard, RequestClaims claims, Contributions.OpenSubmissionRecheck recheck)
{
    public const string ConsequenceChanged = "consequence_changed";

    /// <summary>Ends tracked live associations and their versions. Requires the hash locks and the video rows.</summary>
    public async Task EndAsync(IReadOnlyCollection<HashAssociationEntity> associations, string kind, Guid? endedBy, string? reason, CancellationToken cancellationToken)
    {
        if (associations.Count == 0)
        {
            return;
        }
        var now = clock.GetUtcNow();
        foreach (var association in associations)
        {
            if (association.State != AssociationStates.Live)
            {
                throw new InvalidOperationException("Only a live association can end.");
            }
            association.State = AssociationStates.Removed;
            association.EndedAt = now;
            association.EndedBy = endedBy;
            association.EndedKind = kind;
            association.EndedReason = reason;
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var association in associations)
        {
            await db.Set<VideoVersionEntity>()
                .Where(v => v.VideoId == association.VideoId && v.Id == association.VersionId)
                .ExecuteUpdateAsync(u => u.SetProperty(v => v.State, VersionStates.Removed), cancellationToken);
        }

        // Reports on an association that ended without their decision are obsolete; the reporters learn the outcome.
        var ids = associations.Select(a => a.Id).ToArray();
        var reports = await db.Set<HashReportEntity>()
            .FromSql($"SELECT * FROM hash_reports WHERE association_id = ANY({ids}) AND status = 'open' ORDER BY id FOR UPDATE")
            .ToListAsync(cancellationToken);
        foreach (var report in reports)
        {
            report.Status = HashReportStatuses.Obsolete;
            report.DecidedAt = now;
            report.UpdatedAt = now;
            if (report.ReporterId is { } reporter)
            {
                notifier.Notify(reporter, NotificationKinds.HashReportClosed, NotificationSubjects.HashReport, report.Id.ToString("D"),
                    new { outcome = HashReportStatuses.Obsolete });
            }
        }
        await db.SaveChangesAsync(cancellationToken);

        // A request to reassign a reservation that just ended can no longer apply (decision record 0019).
        await claims.CloseForHashesAsync([.. associations.Select(a => a.Hash)], null, cancellationToken);

        // An open correction of an ended version now conflicts with the published state.
        await recheck.AfterVersionsChangedAsync([.. associations.Select(a => (a.VideoId, a.VersionId))], cancellationToken);
    }

    /// <summary>
    /// Archives every published video of <paramref name="liveBefore"/> that had a valid version before the operation
    /// and has none now. Requires the video rows locked through <see cref="ArchiveService.LockForArchivalAsync"/>.
    /// Returns the archived video IDs.
    /// </summary>
    public async Task<IReadOnlyList<string>> ArchiveLostAsync(
        IReadOnlyDictionary<string, int> liveBefore, string reason, Guid actingMemberId, Guid? causingSubmissionId, CancellationToken cancellationToken)
    {
        var candidates = liveBefore.Where(p => p.Value > 0).Select(p => p.Key).ToArray();
        if (candidates.Length == 0)
        {
            return [];
        }
        var after = await guard.LiveCountsAsync(candidates, cancellationToken);
        var published = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => candidates.Contains(r.Id) && r.State == RecordStates.Published)
            .Select(r => r.Id).ToListAsync(cancellationToken);
        var archived = new List<string>();
        foreach (var videoId in published.Where(id => after[id] == 0).Order(StringComparer.Ordinal))
        {
            await archive.ArchiveLockedAsync(new ArchivalRequest(videoId, ArchiveCauses.LastVersionLost, reason, actingMemberId, causingSubmissionId), cancellationToken);
            archived.Add(videoId);
        }
        return archived;
    }

    /// <summary>
    /// The published videos that would be archived if <paramref name="removing"/> associations ended now: those whose
    /// live associations are all among them.
    /// </summary>
    public async Task<IReadOnlyList<string>> WouldArchiveAsync(IReadOnlyCollection<HashAssociationEntity> removing, CancellationToken cancellationToken)
    {
        var byVideo = removing.Where(a => a.State == AssociationStates.Live).GroupBy(a => a.VideoId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        if (byVideo.Count == 0)
        {
            return [];
        }
        var live = await guard.LiveCountsAsync(byVideo.Keys, cancellationToken);
        var ids = byVideo.Keys.ToArray();
        var published = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => ids.Contains(r.Id) && r.State == RecordStates.Published)
            .Select(r => r.Id).ToListAsync(cancellationToken);
        return [.. published.Where(id => live[id] <= byVideo[id]).Order(StringComparer.Ordinal)];
    }

    public static MetashareException ConsequenceChangedError(IReadOnlyList<string> archivedVideoIds) =>
        new(ErrorKind.Conflict, ConsequenceChanged,
            "The consequence of this decision changed since it was shown. Review which videos will be archived and decide again.")
        {
            Details = new Dictionary<string, object?> { ["archivedVideoIds"] = archivedVideoIds },
        };
}
