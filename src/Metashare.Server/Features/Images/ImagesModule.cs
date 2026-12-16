using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Images;

/// <summary>Maps storage failures to the API's 503 error, without the provider's details.</summary>
public static class StorageErrors
{
    public static MetashareException Unavailable() =>
        new(ErrorKind.Unavailable, "storage_unavailable", "Image storage cannot be reached right now. Records stay available; try the upload again later.")
        {
            RetryAfterSeconds = Hosting.ServiceOutage.RetryAfterSeconds,
        };
}

/// <summary>Turns a failed storage operation inside an image endpoint into <see cref="StorageErrors.Unavailable"/>.</summary>
public sealed class StorageErrorFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (ObjectStorageException)
        {
            throw StorageErrors.Unavailable();
        }
    }
}

/// <summary>
/// Images in S3-compatible object storage (decision record 0017): the storage connection, artwork uploads and
/// delivery, profile pictures, the public share logo, moderation of single uses, cleanup, and the inventory.
/// </summary>
public sealed class ImagesModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        // Read lazily from the final configuration, like the other options; the startup task resolves it, so an
        // incomplete or invalid storage configuration stops startup with a message that names settings, never values.
        services.AddSingleton(sp => new ObjectStorageConfiguration(ObjectStorageOptions.Load(sp.GetRequiredService<IConfiguration>())));
        services.AddSingleton<ObjectStorageHealth>();
        services.AddSingleton<ObjectStorageVerification>();
        services.AddSingleton<ImageProcessor>();
        // A plain client without IHttpClientFactory's logging handlers, which would log request URLs. Redirects are
        // never followed, so a misconfigured endpoint cannot bounce signed requests elsewhere. Callers check
        // ObjectStorageConfiguration.IsConfigured before resolving it.
        services.AddSingleton<IObjectStorage>(sp => new S3ObjectStorage(
            sp.GetRequiredService<ObjectStorageConfiguration>().Options ?? throw ObjectStorageService.NotConfigured(),
            new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(10),
            })
            {
                Timeout = TimeSpan.FromSeconds(60),
            },
            sp.GetRequiredService<ObjectStorageHealth>()));

        services.AddScoped<ObjectStorageService>();
        services.AddScoped<ImageStore>();
        services.AddScoped<ImageDelivery>();
        services.AddScoped<ImageDuplicates>();
        services.AddScoped<ImageInventory>();
        services.AddScoped<ArtworkReferences>();
        services.AddScoped<ImageUseSeparation>();
        services.AddScoped<ArtworkSwitch>();
        services.AddScoped<PublishedArtwork>();
        services.AddScoped<ProfilePictureService>();
        services.AddScoped<ShareLogoService>();
        services.AddScoped<ImageModerationService>();
        services.AddScoped<Archive.IArchivedRecordReferences, ArchivedRecordImages>();
        services.AddScoped<Merges.IRecordMergeHandler, RecordMergeImages>();
        services.AddScoped<History.IRevisionRestorationCheck, ImageRestorationCheck>();
        services.AddSingleton(new SettingsGroup("member_profiles", "Member profiles", 60, [ShareSettings.CommunityProfilesEnabled, ShareSettings.ProfilePicturesEnabled]));
        services.AddScoped<IShareSettingsChangeHandler, ArtworkSettingsChangeHandler>();
        services.AddScoped<IMemberLifecycleHandler, ProfilePictureLifecycleHandler>();
        services.AddScoped<IScheduledActionHandler, ImageCleanupHandler>();
        services.AddScoped<IScheduledActionHandler, ImagePurgeHandler>();
        services.AddScoped<IScheduledActionHandler, ImageOrphanSweepHandler>();
        services.AddScoped<IScheduledActionHandler, ImageRestoreCheckHandler>();
        services.AddScoped<MissingImagesService>();
        services.AddSingleton<Backup.IPostRestoreStep, ImagesAfterRestoreStep>();
        services.AddScoped<IStartupTask, ObjectStorageStartupTask>();
        services.AddScoped<IStartupTask, ImageCleanupStartupTask>();

        // Raw image bodies up to the upload limit on exactly these routes; everything else keeps the 1 MiB cap.
        foreach (var (method, path) in new[] { ("POST", "/api/web/images"), ("PUT", "/api/web/account/picture"), ("PUT", "/api/web/admin/share-logo") })
        {
            services.AddSingleton(new WebLargeBodyRoute(method, path, ImageRules.MaxUploadBytes, "image_too_large",
                $"Images can be at most {ImageRules.MaxUploadBytes / (1024 * 1024)} MB."));
        }
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var web = routes.Web.MapGroup("").AddEndpointFilter<StorageErrorFilter>();

        // Catalog artwork: upload into the member's work, discard a fresh upload, and deliver one use.
        web.MapPost("/images", (string? purpose, HttpRequest request, RequestActor current, ImageStore store, CancellationToken ct) =>
            store.UploadAsync(current.Require(), purpose, request.Body, ct))
            .WithMetadata(new ThrottledActionAttribute(MemberActionKind.Upload));
        web.MapDelete("/images/{id}", async (string id, RequestActor current, ImageStore store, CancellationToken ct) =>
        {
            await store.DiscardAsync(current.Require(), id, ct);
            return Results.NoContent();
        });
        // Images of an editor's gallery that hold the same stored file, to flag duplicates in a reopened draft.
        web.MapGet("/images/duplicates", (string? ids, RequestActor current, ImageDuplicates service, CancellationToken ct) =>
            service.FindAsync(current.Require(), ids, ct));
        web.MapMethods("/images/{id}", ["GET", "HEAD"], (string id, RequestActor current, ImageDelivery delivery, IServiceProvider services, CancellationToken ct) =>
            DeliverAsync(current, delivery, services, id, thumbnail: false, ct));
        web.MapMethods("/images/{id}/thumbnail", ["GET", "HEAD"], (string id, RequestActor current, ImageDelivery delivery, IServiceProvider services, CancellationToken ct) =>
            DeliverAsync(current, delivery, services, id, thumbnail: true, ct));

        // Moderation of a single use, for the content-report workflow.
        web.MapPost("/review/images/{id}/visibility", (string id, ImageVisibilityRequest request, RequestActor current, ImageModerationService service, CancellationToken ct) =>
            service.SetVisibilityAsync(current.Require(), id, request, ct));

        // The signed-in member's profile picture.
        web.MapGet("/account/picture", (RequestActor current, ProfilePictureService service, CancellationToken ct) => service.GetAsync(current.Require(), ct));
        web.MapPut("/account/picture", (HttpRequest request, RequestActor current, ProfilePictureService service, CancellationToken ct) =>
            service.SetAsync(current.Require(), request.Body, ct))
            .WithMetadata(new ThrottledActionAttribute(MemberActionKind.Upload));
        web.MapDelete("/account/picture", async (RequestActor current, ProfilePictureService service, CancellationToken ct) =>
        {
            await service.RemoveAsync(current.Require(), ct);
            return Results.NoContent();
        });

        // The public share logo, stored in the database.
        web.MapMethods("/share/logo", ["GET", "HEAD"], async (HttpContext http, ShareLogoService service, CancellationToken ct) =>
        {
            var logo = await service.GetAsync(ct) ?? throw MetashareException.NotFound("logo_not_found", "This share has no logo.");
            var etag = $"\"{logo.Sha256}\"";
            http.Response.Headers.CacheControl = "public, no-cache";
            http.Response.Headers.ETag = etag;
            http.Response.Headers.XContentTypeOptions = "nosniff";
            if (http.Request.Headers.IfNoneMatch.Any(v => v is not null && v.Split(',').Any(t => t.Trim() == etag)))
            {
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }
            return Results.Bytes(logo.Content, "image/webp");
        }).WithMetadata(new AllowWhileRestrictedAttribute(RestrictionCodes.DeletionPending));
        web.MapPut("/admin/share-logo", (HttpRequest request, RequestActor current, ShareLogoService service, CancellationToken ct) =>
            service.SetAsync(current.Require(), request.Body, ct))
            .WithMetadata(new ThrottledActionAttribute(MemberActionKind.Upload));
        web.MapDelete("/admin/share-logo", async (RequestActor current, ShareLogoService service, CancellationToken ct) =>
        {
            await service.RemoveAsync(current.Require(), ct);
            return Results.NoContent();
        });

        // The storage connection and the artwork switch.
        web.MapGet("/admin/storage", (RequestActor current, ObjectStorageService service, CancellationToken ct) => service.GetStatusAsync(current.Require(), ct));
        web.MapPost("/admin/storage/verify", (RequestActor current, ObjectStorageService service, CancellationToken ct) => service.VerifyAsync(current.Require(), ct));
        web.MapGet("/admin/images/missing", (RequestActor current, MissingImagesService service, CancellationToken ct) => service.ListAsync(current.Require(), ct));
        web.MapGet("/admin/artwork/disable-preview", (RequestActor current, ArtworkSwitch service, CancellationToken ct) =>
            service.PreviewDisableAsync(current.Require(), ct));
    }

    private static async Task<IResult> DeliverAsync(
        RequestActor current, ImageDelivery delivery, IServiceProvider services, string id, bool thumbnail, CancellationToken cancellationToken)
    {
        var image = await delivery.AuthorizeAsync(current.Require(), id, thumbnail, cancellationToken);
        return new StoredImageResult(image, services.GetRequiredService<IObjectStorage>());
    }
}
