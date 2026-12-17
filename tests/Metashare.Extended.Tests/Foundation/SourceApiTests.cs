using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Cases;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>The Metadata Source API against the pinned contract: ordering, cursors, filters, search, and request validation.</summary>
public sealed class SourceApiTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Catalog_orders_videos_by_release_date_pages_with_bound_cursors_and_filters_by_day()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, api) = await SetUpAsync(share);
        var ids = await PublishAsync(world.Admin,
            Video("new-1", "Relay notes", "2026-03-14", "Announced. No file version is known yet."),
            Video("new-2", "Signal study", "2026-02-28"),
            Video("new-3", "Undated beta"),
            Video("new-4", "undated alpha"));

        // Release date ascending, undated last, then title and ID. The last page has no cursor.
        var order = new List<string>();
        string? cursor = null;
        do
        {
            var page = await SourceApi.CatalogAsync(api, cursor is null ? new { collection = "videos", limit = 1 } : new { collection = "videos", limit = 1, cursor });
            order.Add(Assert.Single(page.Items)["video"]!["title"]!.GetValue<string>());
            cursor = page.NextCursor;
        }
        while (cursor is not null && order.Count < 10);
        Assert.Equal(["Signal study", "Relay notes", "undated alpha", "Undated beta"], order);

        // Empty optional fields are omitted, supplied ones kept.
        var all = (await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 100 })).Items;
        Assert.Equal("""{"id":"ID","title":"Signal study","publishedOn":"2026-02-28"}""",
            all[0]["video"]!.ToJsonString().Replace(ids["new-2"], "ID", StringComparison.Ordinal));
        Assert.Equal("Announced. No file version is known yet.", all[1]["video"]!["description"]!.GetValue<string>());
        Assert.Null(all[2]["video"]!["publishedOn"]);

        // A cursor is bound to the collection, operation, query, and filters.
        var first = await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 1 });
        foreach (var mismatch in new object[]
        {
            new { collection = "people", limit = 1, cursor = first.NextCursor },
            new { collection = "videos", limit = 1, cursor = first.NextCursor, filters = new { publishedFrom = "2026-01-01" } },
            new { collection = "videos", limit = 1, cursor = "not-a-cursor" },
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SourceApi.PostRawAsync(api, "v1/catalog", Json(mismatch))).Status);
        }
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SourceApi.PostRawAsync(api, "v1/search", Json(new { collection = "videos", limit = 1, query = "a", cursor = first.NextCursor }))).Status);

        // Release date filters: inclusive ends, open ends, and no undated videos.
        async Task<List<string>> Dated(object filters) =>
            [.. (await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 10, filters })).Items.Select(i => i["video"]!["title"]!.GetValue<string>())];
        Assert.Equal(["Signal study"], await Dated(new { publishedFrom = "2026-02-28", publishedTo = "2026-02-28" }));
        Assert.Equal(["Relay notes"], await Dated(new { publishedFrom = "2026-03-14" }));
        Assert.Equal(["Signal study", "Relay notes"], await Dated(new { publishedTo = "2026-03-14" }));
        Assert.Empty(await Dated(new { publishedFrom = "1900-01-01", publishedTo = "1900-01-01" }));
        var filtered = await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 1, filters = new { publishedTo = "2026-12-31" } });
        var next = await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 1, filters = new { publishedTo = "2026-12-31" }, cursor = filtered.NextCursor });
        Assert.Equal("Relay notes", Assert.Single(next.Items)["video"]!["title"]!.GetValue<string>());
        Assert.Null(next.NextCursor);
        foreach (var invalid in new object[]
        {
            new { collection = "videos", limit = 10, filters = new { publishedFrom = "2026-03-14", publishedTo = "2026-02-28" } },
            new { collection = "videos", limit = 10, filters = new { publishedFrom = "2026-02-30" } },
            new { collection = "videos", limit = 10, filters = new { rating = 5 } },
            new { collection = "videos", limit = 10, filters = new { } },
            new { collection = "people", limit = 10, filters = new { publishedFrom = "2026-02-28" } },
            new { collection = "videos", limit = 0 },
            new { collection = "videos", limit = 101 },
            new { collection = "films", limit = 10 },
            new { collection = "videos", limit = 10, extra = true },
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SourceApi.PostRawAsync(api, "v1/catalog", Json(invalid))).Status);
        }
    }

    [Fact]
    public async Task Search_ranks_by_relevance_matches_accents_and_exact_ids_and_covers_named_collections()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, api) = await SetUpAsync(share);
        var ids = await PublishAsync(world.Admin,
            Video("new-1", "Old signal"),
            Video("new-2", "Signal study"),
            Video("new-3", "Signal"),
            Video("new-4", "Café Noir"),
            Named("new-5", "person", "Signal operator"),
            Named("new-6", "person", "Archive curator"),
            Named("new-7", "studio", "Signal works"));

        var ranked = await SourceApi.SearchAsync(api, new { collection = "videos", limit = 10, query = "SIGNAL" });
        Assert.Equal(["Signal", "Signal study", "Old signal"], ranked.Items.Select(i => i["video"]!["title"]!.GetValue<string>()));
        Assert.Equal("Café Noir", Assert.Single((await SourceApi.SearchAsync(api, new { collection = "videos", limit = 10, query = "cafe noir" })).Items)["video"]!["title"]!.GetValue<string>());
        var byId = await SourceApi.SearchAsync(api, new { collection = "videos", limit = 10, query = ids["new-4"] });
        Assert.Equal(ids["new-4"], byId.Items[0]["video"]!["id"]!.GetValue<string>());
        Assert.Empty((await SourceApi.SearchAsync(api, new { collection = "people", limit = 10, query = ids["new-4"] })).Items);

        // Search pages carry an offset cursor bound to the query.
        var page1 = await SourceApi.SearchAsync(api, new { collection = "videos", limit = 2, query = "signal" });
        var page2 = await SourceApi.SearchAsync(api, new { collection = "videos", limit = 2, query = "signal", cursor = page1.NextCursor });
        Assert.Equal("Old signal", Assert.Single(page2.Items)["video"]!["title"]!.GetValue<string>());
        Assert.Null(page2.NextCursor);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SourceApi.PostRawAsync(api, "v1/search", Json(new { collection = "videos", limit = 2, query = "study", cursor = page1.NextCursor }))).Status);

        // Named collections: ordered by name, paged, and searchable.
        var people = await SourceApi.CatalogAsync(api, new { collection = "people", limit = 1 });
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse($$"""{"id":"{{ids["new-6"]}}","name":"Archive curator"}"""), people.Items[0]));
        var secondPerson = await SourceApi.CatalogAsync(api, new { collection = "people", limit = 1, cursor = people.NextCursor });
        Assert.Equal("Signal operator", Assert.Single(secondPerson.Items)["name"]!.GetValue<string>());
        Assert.Null(secondPerson.NextCursor);
        Assert.Contains("signal", (await SourceApi.SearchAsync(api, new { collection = "studios", limit = 1, query = "Signal" })).Items[0]["name"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
        foreach (var collection in new[] { "categories", "genres", "tags", "sources" })
        {
            Assert.Empty((await SourceApi.CatalogAsync(api, new { collection, limit = 10 })).Items);
        }
        foreach (var invalid in new object[]
        {
            new { collection = "videos", limit = 10, query = "" },
            new { collection = "videos", limit = 10, query = new string('q', 201) },
            new { collection = "videos", limit = 10 },
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SourceApi.PostRawAsync(api, "v1/search", Json(invalid))).Status);
        }

        // The web catalog uses the same search and offers sorting and page sizes.
        var web = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/videos?q=signal&pageSize=25");
        Assert.Equal((3, 25, 1), (web.Total, web.PageSize, web.Page));
        Assert.Equal("Signal", web.Items[0]["title"]!.GetValue<string>());
        var byName = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/videos?pageSize=25&sort=name");
        Assert.Equal(["Café Noir", "Old signal", "Signal", "Signal study"], byName.Items.Select(i => i["title"]!.GetValue<string>()));
        Assert.Equal("invalid_page_size", (await world.Reader.FailAsync(HttpMethod.Get, "/api/web/catalog/videos?pageSize=21", null, HttpStatusCode.BadRequest)).Code);
        Assert.Equal("invalid_sort", (await world.Reader.FailAsync(HttpMethod.Get, "/api/web/catalog/people?sort=releaseDate", null, HttpStatusCode.BadRequest)).Code);
        Assert.Equal("collection_not_found", (await world.Reader.FailAsync(HttpMethod.Get, "/api/web/catalog/films", null, HttpStatusCode.NotFound)).Code);
        Assert.Equal(2, (await world.Reader.GetAsync<HomeDto>("/api/web/home")).Totals.People);

        // The catalog requires a signed-in member.
        Assert.Equal("authentication_required", (await share.NewMember().FailAsync(HttpMethod.Get, "/api/web/catalog/videos", null, HttpStatusCode.Unauthorized)).Code);
    }

    [Fact]
    public async Task Lookup_requests_are_validated_strictly_and_item_failures_are_never_misses()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, api) = await SetUpAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal study");
        await world.Contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash });
        var known = PacanidoFixture.KnownOsHash;
        var unknown = PacanidoFixture.NewUnknownOsHash();

        foreach (var body in new[]
        {
            "{}",
            "[]",
            "{\"hashes\":{}}",
            "{\"hashes\":{\"oshash\":\"E1CD9AFF5DA0DCA5\"}}",
            "{\"hashes\":{\"oshash\":\"e1cd9aff5da0dca\"}}",
            "{\"hashes\":{\"md5\":\"e1cd9aff5da0dca5\"}}",
            "{\"hashes\":{\"oshash\":\"e1cd9aff5da0dca5\"},\"path\":\"x\"}",
            "{\"hashes\":{\"oshash\":\"e1cd9aff5da0dca5\",\"oshash\":\"e1cd9aff5da0dca5\"}}",
            "not json",
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SourceApi.PostRawAsync(api, "v1/lookup", body)).Status);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.PostRawAsync(api, "v1/lookup", $"{{\"hashes\":{{\"sha256\":\"{new string('a', 64)}\"}}}}")).Status);

        var items = Enumerable.Range(0, 100).Select(i => new { id = i, hashes = new { oshash = i % 2 == 0 ? known : unknown } }).ToList();
        var full = await MemberClient.Read<BatchResponseDto>(await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(api, "v1/lookup/batch", new { items }));
        Assert.Equal(Enumerable.Range(0, 100), full.Results.Select(r => r.Id).Order());
        Assert.All(full.Results, r => Assert.Equal(r.Id % 2 == 0 ? "match" : "missing", r.Status));

        foreach (var body in new[]
        {
            "{\"items\":[]}",
            Json(new { items = items.Append(new { id = 100, hashes = new { oshash = known } }) }),
            "{\"items\":[{\"id\":1,\"hashes\":{\"oshash\":\"" + known + "\"}},{\"id\":1,\"hashes\":{\"oshash\":\"" + known + "\"}}]}",
            "{\"items\":[{\"id\":\"1\",\"hashes\":{\"oshash\":\"" + known + "\"}}]}",
            "{\"items\":[{\"id\":1.5,\"hashes\":{\"oshash\":\"" + known + "\"}}]}",
            "{\"items\":[{\"id\":-1,\"hashes\":{\"oshash\":\"" + known + "\"}}]}",
            "{\"items\":[{\"id\":1}]}",
            "{\"items\":[{\"id\":1,\"hashes\":\"" + known + "\"}]}",
            "{\"items\":[{\"id\":1,\"hashes\":{\"oshash\":\"" + known + "\"}}],\"library\":\"x\"}",
            "{\"items\":[{\"id\":1,\"hashes\":{\"oshash\":\"" + known + "\"}}" + string.Concat(Enumerable.Repeat(' ', 70_000)) + "]}",
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SourceApi.PostRawAsync(api, "v1/lookup/batch", body)).Status);
        }

        // A malformed hash in an otherwise valid batch is a permanent item error; an unsupported algorithm is a miss.
        var (status, text) = await SourceApi.PostRawAsync(api, "v1/lookup/batch",
            "{\"items\":[{\"id\":0,\"hashes\":{\"oshash\":\"NOT-A-HASH\"}},{\"id\":1,\"hashes\":{\"sha256\":\"" + new string('b', 64) + "\"}},{\"id\":2,\"hashes\":{\"oshash\":\"" + known + "\"}}]}");
        Assert.Equal(HttpStatusCode.OK, status);
        var results = System.Text.Json.JsonSerializer.Deserialize<BatchResponseDto>(text, MemberClient.Json)!.Results.OrderBy(r => r.Id).Select(r => r.Status);
        Assert.Equal(["error", "missing", "match"], results);
        Assert.DoesNotContain("NOT-A-HASH", text, StringComparison.Ordinal);
    }

    private static async Task<(M1World World, HttpClient Api)> SetUpAsync(TestShare share)
    {
        var world = await M1World.CreateAsync(share);
        return (world, share.NewApiClient(world.ReaderKey));
    }

    private static object Video(string reference, string title, string? publishedOn = null, string? description = null)
    {
        var document = new JsonObject { ["title"] = title };
        if (publishedOn is not null)
        {
            document["publishedOn"] = publishedOn;
        }
        if (description is not null)
        {
            document["description"] = description;
        }
        return new { @ref = reference, type = "video", action = "create", document };
    }

    private static object Named(string reference, string type, string name) =>
        new { @ref = reference, type, action = "create", document = new { name } };

    /// <summary>Publishes records directly as the Administrator, a trusted role.</summary>
    private static async Task<Dictionary<string, string>> PublishAsync(MemberClient admin, params object[] items)
    {
        var result = await admin.PreviewAndSubmitAsync(await admin.CreateDraftAsync(items));
        Assert.Equal("published", result.Outcome);
        return result.RecordIds!;
    }

    private static string Json(object value) => System.Text.Json.JsonSerializer.Serialize(value, MemberClient.Json);
}
