using System.Net;
using Metashare.Extended.Tests.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M1-03 to M1-06: a Contributor's title-only video goes from a private draft through review to the published catalog,
/// receives its first file version, and is found by a Reader's library through Remote Lookup.
/// </summary>
public sealed class M1CatalogWorkflowTests(PostgresFixture postgres)
{
    private const string Title = "Signal study";

    [Fact]
    [Trait("Case", "M1-03")]
    public async Task A_draft_stays_private_and_a_submission_enters_one_review_item_without_reaching_readers()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        using var api = share.NewApiClient(world.ReaderKey);

        // Save a title-only draft. Only the author can see it.
        var draft = await world.Contributor.CreateDraftAsync(CatalogScenario.NewVideo(Title));
        Assert.Equal(1, draft.Version);
        Assert.Equal(TestShare.Epoch.AddDays(30), draft.ExpiresAt);
        var own = await world.Contributor.GetAsync<DraftListDto>("/api/web/contributions/drafts");
        Assert.Equal(Title, Assert.Single(Assert.Single(own.Items).Records).Title);
        var otherContributor = await share.AddMemberAsync(world.Admin, "contributor", "cleo");
        foreach (var other in new[] { world.Admin, otherContributor })
        {
            Assert.Equal("draft_not_found", (await other.FailAsync(HttpMethod.Get, $"/api/web/contributions/drafts/{draft.Id}", null, HttpStatusCode.NotFound)).Code);
            Assert.Empty((await other.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items);
        }
        Assert.Equal("forbidden", (await world.Reader.FailAsync(HttpMethod.Get, $"/api/web/contributions/drafts/{draft.Id}", null, HttpStatusCode.Forbidden)).Code);
        await AssertInvisibleToReaderAsync(world.Reader, api);
        Assert.Empty((await world.Admin.GetAsync<QueueDto>("/api/web/review/submissions")).Items);

        // Preview shows a new record with its title and that confirmation submits it for review.
        var preview = await world.Contributor.PreviewAsync(draft);
        Assert.Equal("submit_for_review", preview.Outcome);
        Assert.Empty(preview.Errors);
        var record = Assert.Single(preview.Records);
        Assert.Equal(("new-1", "video", "create", "New", Title), (record.Ref, record.Type, record.Action, record.Label, record.Title));
        var change = Assert.Single(record.Changes);
        Assert.Equal(("title", "added", Title), (change.Field, change.Kind, change.After!.GetValue<string>()));
        Assert.Null(change.Before);

        // Submission requires the preview token.
        Assert.Equal("preview_outdated", (await world.Contributor.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version }, HttpStatusCode.Conflict)).Code);
        var submitted = await world.Contributor.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", submitted.Outcome);
        Assert.Empty((await world.Contributor.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items);

        // The Administrator sees exactly one review item.
        var queue = await world.Admin.GetAsync<QueueDto>("/api/web/review/submissions");
        Assert.Equal(1, queue.Total);
        var item = Assert.Single(queue.Items);
        Assert.Equal(submitted.SubmissionId, item.Id);
        Assert.Equal("carla", item.Author.Username);
        Assert.Equal(Title, Assert.Single(item.Records).Title);
        var detail = await world.Admin.GetAsync<ReviewDetailDto>($"/api/web/review/submissions/{item.Id}");
        Assert.True(detail.CanDecide);
        Assert.Equal(Title, Assert.Single(detail.Comparison).Title);
        var pending = await world.Contributor.GetAsync<SubmissionListDto>("/api/web/contributions/submissions");
        Assert.Equal("pending", Assert.Single(pending.Items).Status);

        // Neither the draft nor the pending proposal reaches the Reader.
        await AssertInvisibleToReaderAsync(world.Reader, api);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));
    }

    [Fact]
    [Trait("Case", "M1-04")]
    public async Task Approval_publishes_once_and_browse_and_search_return_the_video_without_versions()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        using var api = share.NewApiClient(world.ReaderKey);
        var draft = await world.Contributor.CreateDraftAsync(CatalogScenario.NewVideo(Title));
        var submissionId = (await world.Contributor.PreviewAndSubmitAsync(draft)).SubmissionId!.Value;

        var approved = await world.Admin.ApproveAsync(submissionId, 1, "Thanks");
        Assert.Equal("approved", approved.Status);
        var videoId = approved.RecordIds!["new-1"];
        var repeat = await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{submissionId}/approve", new { revision = 1 }, HttpStatusCode.Conflict);
        Assert.Equal("stale_decision", repeat.Code);
        Assert.Equal("approved", repeat.Details!["status"].GetString());
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_revisions"));
        Assert.Empty((await world.Admin.GetAsync<QueueDto>("/api/web/review/submissions")).Items);

        // Browse and search return the same video ID with an empty versions array.
        var browsed = Assert.Single((await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 10 })).Items);
        var searched = Assert.Single((await SourceApi.SearchAsync(api, new { collection = "videos", limit = 10, query = "signal" })).Items);
        foreach (var item in new[] { browsed, searched })
        {
            Assert.Equal(videoId, item["video"]!["id"]!.GetValue<string>());
            Assert.Equal(Title, item["video"]!["title"]!.GetValue<string>());
            Assert.Empty(item["versions"]!.AsArray());
            Assert.Equal("1", item["schemaVersion"]!.GetValue<string>());
        }
        var web = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/videos?q=Signal");
        Assert.Equal(videoId, Assert.Single(web.Items)["id"]!.GetValue<string>());
        Assert.Equal(0, web.Items[0]["versionCount"]!.GetValue<int>());
        var detail = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}");
        Assert.Equal((1, "manual", "carla", "founder"), (detail.Revision, detail.Attribution.Kind, detail.Attribution.Author!.Username, detail.Attribution.Reviewer!.Username));
        Assert.Empty(detail.Versions!);
        Assert.Null(detail.Lock);

        // The author sees the approval.
        var mine = Assert.Single((await world.Contributor.GetAsync<SubmissionListDto>("/api/web/contributions/submissions")).Items);
        Assert.Equal("approved", mine.Status);
        Assert.Equal(videoId, Assert.Single(mine.Records).RecordId);
        Assert.Equal(("manual", "founder", "Thanks"), (mine.Decision!.Kind, mine.Decision.Reviewer!.Username, mine.Decision.Comment));

        // The test file still has no match.
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash)).Status);
    }

    [Fact]
    [Trait("Case", "M1-05")]
    public async Task The_first_oshash_goes_live_at_once_under_the_same_video_and_a_repeat_changes_nothing()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        using var api = share.NewApiClient(world.ReaderKey);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, Title);

        var (status, added, _) = await world.Contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash, label = "320 px" });
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("added", added!.Outcome);
        Assert.Equal((PacanidoFixture.KnownOsHash, "320 px", 0, "exact"),
            (added.Version.Oshash, added.Version.Label, added.Version.Confirmations, added.Version.Confidence));

        // Published at once under the original video ID, without changing the metadata revision.
        var detail = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}");
        Assert.Equal(1, detail.Revision);
        Assert.Equal(added.Version.Id, Assert.Single(detail.Versions!).Id);
        var (lookupStatus, match) = await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash);
        Assert.Equal(HttpStatusCode.OK, lookupStatus);
        Assert.Equal("exact", match!["confidence"]!.GetValue<string>());
        var document = match["document"]!;
        Assert.Equal(videoId, document["video"]!["id"]!.GetValue<string>());
        var version = Assert.Single(document["versions"]!.AsArray())!;
        Assert.Equal(PacanidoFixture.KnownOsHash, version["hashes"]!["oshash"]!.GetValue<string>());
        Assert.Equal("320 px", version["versionLabel"]!.GetValue<string>());
        Assert.Null(version["id"]);

        // A repeat returns the existing version and creates neither a second version nor a confirmation.
        var (repeatStatus, repeat, _) = await world.Contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash });
        Assert.Equal(HttpStatusCode.OK, repeatStatus);
        Assert.Equal(("exists", added.Version.Id, 0), (repeat!.Outcome, repeat.Version.Id, repeat.Version.Confirmations));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM video_versions"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_associations"));
        Assert.Equal(0, await DatabaseSnapshot.ScalarAsync<int>(share.Database, "SELECT count(*)::int FROM hash_confirmations WHERE removed_at IS NULL"));
        Assert.Equal(1, (await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}")).Revision);
    }

    [Fact]
    [Trait("Case", "M1-06")]
    public async Task A_batch_answers_every_id_a_miss_is_404_the_read_key_cannot_write_and_revocation_applies_at_once()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, Title);
        await world.Contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash });
        using var api = share.NewApiClient(world.ReaderKey);
        var unknown = PacanidoFixture.NewUnknownOsHash();

        var batch = await SourceApi.LookupBatchAsync(api, (0, PacanidoFixture.KnownOsHash), (1, PacanidoFixture.KnownOsHash), (2, unknown));
        Assert.Equal([0, 1, 2], batch.Results.Select(r => r.Id).Order());
        Assert.Equal(["match", "match", "missing"], batch.Results.OrderBy(r => r.Id).Select(r => r.Status));
        foreach (var result in batch.Results.Where(r => r.Status == "match"))
        {
            Assert.Equal(videoId, result.Match!["document"]!["video"]!["id"]!.GetValue<string>());
            Assert.Equal(PacanidoFixture.KnownOsHash, result.Match["document"]!["versions"]![0]!["hashes"]!["oshash"]!.GetValue<string>());
        }
        Assert.Null(batch.Results.Single(r => r.Id == 2).Match);
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, unknown)).Status);

        // The Read key cannot write: the source API has no write operation, the Contribution API refuses writes without
        // their permission, and no web write accepts a bearer key.
        var (lookupWrite, _) = await SourceApi.PostRawAsync(api, "v1/versions", "{}");
        Assert.Equal(HttpStatusCode.NotFound, lookupWrite);
        Assert.Equal(HttpStatusCode.Forbidden, (await SourceApi.PostRawAsync(api, "contributions/v1/drafts", "{\"items\":[]}")).Status);
        foreach (var (path, body) in new[]
        {
            ($"web/records/{videoId}/versions", $"{{\"oshash\":\"{PacanidoFixture.NewUnknownOsHash()}\"}}"),
            ("web/contributions/drafts", "{\"items\":[{\"ref\":\"new-1\",\"type\":\"video\",\"action\":\"create\",\"document\":{\"title\":\"Key\"}}]}"),
            ("web/account/api-keys", "{\"name\":\"Escalation\"}"),
        })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SourceApi.PostRawAsync(api, path, body)).Status);
        }
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_associations"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM drafts"));

        // The exact current truth behind "the Read key cannot write", for the verification record. The Contribution API
        // scope checks follow in a later milestone.
        // (a) No write operation exists under /api/v1/: the route table holds only the eight read operations of the
        //     pinned Metadata Source API, whose POST bodies are queries.
        var sourceOperations = share.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1", StringComparison.Ordinal) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"]).Select(m => $"{m} {e.RoutePattern.RawText}"))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["GET /api/v1/artwork/{id}", "GET /api/v1/capabilities", "POST /api/v1/catalog", "POST /api/v1/lookup", "POST /api/v1/lookup/batch", "POST /api/v1/search",
            "POST /api/v1/sync", "POST /api/v1/video"], sourceOperations);

        // (b) Unsafe methods on the read routes are refused with 405 or 404 and never executed: nothing is stored.
        var beforeUnsafe = await StateInspection.DumpTablesAsync(share.Database);
        foreach (var path in new[] { "v1/capabilities", "v1/artwork/image-id", "v1/lookup", "v1/lookup/batch", "v1/catalog", "v1/search", "v1/sync", "v1/video" })
        {
            foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete, path.StartsWith("v1/capabilities", StringComparison.Ordinal) || path.StartsWith("v1/artwork", StringComparison.Ordinal) ? HttpMethod.Post : HttpMethod.Get })
            {
                using var request = new HttpRequestMessage(method, path);
                if (method != HttpMethod.Get && method != HttpMethod.Delete)
                {
                    request.Content = new StringContent($"{{\"hashes\":{{\"oshash\":\"{PacanidoFixture.KnownOsHash}\"}}}}", System.Text.Encoding.UTF8, "application/json");
                }
                using var response = await api.SendAsync(request);
                Assert.True(response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound, $"{method} {path} returned {(int)response.StatusCode}.");
            }
        }
        var afterUnsafe = await StateInspection.DumpTablesAsync(share.Database);
        Assert.Equal(beforeUnsafe.Keys, afterUnsafe.Keys);
        foreach (var table in beforeUnsafe.Keys)
        {
            Assert.True(beforeUnsafe[table] == afterUnsafe[table], $"The table {table} changed after an unsafe method on a read route.");
        }

        // (c) Every /api/web/ write refuses a bearer key with 401 (shown above for versions, drafts, and keys).

        // Revoke the key; the next request fails.
        var keys = await world.Reader.GetAsync<ApiKeyListDto>("/api/web/account/api-keys");
        using (var revoke = await world.Reader.SendAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{keys.Items.Single().Id}"))
        {
            await MemberClient.Expect(revoke, HttpStatusCode.NoContent);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash)).Status);
        using var discovery = await api.GetAsync("v1/capabilities");
        Assert.Equal(HttpStatusCode.Unauthorized, discovery.StatusCode);
    }

    /// <summary>The Reader finds nothing in the web catalog, web search, source catalog, source search, and lookup.</summary>
    internal static async Task AssertInvisibleToReaderAsync(MemberClient reader, HttpClient api)
    {
        Assert.Equal(0, (await reader.GetAsync<CatalogPageDto>("/api/web/catalog/videos")).Total);
        Assert.Equal(0, (await reader.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?q={Uri.EscapeDataString(Title)}")).Total);
        Assert.Equal(0, (await reader.GetAsync<HomeDto>("/api/web/home")).Totals.Videos);
        Assert.Empty((await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 100 })).Items);
        Assert.Empty((await SourceApi.SearchAsync(api, new { collection = "videos", limit = 100, query = Title })).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash)).Status);
    }
}

/// <summary>A configured share with the Administrator, a Contributor, a Reader, and the Reader's Read key.</summary>
internal sealed record M1World(MemberClient Admin, MemberClient Contributor, MemberClient Reader, string ReaderKey)
{
    public static async Task<M1World> CreateAsync(TestShare share)
    {
        var admin = await share.CompleteSetupAsync();
        var contributor = await share.AddMemberAsync(admin, "contributor", "carla");
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        var key = await reader.CreateApiKeyAsync("Living room library");
        return new M1World(admin, contributor, reader, key.Secret);
    }
}
