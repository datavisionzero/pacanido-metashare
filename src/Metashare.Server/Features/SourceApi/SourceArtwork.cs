using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Core.Catalog;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.ContentReports;
using Metashare.Server.Features.Discovery;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.SourceApi;

/// <summary>Artwork for libraries, advertised as <c>artwork</c> while artwork is on and storage is configured.</summary>
public sealed class ArtworkCapability(ObjectStorageConfiguration storage) : ISourceCapability
{
    public int Order => 30;

    public void Describe(CapabilitiesBuilder builder, ShareSettingsSnapshot settings)
    {
        if (settings.Get(ShareSettings.ArtworkEnabled) && storage.IsConfigured)
        {
            builder.Capabilities.Add("artwork");
        }
    }
}

/// <summary>
/// <c>GET v1/artwork/{id}</c>: the published static WebP of one image use that a source v1 document can name, a video
/// gallery image or a person portrait. Every request rechecks the artwork setting, that use's visibility, and that a
/// published record that is not withheld uses it now. Drafts, archives, older revisions, studio logos, and profile
/// pictures are never delivered here, and every refusal is a 404. The image is streamed, never redirected.
/// </summary>
public sealed class SourceArtworkService(
    MetashareDbContext db, ShareSettingsStore settings, ObjectStorageConfiguration storage, ContentRestrictions restrictions)
{
    public async Task<DeliverableImage> AuthorizeAsync(Actor actor, string id, CancellationToken cancellationToken)
    {
        actor.RequireScope(ApiKeyScope.Read);
        if (!ImageIds.IsValid(id) || !storage.IsConfigured || !(await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled))
        {
            throw NotFound();
        }
        var row = await db.Set<ImageUseEntity>().AsNoTracking()
            .Where(u => u.Id == id && u.HiddenAt == null && (u.Purpose == ImagePurposes.Video || u.Purpose == ImagePurposes.Portrait))
            .Join(db.Set<ImageFileEntity>().AsNoTracking(), u => u.FileSha256, f => f.Sha256, (u, f) => new { Use = u, File = f })
            .SingleOrDefaultAsync(cancellationToken) ?? throw NotFound();
        var recordType = row.Use.Purpose == ImagePurposes.Video ? "video" : "person";
        var holders = await db.QueryAsync("""
            SELECT rec.id, rec.document::text
            FROM image_references r
            JOIN records rec ON rec.id = r.record_id
            WHERE r.use_id = @id AND r.holder_kind = 'record' AND rec.state = 'published' AND rec.type = @type
            """, r => (Id: r.GetString(0), Document: r.GetString(1)), cancellationToken, RawSql.Param("id", id), RawSql.Param("type", recordType));
        // The use must remain in the document as members see it: not withheld, and not removed by a hidden value.
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        var type = RecordTypes.Parse(recordType);
        var visible = holders.Any(h => !snapshot.IsWithheld(h.Id)
            && ImageIds.Of(type, JsonNode.Parse(SourceRestrictions.Visible(snapshot, h.Id, type, h.Document)) as JsonObject ?? []).Any(i => i.ImageId == id));
        if (!visible)
        {
            throw NotFound();
        }
        return new DeliverableImage(ImageKeys.Image(row.File.Sha256), $"\"{row.File.Sha256}\"", row.File.ByteSize);
    }

    private static Core.Errors.MetashareException NotFound() =>
        Core.Errors.MetashareException.NotFound("artwork_not_found", "This artwork does not exist or is not available.");
}
