using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.ContentReports;
using Metashare.Server.Features.HashModeration;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

/// <summary>A file version that a lookup reveals, with the confidence of its match.</summary>
public sealed record VisibleVersion(LiveVersion Live, MatchConfidence Confidence)
{
    public string VideoId => Live.Version.VideoId;
}

/// <summary>A visible version with its published video, for a lookup that answers with the video's document.</summary>
public sealed record VisibleMatch(VisibleVersion Version, RecordEntity Video);

/// <summary>
/// The one rule for which file versions the share reveals (decision record 0049). A version is visible when its
/// OSHash association is live, no active block covers the hash, the version is published, and its video is published
/// and not withheld. An unknown, blocked, reserved or withheld hash is therefore never visible. Remote Lookup, the
/// video documents of the Metadata Source API, the record reads of the Contribution API and the hash index journal
/// all read through this class, so a hash that one of them hides is hidden in all of them.
/// </summary>
public sealed class VisibleVersions(MetashareDbContext db, CatalogQueries queries, ContentRestrictions restrictions)
{
    private sealed class Match
    {
        public required HashAssociationEntity Association { get; init; }

        public required VideoVersionEntity Version { get; init; }

        public required RecordEntity Video { get; init; }
    }

    /// <summary>
    /// A reader for code that runs outside a request scope, such as the journal at commit. It reads the restrictions
    /// and the confirmation threshold again instead of using a request's cached values.
    /// </summary>
    public static VisibleVersions Fresh(MetashareDbContext db, TimeProvider clock)
    {
        var restrictions = new ContentRestrictions(db);
        return new VisibleVersions(db, new CatalogQueries(db, new ShareSettingsStore(db, clock), restrictions), restrictions);
    }

    /// <summary>The visible versions of the given videos, ordered by video, then by addition.</summary>
    public async Task<IReadOnlyList<VisibleVersion>> OfVideosAsync(IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        if (videoIds.Count == 0)
        {
            return [];
        }
        var ids = videoIds.Distinct(StringComparer.Ordinal).ToArray();
        var rows = await Matches().Where(m => ids.Contains(m.Association.VideoId))
            .Select(m => new { m.Association, m.Version })
            .ToListAsync(cancellationToken);
        var visible = await WithConfidenceAsync([.. rows.Select(r => (r.Association, r.Version))], cancellationToken);
        return [.. visible
            .OrderBy(v => v.VideoId, StringComparer.Ordinal)
            .ThenBy(v => v.Live.Version.CreatedAt).ThenBy(v => v.Live.Version.Id, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The visible versions that the given hashes identify, each with its video. A live hash is unique, so each hash
    /// has at most one entry. The result is a list and never a collection keyed by a submitted value.
    /// </summary>
    public async Task<IReadOnlyList<VisibleMatch>> OfHashesAsync(IReadOnlyCollection<string> hashes, CancellationToken cancellationToken)
    {
        if (hashes.Count == 0)
        {
            return [];
        }
        var values = hashes.Distinct(StringComparer.Ordinal).ToArray();
        var rows = await Matches().Where(m => values.Contains(m.Association.Hash)).ToListAsync(cancellationToken);
        var visible = await WithConfidenceAsync([.. rows.Select(r => (r.Association, r.Version))], cancellationToken);
        var videos = rows.Select(r => r.Video).DistinctBy(r => r.Id).ToDictionary(r => r.Id, StringComparer.Ordinal);
        return [.. visible.Select(v => new VisibleMatch(v, videos[v.VideoId]))];
    }

    /// <summary>Everything the rule can decide in SQL. Withheld videos leave in <see cref="WithConfidenceAsync"/>.</summary>
    private IQueryable<Match> Matches() =>
        db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => a.Algorithm == OsHash.Algorithm && a.State == AssociationStates.Live)
            .Where(a => !db.Set<HashBlockEntity>().Any(b => b.Algorithm == a.Algorithm && b.Hash == a.Hash && b.LiftedAt == null))
            .Join(db.Set<VideoVersionEntity>().AsNoTracking().Where(v => v.State == VersionStates.Published),
                a => new { a.VideoId, a.VersionId }, v => new { v.VideoId, VersionId = v.Id }, (a, v) => new { a, v })
            .Join(db.Set<RecordEntity>().AsNoTracking().Where(r => r.State == RecordStates.Published && r.Type == "video"),
                av => av.a.VideoId, r => r.Id, (av, r) => new Match { Association = av.a, Version = av.v, Video = r });

    private async Task<List<VisibleVersion>> WithConfidenceAsync(
        List<(HashAssociationEntity Association, VideoVersionEntity Version)> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return [];
        }
        // A withheld video is hidden like an unknown one: a hidden record, or a hidden primary title.
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        rows = [.. rows.Where(r => !snapshot.IsWithheld(r.Association.VideoId))];
        if (rows.Count == 0)
        {
            return [];
        }
        var minimum = await queries.MinimumConfirmationsAsync(cancellationToken);
        var counts = await queries.MatchCountsAsync([.. rows.Select(r => r.Association.Id)], cancellationToken);
        return [.. rows.Select(r =>
        {
            var count = counts.GetValueOrDefault(r.Association.Id);
            var live = new LiveVersion(r.Version, r.Association, count.Total, count.Automatic);
            return new VisibleVersion(live, CatalogQueries.ConfidenceOf(live, minimum));
        })];
    }
}
