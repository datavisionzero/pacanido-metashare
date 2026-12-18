using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// A proposal in the record editor that carries another published video's OSHash is the same explicit claim as adding
/// the version on its own (vision: videos and file versions; decision record 0032). Previews and submissions, in the
/// web app and the Contribution API, flag the claim for reviewers and name the video that holds the hash, unless that
/// video is withheld. Repeating the preview updates the claim, a refused submission keeps nothing else (a draft stays),
/// and an API retry replays the conflict from its receipt without a second claim.
/// </summary>
public sealed class ProposalHashClaimTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-07")]
    [Trait("Case", "M4-02")]
    public async Task A_proposal_that_carries_another_videos_hash_flags_the_claim_and_names_the_holder()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var rosa = await share.AddMemberAsync(world.Admin, "contributor", "rosa");
        using var rosaKey = new ContributionClient(share, (await rosa.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Harbor at dusk" }),
            M2Scenario.Create("b", "video", new { title = "Harbor at dawn" }));
        var (a, b) = (ids["a"], ids["b"]);
        var hash = HashScenario.Hash(4300);
        var versionId = await world.Carla.AddVersionAsync(a, hash);
        var association = await HashScenario.LiveAssociationAsync(share, hash);

        // The web preview of a new video with the hash: the issue names the holder and the flagged claim.
        var draft = await world.Cleo.CreateDraftAsync(M2Scenario.Create("n", "video", new { title = "Harbor at noon" }, versions: new[] { new { oshash = hash } }));
        var claim = HashClaimOf(await world.Cleo.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version }));
        Assert.Equal((a, versionId, "report_match"), (claim.Str("videoId"), claim.Str("versionId"), claim.Str("nextStep")));
        var cleoClaim = Guid.Parse(claim.Str("reportId"));
        Assert.Equal("claim|||open", await ReportRowAsync(share, cleoClaim));
        // Previewing again updates the same claim.
        claim = HashClaimOf(await world.Cleo.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version }));
        Assert.Equal(cleoClaim, Guid.Parse(claim.Str("reportId")));
        Assert.Equal(1L, await ClaimsOfAsync(share, "cleo"));

        // A web submission of an edit of video B whose hash went live on video A after the preview: refused at
        // submission, the claim names B as the video it was claimed for, and nothing else stays.
        var later = HashScenario.Hash(4301);
        var laterDraft = await rosa.CreateDraftAsync(new
        {
            @ref = b,
            type = "video",
            action = "edit",
            baseRevision = 1,
            document = new JsonObject { ["title"] = "Harbor at dawn, festival cut" },
            versions = new[] { new { oshash = later } },
        });
        var clean = await rosa.PreviewAsync(laterDraft);
        Assert.Empty(clean.Errors);
        var laterVersion = await world.Carla.AddVersionAsync(a, later);
        using (var refused = await rosa.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{laterDraft.Id}/submit",
            new { version = laterDraft.Version, previewToken = clean.PreviewToken }))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var error = (await refused.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("hash_conflict", error.Str("code"));
            Assert.Contains("reviewers were told about your claim", error.Str("message"), StringComparison.Ordinal);
            var details = error["details"]!;
            Assert.Equal((a, laterVersion, "report_match"), (details.Str("videoId"), details.Str("versionId"), details.Str("nextStep")));
            Assert.Equal(b, Assert.Single(details["refs"]!.AsArray())!.GetValue<string>());
            var listed = Assert.Single(details["claims"]!.AsArray())!;
            Assert.Equal((b, "versions[0].oshash", details.Str("reportId")), (listed.Str("ref"), listed.Str("field"), listed.Str("reportId")));
            Assert.Equal($"claim||{b}|open", await ReportRowAsync(share, Guid.Parse(details.Str("reportId"))));
        }
        Assert.Equal(HttpStatusCode.OK, (await rosa.SendAsync(HttpMethod.Get, $"/api/web/contributions/drafts/{laterDraft.Id}")).StatusCode);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            "SELECT count(*) FROM submissions s JOIN members m ON m.id = s.author_id WHERE m.username = 'rosa'"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM record_locks WHERE record_id = '{b}'"));
        Assert.Equal(association, await HashScenario.LiveAssociationAsync(share, hash));

        // Reviewers see each claim beside its match, with the video it was claimed for.
        var laterAssociation = await HashScenario.LiveAssociationAsync(share, later);
        var queue = (await mona.GetAsync<JsonObject>("/api/web/review/match-reports"))["items"]!.AsArray();
        foreach (var held in new[] { association, laterAssociation })
        {
            var item = Assert.Single(queue, i => i!["associationId"]!.GetValue<long>() == held)!;
            Assert.Equal((0, 1), (item["openReports"]!.GetValue<int>(), item["openClaims"]!.GetValue<int>()));
        }
        var flagged = Assert.Single((await mona.ReportedMatchAsync(laterAssociation))["reports"]!.AsArray())!;
        Assert.Equal(("claim", "rosa", b), (flagged.Str("kind"), flagged["reporter"]!.Str("username"), flagged["suggestedVideo"]!.Str("id")));

        // The Contribution API: validation names the match without a claim, and a refused submission flags the claim and
        // keeps it with its receipt. A retry with the same operation ID replays the conflict and adds nothing.
        var proposal = ApiItems.Proposal(WithVersion(ApiItems.Edit(b, "video", 1, new { title = "Harbor at dawn, festival cut" }), hash));
        var claimsBefore = await ClaimsOfAsync(share, "rosa");
        var validated = (await rosaKey.PostAsync("proposals/validate", proposal, operationKey: null)).Expect(HttpStatusCode.OK).Json;
        var conflict = Assert.Single(validated["errors"]!.AsArray(), e => e!.Str("code") == "hash_conflict")!;
        Assert.Null(conflict["claim"]);
        Assert.Equal((a, versionId, "report_match"), (conflict["match"]!.Str("videoId"), conflict["match"]!.Str("versionId"), conflict["match"]!.Str("nextStep")));
        Assert.Equal(claimsBefore, await ClaimsOfAsync(share, "rosa"));
        var operation = ContributionClient.NewOperationKey();
        var first = (await rosaKey.PostAsync("proposals", proposal, operation)).Expect(HttpStatusCode.Conflict, "hash_conflict");
        var rosaClaim = first.Json["details"]!.Str("reportId");
        Assert.Equal(claimsBefore + 1, await ClaimsOfAsync(share, "rosa"));
        Assert.Equal((a, versionId), (first.Json["details"]!.Str("videoId"), first.Json["details"]!.Str("versionId")));
        var retried = (await rosaKey.PostAsync("proposals", proposal, operation)).Expect(HttpStatusCode.Conflict, "hash_conflict");
        // A conflict answered from the receipt path links the served guide like every other error.
        Assert.Equal("https://share.test/api-docs/contribution-v1.md#error-codes", first.Json.Str("documentation"));
        Assert.Equal(first.Json.Str("documentation"), retried.Json.Str("documentation"));
        Assert.Equal("true", retried.Header("Idempotency-Replayed"));
        Assert.Equal(first.Text, retried.Text);
        Assert.Equal(2L, await ClaimsOfAsync(share, "rosa"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM api_operation_receipts WHERE result::text LIKE '%{hash}%'"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            "SELECT count(*) FROM submissions s JOIN members m ON m.id = s.author_id WHERE m.username = 'rosa'"));

        // A holder withheld after a content report is not named; the claim is still flagged.
        var subject = (await world.Reader.ReportFieldAsync(a, "title", "This title is a slur.")).Str("subjectKey");
        await mona.DecideAsync(subject, "hide", "Breaks the share rules.");
        claim = HashClaimOf(await world.Cleo.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version }));
        Assert.Equal(cleoClaim, Guid.Parse(claim.Str("reportId")));
        Assert.Null(claim["videoId"]);
        Assert.Null(claim["versionId"]);
        Assert.Null(claim["nextStep"]);
    }

    private static JsonObject HashClaimOf(JsonObject preview)
    {
        var issue = Assert.Single(preview["errors"]!.AsArray(), e => e!.Str("code") == "hash_conflict")!;
        Assert.Contains("reviewers were told about your claim", issue.Str("message"), StringComparison.Ordinal);
        return issue["claim"]!.AsObject();
    }

    private static JsonObject WithVersion(JsonObject item, string hash)
    {
        item["versions"] = new JsonArray(new JsonObject { ["oshash"] = hash });
        return item;
    }

    private static Task<long> ClaimsOfAsync(TestShare share, string username) =>
        DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM hash_reports r JOIN members m ON m.id = r.reporter_id WHERE m.username = '{username}'");

    private static async Task<string> ReportRowAsync(TestShare share, Guid id) =>
        (await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT kind || '|' || coalesce(explanation, '') || '|' || coalesce(suggested_video_id, '') || '|' || status FROM hash_reports WHERE id = '{id}'"))!;
}
