using System.Net;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Client;

/// <summary>
/// M4-12 with the real pinned pacanido client (0.1.0-rc.29, commit daa6dab): a library of 100 files whose matches
/// approach the 2 MiB single-result limit through many linked people, looked up in full batches. Also how the client
/// treats an exhausted daily allowance (429 with <c>Retry-After</c>). Run with <c>scripts/extended-tests.sh client</c>.
/// Evidence: docs/verification/M4.md (Client observations).
/// </summary>
[Trait("Suite", "client")]
[Collection(ClientCollection.Name)]
public sealed class M4ClientBatchTests(PostgresFixture postgres, ITestOutputHelper output)
{
    private const int People = 125;
    private const int Videos = 100;
    private const string ThreeAttempts = "The source was unavailable after three attempts.";

    [Fact]
    [Trait("Case", "M4-12")]
    public async Task A_full_batch_of_large_matches_keeps_completed_items_and_fails_the_rest_after_three_attempts_never_as_misses()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        var videos = await PublishLargeCatalogAsync(client.Admin);
        var (_, key) = await client.ReaderKeyAsync();

        await using var pacanido = await PacanidoInstance.StartAsync();
        for (var i = 0; i < Videos; i++)
        {
            await client.Admin.AddVersionAsync(videos[i], pacanido.AddMediaFile($"large/f{i:D3}.mp4", seed: 1200 + i));
        }
        // All files are hashed before the source is connected, so the first lookup is one full batch of 100.
        var library = await pacanido.AddLibraryAsync("large");
        await pacanido.SettleAsync(Videos);
        await PacanidoInstance.WaitAsync(async () => (await pacanido.SqlAsync(
            "SELECT count(*) FROM files WHERE oshash IS NOT NULL AND (analysis IS NOT NULL OR analysisError IS NOT NULL)"))[0]![0]!.GetValue<int>() == Videos,
            "pacanido to hash all files");
        var source = (await pacanido.AddSourceAsync(client, key, [library]))["id"]!.GetValue<string>();

        // First cycle: the client sends the whole library, then resends the deferred items twice, then gives up on them.
        var matches = await pacanido.WaitForMatchesAsync(source, Videos, timeout: TimeSpan.FromMinutes(5));
        var cycles = new List<(int Applied, int Failed)> { Tally(matches) };
        var batches = client.Requests.Where(r => r.IsBatch).ToList();
        Assert.Equal(3, batches.Count);
        Assert.Equal(Videos, batches[0].Items);
        Assert.InRange(batches[0].Count("match"), 2, 4);
        Assert.Equal(Videos - batches[0].Count("match"), batches[0].Count("retry"));
        // Each later batch carries exactly the items the previous one deferred.
        Assert.Equal(batches[0].Count("retry"), batches[1].Items);
        Assert.Equal(batches[1].Count("retry"), batches[2].Items);
        Assert.Equal(batches.Sum(b => b.Count("match")), cycles[0].Applied);
        Assert.Equal(batches[2].Count("retry"), cycles[0].Failed);
        Assert.All(matches.Values.Where(m => m.State == "failed"), m => Assert.Equal(ThreeAttempts, m.Error));
        output.WriteLine($"Cycle 1: batches of {string.Join(", ", batches.Select(Describe))}; {cycles[0].Applied} applied, {cycles[0].Failed} failed after three attempts.");

        // The administrator reruns the failed items (Recheck). Each rerun sends one batch of all outstanding items, so
        // the client finishes the library only through repeated manual reruns.
        var reruns = 0;
        while (cycles[^1].Applied < Videos)
        {
            Assert.True(++reruns <= 20, "The reruns made no progress.");
            var before = client.Requests.Count(r => r.IsBatch);
            var outstanding = Videos - cycles[^1].Applied;
            Assert.Equal(outstanding, (await pacanido.CallAsync(HttpMethod.Post, $"admin/plugins/{source}/recheck"))!["count"]!.GetValue<int>());
            matches = await pacanido.WaitForMatchesAsync(source, Videos, timeout: TimeSpan.FromMinutes(5));
            var tally = Tally(matches);
            Assert.True(tally.Applied > cycles[^1].Applied, "A rerun completed nothing.");
            cycles.Add(tally);
            var rerun = client.Requests.Where(r => r.IsBatch).Skip(before).ToList();
            Assert.Equal(outstanding, rerun[0].Items);
            output.WriteLine($"Rerun {reruns}: batches of {string.Join(", ", rerun.Select(Describe))}; {tally.Applied} applied in total.");
        }

        // Share side as the client saw it: every response within 8 MiB, matches and retries only, never a miss.
        batches = [.. client.Requests.Where(r => r.IsBatch)];
        Assert.All(batches, b =>
        {
            Assert.Equal(200, b.Status);
            Assert.True(b.ResponseBytes <= BatchBudget.BatchResponseLimit, $"A batch answered {b.ResponseBytes} bytes.");
            Assert.Equal(b.Items, b.Count("match") + b.Count("retry"));
        });
        Assert.Equal(Videos, batches.Sum(b => b.Count("match")));
        Assert.DoesNotContain(client.Requests, r => r.Path.EndsWith("/v1/lookup", StringComparison.Ordinal));
        // Client side: every item ended applied; none was ever recorded as a miss.
        Assert.All((await pacanido.MatchesAsync(source)).Values, m => Assert.Equal("applied", m.State));
        var stats = (await pacanido.SourceAsync(source))["stats"]!;
        Assert.Equal((Videos, 0, 0), (stats["applied"]!.GetValue<int>(), stats["none"]!.GetValue<int>(), stats["failed"]!.GetValue<int>()));
        var sample = await pacanido.VideoOfAsync(library, "f042.mp4");
        Assert.Equal("Ensemble recording 042", PacanidoAdmin.Title(sample));
        Assert.Equal(People, PacanidoAdmin.Linked(sample, "people").Count);
        output.WriteLine($"Finished after {reruns} manual reruns and {batches.Count} batch requests; largest response {batches.Max(b => b.ResponseBytes)} bytes.");
    }

    [Fact]
    [Trait("Case", "M4-12")]
    public async Task An_exhausted_allowance_pauses_the_client_until_the_Retry_After_time_without_failing_or_missing_items()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        var ids = await client.Admin.PublishDirectlyAsync(
            M2Scenario.Create("engines", "video", new { title = "Engines" }),
            M2Scenario.Create("looms", "video", new { title = "Looms" }));
        var (reader, key) = await client.ReaderKeyAsync();

        await using var pacanido = await PacanidoInstance.StartAsync();
        await client.Admin.AddVersionAsync(ids["engines"], pacanido.AddMediaFile("films/engines.mp4", seed: 1301));
        await client.Admin.AddVersionAsync(ids["looms"], pacanido.AddMediaFile("films/looms.mp4", seed: 1302));
        var library = await pacanido.AddLibraryAsync("films");
        await pacanido.SettleAsync(2);
        await PacanidoInstance.WaitAsync(async () => (await pacanido.SqlAsync("SELECT count(*) FROM files WHERE oshash IS NOT NULL"))[0]![0]!.GetValue<int>() == 2,
            "pacanido to hash both files");

        // Connect without a library, then use up the Reader allowance before the library is enabled.
        var source = (await pacanido.AddSourceAsync(client, key, []))["id"]!.GetValue<string>();
        var used = (await reader.GetAsync<JsonObject>("/api/web/account/api-usage"))["used"]!.GetValue<int>();
        await SetReaderLimitAsync(client.Admin, used);
        await pacanido.CallAsync(HttpMethod.Put, $"admin/plugins/{source}/libraries/{library}", new { enabled = true, matchMode = "remote" });

        await PacanidoInstance.WaitAsync(() => Task.FromResult(client.Requests.Any(r => r.IsLookup && r.Status == 429)), "the refused lookup");
        var refused = client.Requests.First(r => r.IsLookup && r.Status == 429);
        // The share's clock is fixed at 09:00 UTC, so the reset is 15 hours away.
        Assert.Equal(TimeSpan.FromHours(15), refused.RetryAfter);
        var state = await pacanido.SourceAsync(source);
        var wait = state["retryAt"]!.GetValue<long>() - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        output.WriteLine($"pacanido after 429 with Retry-After {refused.RetryAfter}: retryAt in {wait} s, status {state["status"]}, enabled {state["enabled"]}.");
        Assert.InRange(wait, TimeSpan.FromHours(15).TotalSeconds - 300, TimeSpan.FromHours(15).TotalSeconds + 5);
        Assert.True(state["enabled"]!.GetValue<bool>());

        // While it waits, the client sends nothing more and records neither a miss nor a failure.
        var lookups = client.Requests.Count(r => r.IsLookup);
        await Task.Delay(TimeSpan.FromSeconds(10));
        Assert.Equal(lookups, client.Requests.Count(r => r.IsLookup));
        Assert.Empty(await pacanido.MatchesAsync(source));

        // A raised limit does not wake the client; reconnecting the source (Refresh) does, and both files import.
        await SetReaderLimitAsync(client.Admin, 10_000);
        await Task.Delay(TimeSpan.FromSeconds(5));
        Assert.Equal(lookups, client.Requests.Count(r => r.IsLookup));
        await pacanido.CallAsync(HttpMethod.Post, $"admin/metadata-sources/{source}/refresh", new { });
        var matches = await pacanido.WaitForMatchesAsync(source, 2);
        Assert.All(matches.Values, m => Assert.Equal("applied", m.State));
    }

    /// <summary>100 videos that each credit the same 125 people with the longest descriptions: about 1.9 MiB per match.</summary>
    private static async Task<List<string>> PublishLargeCatalogAsync(MemberClient admin)
    {
        var description = new string('€', CatalogLimits.DescriptionMaxLength);
        var people = new List<string>();
        for (var start = 0; start < People; start += 15)
        {
            var batch = Enumerable.Range(start, Math.Min(15, People - start))
                .Select(i => M2Scenario.Create($"p{i}", "person", new { name = $"Ensemble member {i:D3}", description }, explanation: "A different member of the ensemble."))
                .ToArray();
            people.AddRange((await admin.PublishDirectlyAsync(batch)).Values);
        }
        var credits = people.Select(id => new { personId = id, role = "Actor" }).ToArray();
        var videos = new List<string>();
        for (var start = 0; start < Videos; start += 25)
        {
            var batch = Enumerable.Range(start, 25)
                .Select(i => M2Scenario.Create($"v{i}", "video", new { title = $"Ensemble recording {i:D3}", credits }, explanation: "Another recording of the ensemble."))
                .ToArray();
            var ids = await admin.PublishDirectlyAsync(batch);
            videos.AddRange(Enumerable.Range(start, 25).Select(i => ids[$"v{i}"]));
        }
        return videos;
    }

    private static async Task SetReaderLimitAsync(MemberClient admin, int limit)
    {
        using var response = await admin.SendAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new JsonObject { ["values"] = new JsonObject { ["api.daily_limit.reader"] = limit } });
        await MemberClient.Expect(response, HttpStatusCode.OK);
    }

    private static (int Applied, int Failed) Tally(Dictionary<string, (string State, string? Error)> matches)
    {
        Assert.All(matches.Values, m => Assert.True(m.State is "applied" or "failed", $"Unexpected outcome {m.State}: {m.Error}"));
        return (matches.Values.Count(m => m.State == "applied"), matches.Values.Count(m => m.State == "failed"));
    }

    private static string Describe(SourceRequest batch) =>
        $"{batch.Items} items ({batch.Count("match")} match, {batch.Count("retry")} retry, {batch.ResponseBytes / 1024} KiB)";
}
