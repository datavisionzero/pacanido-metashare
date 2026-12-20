using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.ContentReports;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Profiles;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.SourceApi;

/// <summary>The share state a source response is built from, read once per request.</summary>
public sealed record SourceView(RestrictionSnapshot Restrictions, bool ArtworkEnabled, ActiveProfile Profile);

/// <summary>
/// Builds Metadata Source API v1 documents from current published data, the same way for lookups and catalog pages:
/// hidden values and links to withheld records leave first (decision record 0021), then hidden artwork, and every image
/// field while artwork is off. A video document is complete: it carries every linked published record once, with the
/// owner of a linked studio and the parent of a linked category, so a library can import it without further requests.
/// </summary>
public sealed class SourceDocumentLoader(MetashareDbContext db, ShareSettingsStore settings, ContentRestrictions restrictions, ProfileStore profiles, VisibleVersions visible)
{
    public async Task<SourceView> ViewAsync(CancellationToken cancellationToken) => new(
        await restrictions.CurrentAsync(cancellationToken),
        (await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled),
        await profiles.GetActiveAsync(cancellationToken));

    /// <summary>
    /// Complete video documents keyed by video ID, with every visible version and the active profile envelope. The
    /// rows must be published and not withheld.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, JsonObject>> CompleteVideosAsync(
        SourceView view, IReadOnlyList<RecordEntity> videos, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if (videos.Count == 0)
        {
            return result;
        }
        var versions = (await visible.OfVideosAsync([.. videos.Select(v => v.Id)], cancellationToken))
            .ToLookup(v => v.VideoId, v => v.Live, StringComparer.Ordinal);
        var documents = await VisibleAsync(view, videos, cancellationToken);
        var linked = await LinkedAsync(view, documents.Values, cancellationToken);
        foreach (var video in videos)
        {
            var complete = SourceDocuments.CompleteVideo(video.Id, (VideoDocument)documents[video.Id], linked, versions[video.Id].Select(CatalogQueries.Published));
            result[video.Id] = SourceDocuments.WithProfile(complete, view.Profile.Id, view.Profile.PublisherRevision);
        }
        return result;
    }

    /// <summary>
    /// Catalog and search items of a named collection keyed by record ID. A studio carries its owner and a category its
    /// parent while that record is published and visible, so the editor can resolve them by exact ID.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, JsonObject>> NamedItemsAsync(
        SourceView view, IReadOnlyList<RecordEntity> rows, CancellationToken cancellationToken)
    {
        var documents = await VisibleAsync(view, rows, cancellationToken);
        var references = documents.Values.Select(d => d switch
        {
            StudioDocument studio => studio.OwnerPersonId,
            CategoryDocument category => category.ParentId,
            _ => null,
        }).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var available = references.Length == 0
            ? []
            : (await db.Set<RecordEntity>().AsNoTracking()
                .Where(r => references.Contains(r.Id) && r.State == RecordStates.Published)
                .Select(r => r.Id).ToListAsync(cancellationToken))
                .Where(id => !view.Restrictions.IsWithheld(id)).ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var document = documents[row.Id];
            var item = SourceDocuments.Named(row.Id, (NamedRecordDocument)document);
            switch (document)
            {
                case StudioDocument { OwnerPersonId: { } owner } when available.Contains(owner):
                    item["ownerPersonId"] = owner;
                    break;
                case CategoryDocument { ParentId: { } parent } when available.Contains(parent):
                    item["parentId"] = parent;
                    break;
                default:
                    break;
            }
            result[row.Id] = item;
        }
        return result;
    }

    /// <summary>The published records a set of videos links to, two levels deep, as members may see them.</summary>
    private async Task<Dictionary<string, RecordDocument>> LinkedAsync(SourceView view, IEnumerable<RecordDocument> videos, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, RecordDocument>(StringComparer.Ordinal);
        var pending = videos.SelectMany(v => RecordLinks.Of(v.Type, v.ToJson())).Select(l => l.TargetId).ToHashSet(StringComparer.Ordinal);
        // Two rounds: linked records, then the owners of studios and parents of categories.
        for (var round = 0; round < 2 && pending.Count > 0; round++)
        {
            var batch = pending.Where(id => !result.ContainsKey(id) && !view.Restrictions.IsWithheld(id)).ToArray();
            var rows = await db.Set<RecordEntity>().AsNoTracking()
                .Where(r => batch.Contains(r.Id) && r.State == RecordStates.Published)
                .ToListAsync(cancellationToken);
            var documents = await VisibleAsync(view, rows, cancellationToken);
            pending = [];
            foreach (var (id, document) in documents)
            {
                result[id] = document;
                foreach (var link in RecordLinks.Of(document.Type, document.ToJson()))
                {
                    pending.Add(link.TargetId);
                }
            }
        }
        return result;
    }

    /// <summary>The documents as members see them: restricted content removed, then hidden artwork or all artwork.</summary>
    private async Task<Dictionary<string, RecordDocument>> VisibleAsync(SourceView view, IReadOnlyCollection<RecordEntity> rows, CancellationToken cancellationToken)
    {
        var filtered = new List<(RecordEntity Row, RecordType Type, JsonObject Json)>(rows.Count);
        foreach (var row in rows)
        {
            var type = RecordTypes.Parse(row.Type);
            var json = JsonNode.Parse(SourceRestrictions.Visible(view.Restrictions, row.Id, type, row.Document)) as JsonObject
                ?? throw new System.Text.Json.JsonException("The stored record document is not an object.");
            filtered.Add((row, type, view.ArtworkEnabled ? json : ImageIds.WithoutArtwork(type, json)));
        }
        IReadOnlySet<string> hidden = new HashSet<string>(StringComparer.Ordinal);
        if (view.ArtworkEnabled)
        {
            var ids = filtered.SelectMany(f => ImageIds.Of(f.Type, f.Json)).Select(i => i.ImageId).Distinct(StringComparer.Ordinal).ToList();
            if (ids.Count > 0)
            {
                hidden = await ImageModerationService.HiddenAmongAsync(db, ids, cancellationToken);
            }
        }
        var result = new Dictionary<string, RecordDocument>(StringComparer.Ordinal);
        foreach (var (row, type, json) in filtered)
        {
            var visible = hidden.Count == 0 ? json : ImageIds.Without(type, json, hidden);
            result[row.Id] = RecordDocuments.Deserialize(type, visible.ToJsonString());
        }
        return result;
    }
}
