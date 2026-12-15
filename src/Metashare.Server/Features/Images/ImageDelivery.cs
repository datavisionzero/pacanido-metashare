using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

/// <summary>The stored object a request may receive: its key, digest, and size.</summary>
public sealed record DeliverableImage(string Key, string ETag, long Size);

/// <summary>
/// Decides per request whether the actor may see one image use, from current data (decision record 0017). The
/// bucket stays private; the application streams every image after this check and never redirects. Any refusal is a
/// 404, so a member cannot tell a hidden, unpublished, or foreign image from a missing one.
/// <list type="bullet">
/// <item>Catalog artwork is delivered only while the artwork setting is on.</item>
/// <item>A hidden use reaches only reviewers (catalog artwork) or member administrators (profile pictures).</item>
/// <item>A use referenced by a published record reaches every member who may browse the catalog.</item>
/// <item>Archived and other unpublished records and retained revisions reach Moderators and Administrators.</item>
/// <item>A draft reaches its author; a submission its author and reviewers; a fresh upload its uploader.</item>
/// <item>A current profile picture reaches every signed-in member.</item>
/// </list>
/// </summary>
public sealed class ImageDelivery(MetashareDbContext db, ShareSettingsStore settings, ObjectStorageConfiguration configuration, ContentReports.ContentRestrictions restrictions)
{
    public async Task<DeliverableImage> AuthorizeAsync(Actor actor, string id, bool thumbnail, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        return await DeliverAsync(id, thumbnail, use => MayViewAsync(actor, use, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// An image of the actor's own unpublished work for the Contribution API (decision record 0022): a fresh upload,
    /// or an image of the actor's draft or submission, while artwork is on and no reviewer hid it. Published artwork
    /// is delivered by the Metadata Source API, and nothing else is reachable here.
    /// </summary>
    public async Task<DeliverableImage> AuthorizeOwnWorkAsync(Actor actor, string id, bool thumbnail, CancellationToken cancellationToken)
    {
        if (!actor.Can(Permission.ContributeChanges) && !actor.Can(Permission.ManageOwnSubmissions))
        {
            throw MetashareException.Forbidden();
        }
        return await DeliverAsync(id, thumbnail, use => MayViewOwnWorkAsync(actor, use, cancellationToken), cancellationToken);
    }

    private async Task<DeliverableImage> DeliverAsync(string id, bool thumbnail, Func<ImageUseEntity, Task<bool>> mayView, CancellationToken cancellationToken)
    {
        if (!ImageIds.IsValid(id) || !configuration.IsConfigured)
        {
            throw NotFound();
        }
        var row = await db.Set<ImageUseEntity>().AsNoTracking()
            .Where(u => u.Id == id)
            .Join(db.Set<ImageFileEntity>().AsNoTracking(), u => u.FileSha256, f => f.Sha256, (u, f) => new { Use = u, File = f })
            .SingleOrDefaultAsync(cancellationToken) ?? throw NotFound();
        if (!await mayView(row.Use))
        {
            throw NotFound();
        }
        var file = row.File;
        return thumbnail && file.ThumbnailSize is { } size
            ? new DeliverableImage(ImageKeys.Thumbnail(file.Sha256), $"\"{file.Sha256}-t\"", size)
            : new DeliverableImage(ImageKeys.Image(file.Sha256), $"\"{file.Sha256}\"", file.ByteSize);
    }

    private async Task<bool> MayViewOwnWorkAsync(Actor actor, ImageUseEntity use, CancellationToken cancellationToken)
    {
        if (use.Purpose == ImagePurposes.Profile || use.IsHidden || !(await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled))
        {
            return false;
        }
        var held = await db.QueryAsync("""
            SELECT 1 FROM image_references r
            LEFT JOIN drafts d ON d.id = r.draft_id
            LEFT JOIN submissions s ON s.id = r.submission_id
            WHERE r.use_id = @id
              AND ((r.holder_kind = 'upload' AND r.member_id = @member)
                OR (r.holder_kind = 'draft' AND d.author_id = @member)
                OR (r.holder_kind = 'submission' AND s.author_id = @member))
            LIMIT 1
            """, r => r.GetInt32(0), cancellationToken, RawSql.Param("id", use.Id), RawSql.Param("member", actor.MemberId));
        return held.Count > 0;
    }

    /// <summary>Whether the actor may see the use now. Shared with previews and comparisons, which must not reveal more.</summary>
    public async Task<bool> MayViewAsync(Actor actor, ImageUseEntity use, CancellationToken cancellationToken)
    {
        var profile = use.Purpose == ImagePurposes.Profile;
        if (!profile && !(await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled))
        {
            return false;
        }
        if (use.IsHidden)
        {
            return actor.Can(profile ? Permission.ManageMembers : Permission.ReviewSubmissions);
        }
        var holders = await db.QueryAsync("""
            SELECT r.holder_kind, rec.state, d.author_id, s.author_id, r.member_id, r.record_id
            FROM image_references r
            LEFT JOIN records rec ON rec.id = r.record_id AND r.holder_kind = 'record'
            LEFT JOIN drafts d ON d.id = r.draft_id
            LEFT JOIN submissions s ON s.id = r.submission_id
            WHERE r.use_id = @id
            """, r => new Holder(
                r.GetString(0),
                r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetGuid(2),
                r.IsDBNull(3) ? null : r.GetGuid(3),
                r.IsDBNull(4) ? null : r.GetGuid(4),
                r.IsDBNull(5) ? null : r.GetString(5)), cancellationToken, RawSql.Param("id", use.Id));
        if (profile)
        {
            return holders.Any(h => h.Kind == ImageHolderKinds.Profile) && actor.Can(Permission.BrowseCatalog)
                || use.UploadedBy == actor.MemberId;
        }
        if (use.UploadedBy == actor.MemberId)
        {
            return true;
        }
        // Artwork of a withheld record is as unavailable as the record itself (vision: community content reports).
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        foreach (var holder in holders)
        {
            var allowed = holder.Kind switch
            {
                ImageHolderKinds.Record when holder.RecordState == RecordStates.Published && holder.RecordId is { } recordId && snapshot.IsWithheld(recordId) =>
                    actor.Can(Permission.ModerateCatalog) || actor.Can(Permission.ReviewSubmissions),
                ImageHolderKinds.Record when holder.RecordState == RecordStates.Published => actor.Can(Permission.BrowseCatalog),
                ImageHolderKinds.Record or ImageHolderKinds.Revision => actor.Can(Permission.ModerateCatalog) || actor.Can(Permission.ReviewSubmissions),
                ImageHolderKinds.Draft => holder.DraftAuthor == actor.MemberId,
                ImageHolderKinds.Submission => holder.SubmissionAuthor == actor.MemberId || actor.Can(Permission.ReviewSubmissions),
                ImageHolderKinds.Upload => holder.Member == actor.MemberId,
                _ => false,
            };
            if (allowed)
            {
                return true;
            }
        }
        return false;
    }

    public static MetashareException NotFound() => MetashareException.NotFound("image_not_found", "This image does not exist or is not available to you.");

    private sealed record Holder(string Kind, string? RecordState, Guid? DraftAuthor, Guid? SubmissionAuthor, Guid? Member, string? RecordId);
}

/// <summary>
/// Streams one stored object to the response with a strong validator. The browser revalidates on every use
/// (<c>private, no-cache</c>), so a hidden image or a switched-off artwork setting takes effect at once while unchanged
/// images still answer 304 without a body.
/// </summary>
public sealed class StoredImageResult(DeliverableImage image, IObjectStorage storage) : IResult
{
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var response = httpContext.Response;
        response.Headers.CacheControl = "private, no-cache";
        response.Headers.ETag = image.ETag;
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        if (httpContext.Request.Headers.IfNoneMatch.Any(v => v is not null && v.Split(',').Any(t => t.Trim() == image.ETag)))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }
        StoredObject? opened;
        try
        {
            opened = await storage.GetAsync(image.Key, httpContext.RequestAborted);
        }
        catch (ObjectStorageException)
        {
            throw StorageErrors.Unavailable();
        }
        await using var stored = opened ?? throw ImageDelivery.NotFound();
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "image/webp";
        response.ContentLength = stored.Length ?? image.Size;
        if (HttpMethods.IsHead(httpContext.Request.Method))
        {
            return;
        }
        await stored.Content.CopyToAsync(response.Body, httpContext.RequestAborted);
    }
}
