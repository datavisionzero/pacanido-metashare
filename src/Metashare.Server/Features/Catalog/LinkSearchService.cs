using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

/// <summary>
/// A published record offered while linking: its primary name, the alternative name that matched when the primary
/// did not, and identifying context such as a category's parent or a studio's owner. A video may carry
/// <c>coverImageId</c>, a person <c>portraitImageId</c>, and a studio <c>logoImageId</c>; the field is left out (null)
/// without a visible image or while artwork is switched off.
/// </summary>
public sealed record LinkCandidate(
    string Id,
    string Type,
    string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MatchedName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Context,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CoverImageId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PortraitImageId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LogoImageId = null);

public sealed record LinkCandidateList(IReadOnlyList<LinkCandidate> Items);

/// <summary>
/// Record search for the editor's link pickers. It is catalog search (decision record 0025) by relevance: primary and
/// alternative names, case, accents, common umlaut spellings, minor typos, and exact record and external IDs, so a
/// member finds an existing record before proposing a duplicate. Linking never locks a record.
/// </summary>
public sealed class LinkSearchService(MetashareDbContext db, CatalogQueries queries, Search.CatalogSearch search, Images.PublishedArtwork artwork, ContentReports.ContentRestrictions restrictions)
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 50;

    public async Task<LinkCandidateList> SearchAsync(Actor actor, string? type, string? q, int? limit, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        if (!RecordTypes.TryParse(type, out var recordType))
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_type", "Choose video, person, studio, category, genre, tag, or source.");
        }
        var size = limit ?? DefaultLimit;
        if (size is < 1 or > MaxLimit)
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_limit", $"Choose a limit from 1 to {MaxLimit}.");
        }
        if (string.IsNullOrWhiteSpace(q) || q.Length > Search.CatalogFilter.MaxTextLength)
        {
            return new LinkCandidateList([]);
        }
        var hits = (await search.RunAsync(recordType, Search.CatalogFilter.TextOnly(recordType, q), "relevance", 0, size, cancellationToken)).Hits;
        var matchedNames = hits.ToDictionary(h => h.Id, h => h.MatchedName, StringComparer.Ordinal);
        var loaded = (await queries.LoadAsync([.. hits.Select(h => h.Id)], cancellationToken)).ToDictionary(r => r.Id, StringComparer.Ordinal);
        var rows = hits.Where(h => loaded.ContainsKey(h.Id)).Select(h => loaded[h.Id]).ToList();
        // Hidden names and links to withheld records stay out of the candidates (vision: community content reports).
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        var documents = rows.ToDictionary(r => r.Id, r => RecordDocuments.Deserialize(recordType,
            snapshot.Filter(r.Id, recordType, System.Text.Json.Nodes.JsonNode.Parse(r.Document)!.AsObject()).ToJsonString()), StringComparer.Ordinal);
        var contextIds = documents.Values.Select(d => d switch
        {
            CategoryDocument c => c.ParentId,
            StudioDocument s => s.OwnerPersonId,
            _ => null,
        }).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var contextNames = (await db.Set<RecordEntity>().AsNoTracking().Where(r => contextIds.Contains(r.Id) && r.State == RecordStates.Published).ToListAsync(cancellationToken))
            .Where(r => !snapshot.IsWithheld(r.Id))
            .ToDictionary(r => r.Id, r => RecordDocuments.Deserialize(RecordTypes.Parse(r.Type), r.Document).Label, StringComparer.Ordinal);
        var images = await artwork.ListImagesAsync(rows, cancellationToken);
        return new LinkCandidateList([.. rows.Select(r =>
        {
            var document = documents[r.Id];
            var matched = matchedNames[r.Id];
            var context = document switch
            {
                CategoryDocument { ParentId: { } parent } => contextNames.TryGetValue(parent, out var name) ? $"In {name}" : null,
                StudioDocument { OwnerPersonId: { } owner } => contextNames.TryGetValue(owner, out var name) ? $"Owned by {name}" : null,
                _ => null,
            };
            var image = images.GetValueOrDefault(r.Id);
            return new LinkCandidate(r.Id, r.Type, document.Label, matched, context,
                CoverImageId: recordType == RecordType.Video ? image : null,
                PortraitImageId: recordType == RecordType.Person ? image : null,
                LogoImageId: recordType == RecordType.Studio ? image : null);
        })]);
    }
}
