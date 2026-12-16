using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;

namespace Metashare.Server.Features.Images;

/// <summary>One record a publication writes: its record ID, type, the document to write, and the document it replaces.</summary>
public sealed record PublishedArtworkItem(string RecordId, RecordType Type, JsonObject Document, JsonObject? Current);

/// <summary>
/// Gives every approved use of an image its own opaque ID and review status (vision: published artwork only; decision
/// record 0017, proposed decision 6). A proposal may reuse an image that another record publishes or published, or put
/// the same fresh upload on two records. Publication then writes a new use of the same stored file for the record,
/// with the author of the original upload, and the record's document carries the new ID. The new use starts with its
/// own review status: hiding the image on one record leaves the other record as it is, while the file stays stored
/// once. A hidden source refuses the publication, because a copy would be hidden without a decision recorded for it.
/// An image the record already shows keeps its ID, and so does an image of the record's own earlier revisions, which
/// a restoration brings back. Runs inside the publication transaction: the candidate use rows are locked, so two
/// publications that take the same fresh upload serialize and the second one gets a new use. The deferred exclusion
/// constraint <c>image_references_one_record_per_use</c> is the last line of defense.
/// </summary>
public sealed class ImageUseSeparation(MetashareDbContext db)
{
    /// <summary>Returns the documents to write, in the order given, with reused images moved to their own uses.</summary>
    public async Task<IReadOnlyList<JsonObject>> SeparateAsync(IReadOnlyList<PublishedArtworkItem> items, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var candidates = new List<(int Index, string Id)>();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var kept = item.Current is null
                ? []
                : ImageIds.Of(item.Type, item.Current).Select(i => i.ImageId).ToHashSet(StringComparer.Ordinal);
            candidates.AddRange(ImageIds.Of(item.Type, item.Document).Select(i => i.ImageId)
                .Where(id => !kept.Contains(id)).Distinct(StringComparer.Ordinal).Select(id => (index, id)));
        }
        if (candidates.Count == 0)
        {
            return [.. items.Select(i => i.Document)];
        }

        var ids = candidates.Select(c => c.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        // NO KEY UPDATE serializes publications of the same use without blocking drafts that reference it.
        var uses = (await db.QueryAsync("""
            SELECT id, file_sha256, purpose, uploaded_by, hidden_at, hidden_by, hidden_reason
            FROM image_uses WHERE id = ANY(@ids) ORDER BY id FOR NO KEY UPDATE
            """, r => new ImageUseEntity
        {
            Id = r.GetString(0),
            FileSha256 = r.GetString(1),
            Purpose = r.GetString(2),
            UploadedBy = r.IsDBNull(3) ? null : r.GetGuid(3),
            HiddenAt = r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
            HiddenBy = r.IsDBNull(5) ? null : r.GetGuid(5),
            HiddenReason = r.IsDBNull(6) ? null : r.GetString(6),
        }, cancellationToken, RawSql.Param("ids", ids))).ToDictionary(u => u.Id, StringComparer.Ordinal);
        var holders = (await db.QueryAsync("""
            SELECT DISTINCT use_id, record_id FROM image_references
            WHERE use_id = ANY(@ids) AND holder_kind IN ('record', 'revision')
            """, r => (UseId: r.GetString(0), RecordId: r.GetString(1)), cancellationToken, RawSql.Param("ids", ids)))
            .ToLookup(h => h.UseId, h => h.RecordId, StringComparer.Ordinal);

        var claimed = new Dictionary<string, string>(StringComparer.Ordinal);
        var maps = items.Select(_ => new Dictionary<string, string>(StringComparer.Ordinal)).ToArray();
        foreach (var (index, id) in candidates)
        {
            if (!uses.TryGetValue(id, out var source))
            {
                // The evaluation refused unknown images; nothing to separate.
                continue;
            }
            var recordId = items[index].RecordId;
            var elsewhere = holders[id].Any(holder => holder != recordId)
                || claimed.TryGetValue(id, out var owner) && owner != recordId;
            if (!elsewhere)
            {
                claimed[id] = recordId;
                continue;
            }
            if (source.HiddenAt is not null)
            {
                // The evaluation refuses a hidden image the record does not show yet; a reviewer hid it since. A copy
                // would carry a hidden state that no decision recorded for it explains, so nothing is published.
                throw new MetashareException(ErrorKind.Conflict, ArtworkReferences.ImageHidden,
                    "A reviewer hid an image of this proposal in the meantime. Nothing was published. Preview again and choose another image.")
                {
                    Details = new Dictionary<string, object?> { ["recordId"] = recordId, ["imageId"] = id },
                };
            }
            // A new use has its own review status: it starts visible, whatever decisions name other uses of the file.
            var copy = ImageStore.NewUse(source.FileSha256, source.Purpose, source.UploadedBy, now);
            db.Add(copy);
            maps[index][id] = copy.Id;
        }
        if (maps.All(m => m.Count == 0))
        {
            return [.. items.Select(i => i.Document)];
        }
        // The new uses exist before the records whose reference triggers look them up.
        await db.SaveChangesAsync(cancellationToken);
        return [.. items.Select((item, index) => ImageIds.Replace(item.Type, item.Document, maps[index]))];
    }
}
