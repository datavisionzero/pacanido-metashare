using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Images;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

public sealed record LinkedRecordRef(string Id, string Name);

/// <summary>A video in a list; <c>coverImageId</c> is null without a visible cover or while artwork is switched off.</summary>
public sealed record VideoSummary(
    string Id, string Title, string? PublishedOn, IReadOnlyList<LinkedRecordRef> Studios, int VersionCount, string? CoverImageId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MatchedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Missing = null);

/// <summary>A record in a list. <c>matchedName</c> is the alternative name that matched a search instead of the primary one.</summary>
public sealed record NamedSummary(string Id, string Name, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MatchedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Missing = null);

/// <summary>
/// A category in a list. <c>parent</c> is the published top-level category of a child category, so lists and
/// suggestions can tell "Live" under Music from "Live" under Jazz (vision: show the parent in selectors and search
/// results); null for a top-level category.
/// </summary>
public sealed record CategorySummary(string Id, string Name, LinkedRecordRef? Parent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MatchedName = null);

/// <summary>A person in a list; <c>portraitImageId</c> is null without a visible portrait or while artwork is switched off.</summary>
public sealed record PersonSummary(string Id, string Name, string? PortraitImageId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MatchedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Missing = null);

/// <summary>A studio in a list; <c>logoImageId</c> is null without a visible logo or while artwork is switched off.</summary>
public sealed record StudioSummary(string Id, string Name, string? LogoImageId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MatchedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Missing = null);

public sealed record CatalogPage(IReadOnlyList<object> Items, int Total, int Page, int PageSize);

public sealed record VersionView(
    string Id,
    string Oshash,
    string? Label,
    long? FileSize,
    int? Width,
    int? Height,
    double? DurationSeconds,
    int Confirmations,
    string Confidence,
    DateTimeOffset AddedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? SuppliedByYou = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ConfirmedByYou = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int AutomaticObservations = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ObservedByYou = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DisputedByYou = false);

/// <summary>
/// The open submission that locks a record. <c>yours</c> says whether the viewer wrote it, and only then
/// <c>submissionId</c> names it, so the author is sent to revise their own submission; nothing identifies another
/// member's submission.
/// </summary>
public sealed record LockView(
    string Kind,
    bool Yours = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? SubmissionId = null);

public sealed record AttributionView(DateTimeOffset PublishedAt, string Kind, MemberRef? Author, MemberRef? Reviewer);

public sealed record RecordDetail(
    string Id,
    string Type,
    int Revision,
    JsonObject Document,
    IReadOnlyList<VersionView>? Versions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] LockView? Lock,
    AttributionView Attribution,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ResolvedFrom = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ConfirmationThreshold = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? RestrictedFields = null);

/// <summary>The published catalog for signed-in members: paged lists with search and sorting, and record details.</summary>
public sealed class CatalogReadService(MetashareDbContext db, CatalogQueries queries, PublishedArtwork artwork, Merges.RecordRedirects redirects, MemberReferences members, ContentReports.PublishedContent content, Search.CatalogSearch search)
{
    public static readonly IReadOnlyList<int> PageSizes = [25, 50, 100];
    public const int DefaultPageSize = 50;

    /// <summary>The largest offset a list accepts, far beyond the capacity target, so page arithmetic never overflows.</summary>
    public const int MaxOffset = 10_000_000;

    public Task<CatalogPage> ListAsync(
        Actor actor, string collection, string? q, int? page, int? pageSize, string? sort, CancellationToken cancellationToken) =>
        ListAsync(actor, collection, string.IsNullOrWhiteSpace(q) ? new Dictionary<string, string>() : new Dictionary<string, string> { ["q"] = q },
            page, pageSize, sort, cancellationToken);

    /// <summary>
    /// One page of a collection with the search text and filters of <paramref name="parameters"/> (decision record
    /// 0025). Every record appears once under its primary name or title; <c>matchedName</c> names the alternative that
    /// matched instead.
    /// </summary>
    public async Task<CatalogPage> ListAsync(
        Actor actor, string collection, IReadOnlyDictionary<string, string> parameters, int? page, int? pageSize, string? sort, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        if (!RecordTypes.TryParseCollection(collection, out var type))
        {
            throw MetashareException.NotFound("collection_not_found", "This catalog collection does not exist.");
        }
        var size = pageSize ?? DefaultPageSize;
        if (size != WebList.Size && !PageSizes.Contains(size))
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_page_size", "Choose a page size of 20, 25, 50, or 100.");
        }
        var number = page ?? 1;
        if (number < 1)
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_page", "Pages start at 1.");
        }
        if ((long)(number - 1) * size > MaxOffset)
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_page", "This page is beyond the end of any catalog list. Choose an earlier page.");
        }
        var filter = await search.ParseAsync(type, parameters, cancellationToken);
        var order = sort ?? filter.Sort ?? (filter.HasText ? "relevance" : "name");
        if (order is not ("name" or "recent" or "relevance") && !(order == "releaseDate" && type == RecordType.Video))
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_sort",
                type == RecordType.Video ? "Sort by name, recent, releaseDate, or relevance." : "Sort by name, recent, or relevance.");
        }
        var offset = (number - 1) * size;

        // Every order is applied in SQL to the full set of matches, with the record ID as the last tie-breaker.
        var result = await search.RunAsync(type, filter, order, offset, size, cancellationToken);
        var rows = await queries.LoadAsync([.. result.Hits.Select(h => h.Id)], cancellationToken);
        var matched = result.Hits.ToDictionary(h => h.Id, h => h.MatchedName, StringComparer.Ordinal);
        var summaries = await SummariesAsync(type, rows, matched, cancellationToken);
        if (filter.Incomplete)
        {
            // Each row of the Incomplete records view says which of the share's requirements it misses.
            var missing = result.Hits.ToDictionary(h => h.Id, h => h.Missing ?? [], StringComparer.Ordinal);
            summaries = [.. summaries.Select(s => s switch
            {
                VideoSummary v => v with { Missing = missing.GetValueOrDefault(v.Id, []) },
                PersonSummary p => p with { Missing = missing.GetValueOrDefault(p.Id, []) },
                StudioSummary t => t with { Missing = missing.GetValueOrDefault(t.Id, []) },
                NamedSummary n => n with { Missing = missing.GetValueOrDefault(n.Id, []) },
                _ => s,
            })];
        }
        return new CatalogPage(summaries, result.Total, number, size);
    }

    /// <summary>
    /// List items for published records, read from the member-facing (filtered) documents: a video's title, release
    /// date, visible studios, and version count, or a record's name, with the list image where artwork allows it.
    /// </summary>
    public async Task<IReadOnlyList<object>> SummariesAsync(
        RecordType type, IReadOnlyList<RecordEntity> rows, IReadOnlyDictionary<string, string?>? matched, CancellationToken cancellationToken)
    {
        var snapshot = await content.SnapshotAsync(cancellationToken);
        var images = await artwork.ListImagesAsync(rows, cancellationToken);
        var documents = rows.ToDictionary(r => r.Id,
            r => RecordDocuments.Deserialize(type, snapshot.Filter(r.Id, type, JsonNode.Parse(r.Document)!.AsObject()).ToJsonString()), StringComparer.Ordinal);
        string? Matched(string id) => matched?.GetValueOrDefault(id);
        if (type == RecordType.Video)
        {
            var versions = await queries.LoadVersionsAsync([.. rows.Select(r => r.Id)], cancellationToken);
            var studioIds = documents.Values.OfType<VideoDocument>().SelectMany(d => d.StudioIds ?? []).Distinct(StringComparer.Ordinal).ToArray();
            var studios = (await queries.LoadAsync(studioIds, cancellationToken))
                .ToDictionary(r => r.Id, r => RecordDocuments.Deserialize(RecordType.Studio, r.Document).Label, StringComparer.Ordinal);
            return [.. rows.Select(r =>
            {
                var document = (VideoDocument)documents[r.Id];
                return (object)new VideoSummary(r.Id, document.Title, document.PublishedOn,
                    [.. (document.StudioIds ?? []).Where(studios.ContainsKey).Select(id => new LinkedRecordRef(id, studios[id]))],
                    versions[r.Id].Count(), images.GetValueOrDefault(r.Id), Matched(r.Id));
            })];
        }
        if (type == RecordType.Category)
        {
            var parentIds = documents.Values.OfType<CategoryDocument>().Select(d => d.ParentId).OfType<string>()
                .Distinct(StringComparer.Ordinal).ToArray();
            var parents = (await queries.LoadAsync(parentIds, cancellationToken))
                .ToDictionary(r => r.Id, r => RecordDocuments.Deserialize(RecordType.Category, r.Document).Label, StringComparer.Ordinal);
            return [.. rows.Select(r =>
            {
                var document = (CategoryDocument)documents[r.Id];
                var parent = document.ParentId is { } id && parents.TryGetValue(id, out var parentName) ? new LinkedRecordRef(id, parentName) : null;
                return (object)new CategorySummary(r.Id, document.Label, parent, Matched(r.Id));
            })];
        }
        return [.. rows.Select(r =>
        {
            var name = documents[r.Id].Label;
            return type switch
            {
                RecordType.Person => (object)new PersonSummary(r.Id, name, images.GetValueOrDefault(r.Id), Matched(r.Id)),
                RecordType.Studio => new StudioSummary(r.Id, name, images.GetValueOrDefault(r.Id), Matched(r.Id)),
                _ => new NamedSummary(r.Id, name, Matched(r.Id)),
            };
        })];
    }

    public async Task<RecordDetail> GetAsync(Actor actor, string id, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var record = await db.Set<RecordEntity>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == id && r.State == RecordStates.Published, cancellationToken);
        string? resolvedFrom = null;
        if (record is null && await redirects.ResolveAsync(id, cancellationToken) is { } survivor)
        {
            // A retired ID resolves to the record it was merged into (vision: merging published duplicates).
            record = await db.Set<RecordEntity>().AsNoTracking()
                .SingleOrDefaultAsync(r => r.Id == survivor && r.State == RecordStates.Published, cancellationToken);
            resolvedFrom = id;
        }
        // A withheld record (hidden entirely, or by its primary title or name) is not found for members.
        var restrictions = await content.SnapshotAsync(cancellationToken);
        if (record is null || restrictions.IsWithheld(record.Id))
        {
            throw RecordNotFound();
        }
        var type = RecordTypes.Parse(record.Type);
        var stored = JsonNode.Parse(record.Document)!.AsObject();
        IReadOnlyList<VersionView>? versions = null;
        int? threshold = null;
        if (type == RecordType.Video)
        {
            // The share's threshold for exact matches, and for each version whether the viewer supplied or confirmed it,
            // so the page can show "N of M" and offer Confirm match only where it applies. Nothing names other members.
            var minimum = await queries.MinimumConfirmationsAsync(cancellationToken);
            threshold = minimum;
            var live = (await queries.LoadVersionsAsync([record.Id], cancellationToken))[record.Id].ToList();
            var associationIds = live.Select(v => v.Association.Id).ToArray();
            var confirmedByViewer = await db.Set<HashModeration.HashConfirmationEntity>().AsNoTracking()
                .Where(c => associationIds.Contains(c.AssociationId) && c.MemberId == actor.MemberId && c.RemovedAt == null)
                .ToDictionaryAsync(c => c.AssociationId, c => c.Automatic, cancellationToken);
            var disputed = (await db.Set<HashModeration.HashReportEntity>().AsNoTracking()
                .Where(r => associationIds.Contains(r.AssociationId) && r.ReporterId == actor.MemberId && r.Status == HashModeration.HashReportStatuses.Open)
                .Select(r => r.AssociationId).ToListAsync(cancellationToken)).ToHashSet();
            versions = [.. live.Select(v => VersionViewOf(v, minimum) with
            {
                SuppliedByYou = v.Association.SuppliedBy == actor.MemberId,
                ConfirmedByYou = confirmedByViewer.TryGetValue(v.Association.Id, out var automatic) && !automatic,
                ObservedByYou = automatic,
                DisputedByYou = disputed.Contains(v.Association.Id),
            })];
        }
        var holder = await db.Set<RecordLockEntity>().AsNoTracking()
            .Where(l => l.RecordId == record.Id)
            .Join(db.Set<SubmissionEntity>(), l => l.SubmissionId, s => s.Id, (l, s) => new { l.SubmissionId, s.AuthorId })
            .SingleOrDefaultAsync(cancellationToken);
        var yours = holder is not null && holder.AuthorId == actor.MemberId;
        var revision = await db.Set<RecordRevisionEntity>().AsNoTracking()
            .SingleAsync(r => r.RecordId == record.Id && r.Revision == record.Revision, cancellationToken);
        var names = await members.LoadAsync([revision.AuthorId, revision.ReviewerId], cancellationToken);
        MemberRef? Ref(Guid? memberId) => names.Of(memberId);

        return new RecordDetail(
            record.Id,
            record.Type,
            record.Revision,
            await content.FilterAsync(record.Id, type, stored.DeepClone().AsObject(), cancellationToken),
            versions,
            holder is null ? null : new LockView("open_submission", yours, yours ? holder.SubmissionId : null),
            new AttributionView(revision.PublishedAt, revision.Kind ?? RevisionKinds.Direct, Ref(revision.AuthorId), Ref(revision.ReviewerId)),
            resolvedFrom,
            threshold,
            actor.Can(Permission.ContributeChanges) ? RestrictedFieldsOf(restrictions, record.Id, type, stored) : null);
    }

    /// <summary>
    /// The fields whose content a restriction leaves out (hidden values or links to withheld records), so the editor
    /// can explain that an edit keeps what the contributor cannot see (decision record 0021). Names only, never the
    /// hidden content. Null when nothing is restricted.
    /// </summary>
    private static IReadOnlyList<string>? RestrictedFieldsOf(ContentReports.RestrictionSnapshot restrictions, string recordId, RecordType type, JsonObject stored)
    {
        if (restrictions.IsEmpty)
        {
            return null;
        }
        var filtered = restrictions.Filter(recordId, type, stored.DeepClone().AsObject());
        var fields = stored.Select(p => p.Key)
            .Where(field => !JsonNode.DeepEquals(stored[field], filtered[field]))
            .Order(StringComparer.Ordinal)
            .ToArray();
        return fields.Length == 0 ? null : fields;
    }

    public static VersionView VersionViewOf(LiveVersion live, int minimumConfirmations) =>
        VersionViewOf(live, CatalogQueries.ConfidenceOf(live, minimumConfirmations));

    public static VersionView VersionViewOf(LiveVersion live, MatchConfidence confidence) => new(
        live.Version.Id,
        live.Association.Hash,
        live.Version.Label,
        live.Version.FileSize,
        live.Version.Width,
        live.Version.Height,
        live.Version.DurationSeconds,
        live.Confirmations,
        confidence.ToWire(),
        live.Version.CreatedAt, AutomaticObservations: live.AutomaticObservations);

    public static MetashareException RecordNotFound() => MetashareException.NotFound("record_not_found", "This record does not exist or is not published.");
}
