using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

/// <summary>The images of a list that hold the same stored file, each group in the order the list names them.</summary>
public sealed record ImageDuplicatesView(IReadOnlyList<IReadOnlyList<string>> Groups);

/// <summary>
/// Finds images of an editor's gallery that hold the same stored file, so the editor can flag a duplicate in a draft
/// reopened later, when it no longer knows which file each upload came from (vision 902). Every upload gets its own
/// use ID, but the server keeps one file per optimized output, so the same picture uploaded twice shares a file. Only
/// uses the actor may view count; others are ignored without saying so, like a refused image delivery. The response
/// names no file, digest, or storage key.
/// </summary>
public sealed class ImageDuplicates(MetashareDbContext db, ImageDelivery delivery)
{
    /// <summary>More than any gallery holds, with room for a gallery the member is still trimming.</summary>
    public const int MaxIds = 40;

    public async Task<ImageDuplicatesView> FindAsync(Actor actor, string? ids, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ContributeChanges);
        var requested = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToList();
        if (requested.Count > MaxIds)
        {
            throw MetashareException.Validation([new FieldError("ids", "too_many_items", $"Ask for at most {MaxIds} images at once.")]);
        }
        if (requested.Any(id => !ImageIds.IsValid(id)))
        {
            throw MetashareException.Validation([new FieldError("ids", "invalid_value", "Use image IDs separated by commas.")]);
        }
        if (requested.Count < 2)
        {
            return new ImageDuplicatesView([]);
        }
        var uses = await db.Set<ImageUseEntity>().AsNoTracking().Where(u => requested.Contains(u.Id)).ToListAsync(cancellationToken);
        var visible = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var use in uses)
        {
            if (use.Purpose != ImagePurposes.Profile && await delivery.MayViewAsync(actor, use, cancellationToken))
            {
                visible[use.Id] = use.FileSha256;
            }
        }
        var groups = requested.Where(visible.ContainsKey)
            .GroupBy(id => visible[id], StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => (IReadOnlyList<string>)[.. g])
            .ToList();
        return new ImageDuplicatesView(groups);
    }
}
