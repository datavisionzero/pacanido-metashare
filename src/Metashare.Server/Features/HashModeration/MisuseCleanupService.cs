using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Archive;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.HashModeration;

public sealed record CleanupMember(Guid Id, string Username, string Role, bool Suspended);

/// <summary>
/// A live match the member supplied. <c>confirmedByOthers</c> marks matches other members confirmed;
/// <c>lastValidVersion</c> marks a match whose removal alone would archive its published video.
/// </summary>
public sealed record SuppliedMatchView(
    long AssociationId,
    string Oshash,
    VideoRef Video,
    string VersionId,
    string? Label,
    DateTimeOffset SuppliedAt,
    int Confirmations,
    bool ConfirmedByOthers,
    bool LastValidVersion);

public sealed record GivenConfirmationView(long ConfirmationId, long AssociationId, string Oshash, VideoRef Video, string VersionId, string? Label, DateTimeOffset ConfirmedAt, bool Automatic);

public sealed record MemberHashContributions(CleanupMember Member, DateTimeOffset? Since, IReadOnlyList<SuppliedMatchView> Matches, IReadOnlyList<GivenConfirmationView> Confirmations, int MatchTotal, int ConfirmationTotal);

public sealed record CleanupSelection(IReadOnlyList<long>? AssociationIds, IReadOnlyList<long>? ConfirmationIds);

/// <summary>The selected entries with their marks and the published videos that would lose their last valid version.</summary>
public sealed record CleanupPreview(IReadOnlyList<SuppliedMatchView> Matches, IReadOnlyList<GivenConfirmationView> Confirmations, IReadOnlyList<VideoRef> ArchivedVideos);

/// <summary>
/// Removes the selection with one written reason. <c>expectedArchivedVideoIds</c> are the videos the preview said would
/// be archived; a different consequence at commit needs a fresh preview.
/// </summary>
public sealed record CleanupRemoveRequest(IReadOnlyList<long>? AssociationIds, IReadOnlyList<long>? ConfirmationIds, string? Reason, IReadOnlyList<string>? ExpectedArchivedVideoIds);

public sealed record CleanupResult(int RemovedMatches, int RemovedConfirmations, IReadOnlyList<string> ArchivedVideoIds);

/// <summary>
/// Cleaning up after misuse (Moderators and Administrators, web only). Standalone matches and confirmations take effect
/// without review, so a reviewer lists the live matches a member supplied and the confirmations the member gave since a
/// date, previews a selection, and removes it with one reason. Each removed match follows Remove Match: it no longer
/// resolves, its open reports close as obsolete, and a published video that loses its last valid version is archived
/// in the same transaction. Each removed confirmation stops counting. Unselected entries stay. Suspension changes
/// nothing here, and the list exists until the member's final deletion, which detaches both kinds of entries.
/// </summary>
public sealed class MisuseCleanupService(
    MetashareDbContext db,
    TimeProvider clock,
    MemberWriteGuard guard,
    HashGuard hashes,
    AssociationLifecycle associations,
    ArchiveService archive,
    CatalogQueries queries)
{
    public const string SelectionChanged = "selection_changed";

    public async Task<MemberHashContributions> ListAsync(Actor actor, string username, DateTimeOffset? since, CancellationToken cancellationToken, int page = 1)
    {
        HashReviewService.RequireReviewer(actor);
        var member = await MemberAsync(username, cancellationToken);
        var from = since ?? DateTimeOffset.MinValue;
        var supplied = db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => a.SuppliedBy == member.Id && a.State == AssociationStates.Live && a.CreatedAt >= from);
        var matches = await supplied
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Batch(page).ToListAsync(cancellationToken);
        var given = db.Set<HashConfirmationEntity>().AsNoTracking()
            .Where(c => c.MemberId == member.Id && c.RemovedAt == null && c.ConfirmedAt >= from)
            .Join(db.Set<HashAssociationEntity>().Where(a => a.State == AssociationStates.Live), c => c.AssociationId, a => a.Id, (c, a) => new { c, a });
        var confirmations = await given
            .OrderBy(x => x.c.ConfirmedAt).ThenBy(x => x.c.Id).Batch(page).ToListAsync(cancellationToken);
        var (matchViews, confirmationViews) = await ViewsAsync(matches, [.. confirmations.Select(x => (x.c, x.a))], cancellationToken);
        return new MemberHashContributions(
            new CleanupMember(member.Id, member.Username, member.Role.ToWire(), member.IsSuspendedAt(clock.GetUtcNow())),
            since, matchViews, confirmationViews, await supplied.CountAsync(cancellationToken), await given.CountAsync(cancellationToken));
    }

    public async Task<CleanupPreview> PreviewAsync(Actor actor, string username, CleanupSelection selection, CancellationToken cancellationToken)
    {
        HashReviewService.RequireReviewer(actor);
        var member = await MemberAsync(username, cancellationToken);
        var (matches, confirmations) = await LoadSelectionAsync(member.Id, selection.AssociationIds, selection.ConfirmationIds, locked: false, cancellationToken);
        var (matchViews, confirmationViews) = await ViewsAsync(matches, [.. confirmations.Select(x => (x.Confirmation, x.Association))], cancellationToken);
        var archived = await associations.WouldArchiveAsync(matches, cancellationToken);
        var videos = await VideosAsync(archived, cancellationToken);
        return new CleanupPreview(matchViews, confirmationViews, [.. archived.Select(id => videos[id])]);
    }

    public async Task<CleanupResult> RemoveAsync(Actor actor, string username, CleanupRemoveRequest request, CancellationToken cancellationToken)
    {
        HashReviewService.RequireReviewer(actor);
        var reason = ReviewService.RequiredReason(request.Reason, "Explain why these entries are removed.");
        if ((request.AssociationIds?.Count ?? 0) + (request.ConfirmationIds?.Count ?? 0) == 0)
        {
            throw MetashareException.Validation([new FieldError("associationIds", "required", "Select at least one match or confirmation to remove.")]);
        }
        var expected = (request.ExpectedArchivedVideoIds ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ReviewSubmissions], cancellationToken);
        var member = await MemberAsync(username, cancellationToken);
        var associationIds = (request.AssociationIds ?? []).Distinct().ToArray();
        var seen = await db.Set<HashAssociationEntity>().AsNoTracking().Where(a => associationIds.Contains(a.Id)).ToListAsync(cancellationToken);
        await archive.LockForArchivalAsync([.. seen.Select(a => a.VideoId)], cancellationToken);
        await hashes.LockAsync(seen.Select(a => a.Hash), cancellationToken);
        var (matches, confirmations) = await LoadSelectionAsync(member.Id, request.AssociationIds, request.ConfirmationIds, locked: true, cancellationToken);

        var archivedNow = await associations.WouldArchiveAsync(matches, cancellationToken);
        if (!archivedNow.SequenceEqual(expected, StringComparer.Ordinal))
        {
            throw AssociationLifecycle.ConsequenceChangedError(archivedNow);
        }
        foreach (var (confirmation, _) in confirmations)
        {
            confirmation.RemovedAt = now;
            confirmation.RemovedBy = actor.MemberId;
            confirmation.RemovalReason = reason;
        }
        await db.SaveChangesAsync(cancellationToken);
        var liveBefore = await hashes.LiveCountsAsync([.. matches.Select(a => a.VideoId)], cancellationToken);
        await associations.EndAsync(matches, AssociationEndKinds.Removed, actor.MemberId, reason, cancellationToken);
        var archived = await associations.ArchiveLostAsync(liveBefore, reason, actor.MemberId, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new CleanupResult(matches.Count, confirmations.Count, archived);
    }

    /// <summary>
    /// The selected live matches supplied by the member and the selected counting confirmations the member gave. An
    /// entry that is gone or belongs to someone else fails the whole request with <see cref="SelectionChanged"/>.
    /// </summary>
    private async Task<(List<HashAssociationEntity> Matches, List<(HashConfirmationEntity Confirmation, HashAssociationEntity Association)> Confirmations)> LoadSelectionAsync(
        Guid memberId, IReadOnlyList<long>? associationIds, IReadOnlyList<long>? confirmationIds, bool locked, CancellationToken cancellationToken)
    {
        var aIds = (associationIds ?? []).Distinct().Order().ToArray();
        var cIds = (confirmationIds ?? []).Distinct().Order().ToArray();
        var matches = locked
            ? await db.Set<HashAssociationEntity>().FromSql($"SELECT * FROM hash_associations WHERE id = ANY({aIds}) ORDER BY id FOR UPDATE").ToListAsync(cancellationToken)
            : await db.Set<HashAssociationEntity>().AsNoTracking().Where(a => aIds.Contains(a.Id)).ToListAsync(cancellationToken);
        var confirmationRows = locked
            ? await db.Set<HashConfirmationEntity>().FromSql($"SELECT * FROM hash_confirmations WHERE id = ANY({cIds}) ORDER BY id FOR UPDATE").ToListAsync(cancellationToken)
            : await db.Set<HashConfirmationEntity>().AsNoTracking().Where(c => cIds.Contains(c.Id)).ToListAsync(cancellationToken);
        var confirmed = confirmationRows.Select(c => c.AssociationId).Distinct().ToArray();
        var confirmedAssociations = await db.Set<HashAssociationEntity>().AsNoTracking().Where(a => confirmed.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);

        var unavailable = aIds.Except(matches.Where(a => a.SuppliedBy == memberId && a.State == AssociationStates.Live).Select(a => a.Id)).ToList();
        var unavailableConfirmations = cIds.Except(confirmationRows
            .Where(c => c.MemberId == memberId && c.RemovedAt == null && confirmedAssociations[c.AssociationId].State == AssociationStates.Live)
            .Select(c => c.Id)).ToList();
        if (unavailable.Count > 0 || unavailableConfirmations.Count > 0)
        {
            throw new MetashareException(ErrorKind.Conflict, SelectionChanged,
                "Some selected entries were already removed or do not belong to this member. Load the list again.")
            {
                Details = new Dictionary<string, object?> { ["associationIds"] = unavailable, ["confirmationIds"] = unavailableConfirmations },
            };
        }
        return (matches, [.. confirmationRows.Select(c => (c, confirmedAssociations[c.AssociationId]))]);
    }

    private async Task<(IReadOnlyList<SuppliedMatchView>, IReadOnlyList<GivenConfirmationView>)> ViewsAsync(
        IReadOnlyList<HashAssociationEntity> matches, IReadOnlyList<(HashConfirmationEntity Confirmation, HashAssociationEntity Association)> confirmations, CancellationToken cancellationToken)
    {
        var all = matches.Concat(confirmations.Select(c => c.Association)).ToList();
        var videoIds = all.Select(a => a.VideoId).Distinct(StringComparer.Ordinal).ToArray();
        var videos = await VideosAsync(videoIds, cancellationToken);
        var versions = await db.Set<VideoVersionEntity>().AsNoTracking().Where(v => videoIds.Contains(v.VideoId)).ToListAsync(cancellationToken);
        var labels = versions.ToDictionary(v => (v.VideoId, v.Id), v => v.Label);
        var counts = await queries.ConfirmationCountsAsync([.. matches.Select(a => a.Id)], cancellationToken);
        var live = await hashes.LiveCountsAsync(videoIds, cancellationToken);
        return (
            [.. matches.Select(a => new SuppliedMatchView(a.Id, a.Hash, videos[a.VideoId], a.VersionId, labels.GetValueOrDefault((a.VideoId, a.VersionId)), a.CreatedAt,
                counts.GetValueOrDefault(a.Id), counts.GetValueOrDefault(a.Id) > 0, videos[a.VideoId].State == RecordStates.Published && live[a.VideoId] == 1))],
            [.. confirmations.Select(x => new GivenConfirmationView(x.Confirmation.Id, x.Association.Id, x.Association.Hash, videos[x.Association.VideoId],
                x.Association.VersionId, labels.GetValueOrDefault((x.Association.VideoId, x.Association.VersionId)), x.Confirmation.ConfirmedAt, x.Confirmation.Automatic))]);
    }

    private async Task<Dictionary<string, VideoRef>> VideosAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        var array = ids.ToArray();
        var rows = await db.Set<RecordEntity>().AsNoTracking().Where(r => array.Contains(r.Id)).ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Id, r => new VideoRef(r.Id, RecordDocuments.Deserialize(RecordType.Video, r.Document).Label, r.State), StringComparer.Ordinal);
    }

    /// <summary>The selected member by username. A deleted account has no username any more, so its list is gone.</summary>
    private async Task<MemberEntity> MemberAsync(string username, CancellationToken cancellationToken)
    {
        var normalized = AccountRules.NormalizeUsername(username);
        return await db.Set<MemberEntity>().AsNoTracking()
            .SingleOrDefaultAsync(m => m.UsernameNormalized == normalized && m.Status != MemberStatus.Deleted, cancellationToken)
            ?? throw MetashareException.NotFound("member_not_found", "This member does not exist.");
    }
}
