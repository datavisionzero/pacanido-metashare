using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Images;
using Metashare.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-20: the object storage connection. Without one the share runs, the logo works, and artwork and profile pictures
/// cannot be enabled. A verified connection enables artwork; no uploaded image reaches the server's disk; the bucket
/// refuses anonymous reads; the application streams images only after its own check and never redirects; unreachable
/// storage leaves records readable, fails uploads clearly, and shows on the dashboard; the credentials appear in no
/// table, response, or log.
/// </summary>
public sealed class M3StorageConnectionTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M3-20")]
    public async Task Without_storage_the_share_runs_the_logo_works_and_image_settings_stay_off()
    {
        await using var images = await ImageShare.StartAsync(postgres, null);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var contributor = await share.AddMemberAsync(admin, "contributor", "carla");

        var bootstrap = await admin.RefreshAsync();
        Assert.False(bootstrap.Share.ArtworkEnabled);
        Assert.False(bootstrap.Share.ProfilePicturesAvailable);
        Assert.False(bootstrap.Share.HasLogo);

        foreach (var key in new[] { "artwork.enabled", "profiles.pictures_enabled" })
        {
            using var response = await admin.PatchSettingsAsync(new() { [key] = true });
            var error = await MemberClient.ReadError(response, HttpStatusCode.UnprocessableEntity);
            Assert.Contains(error.Fields!, f => f.Field == key && f.Code == "object_storage_required");
        }

        var status = await admin.StorageStatusAsync();
        Assert.Equal(("not_configured", false, false), (status.State, status.Configured, status.Verified));
        Assert.Equal("object_storage_not_configured", (await admin.FailAsync(HttpMethod.Post, "/api/web/admin/storage/verify", null, HttpStatusCode.Conflict)).Code);
        Assert.Equal("artwork_disabled", (await contributor.FailUploadAsync(TestImages.Jpeg(800, 600), HttpStatusCode.Conflict)).Code);
        using (var picture = await contributor.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(300, 300)))
        {
            Assert.Equal("object_storage_not_configured", (await MemberClient.ReadError(picture, HttpStatusCode.Conflict)).Code);
        }

        // The logo lives in the database and is public.
        using (var upload = await admin.SendImageAsync(HttpMethod.Put, "/api/web/admin/share-logo", TestImages.Png(2048, 1024), "image/png"))
        {
            var logo = await MemberClient.Read<JsonObject>(upload);
            Assert.Equal((1024, 512), (logo["width"]!.GetValue<int>(), logo["height"]!.GetValue<int>()));
        }
        using (var forbidden = await contributor.SendImageAsync(HttpMethod.Put, "/api/web/admin/share-logo", TestImages.Png(200, 100), "image/png"))
        {
            await MemberClient.ReadError(forbidden, HttpStatusCode.Forbidden);
        }
        var visitor = share.NewMember();
        using (var publicLogo = await visitor.Http.GetAsync("/api/web/share/logo"))
        {
            Assert.Equal(HttpStatusCode.OK, publicLogo.StatusCode);
            Assert.Equal("image/webp", publicLogo.Content.Headers.ContentType!.MediaType);
            Assert.Equal((1024, 512), TestImages.SizeOf(await publicLogo.Content.ReadAsByteArrayAsync()));
        }
        Assert.True((await visitor.RefreshAsync()).Share.HasLogo);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_files"));
    }

    [Fact]
    [Trait("Case", "M3-20")]
    public async Task A_verified_connection_enables_artwork_and_delivery_checks_access_without_redirects()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        // Setup verifies the configured connection and enables artwork and profile pictures.
        var admin = await share.CompleteSetupAsync();
        var bootstrap = await admin.RefreshAsync();
        Assert.True(bootstrap.Share.ArtworkEnabled);
        Assert.True(bootstrap.Share.ProfilePicturesAvailable);

        var status = await admin.StorageStatusAsync();
        Assert.Equal(("available", true, true), (status.State, status.Configured, status.Verified));
        Assert.Equal(images.Bucket!.Name, status.Bucket);
        var verification = await admin.VerifyStorageAsync();
        Assert.True(verification.Verified, verification.Message);
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            "SELECT count(*) FROM audit_log WHERE action = 'object_storage.verified' AND outcome = 'success'"));
        // The test object is gone again.
        Assert.DoesNotContain(await images.StoredKeysAsync(), k => k.StartsWith(ImageKeys.VerificationPrefix, StringComparison.Ordinal));

        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var dana = await share.AddMemberAsync(admin, "contributor", "dana");
        var uploaded = await carla.UploadAsync(TestImages.Jpeg(1600, 900));
        Assert.Equal((1600, 900, 400, 225), (uploaded.Width, uploaded.Height, uploaded.Thumbnail!.Width, uploaded.Thumbnail.Height));
        Assert.Matches("^[A-Za-z0-9]{22}$", uploaded.Id);

        var (code, body, response) = await carla.FetchImageAsync(uploaded.Id);
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Equal("image/webp", response.Content.Headers.ContentType!.MediaType);
            Assert.Null(response.Headers.Location);
            Assert.Contains("private", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            Assert.Equal((1600, 900), TestImages.SizeOf(body));
        }
        var (thumbCode, thumb, thumbResponse) = await carla.FetchImageAsync(uploaded.Id, thumbnail: true);
        thumbResponse.Dispose();
        Assert.Equal((HttpStatusCode.OK, (400, 225)), (thumbCode, TestImages.SizeOf(thumb)));

        // Nobody else sees the private upload, and nothing redirects to the provider.
        Assert.Equal(HttpStatusCode.NotFound, await dana.ImageStatusAsync(uploaded.Id));
        Assert.Equal(HttpStatusCode.Unauthorized, await share.NewMember().ImageStatusAsync(uploaded.Id));
        Assert.Equal(HttpStatusCode.NotFound, await carla.ImageStatusAsync("A" + new string('b', 21)));

        // The bucket itself refuses unsigned reads and listings.
        var key = (await images.StoredKeysAsync()).Single(k => k.StartsWith(ImageKeys.ImagesPrefix, StringComparison.Ordinal));
        using var anonymous = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false });
        using (var direct = await anonymous.GetAsync(images.Bucket.ObjectUrl(key)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, direct.StatusCode);
        }
        using (var listing = await anonymous.GetAsync(new Uri(images.Bucket.Endpoint, images.Bucket.Name + "?list-type=2")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, listing.StatusCode);
        }
        Assert.Equal(403, await images.Storage.AnonymousReadStatusAsync(key, CancellationToken.None));
    }

    [Fact]
    [Trait("Case", "M3-20")]
    public async Task Uploads_are_processed_in_memory_and_never_written_to_disk()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var upload = TestImages.LargeJpeg(6L * 1024 * 1024);
        var watched = new[]
        {
            Path.GetTempPath(),
            Directory.GetCurrentDirectory(),
            share.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>().ContentRootPath,
        }.Select(Path.GetFullPath).Distinct().ToList();
        var touched = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>();
        var watchers = watched.Select(path =>
        {
            var watcher = new FileSystemWatcher(path) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            watcher.Created += (_, e) => touched.TryAdd(e.FullPath, 0);
            watcher.Changed += (_, e) => touched.TryAdd(e.FullPath, 0);
            watcher.Renamed += (_, e) => touched.TryAdd(e.FullPath, 0);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }).ToList();
        // The temp folder can be large and busy; it is checked through the watcher only.
        var temp = Path.GetFullPath(Path.GetTempPath());
        var roots = watched.Where(p => !p.StartsWith(temp, StringComparison.Ordinal) && !temp.StartsWith(p, StringComparison.Ordinal)).ToList();
        var before = roots.SelectMany(Files).ToHashSet(StringComparer.Ordinal);

        UploadedImageDto uploaded;
        byte[] delivered;
        try
        {
            uploaded = await carla.UploadAsync(upload);
            var (_, body, response) = await carla.FetchImageAsync(uploaded.Id);
            response.Dispose();
            delivered = body;
            await Task.Delay(500);
        }
        finally
        {
            watchers.ForEach(w => w.Dispose());
        }

        // No file written meanwhile holds a piece of the upload or of the optimized image, and the content root and
        // working directory gained no file at all. Unrelated files of parallel tests may appear in the temp folder.
        var uploadSample = upload.AsMemory(upload.Length / 2, 256);
        var deliveredSample = delivered.AsMemory(delivered.Length / 2, Math.Min(256, delivered.Length / 2));
        foreach (var path in touched.Keys.Concat(roots.SelectMany(Files).Where(f => !before.Contains(f))).Distinct())
        {
            if (!File.Exists(path) || new FileInfo(path).Length is < 256 or > 64L * 1024 * 1024)
            {
                continue;
            }
            byte[] content;
            try
            {
                content = await File.ReadAllBytesAsync(path);
            }
            catch (IOException)
            {
                continue;
            }
            Assert.True(content.AsSpan().IndexOf(uploadSample.Span) < 0, $"A file contains the upload: {path}");
            Assert.True(content.AsSpan().IndexOf(deliveredSample.Span) < 0, $"A file contains the optimized image: {path}");
        }
        foreach (var root in roots)
        {
            Assert.DoesNotContain(Files(root), f => !before.Contains(f));
        }
        var digest = await ShaOfAsync(share, uploaded.Id);
        Assert.Contains(ImageKeys.Image(digest), await images.StoredKeysAsync());

        static IEnumerable<string> Files(string root)
        {
            try
            {
                return Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList();
            }
            catch (IOException)
            {
                return [];
            }
        }
    }

    [Fact]
    [Trait("Case", "M3-20")]
    public async Task Oversized_uploads_and_files_that_are_not_images_are_refused()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");

        // Declared too large: refused before the body is read.
        var tooLarge = new byte[ImageRules.MaxUploadBytes + 1];
        var refused = await carla.FailUploadAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge);
        Assert.Equal("image_too_large", refused.Code);

        // Streamed without a length: refused once the limit is passed.
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/web/images?purpose=video")
        {
            Content = new StreamContent(new ChunkedStream(ImageRules.MaxUploadBytes + 4096)),
        })
        {
            request.Headers.TransferEncodingChunked = true;
            using var response = await carla.Http.SendAsync(request);
            Assert.Equal("image_too_large", (await MemberClient.ReadError(response, HttpStatusCode.RequestEntityTooLarge)).Code);
        }

        // Exactly at the limit the size is accepted and the content decides.
        Assert.Equal("unsupported_image_type", (await carla.FailUploadAsync(new byte[ImageRules.MaxUploadBytes], HttpStatusCode.UnprocessableEntity)).Code);
        Assert.Equal("unsupported_image_type", (await carla.FailUploadAsync(Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"), HttpStatusCode.UnprocessableEntity)).Code);
        Assert.Equal("invalid_purpose", (await carla.FailUploadAsync(TestImages.Png(10, 10), HttpStatusCode.UnprocessableEntity, "profile")).Fields![0].Code);

        // Other web endpoints keep the 1 MiB cap.
        using (var big = await carla.SendImageAsync(HttpMethod.Post, "/api/web/contributions/drafts", new byte[2 * 1024 * 1024], "application/json"))
        {
            Assert.Equal("request_too_large", (await MemberClient.ReadError(big, HttpStatusCode.RequestEntityTooLarge)).Code);
        }
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_files"));
        Assert.Empty(await images.StoredKeysAsync());
    }

    [Fact]
    [Trait("Case", "M3-20")]
    public async Task Unreachable_storage_keeps_records_readable_fails_uploads_clearly_and_shows_on_the_dashboard()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cover = await carla.UploadAsync(TestImages.Jpeg(1200, 675));
        var video = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Harbor lights", cover.Id);
        Assert.Equal(HttpStatusCode.OK, await carla.ImageStatusAsync(cover.Id));

        images.Switch.Reachable = false;
        var record = await carla.RecordAsync(video);
        Assert.Equal("Harbor lights", record["title"]!.GetValue<string>());
        Assert.Equal(cover.Id, record["coverImageId"]!.GetValue<string>());
        var failed = await carla.FailUploadAsync(TestImages.Jpeg(800, 600), HttpStatusCode.ServiceUnavailable);
        Assert.Equal("storage_unavailable", failed.Code);
        Assert.Contains("Records stay available", failed.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await carla.ImageStatusAsync(cover.Id));

        var status = await admin.StorageStatusAsync();
        Assert.Equal(("unreachable", "unreachable"), (status.State, status.LastError));
        var verification = await admin.VerifyStorageAsync();
        Assert.Equal((false, "put", "unreachable"), (verification.Verified, verification.Step, verification.Error));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            "SELECT count(*) FROM audit_log WHERE action = 'object_storage.verification_failed' AND outcome = 'failure'"));

        // The administration dashboard's system health reports the failure and links to the storage page (M5).
        static JsonNode StorageHealth(JsonObject dashboard) =>
            dashboard["health"]!.AsArray().Single(h => h!["key"]!.GetValue<string>() == "object_storage")!;
        var failing = StorageHealth(await admin.GetAsync<JsonObject>("/api/web/admin/dashboard?range=30"));
        Assert.Equal(("failing", "/admin/storage"), (failing["state"]!.GetValue<string>(), failing["link"]!.GetValue<string>()));
        Assert.Contains("unreachable", failing["summary"]!.GetValue<string>(), StringComparison.Ordinal);

        // Once the storage answers again, a new test verifies it and images are delivered again.
        images.Switch.Reachable = true;
        Assert.Equal("unverified", (await admin.StorageStatusAsync()).State);
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        Assert.Equal("available", (await admin.StorageStatusAsync()).State);
        Assert.Equal(HttpStatusCode.OK, await carla.ImageStatusAsync(cover.Id));
        Assert.Equal("ok", StorageHealth(await admin.GetAsync<JsonObject>("/api/web/admin/dashboard?range=30"))["state"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M3-20")]
    public async Task The_credentials_appear_in_no_table_response_or_log()
    {
        var logs = new LogCapture();
        await using var images = await ImageShare.StartAsync(postgres, storage, logs.Install);
        var share = images.Share;
        var bucket = images.Bucket!;
        var responses = new StringBuilder();
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");

        responses.AppendLine((await admin.GetAsync<JsonObject>("/api/web/admin/storage")).ToJsonString());
        responses.AppendLine((await admin.VerifyStorageAsync()).ToString());
        responses.AppendLine((await admin.GetAsync<JsonObject>("/api/web/admin/settings")).ToJsonString());
        responses.AppendLine((await admin.GetAsync<JsonObject>("/api/web/bootstrap")).ToJsonString());
        responses.AppendLine((await admin.GetAsync<JsonObject>("/api/web/admin/audit")).ToJsonString());
        var uploaded = await carla.UploadAsync(TestImages.Jpeg(640, 480));
        responses.AppendLine(uploaded.ToString());
        images.Switch.Reachable = false;
        responses.AppendLine((await carla.FailUploadAsync(TestImages.Jpeg(640, 480), HttpStatusCode.ServiceUnavailable)).ToString());
        responses.AppendLine((await admin.GetAsync<JsonObject>("/api/web/admin/storage")).ToJsonString());
        responses.AppendLine((await admin.VerifyStorageAsync()).ToString());
        images.Switch.Reachable = true;
        var again = await admin.VerifyStorageAsync();
        Assert.True(again.Verified);
        responses.AppendLine(again.ToString());

        // A share with a wrong secret: the provider's refusal is reported by code only.
        await using var wrong = await ImageShare.StartAsync(postgres, storage, logs.Install,
            new Dictionary<string, string?>(bucket.Settings) { ["S3_SECRET_KEY"] = bucket.SecretKey + "x" });
        var wrongAdmin = await wrong.Share.CompleteSetupAsync();
        var refused = await wrongAdmin.VerifyStorageAsync();
        Assert.False(refused.Verified);
        Assert.Equal("put", refused.Step);
        Assert.False(string.IsNullOrEmpty(refused.Error));
        responses.AppendLine(refused.ToString());
        responses.AppendLine((await wrongAdmin.GetAsync<JsonObject>("/api/web/admin/storage")).ToJsonString());

        var tables = (await StateInspection.DumpTablesAsync(share.Database)).Concat(await StateInspection.DumpTablesAsync(wrong.Share.Database)).ToList();
        Assert.Contains(tables, t => t.Key == "object_storage_state" && t.Value.Length > 0);
        Assert.True(logs.Count > 0);
        foreach (var secret in new[] { bucket.AccessKey, bucket.SecretKey })
        {
            Assert.DoesNotContain(tables, t => t.Value.Contains(secret, StringComparison.Ordinal));
            Assert.DoesNotContain(secret, responses.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(secret, logs.Text, StringComparison.Ordinal);
        }
    }

    private static async Task<string> ShaOfAsync(TestShare share, string useId) =>
        (await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT file_sha256 FROM image_uses WHERE id = '{useId}'"))!;

    /// <summary>A body of zeros of a given length that only reveals its length by being read.</summary>
    private sealed class ChunkedStream(long length) : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Min(count, length - _position);
            Array.Clear(buffer, offset, read);
            _position += read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    [Trait("Case", "M3-20")]
    public async Task A_connection_that_cannot_be_verified_keeps_artwork_and_profile_pictures_off()
    {
        // The storage answers, but refuses the configured secret: setup cannot verify it.
        var bucket = await storage.CreateBucketAsync();
        await using var images = await ImageShare.StartOnBucketAsync(postgres, bucket, settings: new Dictionary<string, string?>
        {
            ["S3_SECRET_KEY"] = bucket.Settings["S3_SECRET_KEY"] + "-wrong",
        });
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();

        var bootstrap = await admin.RefreshAsync();
        Assert.False(bootstrap.Share.ArtworkEnabled);
        Assert.False(bootstrap.Share.ProfilePicturesAvailable);
        var status = await admin.StorageStatusAsync();
        // A refused credential fails the live probe, so the dashboard reports the connection as unreachable,
        // never as available. "unverified" is reserved for a reachable bucket that setup has not verified yet.
        Assert.Equal(("unreachable", true, false), (status.State, status.Configured, status.Verified));
        Assert.NotNull(status.LastError);
        Assert.False((await admin.VerifyStorageAsync()).Verified);
        foreach (var key in new[] { "artwork.enabled", "profiles.pictures_enabled" })
        {
            using var response = await admin.PatchSettingsAsync(new() { [key] = true });
            var error = await MemberClient.ReadError(response, HttpStatusCode.UnprocessableEntity);
            Assert.Contains(error.Fields!, f => f.Field == key && f.Code == "object_storage_required");
        }
        Assert.Equal("artwork_disabled", (await admin.FailUploadAsync(TestImages.Jpeg(800, 600), HttpStatusCode.Conflict)).Code);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_files"));
    }

    [Fact]
    [Trait("Case", "M3-20")]
    public async Task A_bucket_that_allows_anonymous_reads_fails_the_check_and_keeps_artwork_off_until_it_is_private()
    {
        var bucket = await storage.CreateBucketAsync();
        await storage.SetPublicReadAsync(bucket, true);
        await using var images = await ImageShare.StartOnBucketAsync(postgres, bucket);
        var share = images.Share;
        // Setup's own check finds the public bucket, so artwork and profile pictures stay off.
        var admin = await share.CompleteSetupAsync();
        var bootstrap = await admin.RefreshAsync();
        Assert.False(bootstrap.Share.ArtworkEnabled);
        Assert.False(bootstrap.Share.ProfilePicturesAvailable);
        Assert.Equal(("unverified", false), ((await admin.StorageStatusAsync()).State, (await admin.StorageStatusAsync()).Verified));

        var refused = await admin.VerifyStorageAsync();
        Assert.Equal((false, "anonymous_read", "bucket_public"), (refused.Verified, refused.Step, refused.Error));
        Assert.Contains("Make it private", refused.Message, StringComparison.Ordinal);
        Assert.True(await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            "SELECT count(*) FROM audit_log WHERE action = 'object_storage.verification_failed' AND outcome = 'failure'") >= 1);
        using (var response = await admin.PatchSettingsAsync(new() { ["artwork.enabled"] = true }))
        {
            var error = await MemberClient.ReadError(response, HttpStatusCode.UnprocessableEntity);
            Assert.Contains(error.Fields!, f => f.Field == "artwork.enabled" && f.Code == "object_storage_required");
        }
        // The check leaves no test object behind, even though it failed.
        Assert.DoesNotContain(await images.StoredKeysAsync(), k => k.StartsWith(ImageKeys.VerificationPrefix, StringComparison.Ordinal));

        // Made private, the bucket passes and artwork can be switched on.
        await storage.SetPublicReadAsync(bucket, false);
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        using (var response = await admin.PatchSettingsAsync(new() { ["artwork.enabled"] = true }))
        {
            await MemberClient.Expect(response, HttpStatusCode.OK);
        }

        // A bucket that becomes public later fails the next check, which withdraws the earlier verification.
        await storage.SetPublicReadAsync(bucket, true);
        Assert.Equal("bucket_public", (await admin.VerifyStorageAsync()).Error);
        var status = await admin.StorageStatusAsync();
        Assert.Equal(("unverified", false), (status.State, status.Verified));
    }

    [Fact]
    [Trait("Case", "M3-14")]
    public async Task The_profile_picture_and_share_logo_routes_keep_the_20_mb_input_limit()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");

        foreach (var (member, path) in new[] { (carla, "/api/web/account/picture"), (admin, "/api/web/admin/share-logo") })
        {
            using (var tooLarge = await member.SendImageAsync(HttpMethod.Put, path, new byte[ImageRules.MaxUploadBytes + 1]))
            {
                Assert.Equal("image_too_large", (await MemberClient.ReadError(tooLarge, HttpStatusCode.RequestEntityTooLarge)).Code);
            }
            using var atLimit = await member.SendImageAsync(HttpMethod.Put, path, new byte[ImageRules.MaxUploadBytes]);
            Assert.Equal("unsupported_image_type", (await MemberClient.ReadError(atLimit, HttpStatusCode.UnprocessableEntity)).Code);
        }
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_files"));
        Assert.False((await admin.RefreshAsync()).Share.HasLogo);
    }
}
