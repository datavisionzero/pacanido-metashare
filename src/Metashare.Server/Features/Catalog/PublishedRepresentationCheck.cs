using System.Globalization;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

/// <summary>
/// A published document that would break pacanido's pinned schema or one of its size limits: the code, the message, the
/// offending record (its ID and, for a record of the proposal, its reference), the field, and the details a client
/// shows. The same problem is a preview issue before submission and a 422 refusal at submission and publication.
/// </summary>
public sealed record RepresentationProblem(string Code, string Message, string? RecordId, string? Ref, string? Field, IReadOnlyDictionary<string, object?> Details)
{
    public MetashareException ToException() => new(ErrorKind.Validation, Code, Message) { Details = new Dictionary<string, object?>(Details) };
}

/// <summary>A record as it will be published: its final ID, the document, and the published document it replaces.</summary>
public sealed record RepresentedRecord(string RecordId, RecordDocument Document, RecordDocument? Before);

/// <summary>
/// The state a check reads in place of the stored catalog: the documents of a proposal under their final IDs (or
/// placeholders for records it creates), and the published file versions its videos will have. Publication checks after
/// it wrote, so it passes <see cref="Stored"/> and the check reads the database alone.
/// </summary>
public sealed record ProposedState(
    IReadOnlyDictionary<string, RecordDocument> Documents,
    IReadOnlyDictionary<string, IReadOnlyList<PublishedVersion>> Versions)
{
    public static readonly ProposedState Stored = new(
        new Dictionary<string, RecordDocument>(StringComparer.Ordinal), new Dictionary<string, IReadOnlyList<PublishedVersion>>(StringComparer.Ordinal));
}

/// <summary>
/// Checks the published representation of a change against pacanido's pinned schema and size limits (vision: "validate
/// the published representation against pacanido's schema and size limits before committing a change ... identify any
/// offending record or image during validation so the contributor can correct it"). Every written person, studio,
/// category, genre, tag, and source is checked as its collection item; every written video, and every published video
/// that a grown shared record or one with a new owner or parent reaches, as a complete document within 2 MiB and the schema; every artwork file within
/// 16 MiB. The proposal evaluator runs it at preview, submission, and revision against the proposed state, and
/// publication runs it again against the written rows before it commits, so the same code decides at both moments.
/// </summary>
public sealed class PublishedRepresentationCheck(MetashareDbContext db, CatalogQueries queries, ProfileStore profiles, PublishedRepresentationSchema schema)
{
    /// <summary>A published document that pacanido's pinned schema refuses.</summary>
    public const string SchemaMismatchCode = "schema_mismatch";

    /// <summary>A published artwork file larger than pacanido accepts.</summary>
    public const string ArtworkTooLargeCode = "artwork_too_large";

    /// <summary>A complete video document larger than a single lookup result may be.</summary>
    public const string DocumentTooLargeCode = "document_too_large";

    public static bool IsRepresentationCode(string code) => code is SchemaMismatchCode or ArtworkTooLargeCode or DocumentTooLargeCode;

    /// <summary>The first problem of the written records and the videos they reach, or null.</summary>
    public async Task<RepresentationProblem?> CheckAsync(
        IReadOnlyList<RepresentedRecord> written, IReadOnlyDictionary<string, string> refById, ProposedState state, CancellationToken cancellationToken)
    {
        // A written person, studio, category, genre, tag, or source is also a collection item of its own.
        foreach (var (recordId, document, _) in written.Where(w => w.Document is NamedRecordDocument))
        {
            var item = SourceDocuments.Named(recordId, (NamedRecordDocument)document);
            switch (document)
            {
                case StudioDocument { OwnerPersonId: { } owner }:
                    item["ownerPersonId"] = owner;
                    break;
                case CategoryDocument { ParentId: { } parent }:
                    item["parentId"] = parent;
                    break;
                default:
                    break;
            }
            if (schema.CheckNamed(document.Type, item) is { } violation)
            {
                return SchemaMismatch(recordId, refById.GetValueOrDefault(recordId), document.Type, FieldOf(violation.Pointer, 0), violation);
            }
        }
        var videos = written.Where(w => w.Document is VideoDocument).Select(w => w.RecordId).ToHashSet(StringComparer.Ordinal);
        // A shared record changes the documents of the videos that reach it when it grows itself, and also when it
        // names another owner or parent: the new one's document replaces the old one's in every such video, whatever
        // the length of the two IDs.
        var grownShared = written
            .Where(w => w.Document is not VideoDocument && w.Before is not null
                && (RecordDocuments.Serialize(w.Document).Length > RecordDocuments.Serialize(w.Before).Length
                    || NamesAnotherOwnerOrParent(w.Document, w.Before)))
            .Select(w => w.RecordId).ToArray();
        if (grownShared.Length > 0)
        {
            // A person or source is linked directly; an owner or parent through the studios and categories it belongs to.
            var direct = await db.Set<RecordLinkEntity>().AsNoTracking()
                .Where(l => grownShared.Contains(l.TargetId))
                .Select(l => new { l.RecordId, l.Kind })
                .ToListAsync(cancellationToken);
            videos.UnionWith(direct.Where(l => l.Kind is not ("owner" or "parent")).Select(l => l.RecordId));
            var intermediates = direct.Where(l => l.Kind is "owner" or "parent").Select(l => l.RecordId).ToArray();
            videos.UnionWith(await db.Set<RecordLinkEntity>().AsNoTracking()
                .Where(l => intermediates.Contains(l.TargetId) && (l.Kind == "studio" || l.Kind == "category"))
                .Select(l => l.RecordId).ToListAsync(cancellationToken));
        }
        return await CheckVideosAsync(videos, refById, state, cancellationToken)
            ?? await CheckArtworkAsync(written, refById, cancellationToken);
    }

    private static bool NamesAnotherOwnerOrParent(RecordDocument now, RecordDocument before) => (now, before) switch
    {
        (StudioDocument a, StudioDocument b) => a.OwnerPersonId is not null && !string.Equals(a.OwnerPersonId, b.OwnerPersonId, StringComparison.Ordinal),
        (CategoryDocument a, CategoryDocument b) => a.ParentId is not null && !string.Equals(a.ParentId, b.ParentId, StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>
    /// Checks that each video's complete source document with its linked records and versions fits the 2 MiB
    /// single-result limit and pacanido's schema, for publication and for a merge that moves file versions onto a video.
    /// </summary>
    public async Task<RepresentationProblem?> CheckVideosAsync(
        IReadOnlyCollection<string> videos, IReadOnlyDictionary<string, string>? refById, ProposedState state, CancellationToken cancellationToken)
    {
        if (videos.Count == 0)
        {
            return null;
        }
        var profile = await profiles.GetActiveAsync(cancellationToken);
        foreach (var chunk in videos.Order(StringComparer.Ordinal).Chunk(200))
        {
            var stored = chunk.Where(id => !state.Documents.ContainsKey(id)).ToArray();
            var rows = await db.Set<RecordEntity>().AsNoTracking().Where(r => stored.Contains(r.Id) && r.Type == "video").ToListAsync(cancellationToken);
            var documents = rows.ToDictionary(r => r.Id, r => (VideoDocument)RecordDocuments.Deserialize(RecordType.Video, r.Document), StringComparer.Ordinal);
            foreach (var id in chunk)
            {
                if (state.Documents.GetValueOrDefault(id) is VideoDocument proposed)
                {
                    documents[id] = proposed;
                }
            }
            var linked = await LoadLinkedAsync(documents.Values, state, cancellationToken);
            var storedVersions = await queries.LoadVersionsAsync([.. chunk.Where(id => !state.Versions.ContainsKey(id))], cancellationToken);
            foreach (var id in chunk.Where(documents.ContainsKey))
            {
                var document = documents[id];
                var versions = state.Versions.TryGetValue(id, out var proposedVersions) ? proposedVersions : [.. storedVersions[id].Select(CatalogQueries.Published)];
                var complete = SourceDocuments.CompleteVideo(id, document, linked, versions);
                if (SourceDocuments.ByteSize(complete) > BatchBudget.DocumentLimit)
                {
                    var reference = refById?.GetValueOrDefault(id);
                    return new RepresentationProblem(DocumentTooLargeCode,
                        "This change would make a video's document with its linked records larger than 2 MiB, the most a library can receive. Remove links or shorten texts.",
                        id, reference, null, new Dictionary<string, object?> { ["recordId"] = id, ["ref"] = reference });
                }
                if (schema.CheckVideo(SourceDocuments.WithProfile(complete, profile.Id, profile.PublisherRevision), versions.FirstOrDefault()) is { } violation)
                {
                    var (recordId, type, field) = Offender(id, complete, violation.Pointer);
                    return SchemaMismatch(recordId, refById?.GetValueOrDefault(recordId), type, field, violation);
                }
            }
        }
        return null;
    }

    /// <summary>The published file versions of stored videos, as a library receives them.</summary>
    public async Task<ILookup<string, PublishedVersion>> StoredVersionsAsync(IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken) =>
        (await queries.LoadVersionsAsync(videoIds, cancellationToken)).SelectMany(g => g.Select(v => (g.Key, Version: CatalogQueries.Published(v))))
            .ToLookup(p => p.Key, p => p.Version, StringComparer.Ordinal);

    /// <summary>
    /// Every artwork file a written record publishes must fit 16 MiB, the most pacanido accepts for one artwork file.
    /// Optimization keeps files far below this; the check names the image if a stored file ever exceeds it. An upload and
    /// the use publication separates from it share the stored file, so the size is the same before and after.
    /// </summary>
    private async Task<RepresentationProblem?> CheckArtworkAsync(IReadOnlyList<RepresentedRecord> written, IReadOnlyDictionary<string, string> refById, CancellationToken cancellationToken)
    {
        var images = written.SelectMany(w => ImageIds.Of(w.Document.Type, w.Document.ToJson()).Select(i => (w.RecordId, w.Document.Type, i.Field, i.ImageId))).ToList();
        if (images.Count == 0)
        {
            return null;
        }
        var wanted = images.Select(i => i.ImageId).Distinct(StringComparer.Ordinal).ToArray();
        var sizes = (await db.QueryAsync(
                "SELECT u.id, f.byte_size FROM image_uses u JOIN image_files f ON f.sha256 = u.file_sha256 WHERE u.id = ANY(@ids)",
                r => (Id: r.GetString(0), Bytes: (long)r.GetInt32(1)), cancellationToken, RawSql.Param("ids", wanted)))
            .ToDictionary(r => r.Id, r => r.Bytes, StringComparer.Ordinal);
        foreach (var (recordId, type, field, imageId) in images)
        {
            if (sizes.TryGetValue(imageId, out var bytes) && bytes > ImageRules.MaxPublishedArtworkBytes)
            {
                var reference = refById.GetValueOrDefault(recordId);
                return new RepresentationProblem(ArtworkTooLargeCode,
                    $"The image {imageId} in {field} is {(bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture)} MB after optimization, "
                    + $"more than the {ImageRules.MaxPublishedArtworkBytes / (1024 * 1024)} MB a library accepts for one artwork file. Replace it with a smaller image. Nothing was published.",
                    recordId, reference, field,
                    new Dictionary<string, object?>
                    {
                        ["recordId"] = recordId,
                        ["ref"] = reference,
                        ["type"] = type.ToWire(),
                        ["field"] = field,
                        ["imageId"] = imageId,
                        ["bytes"] = bytes,
                        ["maximumBytes"] = ImageRules.MaxPublishedArtworkBytes,
                    });
            }
        }
        return null;
    }

    /// <summary>The record and field a pointer into a complete video document names: the video itself or a linked record.</summary>
    private static (string RecordId, RecordType Type, string? Field) Offender(string videoId, JsonObject complete, string pointer)
    {
        var segments = pointer.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 2 && Collections.TryGetValue(segments[0], out var type) && int.TryParse(segments[1], CultureInfo.InvariantCulture, out var index)
            && complete[segments[0]] is JsonArray items && index < items.Count && items[index]?["id"] is JsonValue id && id.TryGetValue<string>(out var linked))
        {
            return (linked, type, FieldOf(pointer, 2));
        }
        return (videoId, RecordType.Video, segments switch
        {
            ["video", ..] => FieldOf(pointer, 1),
            ["previewImages", ..] => "imageIds",
            [{ } top, ..] => top,
            _ => null,
        });
    }

    private static readonly Dictionary<string, RecordType> Collections = new(StringComparer.Ordinal)
    {
        ["people"] = RecordType.Person,
        ["studios"] = RecordType.Studio,
        ["categories"] = RecordType.Category,
        ["genres"] = RecordType.Genre,
        ["tags"] = RecordType.Tag,
        ["sources"] = RecordType.Source,
    };

    /// <summary>The property name at a depth of a JSON pointer, or null.</summary>
    private static string? FieldOf(string pointer, int depth)
    {
        var segments = pointer.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > depth ? segments[depth].Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal) : null;
    }

    private static RepresentationProblem SchemaMismatch(string recordId, string? reference, RecordType type, string? field, SchemaViolation violation) =>
        new(SchemaMismatchCode,
            $"This change would publish a {(type == RecordType.Person ? "person" : type.ToWire())} that pacanido's metadata schema refuses"
            + (field is null ? "" : $" in {field}") + $": {violation.Message} Correct the value and try again. Nothing was published.",
            recordId, reference, field,
            new Dictionary<string, object?>
            {
                ["recordId"] = recordId,
                ["ref"] = reference,
                ["type"] = type.ToWire(),
                ["field"] = field,
                ["pointer"] = violation.Pointer,
            });

    private async Task<Dictionary<string, RecordDocument>> LoadLinkedAsync(IEnumerable<VideoDocument> videos, ProposedState state, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, RecordDocument>(StringComparer.Ordinal);
        var pending = videos.SelectMany(v => RecordLinks.Of(RecordType.Video, v.ToJson())).Select(l => l.TargetId).ToHashSet(StringComparer.Ordinal);
        // Two rounds: linked records, then the owners of studios and parents of categories.
        for (var round = 0; round < 2 && pending.Count > 0; round++)
        {
            var batch = pending.Where(id => !result.ContainsKey(id)).ToArray();
            pending = [];
            var found = new List<(string Id, RecordDocument Document)>();
            foreach (var id in batch.Where(state.Documents.ContainsKey))
            {
                found.Add((id, state.Documents[id]));
            }
            var stored = batch.Where(id => !state.Documents.ContainsKey(id)).ToArray();
            var rows = await db.Set<RecordEntity>().AsNoTracking().Where(r => stored.Contains(r.Id) && r.State == RecordStates.Published).ToListAsync(cancellationToken);
            found.AddRange(rows.Select(r => (r.Id, RecordDocuments.Deserialize(RecordTypes.Parse(r.Type), r.Document))));
            foreach (var (id, document) in found)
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
}
