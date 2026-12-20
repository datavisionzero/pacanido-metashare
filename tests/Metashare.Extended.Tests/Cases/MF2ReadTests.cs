using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Catalog;
using Metashare.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Metashare.Extended.Tests.Infrastructure.IndexApi;

namespace Metashare.Extended.Tests.Cases;

public sealed class MF2ReadTests(PostgresFixture postgres, ITestOutputHelper output)
{
    [Fact]
    [Trait("Case", "MF2-04")]
    public async Task Confidence_changes_in_both_directions_and_only_a_flip_replaces_the_item()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetMinimumConfirmationsAsync(1);
        var video = (await world.Admin.PublishDirectlyAsync(CatalogScenario.NewVideo("Lowland signal")))["new-1"];
        var version = await world.Carla.AddVersionAsync(video, HashScenario.Hash(13));
        using var source = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Library", "read", "confirm")).Secret);

        async Task<string> AssertConfidenceAsync(string expected, string? checkpoint = null)
        {
            var page = await PageAsync(source.Http, cursor: checkpoint);
            Assert.Equal(checkpoint is null ? "snapshot" : "changes", page.Mode);
            var item = Assert.Single(page.Items);
            var hit = Assert.Single(item.Versions);
            Assert.Equal((video, version, expected), (item.Id, hit.Id, hit.Confidence));
            AssertBatch(item.Versions, (await BatchAsync(source, video))[0]!);
            return page.Checkpoint!;
        }
        var first = await AssertConfidenceAsync("probable");
        await world.Cleo.ConfirmAsync(video, version);
        var exact = await AssertConfidenceAsync("exact", first);
        await world.Cleo.ReportAsync(video, version, "The file may be from another cut.");
        var probable = await AssertConfidenceAsync("probable", exact);

        // A library with a local hit sends its observation using only data from the index.
        var observed = await ObserveAsync(source, Assert.Single((await PageAsync(source.Http)).Items));
        Assert.Equal("counted", observed);
        var confirmed = await AssertConfidenceAsync("exact", probable);
        await world.Admin.ConfirmAsync(video, version);
        Assert.Empty((await ReadAsync(source.Http, confirmed)).Items);
        Assert.Equal(0L,
            await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT coalesce(sum(hash_checks),0)::bigint FROM api_usage_daily"));
    }

    [Fact]
    [Trait("Case", "MF2-05")]
    public async Task Signal_has_its_fixed_version_Relay_has_none_and_each_fetch_is_the_live_catalog_document()
    {
        var ids = new FixtureRecordIds();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services => services.Replace(ServiceDescriptor.Singleton<IRecordIdSource>(ids)),
        });
        var admin = await share.CompleteSetupAsync();
        await SignalFixture.LoadAsync(admin, ids, artwork: false);
        using var client = share.NewApiClient((await admin.CreateApiKeyAsync("Library")).Secret);
        var snapshot = await ReadAsync(client, limit: 1);
        Assert.Equal(["signal"], snapshot.Items.Keys);
        Assert.Equal("320", Assert.Single(snapshot.Items["signal"]!).Id);
        var schema = new PublishedRepresentationSchema();
        var catalog = await SourceApi.CatalogAsync(client, new { collection = "videos", limit = 100 });
        Assert.Equal(2, catalog.Items.Count);
        foreach (var item in catalog.Items)
        {
            var id = item["video"]!.Str("id");
            var document = await FetchAsync(client, id);
            Assert.Null(schema.CheckVideo(document, null));
            Assert.True(JsonNode.DeepEquals(item, document));
            AssertFetch(snapshot.Items.GetValueOrDefault(id) ?? [], document);
        }
        var signal = await FetchAsync(client, "signal");
        Assert.Equal("p1", signal["people"]![0]!.Str("id"));
        Assert.Equal("s1", signal["studios"]![0]!.Str("id"));
        Assert.Empty((await FetchAsync(client, "relay"))["versions"]!.AsArray());
    }

    [Fact]
    [Trait("Case", "MF2-05")]
    [Trait("Case", "MF2-06")]
    public async Task A_Read_key_fetches_complete_videos_and_reads_linked_records_and_independent_batch_outcomes()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetMinimumConfirmationsAsync(1);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("owner", "person", new { name = "Studio founder" }),
            M2Scenario.Create("studio", "studio", new { name = "Harbor films", ownerPersonId = "owner" }),
            M2Scenario.Create("parent", "category", new { name = "Films" }),
            M2Scenario.Create("child", "category", new { name = "Short films", parentId = "parent" }),
            M2Scenario.Create("a", "video", new { title = "The crossing", studioIds = new[] { "studio" }, categoryIds = new[] { "child" } }),
            M2Scenario.Create("b", "video", new { title = "Unused material" }),
            M2Scenario.Create("c", "video", new { title = "Bad credits" }),
            M2Scenario.Create("d", "video", new { title = "Granite quarry" }),
            M2Scenario.Create("e", "video", new { title = "Granite quarry, restored" }));
        var videos = new[] { ids["a"], ids["b"], ids["c"], ids["d"], ids["e"] };
        for (var i = 0; i < videos.Length; ++i)
        {
            await world.Carla.AddVersionAsync(videos[i], HashScenario.Hash(100 + i), "Broadcast");
        }
        await world.Admin.AddVersionAsync(ids["a"], HashScenario.Hash(200), "Festival");
        using var client = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Library")).Secret);
        client.Http.DefaultRequestHeaders.Add("Prefer", "include-read-proof");
        var snapshot = await ReadAsync(client.Http, limit: 2);
        Assert.Equal(5, snapshot.Items.Count);
        var schema = new PublishedRepresentationSchema();
        var records = await BatchAsync(client, videos);
        foreach (var row in records)
        {
            var id = row!.Str("id");
            var document = await FetchAsync(client.Http, id);
            Assert.Null(schema.CheckVideo(document, null));
            Assert.Equal(id, document["video"]!.Str("id"));
            AssertFetch(snapshot.Items[id]!, document);
            AssertBatch(snapshot.Items[id]!, row!);
        }

        // Two further batches reach the owner of the linked studio and the parent of the child category.
        var video = records[0]!["document"]!;
        var direct = await BatchAsync(client, video["studioIds"]![0]!.GetValue<string>(), video["categoryIds"]![0]!.GetValue<string>());
        var related = await BatchAsync(client, direct[0]!["document"]!.Str("ownerPersonId"), direct[1]!["document"]!.Str("parentId"));
        Assert.Equal([ids["owner"], ids["parent"]], related.Select(r => r!.Str("id")));
        var fetched = await FetchAsync(client.Http, ids["a"]);
        Assert.Equal(ids["owner"], Assert.Single(fetched["people"]!.AsArray())!.Str("id"));
        Assert.Equal(2, fetched["categories"]!.AsArray().Count);

        var archived = records[1]!;
        await world.Admin.ArchiveAsync(ids["b"]);
        await world.Admin.DecideAsync((await world.Reader.ReportRecordAsync(ids["c"])).Str("subjectKey"), "hide");
        await MergeAsync(world.Admin, ids["d"], ids["e"]);
        const string unknown = "nosuchrecord0001";
        var results = await BatchAsync(client, unknown, ids["b"], ids["c"], ids["e"], ids["a"]);
        Assert.Equal(["missing", "missing", "missing", "merged", "published"], results.Select(row => row!.Str("status")));
        Assert.Equal(ids["d"], results[3]!.Str("currentId"));
        var known = new { id = ids["b"], revision = archived["revision"]!.GetValue<int>(), changeToken = archived.Str("changeToken"), readProof = archived.Str("readProof") };
        var changes = (await client.PostAsync("records/changes", new { items = new[] { known } }, null)).Expect(HttpStatusCode.OK);
        Assert.Equal("archived", changes.Json["items"]![0]!.Str("status"));

        string? failure = null;
        foreach (var id in new[] { unknown, ids["b"], ids["c"], ids["e"], ids["studio"] })
        {
            using var response = await client.Http.PostAsJsonAsync("v1/video", new { id });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            failure ??= body;
            Assert.Equal(failure, body);
            Assert.DoesNotContain(id, body, StringComparison.Ordinal);
        }
        var delta = await ReadAsync(client.Http, snapshot.Checkpoint, limit: 1);
        Assert.Equal(4, delta.Pages);
        Assert.All(new[] { ids["b"], ids["c"], ids["e"] }, id => Assert.Null(delta.Items[id]));
        Assert.Equal(2, delta.Items[ids["d"]]!.Length);
        AssertFetch(delta.Items[ids["d"]]!, await FetchAsync(client.Http, ids["d"]));
    }

    [Fact]
    [Trait("Case", "MF2-06")]
    public async Task Twenty_thousand_indexed_videos_import_in_four_hundred_Read_requests()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        using var client = share.NewApiClient((await reader.CreateApiKeyAsync("Library")).Secret);
        await SeedAsync(share, 20_000);
        var snapshot = await ReadAsync(client);
        Assert.Equal((20_000, 200), (snapshot.Items.Count, snapshot.Pages));
        var before = await M4ContributionFailureTests.UsedAsync(share);
        var count = 0;
        foreach (var ids in snapshot.Items.Keys.Chunk(50))
        {
            using var response = await client.PostAsJsonAsync("contributions/v1/records/batch", new { items = ids });
            var items = (await MemberClient.Read<JsonObject>(response))["items"]!.AsArray();
            Assert.Equal(ids, items.Select(i => i!.Str("id")));
            foreach (var item in items)
            {
                AssertBatch(snapshot.Items[item!.Str("id")]!, item!);
                count++;
            }
        }
        var requests = await M4ContributionFailureTests.UsedAsync(share) - before;
        Assert.Equal((20_000, 400), (count, requests));
        output.WriteLine($"Index pages: {snapshot.Pages}. Imported videos: {count}. Batch requests: {requests}.");
    }

    internal static async Task MergeAsync(MemberClient admin, string survivor, string retired)
    {
        const string path = "/api/web/review/merges";
        var preview = await admin.PostAsync<JsonObject>(path + "/preview", new { survivorId = survivor, retiredId = retired });
        await M2Scenario.ReadCreatedAsync<JsonObject>(await admin.SendAsync(HttpMethod.Post, path,
            new { survivorId = survivor, retiredId = retired, reason = "Both records describe the same work.", previewToken = preview.Str("previewToken") }));
    }

    internal static async Task<string> ObserveAsync(ContributionClient client, IndexVideo item)
    {
        var version = Assert.Single(item.Versions);
        var observation = new { videoId = item.Id, versionId = version.Id, oshash = version.Hashes.Oshash };
        return (await client.PostAsync("match-observations", new { items = new[] { observation } }))
            .Expect(HttpStatusCode.OK).Json["items"]![0]!.Str("status");
    }

    private static async Task<JsonArray> BatchAsync(ContributionClient client, params string[] ids) =>
        (await client.PostAsync("records/batch", new { items = ids }, null)).Expect(HttpStatusCode.OK).Json["items"]!.AsArray();

    private static void AssertFetch(IndexVersion[] versions, JsonObject document) =>
        Assert.Equal(versions.Select(v => (v.Id, v.Hashes.Oshash)),
            document["versions"]!.AsArray().Select(v => (Id: v!.Str("id"), v!["hashes"]!.Str("oshash"))).OrderBy(v => v.Id, StringComparer.Ordinal));

    private static void AssertBatch(IndexVersion[] versions, JsonNode row)
    {
        Assert.Equal("published", row.Str("status"));
        Assert.Equal(versions, row["versions"]!.AsArray()
            .Select(v => new IndexVersion(v!.Str("id"), new IndexHashes(v.Str("oshash")), v.Str("confidence")))
            .OrderBy(v => v.Id, StringComparer.Ordinal));
    }
}
