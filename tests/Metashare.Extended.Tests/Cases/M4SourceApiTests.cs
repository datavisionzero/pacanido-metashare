using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Catalog;
using Metashare.TestHost;
using Metashare.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M4-04 to M4-07 through the real Metadata Source API endpoints: discovery and bearer access, lookups, live catalog
/// and search with the Signal fixture, and complete documents that follow changes of linked records.
/// </summary>
public sealed class M4SourceApiTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private static readonly string[] SevenCollections = ["categories", "genres", "people", "sources", "studios", "tags", "videos"];

    [Fact]
    [Trait("Case", "M4-04")]
    public async Task Discovery_and_artwork_require_a_read_key_and_advertise_only_what_the_share_supports()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var contributor = await share.AddMemberAsync(admin, "contributor", "carla");
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        using var api = share.NewApiClient((await reader.CreateApiKeyAsync("Library")).Secret);

        // Setup switches artwork on with a verified connection; start with it off.
        await admin.SetArtworkAsync(false);

        // Artwork off: lookup, batch, catalog, and search for all seven collections, OSHash only, Standard as "*", hash index only for sync.
        var discovery = (await api.GetFromJsonAsync<JsonObject>("v1/capabilities"))!;
        Assert.Equal("1", discovery["apiVersion"]!.GetValue<string>());
        Assert.Equal("bearer", discovery["authentication"]!.GetValue<string>());
        Assert.Equal(["hashLookup", "batchLookup", "catalog", "search", "sync", "videoFetch"], Strings(discovery["capabilities"]));
        Assert.Equal(100, discovery["maxBatchSize"]!.GetValue<int>());
        Assert.Equal(SevenCollections, Strings(discovery["collections"]));
        Assert.Equal(["publishedOn"], Strings(discovery["filters"]!["videos"]));
        Assert.Equal(["oshash"], Strings(discovery["hashAlgorithms"]));
        Assert.Equal(["*"], Strings(discovery["profiles"]));
        Assert.Null(discovery["profileRevisions"]);
        Assert.Equal(["hashIndex"], Strings(discovery["syncCollections"]));
        Assert.True((await reader.JsonAsync("/api/web/account/api-keys"))["hashIndexAvailable"]!.GetValue<bool>());
        Assert.DoesNotContain("sha256", discovery.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty((await IndexApi.PageAsync(api)).Items);
        using (var offline = await api.PostAsJsonAsync("v1/sync", new { collection = "videos", limit = 1 }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, offline.StatusCode);
        }

        // Artwork on: advertised, and an approved gallery image is delivered to a key, never anonymously or redirected.
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        var cover = (await admin.UploadAsync(TestImages.Jpeg(640, 360))).Id;
        var logo = (await admin.UploadAsync(TestImages.Png(200, 200), "logo")).Id;
        var draftOnly = (await contributor.UploadAsync(TestImages.Jpeg(320, 180))).Id;
        var ids = await admin.PublishDirectlyAsync(
            ImageScenario.VideoWithImages("Signal study", "v", [cover]),
            M2Scenario.Create("s", "studio", new { name = "Signal works", logoImageId = logo }));
        Assert.Contains("artwork", Strings((await api.GetFromJsonAsync<JsonObject>("v1/capabilities"))!["capabilities"]));
        var fetched = await IndexApi.FetchAsync(api, ids["v"]);
        Assert.Equal(ids["v"], fetched["video"]!.Str("id"));
        Assert.Empty(fetched["versions"]!.AsArray());
        using (var image = await api.GetAsync($"v1/artwork/{cover}"))
        {
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            Assert.Equal("image/webp", image.Content.Headers.ContentType!.MediaType);
            Assert.Equal((640, 360), TestImages.SizeOf(await image.Content.ReadAsByteArrayAsync()));
        }
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"v1/artwork/{logo}")).StatusCode);
        foreach (var unavailable in new[] { draftOnly, "unknown-image-id-000000", "not valid!" })
        {
            using var response = await api.GetAsync($"v1/artwork/{Uri.EscapeDataString(unavailable)}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        // A hidden use, and every image while artwork is switched off, answer 404 and leave the documents.
        await admin.SetVisibilityAsync(cover, hidden: true);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"v1/artwork/{cover}")).StatusCode);
        var page = await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 1 });
        Assert.Null(page.Items[0]["previewImages"]);
        Assert.Null(page.Items[0]["video"]!["primaryPreviewImageId"]);
        await admin.SetVisibilityAsync(cover, hidden: false);
        Assert.Equal(cover, (await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 1 })).Items[0]["video"]!["primaryPreviewImageId"]!.GetValue<string>());
        await admin.SetArtworkAsync(false);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"v1/artwork/{cover}")).StatusCode);
        Assert.DoesNotContain("artwork", Strings((await api.GetFromJsonAsync<JsonObject>("v1/capabilities"))!["capabilities"]));
        Assert.Null((await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 1 })).Items[0]["previewImages"]);
        await admin.SetArtworkAsync(true);

        // Archived artwork: an image kept for an archived record or an old revision gives no access through this endpoint.
        var replacement = (await admin.UploadAsync(TestImages.Jpeg(640, 480))).Id;
        var videoRecord = await admin.JsonAsync($"/api/web/records/{ids["v"]}");
        await admin.PublishDirectlyAsync(M2Scenario.Edit(ids["v"], "video", Revision(videoRecord), new { title = "Signal study", imageIds = new[] { replacement } }));
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"v1/artwork/{cover}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"v1/artwork/{replacement}")).StatusCode);
        await admin.ArchiveAsync(ids["v"], "Withdrawn by the studio.");
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"v1/artwork/{replacement}")).StatusCode);
        await admin.ReactivateAsync(ids["v"]);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"v1/artwork/{replacement}")).StatusCode);

        // Every operation, discovery and artwork included, needs a valid key with Read.
        var confirmOnly = (await contributor.CreateApiKeyAsync("Confirmations", "confirm")).Secret;
        foreach (var (key, expected) in new[] { ((string?)null, HttpStatusCode.Unauthorized), ("not-a-key", HttpStatusCode.Unauthorized), (confirmOnly, HttpStatusCode.Forbidden) })
        {
            using var client = share.NewApiClient(key);
            foreach (var request in new Func<Task<HttpResponseMessage>>[]
            {
                () => client.GetAsync("v1/capabilities"),
                () => client.GetAsync($"v1/artwork/{cover}"),
                () => client.PostAsJsonAsync("v1/lookup", new { hashes = new { oshash = HashScenario.Hash(1) } }),
                () => client.PostAsJsonAsync("v1/lookup/batch", new { items = new[] { new { id = 0, hashes = new { oshash = HashScenario.Hash(1) } } } }),
                () => client.PostAsJsonAsync("v1/catalog", new { collection = "videos", limit = 1 }),
                () => client.PostAsJsonAsync("v1/search", new { collection = "videos", limit = 1, query = "Signal" }),
                () => client.PostAsJsonAsync("v1/sync", IndexApi.Request(1)),
                () => client.PostAsJsonAsync("v1/video", new { id = ids["v"] }),
            })
            {
                using var response = await request();
                Assert.Equal(expected, response.StatusCode);
                Assert.Null(response.Headers.Location);
            }
        }

        // A custom profile is advertised by its exact ID with its publisher revision.
        var profile = await admin.PublishProfileAsync(ProfileScenario.FilmDefinition());
        var custom = (await api.GetFromJsonAsync<JsonObject>("v1/capabilities"))!;
        Assert.Equal([profile["id"]!.GetValue<string>()], Strings(custom["profiles"]));
        Assert.NotNull(ids["v"]);
    }

    [Fact]
    [Trait("Case", "M4-04")]
    public async Task The_release_server_has_no_fixture_loader_route_command_or_fixed_id_source()
    {
        await using var share = await TestShare.StartAsync(postgres);
        await share.CompleteSetupAsync();

        // The production composition creates random record IDs and maps no test-host route.
        Assert.IsType<RandomRecordIds>(share.Services.GetRequiredService<IRecordIdSource>());
        var serverAssembly = typeof(IRecordIdSource).Assembly;
        Assert.Equal([typeof(RandomRecordIds)], serverAssembly.GetTypes().Where(t => typeof(IRecordIdSource).IsAssignableFrom(t) && !t.IsInterface));
        var routes = share.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>()
            .SelectMany(s => s.Endpoints).OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "").ToList();
        Assert.NotEmpty(routes);
        Assert.DoesNotContain(routes, r => r.Contains("test-host", StringComparison.OrdinalIgnoreCase) || r.Contains("fixture", StringComparison.OrdinalIgnoreCase));
        var admin = share.NewMember();
        await admin.SignInAsync(ShareScenario.AdministratorName);
        using (var attempt = await admin.SendAsync(HttpMethod.Post, "/test-host/fixtures/record-ids", new { ids = new { x = "signal" } }))
        {
            Assert.False(attempt.IsSuccessStatusCode);
        }

        // The command line offers exactly the eight commands of the vision, none of which imports records.
        var help = await share.RunCliAsync(["--help"]);
        foreach (var forbidden in new[] { "fixture", "import", "seed" })
        {
            Assert.DoesNotContain(forbidden, help.Out + help.Error, StringComparison.OrdinalIgnoreCase);
        }

        // The release image is built from the server project alone; the fixture host is a separate, unpublished target.
        var stages = DockerStages(await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "Dockerfile")));
        Assert.Contains("--from=server-build", stages["release"], StringComparison.Ordinal);
        foreach (var stage in new[] { "release", "server-build", "restore" })
        {
            Assert.DoesNotContain("testhost", stages[stage], StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("tests/", stages[stage], StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Case", "M4-05")]
    public async Task Lookups_distinguish_matches_misses_and_failures_and_keep_their_bounds()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        using var api = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Signal study" }),
            M2Scenario.Create("b", "video", new { title = "Relay notes" }),
            M2Scenario.Create("c", "video", new { title = "Harbor lights" }));
        var (known, blocked, reserved) = (HashScenario.Hash(41), HashScenario.Hash(42), HashScenario.Hash(43));
        await world.Admin.AddVersionAsync(ids["a"], known, "1080p");
        await world.Admin.AddVersionAsync(ids["a"], HashScenario.Hash(44), "720p");
        var blockedVersion = await world.Admin.AddVersionAsync(ids["b"], blocked);
        await world.Admin.AddVersionAsync(ids["c"], reserved);
        await world.Carla.ReportAsync(ids["b"], blockedVersion, "Two different films share this file.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, blocked), new { decision = "block", reason = "Known collision.", expectArchival = true });
        await world.Admin.ArchiveAsync(ids["c"]);
        var unknown = PacanidoFixture.NewUnknownOsHash();

        // Single lookups: a match carries only the matching version without its ID; everything else is 404.
        var (status, match) = await SourceApi.LookupAsync(api, known);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("exact", match!["confidence"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse($$"""[{"hashes":{"oshash":"{{known}}"},"versionLabel":"1080p"}]"""), match["document"]!["versions"]));
        foreach (var hash in new[] { unknown, blocked, reserved })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, hash)).Status);
        }

        // A mixed batch: one result per ID in any order, repeated hashes under different IDs, misses for the rest.
        var batch = await SourceApi.LookupBatchAsync(api, (7, known), (3, unknown), (99, known), (0, blocked), (42, reserved));
        var byId = batch.Results.ToDictionary(r => r.Id);
        Assert.Equal([0, 3, 7, 42, 99], byId.Keys.Order());
        Assert.Equal(("match", "match"), (byId[7].Status, byId[99].Status));
        Assert.True(JsonNode.DeepEquals(byId[7].Match, byId[99].Match));
        Assert.True(JsonNode.DeepEquals(match, byId[7].Match));
        Assert.Equal(["missing", "missing", "missing"], new[] { byId[3].Status, byId[0].Status, byId[42].Status });

        // A malformed item is a permanent item error; a malformed batch is HTTP 400.
        var (mixedStatus, mixedBody) = await SourceApi.PostRawAsync(api, "v1/lookup/batch",
            Items(Item(1, known), Item(2, "XYZ")));
        Assert.Equal(HttpStatusCode.OK, mixedStatus);
        Assert.Contains("\"id\":2,\"status\":\"error\"", mixedBody, StringComparison.Ordinal);
        foreach (var malformed in new[]
        {
            Items(Item(5, known), Item(5, unknown)),
            Items(Item(100, known)),
            """{"items":[]}""",
            """{"items":{}}""",
        })
        {
            var (badStatus, badBody) = await SourceApi.PostRawAsync(api, "v1/lookup/batch", malformed);
            Assert.Equal(HttpStatusCode.BadRequest, badStatus);
            Assert.DoesNotContain(unknown, badBody, StringComparison.Ordinal);
        }

        // Request bodies are bounded at 64 KiB for both lookups.
        var padding = new string(' ', 64 * 1024);
        foreach (var path in new[] { "v1/lookup", "v1/lookup/batch" })
        {
            var body = path == "v1/lookup"
                ? LookupBody(known) + padding
                : Items(Item(1, known)) + padding;
            var (tooLarge, text) = await SourceApi.PostRawAsync(api, path, body);
            Assert.Equal(HttpStatusCode.BadRequest, tooLarge);
            Assert.Contains("request_too_large", text, StringComparison.Ordinal);
        }
        var limit = Items([.. Enumerable.Range(0, 100).Select(i => Item(i, i % 2 == 0 ? known : unknown))]);
        Assert.True(Encoding.UTF8.GetByteCount(limit) < 64 * 1024);
        Assert.Equal(HttpStatusCode.OK, (await SourceApi.PostRawAsync(api, "v1/lookup/batch", limit)).Status);
    }

    [Fact]
    [Trait("Case", "M4-06")]
    public async Task Catalog_and_search_cover_seven_collections_with_the_Signal_fixture_order_cursors_filters_and_exact_ids()
    {
        var fixtureIds = new FixtureRecordIds();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services => services.Replace(ServiceDescriptor.Singleton<IRecordIdSource>(fixtureIds)),
        });
        var admin = await share.CompleteSetupAsync();
        await SignalFixture.LoadAsync(admin, fixtureIds, artwork: false);
        var more = await admin.PublishDirectlyAsync(
            M2Scenario.Create("g", "genre", new { name = "Documentary" }),
            M2Scenario.Create("t", "tag", new { name = "Archive footage" }),
            M2Scenario.Create("c", "category", new { name = "Short films" }),
            M2Scenario.Create("src", "source", new { name = "Signal archive" }),
            M2Scenario.Create("u", "video", new { title = "Undated sketch" }),
            M2Scenario.Create("d", "video", new { title = "Day of signals", publishedOn = "2026-02-28" }));
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        using var api = share.NewApiClient((await reader.CreateApiKeyAsync("Library")).Secret);

        // Ascending release date, undated last, then title and ID: Signal precedes Relay without special handling.
        var order = await PageThroughAsync(api, "catalog", new JsonObject { ["collection"] = "videos" });
        Assert.Equal(["Day of signals", SignalFixture.SignalTitle, "Relay notes", "Undated sketch"], order.Select(i => i["video"]!["title"]!.GetValue<string>()));
        var relay = order[2];
        Assert.True(JsonNode.DeepEquals(SignalFixture.Relay, relay["video"]), relay["video"]!.ToJsonString());
        Assert.Equal("[]", relay["versions"]!.ToJsonString());
        var signal = order[1];
        Assert.Equal(SignalFixture.SignalId, signal["video"]!["id"]!.GetValue<string>());
        Assert.Single(signal["versions"]!.AsArray());
        Assert.Equal(PacanidoFixture.KnownOsHash, signal["versions"]![0]!["hashes"]!["oshash"]!.GetValue<string>());
        Assert.NotNull(signal["versions"]![0]!["id"]);

        // Every collection pages with stable IDs; IDs stay the same across pages and repeated requests.
        foreach (var collection in SevenCollections)
        {
            var first = await PageThroughAsync(api, "catalog", new JsonObject { ["collection"] = collection });
            var again = await PageThroughAsync(api, "catalog", new JsonObject { ["collection"] = collection });
            Assert.NotEmpty(first);
            Assert.Equal(first.Select(ItemId), again.Select(ItemId));
            Assert.Equal(first.Count, first.Select(ItemId).Distinct().Count());
        }
        Assert.Equal(["p2", "p1"], (await PageThroughAsync(api, "catalog", new JsonObject { ["collection"] = "people" })).Select(ItemId));

        // Search, exact IDs, and a filter applied before paging; the cursor is bound to the selection.
        Assert.Equal(["relay"], (await PageThroughAsync(api, "search", new JsonObject { ["collection"] = "videos", ["query"] = "Relay" })).Select(ItemId));
        Assert.Equal(["relay"], (await PageThroughAsync(api, "search", new JsonObject { ["collection"] = "videos", ["query"] = "relay" })).Select(ItemId).Take(1));
        Assert.Equal(more["g"], ItemId((await PageThroughAsync(api, "search", new JsonObject { ["collection"] = "genres", ["query"] = more["g"] }))[0]));
        Assert.Empty(await PageThroughAsync(api, "search", new JsonObject { ["collection"] = "tags", ["query"] = more["g"] }));
        var day = new JsonObject { ["publishedFrom"] = "2026-02-28", ["publishedTo"] = "2026-02-28" };
        Assert.Equal([more["d"], "signal"], (await PageThroughAsync(api, "catalog", new JsonObject { ["collection"] = "videos", ["filters"] = day })).Select(ItemId));
        Assert.Equal(["signal"], (await PageThroughAsync(api, "search", new JsonObject { ["collection"] = "videos", ["query"] = "Signal study", ["filters"] = day.DeepClone() })).Select(ItemId).Take(1));
        Assert.Equal(["relay"], (await PageThroughAsync(api, "catalog", new JsonObject { ["collection"] = "videos", ["filters"] = new JsonObject { ["publishedFrom"] = "2026-03-01" } })).Select(ItemId));

        // Across pages: one item per page, the cursor carries the filter, and the filter applies before paging, so the
        // undated video and the videos outside the range never take a page.
        var range = new JsonObject { ["publishedFrom"] = "2026-02-28", ["publishedTo"] = "2026-03-14" };
        var filtered = await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 1, filters = range });
        Assert.NotNull(filtered.NextCursor);
        Assert.Equal([more["d"], "signal", "relay"],
            (await PageThroughAsync(api, "catalog", new JsonObject { ["collection"] = "videos", ["filters"] = range.DeepClone() }, limit: 1)).Select(ItemId));
        Assert.Equal([more["d"], "signal"],
            (await PageThroughAsync(api, "catalog", new JsonObject { ["collection"] = "videos", ["filters"] = new JsonObject { ["publishedTo"] = "2026-02-28" } }, limit: 1)).Select(ItemId));
        Assert.Equal(new[] { "signal", more["d"] }.Order(StringComparer.Ordinal),
            (await PageThroughAsync(api, "search", new JsonObject { ["collection"] = "videos", ["query"] = "signal", ["filters"] = day.DeepClone() }, limit: 1))
                .Select(ItemId).Order(StringComparer.Ordinal));

        // Search reaches every collection: an exact ID search returns that record and nothing else.
        foreach (var collection in SevenCollections)
        {
            var any = (await PageThroughAsync(api, "catalog", new JsonObject { ["collection"] = collection }))[0];
            Assert.Equal([ItemId(any)], (await PageThroughAsync(api, "search", new JsonObject { ["collection"] = collection, ["query"] = ItemId(any) })).Select(ItemId));
        }
        var firstPage = await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 1 });
        foreach (var invalid in new[]
        {
            Json(new { collection = "videos", limit = 1, cursor = firstPage.NextCursor, filters = new { publishedTo = "2026-03-01" } }),
            Json(new { collection = "people", limit = 1, cursor = firstPage.NextCursor }),
            Json(new { collection = "videos", limit = 1, filters = new { publishedFrom = "2026-02-29" } }),
            Json(new { collection = "videos", limit = 1, filters = new { publishedFrom = "2026-03-14", publishedTo = "2026-02-28" } }),
            Json(new { collection = "videos", limit = 1, filters = new { publishedFrom = "28.02.2026" } }),
            Json(new { collection = "tags", limit = 1, filters = new { publishedFrom = "2026-02-28" } }),
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SourceApi.PostRawAsync(api, "v1/catalog", invalid)).Status);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await SourceApi.PostRawAsync(api, "v1/search",
            Json(new { collection = "videos", limit = 1, query = "Signal", cursor = firstPage.NextCursor }))).Status);

        // A retired ID found by exact search resolves to its survivor (decision record 0020).
        var duplicate = (await admin.PublishDirectlyAsync(M2Scenario.Create("dup", "person", new { name = "Signal operator (duplicate)" })))["dup"];
        await MergeAsync(admin, survivor: "p1", retired: duplicate);
        var resolved = await PageThroughAsync(api, "search", new JsonObject { ["collection"] = "people", ["query"] = duplicate });
        Assert.Equal(["p1"], resolved.Select(ItemId));
        Assert.DoesNotContain(duplicate, (await PageThroughAsync(api, "catalog", new JsonObject { ["collection"] = "people" })).Select(ItemId));
    }

    [Fact]
    [Trait("Case", "M4-07")]
    public async Task A_video_document_follows_changes_of_linked_records_and_carries_only_supported_fields()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        var cover = (await admin.UploadAsync(TestImages.Jpeg(640, 360))).Id;
        var second = (await admin.UploadAsync(TestImages.Jpeg(360, 640))).Id;
        var portrait = (await admin.UploadAsync(TestImages.Jpeg(300, 400), "portrait")).Id;
        var logo = (await admin.UploadAsync(TestImages.Png(200, 200), "logo")).Id;
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("owner", "person", new { name = "Studio founder" }),
            M2Scenario.Create("p", "person", new { name = "Signal operator", portraitImageId = portrait, alternativeNames = new[] { "The operator" } }),
            M2Scenario.Create("s", "studio", new { name = "Signal works", ownerPersonId = "owner", logoImageId = logo }),
            M2Scenario.Create("top", "category", new { name = "Films" }),
            M2Scenario.Create("child", "category", new { name = "Short films", parentId = "top" }),
            M2Scenario.Create("v", "video", new
            {
                title = "Signal study",
                alternativeTitles = new[] { "Signal" },
                imageIds = new[] { cover, second },
                coverImageId = second,
                studioIds = new[] { "s" },
                categoryIds = new[] { "child" },
                credits = new[] { new { personId = "p", role = "Director" } },
            }),
            M2Scenario.Create("other", "video", new { title = "Relay notes" }));
        var video = ids["v"];
        var hash = HashScenario.Hash(70);
        await admin.AddVersionAsync(video, hash, "1080p");
        await admin.AddVersionAsync(video, HashScenario.Hash(71), "720p");
        await admin.AddVersionAsync(ids["other"], HashScenario.Hash(72));
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        using var api = share.NewApiClient((await reader.CreateApiKeyAsync("Library")).Secret);

        // The lookup returns the complete document: linked records once, owner and parent included, artwork as IDs.
        var document = (await SourceApi.LookupAsync(api, hash)).Match!["document"]!.AsObject();
        Assert.Equal(["Signal operator", "Studio founder"], Names(document["people"]).Order(StringComparer.Ordinal));
        Assert.Equal(portrait, document["people"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == ids["p"])!["portrait"]!.GetValue<string>());
        var studio = Assert.Single(document["studios"]!.AsArray())!;
        Assert.Equal(ids["owner"], studio["ownerPersonId"]!.GetValue<string>());
        Assert.Equal(["Films", "Short films"], Names(document["categories"]).Order(StringComparer.Ordinal));
        Assert.Equal([ids["s"], ids["child"]], Strings(document["associatedIds"]));
        Assert.Equal(second, document["video"]!["primaryPreviewImageId"]!.GetValue<string>());
        Assert.Equal([cover, second], document["previewImages"]!.AsArray().Select(i => i!["path"]!.GetValue<string>()));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse($$"""[{"hashes":{"oshash":"{{hash}}"},"versionLabel":"1080p"}]"""), document["versions"]));

        // Aliases, technical fields, studio logos, and internal image fields stay out of every source payload.
        var catalog = (await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 10 })).Items;
        var studios = (await SourceApi.CatalogAsync(api, new { collection = "studios", limit = 10 })).Items;
        var people = (await SourceApi.CatalogAsync(api, new { collection = "people", limit = 10 })).Items;
        foreach (var payload in new[] { document.ToJsonString() }.Concat(catalog.Concat(studios).Concat(people).Select(i => i.ToJsonString())))
        {
            foreach (var field in new[] { "alternative", "logo", "imageIds", "coverImageId", "portraitImageId", "sizeBytes", "duration", "width", "height", "resolution", "null", "\"\"" })
            {
                Assert.DoesNotContain(field, payload, StringComparison.OrdinalIgnoreCase);
            }
        }
        Assert.Equal(2, catalog.Single(i => i["video"]!["id"]!.GetValue<string>() == video)["versions"]!.AsArray().Count);
        Assert.Equal(ids["owner"], studios.Single(s => s["id"]!.GetValue<string>() == ids["s"])["ownerPersonId"]!.GetValue<string>());

        // A changed person and studio reach the video at the next lookup and catalog read.
        var person = await admin.JsonAsync($"/api/web/records/{ids["p"]}");
        await admin.PublishDirectlyAsync(M2Scenario.Edit(ids["p"], "person", Revision(person), new { name = "Signal operator (credited)", portraitImageId = portrait }));
        var studioRecord = await admin.JsonAsync($"/api/web/records/{ids["s"]}");
        await admin.PublishDirectlyAsync(M2Scenario.Edit(ids["s"], "studio", Revision(studioRecord), new { name = "Signal works", description = "Founded in 1961." }));
        var refreshed = (await SourceApi.LookupAsync(api, hash)).Match!["document"]!;
        Assert.Contains("Signal operator (credited)", Names(refreshed["people"]));
        Assert.Equal("Founded in 1961.", refreshed["studios"]![0]!["description"]!.GetValue<string>());
        Assert.Null(refreshed["studios"]![0]!["ownerPersonId"]);
        Assert.DoesNotContain("Studio founder", Names(refreshed["people"]));
        var listed = (await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 10 })).Items.Single(i => i["video"]!["id"]!.GetValue<string>() == video);
        Assert.Contains("Signal operator (credited)", Names(listed["people"]));

        // Fill the video with credited people close to the 2 MiB single-result limit. A shared edit of one linked
        // person that would push the video past the limit is refused and names the video; a smaller one publishes.
        var description = new string('\u20ac', CatalogLimits.DescriptionMaxLength);
        var credited = new List<string>();
        var grow = (await admin.PublishDirectlyAsync(M2Scenario.Create("grow", "person", new { name = "Growing performer" })))["grow"];
        credited.Add(grow);
        async Task<int> CreditAsync(int count)
        {
            // A draft holds at most 512 KiB, so the large people are published a few at a time.
            const int perDraft = 15;
            var offset = credited.Count;
            for (var start = 0; start < count; start += perDraft)
            {
                var batch = Enumerable.Range(start, Math.Min(perDraft, count - start))
                    .Select(i => M2Scenario.Create($"f{i}", "person", new { name = $"Supporting performer {offset + i:D3}", description }, explanation: "A different performer in the same cast.")).ToArray();
                credited.AddRange((await admin.PublishDirectlyAsync(batch)).Values);
            }
            var record = await admin.JsonAsync($"/api/web/records/{video}");
            var credits = new JsonArray([.. credited.Select(id => (JsonNode)new JsonObject { ["personId"] = id, ["role"] = "Actor" })]);
            await admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", Revision(record), WithCredits(record, credits)));
            var (status, body) = await SourceApi.PostRawAsync(api, "v1/lookup", LookupBody(hash));
            Assert.Equal(HttpStatusCode.OK, status);
            return Encoding.UTF8.GetByteCount(body);
        }
        var size = await CreditAsync(100);
        var remaining = BatchBudget.DocumentLimit - size;
        var more = (remaining - 12_000) / 15_100;
        if (more > 0)
        {
            size = await CreditAsync(more);
            remaining = BatchBudget.DocumentLimit - size;
        }
        Assert.InRange(remaining, 2_000, 20_000);

        // Growth in three-byte characters plus long links: one byte past the remaining room is refused.
        var tooMuch = GrowthTo(remaining + 1_000);
        var growRecord = await admin.JsonAsync($"/api/web/records/{grow}");
        var growDraft = await admin.CreateDraftAsync(M2Scenario.Edit(grow, "person", Revision(growRecord), tooMuch));
        var growPreview = await admin.PreviewAsync(growDraft);
        Assert.Equal(("document_too_large", video), (Assert.Single(growPreview.Errors).Code, growPreview.Errors[0].RecordId));
        using (var contribution = new ContributionClient(share, (await admin.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret))
        {
            var error = (await contribution.PostAsync("proposals", ApiItems.Proposal(ApiItems.Edit(grow, "person", Revision(growRecord), tooMuch))))
                .Expect(HttpStatusCode.UnprocessableEntity).Json;
            Assert.Equal(("document_too_large", video), (error["code"]!.GetValue<string>(), error["details"]!["recordId"]!.GetValue<string>()));
        }
        var leftover = (await admin.JsonAsync("/api/web/contributions/drafts"))["items"]!.AsArray().Single()!["id"]!.GetValue<string>();
        using (var discarded = await admin.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{leftover}", null))
        {
            Assert.True(discarded.IsSuccessStatusCode);
        }
        await admin.PublishDirectlyAsync(M2Scenario.Edit(grow, "person", Revision(growRecord), GrowthTo(remaining - 1_000)));
        var (finalStatus, finalBody) = await SourceApi.PostRawAsync(api, "v1/lookup", LookupBody(hash));
        Assert.Equal(HttpStatusCode.OK, finalStatus);
        Assert.InRange(Encoding.UTF8.GetByteCount(finalBody), BatchBudget.DocumentLimit - 3_000, 2 * 1024 * 1024);
        var page = await MemberClient.Read<SourcePageDto>(await api.PostAsJsonAsync("v1/catalog", new { collection = "videos", limit = 10 }));
        Assert.Contains(page.Items, i => i["video"]!["id"]!.GetValue<string>() == video);
    }

    /// <summary>A person document that adds about <paramref name="bytes"/> UTF-8 bytes through its description and links.</summary>
    private static object GrowthTo(int bytes)
    {
        var links = new Dictionary<string, object> { ["name"] = "Growing performer" };
        var left = bytes;
        foreach (var field in new[] { "websiteUrl", "customSocialUrl1", "customSocialUrl2", "customSocialUrl3" })
        {
            if (left <= 3 * CatalogLimits.DescriptionMaxLength)
            {
                break;
            }
            var length = Math.Min(CatalogLimits.LinkMaxLength, left - 3 * CatalogLimits.DescriptionMaxLength + 40);
            var prefix = "https://example.org/";
            links[field] = prefix + new string('a', Math.Max(1, length - prefix.Length - 15));
            left -= length;
        }
        links["description"] = new string('\u20ac', Math.Clamp(left / 3, 1, CatalogLimits.DescriptionMaxLength));
        return links;
    }

    private static async Task<List<JsonObject>> PageThroughAsync(HttpClient api, string operation, JsonObject selection, int limit = 2)
    {
        var items = new List<JsonObject>();
        string? cursor = null;
        do
        {
            var body = selection.DeepClone().AsObject();
            body["limit"] = limit;
            if (cursor is not null)
            {
                body["cursor"] = cursor;
            }
            var page = await MemberClient.Read<SourcePageDto>(await api.PostAsJsonAsync($"v1/{operation}", body));
            Assert.True(page.Items.Count <= limit);
            items.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null && items.Count < 200);
        return items;
    }

    private static async Task MergeAsync(MemberClient moderator, string survivor, string retired)
    {
        var preview = await moderator.PostAsync<JsonObject>("/api/web/review/merges/preview", new { survivorId = survivor, retiredId = retired, choices = new { } });
        var token = preview["previewToken"]?.GetValue<string>() ?? throw new InvalidOperationException("The merge preview offered no token: " + preview.ToJsonString());
        using var response = await moderator.SendAsync(HttpMethod.Post, "/api/web/review/merges",
            new { survivorId = survivor, retiredId = retired, choices = new { }, reason = "Same person.", previewToken = token });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static JsonObject WithCredits(JsonObject record, JsonArray credits)
    {
        var document = record["document"]!.DeepClone().AsObject();
        document["credits"] = credits;
        return document;
    }

    private static string LookupBody(string hash) => "{\"hashes\":{\"oshash\":\"" + hash + "\"}}";

    private static string Item(int id, string hash) => "{\"id\":" + id + ",\"hashes\":{\"oshash\":\"" + hash + "\"}}";

    private static string Items(params string[] items) => "{\"items\":[" + string.Join(',', items) + "]}";

    private static int Revision(JsonObject record) => record["revision"]!.GetValue<int>();

    private static string ItemId(JsonObject item) => (item["video"] ?? item)["id"]!.GetValue<string>();

    private static List<string> Names(JsonNode? records) => [.. records!.AsArray().Select(r => r!["name"]!.GetValue<string>())];

    private static List<string> Strings(JsonNode? array) => [.. array!.AsArray().Select(n => n!.GetValue<string>())];

    private static string Json(object value) => System.Text.Json.JsonSerializer.Serialize(value, MemberClient.Json);

    /// <summary>The Dockerfile's stages by name, each with its instructions up to the next FROM.</summary>
    private static Dictionary<string, string> DockerStages(string dockerfile)
    {
        var stages = new Dictionary<string, string>(StringComparer.Ordinal);
        var lines = dockerfile.Split('\n').Where(l => !l.TrimStart().StartsWith('#')).ToList();
        string? name = null;
        var body = new StringBuilder();
        foreach (var line in lines.Append("FROM end AS end"))
        {
            if (line.StartsWith("FROM ", StringComparison.Ordinal))
            {
                if (name is not null)
                {
                    stages[name] = body.ToString();
                }
                name = line[(line.LastIndexOf(" AS ", StringComparison.Ordinal) + 4)..].Trim();
                body.Clear();
            }
            body.AppendLine(line);
        }
        return stages;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Metashare.slnx")))
            {
                return directory.FullName;
            }
        }
        throw new InvalidOperationException("The repository root was not found above the test output.");
    }
}
