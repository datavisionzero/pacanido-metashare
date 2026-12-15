using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M4-12, server side: a full batch of 100 matches whose complete documents approach the 2 MiB single-result limit
/// through many linked people. Each response stays within 8 MiB, keeps the matches it completed, and marks the rest
/// <c>retry</c>; smaller follow-up groups finish every item, and no item ever becomes a miss.
/// </summary>
public sealed class M4BatchBudgetTests(PostgresFixture postgres)
{
    private const int People = 125;
    private const int Videos = 100;

    [Fact]
    [Trait("Case", "M4-12")]
    [Trait("Case", "M4-07")]
    public async Task A_batch_of_large_matches_stays_within_8_MiB_and_defers_the_rest_for_retry()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        using var api = share.NewApiClient((await reader.CreateApiKeyAsync("Library")).Secret);

        // Every video credits the same people, each with the longest description in three-byte characters.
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
        var hashes = new string[Videos];
        for (var i = 0; i < Videos; i++)
        {
            hashes[i] = HashScenario.Hash(500 + i);
            await admin.AddVersionAsync(videos[i], hashes[i]);
        }

        // Each single result approaches the 2 MiB limit.
        var (singleStatus, single) = await SourceApi.PostRawAsync(api, "v1/lookup", "{\"hashes\":{\"oshash\":\"" + hashes[0] + "\"}}");
        Assert.Equal(HttpStatusCode.OK, singleStatus);
        var singleSize = Encoding.UTF8.GetByteCount(single);
        Assert.InRange(singleSize, 1_800_000, 2 * 1024 * 1024);

        // Rounds of the outstanding items: each response fits 8 MiB, completed matches are kept, the rest are retry.
        var outstanding = Enumerable.Range(0, Videos).ToList();
        var completed = new Dictionary<int, JsonNode>();
        var rounds = 0;
        while (outstanding.Count > 0)
        {
            Assert.True(++rounds <= Videos, "The batch made no progress.");
            var body = new { items = outstanding.Select(i => new { id = i, hashes = new { oshash = hashes[i] } }) };
            using var response = await api.PostAsJsonAsync("v1/lookup/batch", body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length <= BatchBudget.BatchResponseLimit, $"Round {rounds} answered {bytes.Length} bytes.");
            var results = JsonNode.Parse(bytes)!["results"]!.AsArray();
            Assert.Equal(outstanding.Order(), results.Select(r => r!["id"]!.GetValue<int>()).Order());
            var statuses = results.Select(r => r!["status"]!.GetValue<string>()).ToList();
            Assert.All(statuses, s => Assert.True(s is "match" or "retry", $"Unexpected item status {s}."));
            var matched = results.Where(r => r!["status"]!.GetValue<string>() == "match").ToList();
            Assert.NotEmpty(matched);
            if (rounds == 1)
            {
                // A full batch completes several of the large items and defers the rest.
                Assert.InRange(matched.Count, 2, 4);
                Assert.Contains("retry", statuses);
            }
            foreach (var result in matched)
            {
                var id = result!["id"]!.GetValue<int>();
                var document = result["match"]!["document"]!;
                Assert.Equal(People, document["people"]!.AsArray().Count);
                Assert.Equal(videos[id], document["video"]!["id"]!.GetValue<string>());
                Assert.Equal(hashes[id], document["versions"]![0]!["hashes"]!["oshash"]!.GetValue<string>());
                completed.Add(id, result["match"]!);
            }
            outstanding = [.. results.Where(r => r!["status"]!.GetValue<string>() == "retry").Select(r => r!["id"]!.GetValue<int>())];
        }
        Assert.Equal(Videos, completed.Count);
        Assert.InRange(rounds, Videos / 4, Videos / 2);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(single), completed[0]));

        // M4-07, the 2 MiB page limit: catalog and search pages hold only complete records, so a page of these videos
        // ends after one record with a cursor, and the cursor continues with the next video.
        foreach (var operation in new[] { "catalog", "search" })
        {
            string? cursor = null;
            var seen = new List<string>();
            for (var page = 0; page < 3; page++)
            {
                var request = new JsonObject { ["collection"] = "videos", ["limit"] = 10 };
                if (operation == "search")
                {
                    request["query"] = "Ensemble recording";
                }
                if (cursor is not null)
                {
                    request["cursor"] = cursor;
                }
                using var response = await api.PostAsJsonAsync($"v1/{operation}", request);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var bytes = await response.Content.ReadAsByteArrayAsync();
                Assert.True(bytes.Length <= 2 * 1024 * 1024, $"A {operation} page answered {bytes.Length} bytes.");
                var body = JsonNode.Parse(bytes)!;
                var items = body["items"]!.AsArray();
                Assert.Single(items);
                Assert.Equal(People, items[0]!["people"]!.AsArray().Count);
                seen.Add(items[0]!["video"]!["id"]!.GetValue<string>());
                cursor = body["nextCursor"]!.GetValue<string>();
            }
            Assert.Equal(3, seen.Distinct().Count());
            if (operation == "catalog")
            {
                Assert.Equal(videos.Take(3), seen);
            }
        }
    }
}
