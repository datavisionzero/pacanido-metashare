using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Cases;
using Metashare.Extended.Tests.Infrastructure;
using static Metashare.Extended.Tests.Client.ObservationScenario;

namespace Metashare.Extended.Tests.Client;

/// <summary>Bind the real pacanido server to a disposable share, then read the result through its playback API.</summary>
[Trait("Suite", "client")]
[Trait("Case", "MF2-10")]
[Collection(ClientCollection.Name)]
public sealed class MF2IndexClientTests(PostgresFixture postgres, ITestOutputHelper output)
{
    [Fact]
    public async Task The_first_snapshot_matches_two_hundred_files_locally_and_reads_the_published_videos()
    {
        const int count = 200;
        await using var client = await ClientShare.StartAsync(postgres);
        await using var server = await PacanidoInstance.StartAsync();
        var (_, key) = await client.ReaderKeyAsync();
        foreach (var group in Enumerable.Range(1, count).Chunk(20))
        {
            var ids = await client.Admin.PublishDirectlyAsync([.. group.Select(i =>
                M2Scenario.Create($"study{i}", "video", new { title = $"Coast study {i:D3}" }, "An independent recording at a different location."))]);
            foreach (var i in group)
            {
                var hash = server.AddMediaFile($"films/clip{i:D3}.mp4", 9100 + i);
                await client.Admin.AddVersionAsync(ids[$"study{i}"], hash);
            }
        }
        var library = await PrepareAsync(server, count);
        var source = await BindAsync(server, client, key, library, count);
        var matches = await server.WaitForMatchesAsync(source, count, m => m.Values.All(v => v == "applied"), TimeSpan.FromMinutes(6));
        Assert.Equal(count, matches.Count);
        await PacanidoInstance.WaitAsync(async () =>
        {
            var row = Assert.Single(await server.SqlAsync(
                "SELECT count(*) FROM shareRecords WHERE kind='videos' AND state='current' AND appliedRevision IS NOT NULL"));
            return row![0]!.GetValue<int>() == count;
        }, "the binding worker to adopt all 200 published records");
        var verified = Assert.Single(await server.SqlAsync(
            "SELECT count(*) FROM shareRecords WHERE kind='videos' AND readProof IS NOT NULL AND proofScope IS NOT NULL"));
        Assert.Equal(count, verified![0]!.GetValue<int>());
        var videos = await VideosAsync(server, library);
        Assert.Equal(Enumerable.Range(1, count).Select(i => $"Coast study {i:D3}"),
            videos.Select(v => v!.Str("title")).Order(StringComparer.Ordinal));
        Assert.All(videos, v => AssertPublished(v!, "exact"));
        var requests = client.Requests;
        Assert.Equal([100, 100], requests.Where(r => r.SyncMode == "snapshot").Select(r => r.Items));
        AssertImportReads(requests, [50, 50, 50, 50]);
    }

    private void AssertImportReads(IReadOnlyList<SourceRequest> requests, int[] expectedBatchSizes)
    {
        Assert.DoesNotContain(requests, r => r.IsLookup || r.Path == "/api/v1/video");
        // The binding worker can compare already adopted records while the index is still importing later batches.
        var reads = requests.Where(r => r.Path.StartsWith("/api/contributions/v1/records/", StringComparison.Ordinal)).ToArray();
        var batches = reads.Where(r => r.Path == "/api/contributions/v1/records/batch").ToArray();
        Assert.Equal(expectedBatchSizes, batches.Select(r => r.Items));
        Assert.All(reads, r =>
        {
            Assert.Equal(200, r.Status);
            if (r.Path == "/api/contributions/v1/records/batch")
            {
                return;
            }
            Assert.Equal("/api/contributions/v1/records/changes", r.Path);
            Assert.InRange(r.Items, 1, 50);
            Assert.Equal(r.Items, r.Proofs);
            Assert.True(r.AllUnchanged);
        });
        output.WriteLine($"First import of {batches.Sum(r => r.Items)} matched files: {batches.Length} record batches, " +
            $"{reads.Length - batches.Length} unchanged comparisons, no video fetches or lookups.");
    }

    [Fact]
    [Trait("Case", "MF3-02")]
    public async Task A_bound_library_downloads_the_profile_and_follows_published_corrections_with_a_read_proof()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        await using var server = await PacanidoInstance.StartAsync();
        var (_, key) = await client.ReaderKeyAsync();
        var definition = ProfileScenario.FilmDefinition();
        var profile = await client.Admin.PublishProfileAsync(definition, name: "Film archive");
        definition["codes"]!["people.genderId"]!["3"] = new JsonObject { ["meaning"] = "Nonbinary" };
        await client.Admin.PublishProfileAsync(definition);
        definition["externalIds"]!["studios.externalId1"] = "wikidata";
        await client.Admin.PublishProfileAsync(definition);

        var video = (await client.Admin.PublishDirectlyAsync(CatalogScenario.NewVideo("Harbor")))["new-1"];
        await client.Admin.AddVersionAsync(video, server.AddMediaFile("films/feature.mp4", 911));
        var library = await PrepareAsync(server, 1);
        await BindAsync(server, client, key, library, 1);
        var id = await WaitForVideoAsync(server, library, "Harbor", "exact");
        var path = $"api/media/libraries/{library}/profile";
        var installed = (await server.CallAsync(HttpMethod.Get, path))!;
        Assert.Equal(profile.Str("id"), installed.Str("profileId"));
        Assert.Equal(3, installed["publisherRevision"]!.GetValue<int>());
        Assert.True(JsonNode.DeepEquals(definition, installed["definition"]));
        const string export = "/api/contributions/v1/profile/export";
        Assert.Contains(client.Requests, r => r.Path == export && r.Status == 200);

        // Force a comparison so the import assertion covers this overlap even on a fast machine.
        await CompareAsync();
        AssertImportReads(client.Requests, [1]);

        // A catalog correction has no hash index delta. The binding worker must fetch the new document.
        definition["labels"]!["people.customString1"] = "Screen name";
        await client.Admin.PublishProfileAsync(definition);
        await client.Admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", 1, new { title = "Harbor lights" }));
        var pass = await CompareAsync();
        Assert.Equal(id, await WaitForVideoAsync(server, library, "Harbor lights", "exact"));
        Assert.Contains(pass, r => r.Path == export && r.Status == 200);
        Assert.Contains(pass, r => r.Path == "/api/contributions/v1/records/batch" && r.Status == 200 && r.Items == 1);
        Assert.DoesNotContain(client.Requests, r => r.IsLookup || r.Path == "/api/v1/video");
        var upgraded = await server.CallAsync(HttpMethod.Get, path);
        Assert.Equal(4, upgraded!["publisherRevision"]!.GetValue<int>());
        Assert.True(JsonNode.DeepEquals(definition, upgraded["definition"]));

        async Task<SourceRequest[]> CompareAsync()
        {
            var before = client.Requests.Count;
            await server.SqlAsync("UPDATE metashare SET due=0 WHERE due IS NOT NULL");
            await PacanidoInstance.WaitAsync(async () =>
                client.Requests.Skip(before).Any(r => r.Path == "/api/contributions/v1/records/changes" && r.Status == 200 && r.Proofs == 1)
                && (await server.SqlAsync("SELECT 1 FROM metashare WHERE due>0 AND error IS NULL")).Count == 1,
                "the binding worker to compare a known record with its proof");
            return [.. client.Requests.Skip(before)];
        }
    }

    [Fact]
    [Trait("Case", "MF4-01")]
    public async Task A_community_video_waits_for_review_plays_during_an_outage_and_catches_up_on_retry()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        await using var server = await PacanidoInstance.StartAsync();
        var (_, key) = await client.ReaderKeyAsync();
        const string clip = "films/valley.mp4";
        var hash = await server.AddPlayableFileAsync(clip);
        var library = await PrepareAsync(server, 1);
        await BindAsync(server, client, key, library, 1);

        using var member = await client.Share.AddMemberAsync(client.Admin, "contributor", "carla");
        using var editor = new ContributionClient(client.Share,
            (await member.CreateApiKeyAsync("Editor", "read", "contribute", "manage_submissions")).Secret);
        var proposal = ApiItems.Proposal(ApiItems.Create("clip", "video", new { title = "First light" }, new { oshash = hash }));
        var preview = (await editor.PostAsync("proposals/validate", proposal, null)).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("submit_for_review", preview.Str("outcome"));
        proposal["previewToken"] = preview.Str("previewToken");
        var submitted = (await editor.PostAsync("proposals", proposal)).Expect(HttpStatusCode.Created).Json;
        Assert.Equal("submitted", submitted.Str("outcome"));
        Assert.Equal(0, Assert.Single(await NextSyncAsync(server, client)).Items);
        var placeholder = await WaitForVideoAsync(server, library, "valley", null);
        await server.AssertPlaysAsync(library, placeholder, clip);

        var approval = await client.Admin.ApproveAsync(Guid.Parse(submitted.Str("submissionId")), 1);
        var video = approval.RecordIds!["clip"];
        Assert.Equal(1, Assert.Single(await NextSyncAsync(server, client)).Items);
        Assert.Equal(placeholder, await WaitForVideoAsync(server, library, "First light", "exact"));
        await PacanidoInstance.WaitAsync(async () => (await server.SqlAsync(
            "SELECT 1 FROM shareRecords WHERE kind='videos' AND state='current' AND readProof IS NOT NULL")).Count == 1,
            "the library to adopt the approved record");

        // Bring the check forward once. Leave the actual network retry and the local playback path untouched.
        client.Disconnected = true;
        await server.SqlAsync("UPDATE metashare SET due=0 WHERE due IS NOT NULL");
        await PacanidoInstance.WaitAsync(async () =>
        {
            var status = await server.CallAsync(HttpMethod.Get, $"admin/libraries/{library}/metashare");
            return status!["error"]?.GetValue<string>() == "source_unavailable"
                && status["bound"]!.GetValue<bool>() && status["nextCheck"] is not null;
        }, "a scheduled retry after losing the share");
        await client.Admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", 1, new { title = "First light in the valley" }));
        Assert.Equal(placeholder, await WaitForVideoAsync(server, library, "First light", "exact"));
        await server.AssertPlaysAsync(library, placeholder, clip);

        var before = client.Requests.Count;
        client.Disconnected = false;
        Assert.Equal(placeholder, await WaitForVideoAsync(server, library, "First light in the valley", "exact"));
        Assert.Contains(client.Requests.Skip(before), r => r.Path == "/api/contributions/v1/records/changes" && r.Status == 200 && r.Proofs == 1);
        Assert.DoesNotContain(client.Requests, r => r.IsLookup);
    }

    [Fact]
    public async Task A_standalone_index_connection_fetches_only_the_matched_video_without_accessing_contributions()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        await using var server = await PacanidoInstance.StartAsync();
        var (_, key) = await client.ReaderKeyAsync();
        var video = (await client.Admin.PublishDirectlyAsync(CatalogScenario.NewVideo("High tide")))["new-1"];
        await client.Admin.AddVersionAsync(video, server.AddMediaFile("films/shore.mp4", 8901));
        await client.Admin.AddVersionAsync(video, HashScenario.Hash(8902));
        server.AddMediaFile("films/other.mp4", 8903);
        var library = await PrepareAsync(server, 2);
        var source = (await server.AddSourceAsync(client, key, [library], matchMode: "index")).Str("id");
        var cache = $"admin/libraries/{library}/metadata-sources/{source}/cache/hashIndex";
        await server.CallAsync(HttpMethod.Put, cache, new { intervalMinutes = 15 });
        await WaitForIndexAsync(server);
        var matches = await server.WaitForMatchesAsync(source, 2, rows => rows["shore.mp4"] == "applied");
        Assert.Equal("none", matches["other.mp4"]);
        await WaitForVideoAsync(server, library, "High tide", "exact");
        await WaitForVideoAsync(server, library, "other", null);
        Assert.Equal(1, Assert.Single(client.Requests, r => r.IsSync).Items);
        Assert.Equal(200, Assert.Single(client.Requests, r => r.Path == "/api/v1/video").Status);
        Assert.DoesNotContain(client.Requests, r => r.IsLookup || r.Path.StartsWith("/api/contributions/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_index_observation_confirms_a_probable_match_and_a_threshold_change_causes_a_fresh_snapshot()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        await using var server = await PacanidoInstance.StartAsync();
        await client.Admin.SetMinimumConfirmationsAsync(1);
        using var supplier = await client.Share.AddMemberAsync(client.Admin, "contributor", "carla");
        using var reader = await client.Share.AddMemberAsync(client.Admin, "reader", "rhea");
        var key = (await reader.CreateApiKeyAsync("Server", "read", "confirm")).Secret;
        var id = (await client.Admin.PublishDirectlyAsync(CatalogScenario.NewVideo("Lowland signal")))["new-1"];
        await supplier.AddVersionAsync(id, server.AddMediaFile("films/valley.mp4", 9081));
        var library = await PrepareAsync(server, 1);
        var source = await BindAsync(server, client, key, library, 1);
        var initial = await WaitForVideoAsync(server, library, "Lowland signal", "probable");
        Assert.DoesNotContain(client.Requests, r => r.Path.EndsWith("/match-observations", StringComparison.Ordinal));
        var route = Route(library, source);
        await EnableAsync(server, route, client.Endpoint);
        await ExpectResultAsync(server, route, "counted");
        var delta = await NextSyncAsync(server, client);
        Assert.Equal("changes", Assert.Single(delta).SyncMode);
        Assert.Equal(1, delta[0].Items);
        Assert.Equal(initial, await WaitForVideoAsync(server, library, "Lowland signal", "exact"));

        await client.Admin.SetMinimumConfirmationsAsync(2);
        var retry = await NextSyncAsync(server, client);
        Assert.Equal([410, 200], retry.Select(r => r.Status));
        Assert.Equal("snapshot", retry[1].SyncMode);
        Assert.Equal(initial, await WaitForVideoAsync(server, library, "Lowland signal", "probable"));
        Assert.DoesNotContain(client.Requests, r => r.IsLookup);
    }

    [Fact]
    public async Task A_new_publication_reaches_playback_on_the_default_schedule_with_no_Editor_or_manual_recheck()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        await using var server = await PacanidoInstance.StartAsync();
        var key = (await client.Admin.CreateApiKeyAsync("Own server", "read", "confirm")).Secret;
        var hash = server.AddMediaFile("films/valley.mp4", 9082);
        var library = await PrepareAsync(server, 1);
        var source = await BindAsync(server, client, key, library, 1);
        var first = Assert.Single(client.Requests, r => r.IsSync);
        Assert.Equal("snapshot", first.SyncMode);
        Assert.Equal(0, first.Items);
        var placeholder = await WaitForVideoAsync(server, library, "valley", null);
        var id = (await client.Admin.PublishDirectlyAsync(CatalogScenario.NewVideo("Lowland signal")))["new-1"];
        await client.Admin.AddVersionAsync(id, hash);
        var elapsed = Stopwatch.StartNew();

        // Leave the actual 15-minute due time untouched. Observe only the share until the server calls it again.
        await PacanidoInstance.WaitAsync(() => Task.FromResult(client.Requests.Count(r => r.IsSync) > 1),
            "the scheduled index change set", TimeSpan.FromMinutes(16));
        Assert.Equal(placeholder, await WaitForVideoAsync(server, library, "Lowland signal", "exact"));
        var next = Assert.Single(client.Requests.Where(r => r.IsSync).Skip(1));
        Assert.Equal("changes", next.SyncMode);
        Assert.Equal(1, next.Items);
        output.WriteLine($"Publication to playback on the first scheduled update: {elapsed.Elapsed.TotalSeconds:F1} s.");
        var route = Route(library, source);
        await EnableAsync(server, route, client.Endpoint);
        await ExpectResultAsync(server, route, "own_match");
        Assert.DoesNotContain(client.Requests, r => r.IsLookup);
    }

    [Fact]
    public async Task The_next_index_publications_move_a_file_restore_an_archived_placeholder_and_follow_a_merge()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        await using var server = await PacanidoInstance.StartAsync();
        var (reader, key) = await client.ReaderKeyAsync();
        var ids = await client.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Granite quarry" }),
            M2Scenario.Create("b", "video", new { title = "The night shift" }),
            M2Scenario.Create("c", "video", new { title = "Salt works" }),
            M2Scenario.Create("d", "video", new { title = "After dark" }));
        var moved = server.AddMediaFile("films/night.mp4", 9050);
        var version = await client.Admin.AddVersionAsync(ids["a"], moved);
        await client.Admin.AddVersionAsync(ids["a"], HashScenario.Hash(9050));
        await client.Admin.AddVersionAsync(ids["c"], server.AddMediaFile("films/salt.mp4", 9051));
        await client.Admin.AddVersionAsync(ids["d"], server.AddMediaFile("films/dark.mp4", 9052));
        var library = await PrepareAsync(server, 3);
        await BindAsync(server, client, key, library, 3);
        await WaitForVideoAsync(server, library, "Granite quarry", "exact");
        await WaitForVideoAsync(server, library, "Salt works", "exact");
        await WaitForVideoAsync(server, library, "After dark", "exact");

        await reader.ReportAsync(ids["a"], version, "This file is the night cut.");
        await client.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(client.Share, moved),
            new { decision = "reassign", reason = "This is the night cut.", expectArchival = false, targetVideoId = ids["b"] });
        await client.Admin.ArchiveAsync(ids["c"]);
        var changes = Assert.Single(await NextSyncAsync(server, client));
        Assert.Equal(3, changes.Items);
        var survivor = await WaitForVideoAsync(server, library, "The night shift", "exact");
        await WaitForVideoAsync(server, library, "salt", null);
        Assert.Equal(survivor, (await server.FilesAsync(library))["night.mp4"].Str("videoId"));

        await MF2ReadTests.MergeAsync(client.Admin, ids["b"], ids["d"]);
        var merged = Assert.Single(await NextSyncAsync(server, client));
        Assert.Equal(2, merged.Items);
        await PacanidoInstance.WaitAsync(async () =>
        {
            var files = await server.FilesAsync(library);
            // The worker can detach a version before assigning it to the surviving video.
            var video = files["night.mp4"]["videoId"]?.GetValue<string>();
            return !string.IsNullOrEmpty(video) && video == files["dark.mp4"]["videoId"]?.GetValue<string>();
        }, "the two merged versions to share one video");
        var combined = await WaitForVideoAsync(server, library, "The night shift", "exact");
        Assert.Equal(combined, (await server.FilesAsync(library))["night.mp4"].Str("videoId"));
        var versions = await server.CallAsync(HttpMethod.Get, $"api/media/libraries/{library}/videos/{combined}/versions");
        Assert.Equal(2, versions!.AsArray().Count);
        Assert.DoesNotContain(client.Requests, r => r.IsLookup);
    }

    private static async Task<string> PrepareAsync(PacanidoInstance server, int count)
    {
        var library = await server.AddLibraryAsync("films");
        await server.GrantPlaybackAsync(library);
        await server.SettleAsync(count);
        await PacanidoInstance.WaitAsync(async () =>
        {
            var videos = await VideosAsync(server, library);
            return videos.Count == count && videos.All(v => v!["generated"]!.GetValue<bool>());
        }, "the scanner to publish all placeholders", TimeSpan.FromMinutes(5));
        return library;
    }

    private static async Task<string> BindAsync(PacanidoInstance server, ClientShare client, string key, string library, int count)
    {
        var source = (await server.AddSourceAsync(client, key, [])).Str("id");
        var path = $"admin/libraries/{library}/metashare";
        // An analysis result can commit during preview. Review the destination, mode and impact again on a 412.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var preview = await server.CallAsync(HttpMethod.Post, path + "/preview", new { plugin = source, endpoint = client.Endpoint });
            var review = preview!["review"]!;
            Assert.Equal(source, review.Str("plugin"));
            Assert.Equal(client.Endpoint, review.Str("endpoint"));
            Assert.Equal("index", review.Str("matchMode"));
            Assert.Equal(15, review["indexIntervalMinutes"]!.GetValue<int>());
            Assert.Equal(count, review["impact"]!["videos"]!.GetValue<int>());
            Assert.False(review["observations"]!["enabled"]!.GetValue<bool>());
            var (status, body) = await server.SendAsync(HttpMethod.Put, path,
                new { plugin = source, endpoint = client.Endpoint, confirmation = preview["confirmation"] });
            var result = JsonNode.Parse(body)!;
            if (status == HttpStatusCode.PreconditionFailed && result.Str("code") == "stale_review")
            {
                continue;
            }
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.True(result["bound"]!.GetValue<bool>() && result["ready"]!.GetValue<bool>());
            await WaitForIndexAsync(server);
            return source;
        }
        throw new InvalidOperationException("The binding review did not stabilize.");
    }

    private static async Task<JsonArray> VideosAsync(PacanidoInstance server, string library) =>
        (await server.CallAsync(HttpMethod.Get, $"api/media/libraries/{library}/videos?limit=200"))!.AsArray();

    private static void AssertPublished(JsonNode video, string confidence)
    {
        Assert.False(video["generated"]!.GetValue<bool>());
        Assert.Equal(confidence, video.Str("matchConfidence"));
    }

    private static async Task<string> WaitForVideoAsync(PacanidoInstance server, string library, string title, string? confidence)
    {
        JsonNode? video = null;
        await PacanidoInstance.WaitAsync(async () =>
        {
            video = (await VideosAsync(server, library)).SingleOrDefault(v => v!.Str("title") == title);
            return video is not null && video["generated"]!.GetValue<bool>() == (confidence is null)
                && video["matchConfidence"]?.GetValue<string>() == confidence;
        }, $"playback metadata for {title} ({confidence ?? "placeholder"})");
        var id = video!.Str("id");
        var detail = await server.CallAsync(HttpMethod.Get, $"api/media/libraries/{library}/videos/{id}");
        Assert.Equal(confidence is null, detail!["generated"]!.GetValue<bool>());
        Assert.Equal(confidence, detail["matchConfidence"]?.GetValue<string>());
        return id;
    }

    private static Task WaitForIndexAsync(PacanidoInstance server) =>
        PacanidoInstance.WaitAsync(async () =>
        {
            var row = Assert.Single(await server.SqlAsync("SELECT state, intervalMinutes, due, checkpoint IS NOT NULL FROM sourceSync WHERE collection='hashIndex'"))!;
            Assert.Equal(15, row[1]!.GetValue<int>());
            Assert.NotEqual("failed", row[0]!.GetValue<string>());
            return row[0]!.GetValue<string>() == "idle" && row[2]?.GetValue<long>() > 0 && row[3]!.GetValue<int>() == 1;
        }, "the library to publish the complete index");

    /// <summary>Bring the next poll forward, as pacanido's own suite does. Only the server worker reads or applies the page.</summary>
    private static async Task<SourceRequest[]> NextSyncAsync(PacanidoInstance server, ClientShare client)
    {
        var before = client.Requests.Count;
        await server.SqlAsync("UPDATE sourceSync SET due=0 WHERE collection='hashIndex' AND state='idle'");
        await WaitForIndexAsync(server);
        return [.. client.Requests.Skip(before).Where(r => r.IsSync)];
    }
}
