using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.History;
using Metashare.Server.Features.Merges;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

/// <summary>
/// The image side of a merge of published duplicates (decision records 0017 and 0020). The merge plan already combined
/// the galleries within their limit as the reviewer chose and picked the cover, portrait, or logo, and the survivor's
/// new revision references those uses, so they moved with their visibility. This handler runs inside the merge
/// transaction and ends what the retired record itself still holds: its document no longer counts as published
/// artwork. Its retained revisions keep their references until the history expires them, as for any edit, and a file
/// left without any reference starts its 30-day deletion delay.
/// </summary>
public sealed class RecordMergeImages(MetashareDbContext db, TimeProvider clock) : IRecordMergeHandler
{
    public Task OnMergedAsync(RecordMergeContext merge, CancellationToken cancellationToken) =>
        RecordImageRelease.ReleaseAsync(db, merge.RetiredId, ["record"], clock.GetUtcNow(), cancellationToken);
}

/// <summary>
/// Refuses the restoration of a revision whose artwork is no longer available (decision records 0017 and 0020): an
/// image use a reviewer hid stays hidden, so restoration cannot bring it back, and a use whose file was deleted
/// cannot be shown again. The reviewer starts a corrected proposal without those images instead.
/// </summary>
public sealed class ImageRestorationCheck(MetashareDbContext db) : IRevisionRestorationCheck
{
    public const string ImageHidden = ArtworkReferences.ImageHidden;
    public const string ImageUnavailable = "image_unavailable";

    public async Task<IReadOnlyList<RestorationRestriction>> FindRestrictionsAsync(
        string recordId, int revision, RecordType type, JsonObject document, CancellationToken cancellationToken)
    {
        var images = ImageIds.Of(type, document).ToList();
        if (images.Count == 0)
        {
            return [];
        }
        var ids = images.Select(i => i.ImageId).Distinct(StringComparer.Ordinal).ToArray();
        var stored = await db.Set<ImageUseEntity>().AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, Hidden = u.HiddenAt != null }).ToDictionaryAsync(u => u.Id, u => u.Hidden, StringComparer.Ordinal, cancellationToken);
        var result = new List<RestorationRestriction>();
        foreach (var (field, id) in images)
        {
            if (!stored.TryGetValue(id, out var hidden))
            {
                result.Add(new RestorationRestriction(ImageUnavailable,
                    $"An image of this revision ({field}) is no longer stored. Start a corrected proposal without it.", field));
            }
            else if (hidden)
            {
                result.Add(new RestorationRestriction(ImageHidden,
                    $"A reviewer hid an image of this revision ({field}). Restoration cannot bring it back; start a corrected proposal without it.", field));
            }
        }
        return result;
    }
}
