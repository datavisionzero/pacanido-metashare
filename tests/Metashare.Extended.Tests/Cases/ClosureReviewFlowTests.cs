using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The review and contribution flow closed after the vision reconciliation: reviewers compare revisions in the web app
/// and authors read them through the Contribution API; targeted comments name a field, image, or relationship; reviews
/// carry requirement warnings and optional improvements and the Incomplete records view names what is missing; closed
/// work on an archived record is reused as a reactivation request; flagged duplicates never publish directly; the queue
/// pages through every pending submission in PostgreSQL and filters both ways; and the author of a lock is sent to
/// their own submission.
/// </summary>
public sealed class ClosureReviewFlowTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-13")]
    public async Task Reviewers_compare_revisions_and_authors_read_each_revision_through_the_contribution_api()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Ferry crossing" })))["v"];
        object[] Revision(string title, string studio, string? person = null) => person is null
            ? [M2Scenario.Edit(video, "video", 1, new { title, studioIds = new[] { "s" } }), M2Scenario.Create("s", "studio", new { name = studio })]
            : [M2Scenario.Edit(video, "video", 1, new { title, studioIds = new[] { "s" } }), M2Scenario.Create("s", "studio", new { name = studio }),
                M2Scenario.Create("p", "person", new { name = person })];

        var id = await world.Carla.SubmitForReviewAsync(Revision("Ferry crossing (1961)", "Harbour Pictures", "Signe Varga"));
        // Only one revision so far: nothing to compare.
        Assert.Equal("invalid_value", (await maya.FailAsync(HttpMethod.Get, $"/api/web/review/submissions/{id}/revisions/compare", null, HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        await maya.RequestChangesAsync(id, 1, "Use the studio's registered name and drop the extra person.");
        await world.Carla.ReviseAsync(id, 1, Revision("Ferry crossing (1961)", "Harbor Pictures Ltd."));

        // The reviewer sees what changed since revision 1, not only revision 2 against the published record.
        var compared = await maya.JsonAsync($"/api/web/review/submissions/{id}/revisions/compare");
        Assert.Equal((1, 2), (compared["from"]!.GetValue<int>(), compared["to"]!.GetValue<int>()));
        var records = compared["records"]!.AsArray().ToDictionary(r => r!["ref"]!.GetValue<string>(), r => r!.AsObject());
        Assert.Equal("unchanged", records[video]["status"]!.GetValue<string>());
        Assert.Equal("removed", records["p"]["status"]!.GetValue<string>());
        var studio = records["s"];
        Assert.Equal("changed", studio["status"]!.GetValue<string>());
        var name = Assert.Single(studio["changes"]!.AsArray())!;
        Assert.Equal(("name", "Harbour Pictures", "Harbor Pictures Ltd."),
            (name["field"]!.GetValue<string>(), name["before"]!.GetValue<string>(), name["after"]!.GetValue<string>()));
        // The review page lists both revisions; revision numbers out of range are refused.
        Assert.Equal([1, 2], (await maya.ReviewAsync(id))["revisions"]!.AsArray().Select(r => r!["revision"]!.GetValue<int>()));
        Assert.Equal("invalid_value", (await maya.FailAsync(HttpMethod.Get, $"/api/web/review/submissions/{id}/revisions/compare?from=2&to=2", null, HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        Assert.Equal("invalid_value", (await maya.FailAsync(HttpMethod.Get, $"/api/web/review/submissions/{id}/revisions/compare?to=3", null, HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        // Authors read their own revisions through their own routes, never the review route.
        await world.Carla.FailAsync(HttpMethod.Get, $"/api/web/review/submissions/{id}/revisions/compare", null, HttpStatusCode.Forbidden);

        // The Contribution API returns each revision in the client's shape with its changes since the previous one.
        using var client = new ContributionClient(share, (await world.Carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);
        var second = (await client.GetAsync($"submissions/{id}/revisions/2")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal((2, 1), (second["revision"]!.GetValue<int>(), second["comparedWith"]!.GetValue<int>()));
        Assert.Equal(new[] { "s", video }.Order(StringComparer.Ordinal), second["items"]!.AsArray().Select(i => i!["ref"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Contains(second["changes"]!.AsArray(), c => c!["ref"]!.GetValue<string>() == "p" && c["status"]!.GetValue<string>() == "removed");
        var first = (await client.GetAsync($"submissions/{id}/revisions/1")).Expect(HttpStatusCode.OK).Json;
        Assert.Null(first["comparedWith"]?.GetValue<int>());
        Assert.Equal(3, first["items"]!.AsArray().Count);
        (await client.GetAsync($"submissions/{id}/revisions/3")).Expect(HttpStatusCode.NotFound, "revision_not_found");
        // Another member's submission does not exist for them.
        using var other = new ContributionClient(share, (await world.Cleo.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);
        (await other.GetAsync($"submissions/{id}/revisions/2")).Expect(HttpStatusCode.NotFound, "submission_not_found");

        // A third revision: the reviewer compares any earlier revision with any later one, not only the last two.
        await maya.RequestChangesAsync(id, 2, "The release year is 1962, and keep the person after all.");
        await world.Carla.ReviseAsync(id, 2, Revision("Ferry crossing (1962)", "Harbor Pictures Ltd.", "Signe Varga"));
        async Task<Dictionary<string, string>> StatusesAsync(string query, int from, int to)
        {
            var view = await maya.JsonAsync($"/api/web/review/submissions/{id}/revisions/compare{query}");
            Assert.Equal((from, to), (view["from"]!.GetValue<int>(), view["to"]!.GetValue<int>()));
            return view["records"]!.AsArray().ToDictionary(r => r!["ref"]!.GetValue<string>(), r => r!["status"]!.GetValue<string>());
        }
        Assert.Equal(new Dictionary<string, string> { [video] = "changed", ["s"] = "changed", ["p"] = "unchanged" }, await StatusesAsync("?from=1&to=3", 1, 3));
        Assert.Equal(new Dictionary<string, string> { [video] = "changed", ["s"] = "unchanged", ["p"] = "added" }, await StatusesAsync("?from=2", 2, 3));
        Assert.Equal(new Dictionary<string, string> { [video] = "unchanged", ["s"] = "changed", ["p"] = "removed" }, await StatusesAsync("?to=2", 1, 2));
        var title = (await maya.JsonAsync($"/api/web/review/submissions/{id}/revisions/compare?from=1&to=3"))["records"]!.AsArray()
            .Single(r => r!["ref"]!.GetValue<string>() == video)!["changes"]!.AsArray().Single(c => c!["field"]!.GetValue<string>() == "title")!;
        Assert.Equal(("Ferry crossing (1961)", "Ferry crossing (1962)"), (title["before"]!.GetValue<string>(), title["after"]!.GetValue<string>()));
        Assert.Equal("from", (await maya.FailAsync(HttpMethod.Get, $"/api/web/review/submissions/{id}/revisions/compare?from=3&to=2", null, HttpStatusCode.UnprocessableEntity)).Fields![0].Field);
        Assert.Equal(3, (await client.GetAsync($"submissions/{id}/revisions/3")).Expect(HttpStatusCode.OK).Json["comparedWith"]!.GetValue<int>() + 1);
    }

    [Fact]
    [Trait("Case", "M5-07")]
    public async Task Targeted_comments_name_a_field_an_image_or_a_relationship_of_a_record()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Ferry crossing" }),
            M2Scenario.Create("t", "studio", new { name = "North Pier" }));
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["v"], "video", 1, new { title = "Ferry crossing", studioIds = new[] { ids["t"] } }));

        // A relationship and one linked record of it, a field, and the file versions of the proposal.
        await maya.CommentAsync(id, "Is North Pier the producer?", asReviewer: true, target: new { @ref = ids["v"], field = "studioIds", item = ids["t"] });
        await maya.CommentAsync(id, "Add the year?", asReviewer: true, target: new { @ref = ids["v"], field = "title" });
        await maya.CommentAsync(id, "A file version would help.", asReviewer: true, target: new { @ref = ids["v"], field = "versions" });
        var comments = (await world.Carla.JsonAsync($"/api/web/contributions/submissions/{id}/comments"))["items"]!.AsArray();
        Assert.Contains(comments, c => c!["target"]?["item"]?.GetValue<string>() == ids["t"] && c["target"]!["field"]!.GetValue<string>() == "studioIds");

        // Unknown fields and an item without its field are refused before anything is stored.
        var unknown = await maya.FailPostAsync($"/api/web/review/submissions/{id}/comments", new { body = "?", target = new { @ref = ids["v"], field = "birthDate" } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(("target.field", "unknown_field"), (unknown.Fields![0].Field, unknown.Fields[0].Code));
        var noField = await maya.FailPostAsync($"/api/web/review/submissions/{id}/comments", new { body = "?", target = new { @ref = ids["v"], item = ids["t"] } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(("target.field", "required"), (noField.Fields![0].Field, noField.Fields[0].Code));
        Assert.Equal(3, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submission_comments WHERE submission_id = '{id}'"));
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public async Task Reviews_show_requirement_warnings_and_optional_improvements_and_incomplete_rows_name_what_is_missing()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("old", "video", new { title = "Iron Bridge" }),
            M2Scenario.Create("s", "studio", new { name = "North Pier" }),
            M2Scenario.Create("done", "video", new { title = "Salt Marsh", studioIds = new[] { "s" }, publishedOn = "2021-04-01" }));
        await world.Admin.SetRequirementsAsync(new JsonObject { ["video"] = new JsonArray("studioIds", "publishedOn"), ["person"] = new JsonArray("birthDate") });

        // A title fix on an older video without a studio: allowed, with a requirement warning and optional improvements.
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["old"], "video", 1, new { title = "Iron Bridge (1958)" }));
        var review = await maya.ReviewAsync(id);
        Assert.Equal(["publishedOn", "studioIds"], review["warnings"]!.AsArray()
            .Where(w => w!["code"]!.GetValue<string>() == "requirement_missing" && w["ref"]!.GetValue<string>() == ids["old"])
            .Select(w => w!["field"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        var improvements = review["improvements"]!.AsArray();
        Assert.Contains(improvements, i => i!["code"]!.GetValue<string>() == "improvement_first_oshash" && i["ref"]!.GetValue<string>() == ids["old"]);
        // The same split reaches the author's preview.
        var preview = await world.Cleo.PostJsonAsync($"/api/web/contributions/drafts/{(await world.Cleo.CreateDraftAsync(M2Scenario.Edit(ids["done"], "video", 1, new { title = "Salt Marsh (2021)", studioIds = new[] { ids["s"] }, publishedOn = "2021-04-01" }))).Id}/preview", new { version = 1 });
        Assert.DoesNotContain(preview["warnings"]!.AsArray(), w => w!["code"]!.GetValue<string>() == "requirement_missing");
        Assert.Equal(["improvement_first_oshash"], preview["improvements"]!.AsArray().Select(i => i!["code"]!.GetValue<string>()));

        // The Incomplete records view names the missing requirements of each row, for every record type.
        var videos = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/videos?incomplete=true");
        var row = Assert.Single(videos.Items);
        Assert.Equal(ids["old"], row["id"]!.GetValue<string>());
        Assert.Equal(["publishedOn", "studioIds"], row["missing"]!.AsArray().Select(m => m!.GetValue<string>()).Order(StringComparer.Ordinal));
        await world.Admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Signe Varga", birthDate = "1950-01-01" }));
        await world.Admin.SetRequirementsAsync(new JsonObject { ["person"] = new JsonArray("description") });
        var people = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/people?incomplete=true");
        Assert.Equal(["description"], Assert.Single(people.Items)["missing"]!.AsArray().Select(m => m!.GetValue<string>()));
        // Other lists carry no such column.
        Assert.All((await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/videos")).Items, i => Assert.Null(i["missing"]));
    }

    [Fact]
    [Trait("Case", "M3-10")]
    public async Task Closed_work_on_an_archived_record_is_reused_as_a_reactivation_request_and_reactivation_drafts_claim_their_record()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var studio = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = "North Pier" })))["s"];
        var edit = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(studio, "studio", 1, new { name = "North Pier", description = "Harbour studio founded in 1948." }));

        // Archiving the studio closes the edit; the copy becomes a reactivation request with the same changes.
        await world.Admin.ArchiveAsync(studio);
        Assert.Equal("closed", (await world.Carla.OwnAsync(edit))["status"]!.GetValue<string>());
        var copy = await M2Scenario.ReadCreatedAsync<DraftDto>(await world.Carla.SendAsync(HttpMethod.Post, $"/api/web/contributions/submissions/{edit}/copy", new { }));
        var item = Assert.Single(copy.Items);
        Assert.Equal(("reactivate", studio), (item.Action, item.Ref));
        var preview = await world.Carla.PreviewAsync(copy);
        Assert.Empty(preview.Errors);
        var reactivation = preview.Records.Single();
        Assert.Contains(reactivation.Changes, c => c.Field == "description");

        // The one-draft-per-record rule covers the reactivation draft.
        var second = await world.Carla.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { ArchiveScenario.Reactivate(studio, "studio", 1) } }, HttpStatusCode.Conflict);
        Assert.Equal("draft_exists", second.Code);
        Assert.Equal(1, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM draft_records WHERE record_id = '{studio}'"));

        var submitted = await world.Carla.PreviewAndSubmitAsync(copy);
        Assert.Equal("submitted", submitted.Outcome);
        Assert.Equal(["reactivate"], (await world.Admin.ReviewAsync(submitted.SubmissionId!.Value))["records"]!.AsArray().Select(r => r!["action"]!.GetValue<string>()));
    }

    [Fact]
    [Trait("Case", "M2-12")]
    public async Task An_explained_potential_duplicate_never_publishes_directly_for_a_trusted_contributor()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        await world.Admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Mara Lind" }));
        const string explanation = "A different person: a set designer born in 1972.";

        // Without a flag the Trusted Contributor still publishes directly.
        await tara.PublishDirectlyAsync(M2Scenario.Create("new-1", "person", new { name = "Signe Varga" }));

        // An explained duplicate waits for a Moderator or Administrator, with the reason in the queue.
        var draft = await tara.CreateDraftAsync(M2Scenario.Create("new-1", "person", new { name = "Mara Lind" }, explanation: explanation));
        var preview = await tara.PostJsonAsync($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });
        Assert.Equal(("submit_for_review", "manual_decision", "potential_duplicates"),
            (preview["outcome"]!.GetValue<string>(), preview["review"]!["route"]!.GetValue<string>(), preview["review"]!["reason"]!.GetValue<string>()));
        var result = await tara.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", result.Outcome);
        Assert.Equal(2, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE type = 'person' AND state = 'published'"));
        var queued = Assert.Single((await world.Admin.QueueAsync())["items"]!.AsArray())!;
        Assert.Equal((result.SubmissionId!.Value, "potential_duplicates"), (queued["id"]!.GetValue<Guid>(), queued["reviewReason"]!.GetValue<string>()));

        // A Moderator or Administrator who carries out the change makes the manual decision: it publishes directly.
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new-1", "person", new { name = "Signe Varga" }, explanation: explanation));
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["new-1"]));
    }

    [Fact]
    [Trait("Case", "M5-07")]
    public async Task The_queue_pages_through_every_pending_submission_and_its_flags_filter_both_ways()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Mara Lind" }));
        var plain = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("n", "person", new { name = "Signe Varga" }));
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var duplicate = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("d", "person", new { name = "Mara Lind" }, explanation: "Another person."));
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var resubmitted = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("r", "genre", new { name = "Documentary" }));
        await maya.RequestChangesAsync(resubmitted, 1);
        await world.Carla.ReviseAsync(resubmitted, 1, M2Scenario.Create("r", "genre", new { name = "Documentaries" }));

        async Task<Guid[]> Ids(MemberClient reviewer, string query) =>
            [.. (await reviewer.QueueAsync(query))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).Order()];
        Assert.Equal(new[] { duplicate }, await Ids(maya, "?potentialDuplicates=true"));
        Assert.Equal(new[] { plain, resubmitted }.Order(), await Ids(maya, "?potentialDuplicates=false"));
        Assert.Equal(new[] { resubmitted }, await Ids(maya, "?resubmission=true"));
        Assert.Equal(new[] { plain, duplicate }.Order(), await Ids(maya, "?resubmission=false"));
        Assert.Equal(new[] { resubmitted }, await Ids(maya, "?returnedToMe=true"));
        Assert.Empty(await Ids(world.Admin, "?returnedToMe=true"));
        Assert.Equal(new[] { duplicate }, await Ids(maya, "?recordType=person&contributor=CLEO"));

        // Pages are cut in PostgreSQL; the total counts every match.
        var page = await maya.QueueAsync("?sort=submitted_asc&pageSize=2&page=2");
        Assert.Equal((3, 2, 2), (page["total"]!.GetValue<int>(), page["page"]!.GetValue<int>(), page["pageSize"]!.GetValue<int>()));
        Assert.Equal([resubmitted], page["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()));
        Assert.Equal("invalid_value", (await maya.FailAsync(HttpMethod.Get, "/api/web/review/submissions?pageSize=101", null, HttpStatusCode.UnprocessableEntity)).Fields![0].Code);

        // More than the old cap of 2,000 oldest submissions: the newest still appears, and the warning counts all.
        await M2Scenario.ExecuteAsync(share.Database, $"""
            INSERT INTO submissions
            SELECT (jsonb_populate_record(s, jsonb_build_object('id', gen_random_uuid(), 'submitted_at', s.submitted_at - make_interval(mins => g)))).*
            FROM submissions s, generate_series(1, 2001) g WHERE s.id = '{plain}';
            INSERT INTO submission_revisions
            SELECT (jsonb_populate_record(r, jsonb_build_object('submission_id', n.id))).*
            FROM submission_revisions r JOIN submissions n ON n.author_id = (SELECT author_id FROM submissions WHERE id = '{plain}')
            WHERE r.submission_id = '{plain}' AND n.id NOT IN ('{plain}', '{resubmitted}');
            """);
        var newest = await maya.QueueAsync("?sort=submitted_desc&pageSize=100");
        Assert.Equal(2004, newest["total"]!.GetValue<int>());
        Assert.Contains(newest["items"]!.AsArray(), i => i!["id"]!.GetValue<Guid>() == duplicate);
        var last = await maya.QueueAsync("?sort=submitted_asc&pageSize=100&page=21");
        Assert.Equal(4, last["items"]!.AsArray().Count);

        // With Maya demoted, only the Administrator reviews: the warning counts the Administrator's own work only when
        // nobody else can decide it, and every other pending submission when nobody can.
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE members SET role = 'contributor' WHERE id = '{maya.Id()}'");
        var warned = await world.Admin.QueueAsync("?pageSize=1");
        Assert.Empty(warned["warnings"]!.AsArray());
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE submissions SET author_id = '{world.Admin.Id()}' WHERE id IN (SELECT id FROM submissions WHERE status = 'pending' AND auto_approve_at IS NULL AND phase = 'awaiting_review' AND id <> '{duplicate}')");
        warned = await world.Admin.QueueAsync("?pageSize=1");
        Assert.Equal(2003, Assert.Single(warned["warnings"]!.AsArray())!["count"]!.GetValue<int>());
    }

    [Fact]
    [Trait("Case", "M2-10")]
    public async Task The_author_of_a_lock_is_pointed_to_their_own_submission()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Ferry crossing" })))["v"];
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(video, "video", 1, new { title = "Ferry crossing (1961)" }));

        var own = (await world.Carla.JsonAsync($"/api/web/records/{video}"))["lock"]!;
        Assert.Equal((true, id), (own["yours"]!.GetValue<bool>(), own["submissionId"]!.GetValue<Guid>()));
        var others = (await world.Cleo.JsonAsync($"/api/web/records/{video}"))["lock"]!;
        Assert.False(others["yours"]!.GetValue<bool>());
        Assert.Null(others["submissionId"]);
    }
}
