using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

/// <summary>One record of a proposal as the artwork rules see it: its documents before and after the change.</summary>
public sealed record ArtworkItem(string Ref, RecordType Type, JsonObject Document, JsonObject? Current);

/// <summary>A violated artwork rule for one field of one record.</summary>
public sealed record ArtworkIssue(string Ref, string Field, string Code, string Message);

/// <summary>
/// Which image uses a proposal may reference (decision record 0017). The same rules apply to drafts, previews,
/// submissions, revisions, and publication, for the web app and the Contribution API alike. An image the edited record
/// already shows can always stay. A newly referenced image must exist, fit the field's purpose, be visible, and be
/// the author's own upload, an image a published record already uses, or an image a retained revision of the edited
/// record used, which a restoration brings back. While artwork is switched off, no image field may change.
/// The moderation write of a merge of published duplicates (decision record 0020) only moves uses that the two
/// records already show: the uses of the retired record are available, a hidden use moves and stays hidden, and the
/// artwork switch does not block it.
/// </summary>
public sealed class ArtworkReferences(MetashareDbContext db, ShareSettingsStore settings)
{
    public const string ImageNotFound = "image_not_found";
    public const string ImagePurposeMismatch = "image_purpose_mismatch";
    public const string ImageHidden = "image_hidden";
    public const string ArtworkDisabled = "artwork_disabled";

    /// <param name="items">The records of the proposal.</param>
    /// <param name="authorId">The proposal's author, or null when unknown, which allows only published images.</param>
    /// <param name="enforceSetting">Whether a switched-off artwork setting blocks image changes. Drafts may keep them.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <param name="mergeRewrite">Whether this is the write of a merge, which moves the uses of the retired record.</param>
    public async Task<IReadOnlyList<ArtworkIssue>> CheckAsync(
        IReadOnlyList<ArtworkItem> items, Guid? authorId, bool enforceSetting, CancellationToken cancellationToken, bool mergeRewrite = false)
    {
        var issues = new List<ArtworkIssue>();
        var fresh = new List<(ArtworkItem Item, string Field, string Id)>();
        var enabled = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled);
        foreach (var item in items)
        {
            if (!RecordFields.Images(item.Type).Any())
            {
                continue;
            }
            if (enforceSetting && !enabled && !mergeRewrite && ImageIds.ArtworkDiffers(item.Type, item.Current, item.Document))
            {
                foreach (var field in RecordFields.Images(item.Type).Where(f => !SameField(item, f.Name)))
                {
                    issues.Add(new ArtworkIssue(item.Ref, field.Name, ArtworkDisabled,
                        "Catalog artwork is turned off on this share, so images cannot be added, replaced, or removed."));
                }
                continue;
            }
            var kept = item.Current is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : ImageIds.Of(item.Type, item.Current).Select(i => i.ImageId).ToHashSet(StringComparer.Ordinal);
            // A selection such as the cover must also be in the gallery, which the validator checks; check the gallery entry.
            var selections = RecordFields.Images(item.Type).Where(f => f.Kind == FieldKind.ImageSelection).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var (field, id) in ImageIds.Of(item.Type, item.Document))
            {
                if (!kept.Contains(id) && !selections.Contains(field))
                {
                    fresh.Add((item, field, id));
                }
            }
        }
        if (fresh.Count == 0)
        {
            return issues;
        }

        var ids = fresh.Select(f => f.Id).Distinct(StringComparer.Ordinal).ToArray();
        // Within a merge, the retired record is already 'retired' and still holds its uses until the merge ends.
        var shownStates = mergeRewrite ? new[] { "published", "retired" } : ["published"];
        var uses = (await db.QueryAsync("""
            SELECT u.id, u.purpose, u.uploaded_by, u.hidden_at IS NOT NULL,
                   EXISTS (SELECT 1 FROM image_references r JOIN records rec ON rec.id = r.record_id
                           WHERE r.use_id = u.id AND r.holder_kind = 'record' AND rec.state = ANY(@states)),
                   ARRAY(SELECT DISTINCT r.record_id FROM image_references r WHERE r.use_id = u.id AND r.holder_kind = 'revision')
            FROM image_uses u WHERE u.id = ANY(@ids)
            """, r => new UseRow(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetBoolean(3), r.GetBoolean(4),
                r.GetFieldValue<string[]>(5).ToHashSet(StringComparer.Ordinal)),
            cancellationToken, RawSql.Param("ids", ids), RawSql.Param("states", shownStates))).ToDictionary(u => u.Id, StringComparer.Ordinal);
        foreach (var (item, field, id) in fresh)
        {
            var purpose = RecordFields.Images(item.Type).First(f => f.Name == field).ImagePurpose;
            if (!uses.TryGetValue(id, out var use)
                || !(use.UploadedBy is { } uploader && uploader == authorId || use.Published || use.RevisionsOf.Contains(item.Ref)))
            {
                issues.Add(new ArtworkIssue(item.Ref, field, ImageNotFound, "This image does not exist or is not available to you. Upload it again."));
            }
            else if (use.Purpose != purpose)
            {
                issues.Add(new ArtworkIssue(item.Ref, field, ImagePurposeMismatch,
                    $"This image was uploaded as a {use.Purpose} image. Upload it again as a {purpose} image."));
            }
            else if (use.Hidden && !mergeRewrite)
            {
                issues.Add(new ArtworkIssue(item.Ref, field, ImageHidden, "A reviewer has hidden this image. Choose another image."));
            }
        }
        return issues;
    }

    private static bool SameField(ArtworkItem item, string field)
    {
        var before = item.Current?[field];
        var after = item.Document[field];
        return JsonNode.DeepEquals(Empty(before), Empty(after));
    }

    private static JsonNode? Empty(JsonNode? node) => node is JsonArray { Count: 0 } ? null : node;

    private sealed record UseRow(string Id, string Purpose, Guid? UploadedBy, bool Hidden, bool Published, IReadOnlySet<string> RevisionsOf);
}

/// <summary>Applies the artwork rules inside proposal evaluation.</summary>
public static class ArtworkEvaluation
{
    /// <summary>The proposal's author: given directly, else the author of the submission being evaluated.</summary>
    public static async Task<Guid?> AuthorOfAsync(MetashareDbContext db, Guid? authorId, Guid? submissionId, CancellationToken cancellationToken) =>
        authorId ?? (submissionId is { } id
            ? await db.Set<Contributions.SubmissionEntity>().AsNoTracking().Where(s => s.Id == id).Select(s => (Guid?)s.AuthorId).SingleOrDefaultAsync(cancellationToken)
            : null);

    /// <summary>
    /// The item with the document it changes: the published document of an edit, or the archived document of a
    /// reactivation, whose images may stay like those of an edited record.
    /// </summary>
    public static ArtworkItem ItemOf(ProposalItem item, IReadOnlyDictionary<string, RecordEntity> known) => new(
        item.Ref,
        item.Type,
        item.Document,
        known.TryGetValue(item.Ref, out var record)
            && (item.Action == ProposalAction.Edit && record.State == RecordStates.Published
                || item.Action == ProposalAction.Reactivate && record.State == RecordStates.Archived)
            ? JsonNode.Parse(record.Document)!.AsObject()
            : null);
}

/// <summary>
/// The artwork of a published record as members read it: without any image fields while artwork is switched off, and
/// without hidden uses otherwise. A hidden cover falls back to no cover rather than revealing anything.
/// </summary>
public sealed class PublishedArtwork(MetashareDbContext db, ShareSettingsStore settings)
{
    public async Task<JsonObject> FilterAsync(RecordType type, JsonObject document, CancellationToken cancellationToken)
    {
        if (!RecordFields.Images(type).Any())
        {
            return document;
        }
        return (await FilterManyAsync([(type, document)], cancellationToken))[0];
    }

    public async Task<JsonObject[]> FilterManyAsync(
        IReadOnlyList<(RecordType Type, JsonObject Document)> records, CancellationToken cancellationToken)
    {
        if (!(await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled))
        {
            return [.. records.Select(r => ImageIds.WithoutArtwork(r.Type, r.Document))];
        }
        var ids = records.SelectMany(r => ImageIds.Of(r.Type, r.Document)).Select(i => i.ImageId).Distinct(StringComparer.Ordinal).ToList();
        var hidden = await ImageModerationService.HiddenAmongAsync(db, ids, cancellationToken);
        return [.. records.Select(r => hidden.Count == 0 ? r.Document : ImageIds.Without(r.Type, r.Document, hidden))];
    }

    /// <summary>
    /// The image that lists and link pickers show for each published record, keyed by record ID: a video's cover, a
    /// person's portrait, or a studio's logo. The same rules as <see cref="FilterAsync"/> apply in one batched query:
    /// nothing while artwork is switched off, and never a hidden use. Records without such an image are left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> ListImagesAsync(IEnumerable<RecordEntity> records, CancellationToken cancellationToken)
    {
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            if (ListImageField(RecordTypes.Parse(record.Type)) is { } field
                && JsonNode.Parse(record.Document)?[field] is JsonValue value && value.TryGetValue<string>(out var id) && ImageIds.IsValid(id))
            {
                wanted[record.Id] = id;
            }
        }
        if (wanted.Count == 0 || !(await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
        var hidden = await ImageModerationService.HiddenAmongAsync(db, [.. wanted.Values.Distinct(StringComparer.Ordinal)], cancellationToken);
        return wanted.Where(w => !hidden.Contains(w.Value)).ToDictionary(w => w.Key, w => w.Value, StringComparer.Ordinal);
    }

    /// <summary>The field whose image represents a record in lists: <c>coverImageId</c>, <c>portraitImageId</c>, or <c>logoImageId</c>.</summary>
    public static string? ListImageField(RecordType type) => type switch
    {
        RecordType.Video => "coverImageId",
        RecordType.Person => "portraitImageId",
        RecordType.Studio => "logoImageId",
        _ => null,
    };
}
