using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// A claim of a hash that belongs to another video (vision: videos and file versions). The published match stays, the
/// member learns which video and version hold the hash and how to report it, and reviewers see the claim beside the
/// reports of that match. The same rule holds in the web app and the Contribution API, where a retry replays the
/// conflict without a second claim. One decision resolves reports and claims together.
/// </summary>
public sealed class HashConflictClaimTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-07")]
    [Trait("Case", "M4-02")]
    public async Task A_claim_of_another_videos_hash_keeps_the_match_names_it_and_reaches_the_reviewers_in_both_entry_points()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var rosa = await share.AddMemberAsync(world.Admin, "contributor", "rosa");
        using var rosaKey = new ContributionClient(share, (await rosa.CreateApiKeyAsync("Organizer", "read", "confirm", "contribute")).Secret);
        using var lookups = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Harbor at dusk" }),
            M2Scenario.Create("b", "video", new { title = "Harbor at dawn" }));
        var (a, b) = (ids["a"], ids["b"]);
        var hash = HashScenario.Hash(4200);
        var versionId = await world.Carla.AddVersionAsync(a, hash);
        var association = await HashScenario.LiveAssociationAsync(share, hash);

        // The web app: Cleo claims the hash for video B. Nothing is added, and the conflict names the match.
        var (status, _, error) = await world.Cleo.AddVersionAsync(b, new { oshash = hash });
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("hash_conflict", error!.Code);
        Assert.Contains("reviewers were told about your claim", error.Message, StringComparison.Ordinal);
        Assert.Equal((a, versionId, "report_match"),
            (error.Details!["videoId"].GetString(), error.Details["versionId"].GetString(), error.Details["nextStep"].GetString()));
        var claimId = error.Details["reportId"].GetGuid();
        Assert.Equal(association, await HashScenario.LiveAssociationAsync(share, hash));
        Assert.Empty((await world.Reader.VisibleVersionsAsync(b))!);
        Assert.True(await HashScenario.ResolvesAsync(lookups, hash));
        Assert.Equal($"claim||{b}|open", await ReportRowAsync(share, claimId));

        // Reviewers learn of it once and see the claim with the video it was claimed for.
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM notifications n JOIN members m ON m.id = n.member_id WHERE m.username = '{ShareScenario.AdministratorName}' AND n.kind = 'hash_report_received' AND n.subject_id = '{association}'"));
        var queue = await world.Admin.GetAsync<JsonObject>("/api/web/review/match-reports");
        var item = Assert.Single(queue["items"]!.AsArray(), i => i!["associationId"]!.GetValue<long>() == association)!;
        Assert.Equal((0, 1), (item["openReports"]!.GetValue<int>(), item["openClaims"]!.GetValue<int>()));
        var detail = await world.Admin.ReportedMatchAsync(association);
        var claim = Assert.Single(detail["reports"]!.AsArray())!;
        Assert.Equal(("claim", "cleo", b), (claim.Str("kind"), claim["reporter"]!.Str("username"), claim["suggestedVideo"]!.Str("id")));
        Assert.Null(claim["explanation"]);

        // Repeating the claim updates it; the member follows it among their own reports.
        (_, _, error) = await world.Cleo.AddVersionAsync(b, new { oshash = hash });
        Assert.Equal(claimId, error!.Details!["reportId"].GetGuid());
        var own = await world.Cleo.GetAsync<JsonObject>($"/api/web/match-reports/{claimId}");
        Assert.Equal(("claim", b, "Harbor at dusk"), (own.Str("kind"), own.Str("suggestedVideoId"), own.Str("videoTitle")));

        // Reporting the match with an explanation replaces the claim with a full report.
        Assert.Equal(HttpStatusCode.OK, (await world.Cleo.TryReportAsync(a, versionId, "This file is the dawn cut.", b)).StatusCode);
        Assert.Equal($"report|This file is the dawn cut.|{b}|open", await ReportRowAsync(share, claimId));

        // The Contribution API follows the same rule: a contract-valid conflict, committed with its receipt, and a
        // retry with the same operation ID replays it without a second claim.
        var operation = ContributionClient.NewOperationKey();
        var first = (await rosaKey.PostAsync($"videos/{b}/versions", new { oshash = hash }, operation)).Expect(HttpStatusCode.Conflict, "hash_conflict");
        var details = first.Json["details"]!;
        Assert.Equal((a, versionId, "report_match"), (details.Str("videoId"), details.Str("versionId"), details.Str("nextStep")));
        var apiClaim = Guid.Parse(details.Str("reportId"));
        var retried = (await rosaKey.PostAsync($"videos/{b}/versions", new { oshash = hash }, operation)).Expect(HttpStatusCode.Conflict, "hash_conflict");
        Assert.Equal("true", retried.Header("Idempotency-Replayed"));
        Assert.Equal(first.Text, retried.Text);
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM hash_reports r JOIN members m ON m.id = r.reporter_id WHERE m.username = 'rosa'"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM api_operation_receipts WHERE result::text LIKE '%{hash}%'"));
        var apiOwn = (await rosaKey.GetAsync($"match-reports/{apiClaim}")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(("claim", b, "open"), (apiOwn.Str("kind"), apiOwn.Str("suggestedVideoId"), apiOwn.Str("status")));
        Assert.Null(apiOwn["explanation"]);

        // One decision resolves the report and the claim; both members learn the outcome.
        detail = await world.Admin.ReportedMatchAsync(association);
        Assert.Equal((1, 1), (detail["openReports"]!.GetValue<int>(), detail["openClaims"]!.GetValue<int>()));
        var decided = await world.Admin.DecideAsync(association, new { decision = "reassign", reason = "The file is the dawn cut.", expectArchival = true, targetVideoId = b });
        Assert.Equal(2, decided["resolvedReports"]!.GetValue<int>());
        Assert.Equal("reassigned", await HashScenario.ReportStatusAsync(share, apiClaim));
        Assert.Equal("reassigned", (await rosaKey.GetAsync($"match-reports/{apiClaim}")).Expect(HttpStatusCode.OK).Json.Str("status"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM notifications n JOIN members m ON m.id = n.member_id WHERE m.username = 'rosa' AND n.kind = 'hash_report_decided'"));
        Assert.Single((await world.Reader.VisibleVersionsAsync(b))!);
    }

    [Fact]
    [Trait("Case", "M3-07")]
    public async Task A_claim_keeps_an_open_report_of_the_same_member_and_a_hash_on_this_video_is_no_claim()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Quarry lights" }),
            M2Scenario.Create("b", "video", new { title = "Quarry nights" }));
        var hash = HashScenario.Hash(4210);
        var versionId = await world.Carla.AddVersionAsync(ids["a"], hash);

        // A repeated addition to the same video is "exists" and flags nothing.
        var (status, result, _) = await world.Cleo.AddVersionAsync(ids["a"], new { oshash = hash });
        Assert.Equal((HttpStatusCode.OK, "exists"), (status, result!.Outcome));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_reports"));

        // An open report keeps its explanation when the same member later claims the hash elsewhere.
        var report = await world.Cleo.ReportAsync(ids["a"], versionId, "Wrong film.");
        var (_, _, error) = await world.Cleo.AddVersionAsync(ids["b"], new { oshash = hash });
        Assert.Equal(report, error!.Details!["reportId"].GetGuid());
        Assert.Equal($"report|Wrong film.|{ids["b"]}|open", await ReportRowAsync(share, report));
    }

    private static async Task<string> ReportRowAsync(TestShare share, Guid id) =>
        (await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT kind || '|' || coalesce(explanation, '') || '|' || coalesce(suggested_video_id, '') || '|' || status FROM hash_reports WHERE id = '{id}'"))!;
}
