using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-04: Identify a video in the web app. The browser sends only the OSHash it calculated, in the body of
/// <c>POST /api/web/identify</c>. The answer names the published video and version or says <c>no_match</c>; an unknown
/// hash leaves no trace, and blocked, archived, and withheld matches miss like unknown ones.
/// </summary>
public sealed class M5IdentifyTests(PostgresFixture postgres)
{
    private const string Path = "/api/web/identify";
    private const string PrivatePath = "/home/rhea/Videos/private/holiday-2026.mp4";

    [Fact]
    [Trait("Case", "M5-04")]
    public async Task Every_member_identifies_a_published_match_and_an_unknown_hash_leaves_no_trace()
    {
        var logs = new LogCapture();
        using var exceptions = new ExceptionCapture();
        using var metrics = new MetricCapture();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = logs.Install });
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Signal study" }));
        var video = ids["v"];
        var known = HashScenario.Hash(500);
        var version = await world.Cleo.AddVersionAsync(video, known);
        var usageBefore = await DatabaseSnapshot.TakeAsync(share.Database, "SELECT coalesce(string_agg(t::text, ';' ORDER BY t::text), '') FROM api_usage_daily t");

        // Readers, Contributors, and Administrators identify the same match.
        foreach (var member in new[] { world.Reader, world.Cleo, world.Admin })
        {
            var match = await member.PostAsync<JsonObject>(Path, new { oshash = known });
            Assert.Equal("match", match["outcome"]!.GetValue<string>());
            Assert.Equal(video, match["videoId"]!.GetValue<string>());
            Assert.Equal(version, match["versionId"]!.GetValue<string>());
        }

        // An unknown hash is an explicit no_match with 200, so the page never mistakes a failure for a miss.
        var unknown = PacanidoFixture.NewUnknownOsHash();
        var miss = await world.Reader.PostAsync<JsonObject>(Path, new { oshash = unknown });
        Assert.Equal("{\"outcome\":\"no_match\"}", miss.ToJsonString());

        // Malformed bodies are refused with fixed texts that never repeat the value or a file path.
        var malformedHash = PacanidoFixture.NewUnknownOsHash();
        var responses = new List<string> { miss.ToJsonString() };
        foreach (var body in new[]
        {
            $"{{\"oshash\":\"{malformedHash.ToUpperInvariant()}\"}}",
            $"{{\"oshash\":\"{malformedHash}0\"}}",
            $"{{\"oshash\":\"{malformedHash}\",\"path\":\"{PrivatePath}\"}}",
            $"{{\"oshash\":[\"{malformedHash}\"]}}",
            $"{{\"hashes\":{{\"oshash\":\"{malformedHash}\"}}}}",
            $"{{\"oshash\":\"{malformedHash}\"",
            $"\"{malformedHash}\"",
        })
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await world.Reader.Http.PostAsync(Path, content, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            responses.Add(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        // Signed out: no answer at all.
        using (var anonymous = share.NewMember())
        {
            var refused = await anonymous.FailAsync(HttpMethod.Post, Path, new { oshash = unknown }, HttpStatusCode.Unauthorized);
            responses.Add(refused.Message);
        }

        // Web identification is not Metadata Source API usage: the API counters stay unchanged.
        Assert.Equal(usageBefore, await DatabaseSnapshot.TakeAsync(share.Database, "SELECT coalesce(string_agg(t::text, ';' ORDER BY t::text), '') FROM api_usage_daily t"));

        var surfaces = new Dictionary<string, string>
        {
            ["server log with exception traces"] = logs.Text,
            ["exceptions raised in the process"] = exceptions.Text,
            ["metrics"] = metrics.Text,
            ["caches"] = string.Join('\n', StateInspection.CacheKeys(share.Services)),
            ["responses"] = string.Join('\n', responses),
        };
        foreach (var (table, rows) in await StateInspection.DumpTablesAsync(share.Database))
        {
            surfaces[$"table {table}"] = rows;
        }
        foreach (var (surface, text) in surfaces)
        {
            foreach (var secret in new[] { unknown, malformedHash })
            {
                Assert.False(text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"An unknown lookup hash appeared in the {surface}.");
            }
            Assert.False(text.Contains("holiday-2026", StringComparison.Ordinal), $"A private path appeared in the {surface}.");
        }
        // The capture saw the requests, so the absence above is meaningful.
        Assert.Contains("/api/web/identify", logs.Text, StringComparison.Ordinal);
        Assert.Contains("hash_associations", logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M5-04")]
    public async Task Blocked_archived_and_withheld_matches_miss_like_unknown_hashes()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("b", "video", new { title = "Northern ferry" }),
            M2Scenario.Create("a", "video", new { title = "Copper kettle" }),
            M2Scenario.Create("w", "video", new { title = "Quiet pier" }));
        var (blockedVideo, archivedVideo, withheldVideo) = (ids["b"], ids["a"], ids["w"]);
        var blocked = HashScenario.Hash(510);
        var archived = HashScenario.Hash(511);
        var withheld = HashScenario.Hash(512);
        // A second version keeps the blocked video published, so only the block decides the miss.
        await world.Cleo.AddVersionAsync(blockedVideo, HashScenario.Hash(513));
        var blockedVersion = await world.Cleo.AddVersionAsync(blockedVideo, blocked);
        await world.Cleo.AddVersionAsync(archivedVideo, archived);
        await world.Cleo.AddVersionAsync(withheldVideo, withheld);
        foreach (var hash in new[] { blocked, archived, withheld })
        {
            Assert.Equal("match", (await world.Reader.PostAsync<JsonObject>(Path, new { oshash = hash }))["outcome"]!.GetValue<string>());
        }

        // A blocked hash, a hash reserved by an archived video, and a hash of a withheld video.
        await world.Reader.ReportAsync(blockedVideo, blockedVersion, "Two different films share this hash.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, blocked), new { decision = "block", reason = "Known collision.", expectArchival = false });
        await world.Admin.ArchiveAsync(archivedVideo, "Duplicate entry.");
        await world.Admin.DecideAsync((await world.Reader.ReportRecordAsync(withheldVideo, "This record is spam.")).Str("subjectKey"), "hide", "Breaks the share rules.");
        await world.Reader.FailAsync(HttpMethod.Get, $"/api/web/records/{withheldVideo}", null, HttpStatusCode.NotFound);

        foreach (var hash in new[] { blocked, archived, withheld })
        {
            Assert.Equal("{\"outcome\":\"no_match\"}", (await world.Reader.PostAsync<JsonObject>(Path, new { oshash = hash })).ToJsonString());
        }
    }
    [Fact]
    [Trait("Case", "M5-04")]
    public async Task The_author_list_and_home_tell_corrections_apart_from_waiting_for_review()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var id = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Harbor lights" }));
        static JsonObject Item(JsonObject list, Guid id) =>
            list["items"]!.AsArray().Select(i => i!.AsObject()).Single(i => i["id"]!.GetValue<Guid>() == id);

        Assert.Null(Item(await world.Cleo.GetAsync<JsonObject>("/api/web/contributions/submissions"), id)["changesRequestedReason"]);
        Assert.Equal(1, (await world.Cleo.GetAsync<HomeDto>("/api/web/home")).Tasks.OwnPending);
        await world.Admin.PostAsync<JsonObject>($"/api/web/review/submissions/{id}/request-changes", new { revision = 1, reason = "Please add the release date." });
        var item = Item(await world.Cleo.GetAsync<JsonObject>("/api/web/contributions/submissions"), id);
        Assert.Equal("awaiting_corrections", item["phase"]!.GetValue<string>());
        Assert.Equal("Please add the release date.", item["changesRequestedReason"]!.GetValue<string>());
        Assert.NotNull(item["correctionCloseAt"]);
        // Home lists it under requested corrections, so it no longer counts as awaiting review.
        Assert.Equal(0, (await world.Cleo.GetAsync<HomeDto>("/api/web/home")).Tasks.OwnPending);

        // Once the author resubmits, the reason leaves the list item; the submission page keeps the history.
        await world.Cleo.ReviseAsync(id, 1, M2Scenario.Create("v", "video", new { title = "Harbor lights", publishedOn = "2020-05-01" }));
        Assert.Null(Item(await world.Cleo.GetAsync<JsonObject>("/api/web/contributions/submissions"), id)["changesRequestedReason"]);
        Assert.Equal(1, (await world.Cleo.GetAsync<HomeDto>("/api/web/home")).Tasks.OwnPending);
    }
}
