using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Server.Features.Images;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.Extended.Tests.Infrastructure;

public sealed record ImageVariantDto(int Width, int Height, long Bytes);

public sealed record UploadedImageDto(string Id, string Purpose, int Width, int Height, long Bytes, ImageVariantDto? Thumbnail, DateTimeOffset HeldUntil);

public sealed record StorageUsageDto(int Files, long Bytes);

public sealed record StorageStatusDto(
    bool Configured, string State, string? Endpoint, string? Bucket, string? Region, bool? PathStyle, bool Verified,
    DateTimeOffset? VerifiedAt, string? LastError, bool ArtworkEnabled, bool ProfilePicturesEnabled, StorageUsageDto Usage);

public sealed record VerificationDto(bool Verified, string? Step, string? Error, string? Message);

public sealed record ProfilePictureDto(string? ImageId, bool Available, int? Width, int? Height);

/// <summary>
/// Makes the storage connection of a share unreachable on demand: while <see cref="Reachable"/> is false, every
/// request fails like a refused connection before it leaves the process.
/// </summary>
public sealed class StorageSwitch : DelegatingHandler
{
    public StorageSwitch()
        : base(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
    }

    public bool Reachable { get; set; } = true;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Reachable ? base.SendAsync(request, cancellationToken) : throw new HttpRequestException("Connection refused (simulated).");
}

/// <summary>A share connected to its own bucket in the storage container, with a switch to make the storage unreachable.</summary>
public sealed class ImageShare : IAsyncDisposable
{
    private ImageShare(TestShare share, TestBucket? bucket, StorageSwitch storageSwitch)
    {
        Share = share;
        Bucket = bucket;
        Switch = storageSwitch;
    }

    public TestShare Share { get; }

    public TestBucket? Bucket { get; }

    public StorageSwitch Switch { get; }

    /// <summary>Starts a share. With <paramref name="storage"/> it is connected to a fresh private bucket.</summary>
    public static async Task<ImageShare> StartAsync(
        PostgresFixture postgres, ObjectStorageFixture? storage, Action<IServiceCollection>? configure = null, IReadOnlyDictionary<string, string?>? settings = null) =>
        await StartOnBucketAsync(postgres, storage is null ? null : await storage.CreateBucketAsync(), configure, settings);

    /// <summary>
    /// Starts a share connected to an existing bucket, optionally on an existing database at a given time, for example
    /// the target of a restore that keeps using the bucket of the backed-up share.
    /// </summary>
    public static async Task<ImageShare> StartOnBucketAsync(
        PostgresFixture postgres,
        TestBucket? bucket,
        Action<IServiceCollection>? configure = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        TestDatabase? database = null,
        DateTimeOffset? startAt = null)
    {
        var storageSwitch = new StorageSwitch();
        var all = new Dictionary<string, string?>(bucket?.Settings ?? new Dictionary<string, string?>());
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            all[key] = value;
        }
        var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            Settings = all,
            Database = database,
            StartAt = startAt,
            ConfigureServices = services =>
            {
                if (bucket is not null)
                {
                    services.Replace(ServiceDescriptor.Singleton<IObjectStorage>(sp => new S3ObjectStorage(
                        sp.GetRequiredService<ObjectStorageConfiguration>().Options!, new HttpClient(storageSwitch), sp.GetRequiredService<ObjectStorageHealth>())));
                }
                configure?.Invoke(services);
            },
        });
        return new ImageShare(share, bucket, storageSwitch);
    }

    /// <summary>The share's own storage client, for checks of the bucket contents.</summary>
    public IObjectStorage Storage => Share.Services.GetRequiredService<IObjectStorage>();

    public async Task<List<string>> StoredKeysAsync()
    {
        var keys = new List<string>();
        await foreach (var item in Storage.ListAsync("", CancellationToken.None))
        {
            keys.Add(item.Key);
        }
        return keys;
    }

    public async ValueTask DisposeAsync()
    {
        await Share.DisposeAsync();
        Switch.Dispose();
    }
}

/// <summary>Image workflows through the real web API.</summary>
public static class ImageScenario
{
    public static async Task<HttpResponseMessage> SendImageAsync(this MemberClient member, HttpMethod method, string path, byte[] bytes, string contentType = "image/jpeg")
    {
        using var request = new HttpRequestMessage(method, path) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return await member.Http.SendAsync(request);
    }

    public static async Task<UploadedImageDto> UploadAsync(this MemberClient member, byte[] bytes, string purpose = "video")
    {
        using var response = await member.SendImageAsync(HttpMethod.Post, $"/api/web/images?purpose={purpose}", bytes);
        return await MemberClient.Read<UploadedImageDto>(response);
    }

    public static async Task<ErrorDto> FailUploadAsync(this MemberClient member, byte[] bytes, HttpStatusCode status, string purpose = "video")
    {
        using var response = await member.SendImageAsync(HttpMethod.Post, $"/api/web/images?purpose={purpose}", bytes);
        return await MemberClient.ReadError(response, status);
    }

    /// <summary>Fetches an image use and returns the status, the body, and the response headers.</summary>
    public static async Task<(HttpStatusCode Status, byte[] Body, HttpResponseMessage Response)> FetchImageAsync(this MemberClient member, string id, bool thumbnail = false)
    {
        var response = await member.Http.GetAsync($"/api/web/images/{id}{(thumbnail ? "/thumbnail" : "")}");
        return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(), response);
    }

    public static async Task<HttpStatusCode> ImageStatusAsync(this MemberClient member, string id, bool thumbnail = false)
    {
        using var response = await member.Http.GetAsync($"/api/web/images/{id}{(thumbnail ? "/thumbnail" : "")}");
        return response.StatusCode;
    }

    public static Task<StorageStatusDto> StorageStatusAsync(this MemberClient admin) => admin.GetAsync<StorageStatusDto>("/api/web/admin/storage");

    public static async Task<VerificationDto> VerifyStorageAsync(this MemberClient admin)
    {
        using var response = await admin.Http.PostAsync("/api/web/admin/storage/verify", null);
        return await MemberClient.Read<VerificationDto>(response);
    }

    public static async Task<HttpResponseMessage> PatchSettingsAsync(this MemberClient admin, Dictionary<string, object?> values)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/api/web/admin/settings") { Content = JsonContent.Create(new { values }, options: MemberClient.Json) };
        return await admin.Http.SendAsync(request);
    }

    public static async Task SetArtworkAsync(this MemberClient admin, bool enabled)
    {
        using var response = await admin.PatchSettingsAsync(new() { ["artwork.enabled"] = enabled });
        await MemberClient.Expect(response, HttpStatusCode.OK);
    }

    /// <summary>A new video draft item with the given gallery; the cover defaults to the first image.</summary>
    public static object VideoWithImages(string title, string reference, string[] imageIds, string? cover = null)
    {
        var document = new JsonObject { ["title"] = title, ["imageIds"] = new JsonArray([.. imageIds.Select(i => (JsonNode)i)]) };
        if (cover is not null)
        {
            document["coverImageId"] = cover;
        }
        return new { @ref = reference, type = "video", action = "create", document };
    }

    /// <summary>Drafts, previews, and submits a video with images, then approves it. Returns the video ID.</summary>
    public static async Task<string> PublishVideoWithImagesAsync(MemberClient author, MemberClient reviewer, string title, params string[] imageIds)
    {
        var draft = await author.CreateDraftAsync(VideoWithImages(title, "new-1", imageIds));
        var submitted = await author.PreviewAndSubmitAsync(draft);
        if (submitted.Outcome == "published")
        {
            return submitted.RecordIds!["new-1"];
        }
        var decision = await reviewer.ApproveAsync(submitted.SubmissionId!.Value, 1);
        return decision.RecordIds!["new-1"];
    }

    public static async Task<JsonObject> SetVisibilityAsync(this MemberClient reviewer, string imageId, bool hidden, string? reason = "Reported as unsuitable.")
    {
        using var response = await reviewer.SendAsync(HttpMethod.Post, $"/api/web/review/images/{imageId}/visibility", new { hidden, reason });
        return await MemberClient.Read<JsonObject>(response);
    }
}
