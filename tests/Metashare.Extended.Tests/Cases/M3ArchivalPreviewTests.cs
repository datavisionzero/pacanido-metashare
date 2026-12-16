using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-09 and M3-10 through the web endpoints: the archival preview shows Moderators and Administrators the blocking
/// published links, the open submissions archival would close, the reserved hashes, and the retention deadline, while
/// Contributors see only whether and how many links block; the direct archive action still rechecks in its own
/// transaction; an <c>archived_reference</c> issue names its target and whether a reactivation can be requested; and a
/// video archived after losing its last version returns only with a new hash that is not blocked, reserved, or live.
/// </summary>
public sealed class M3ArchivalPreviewTests(PostgresFixture postgres)
{
    private static Task<HttpResponseMessage> TryPreviewAsync(MemberClient member, string recordId) =>
        member.SendAsync(HttpMethod.Get, $"/api/web/records/{recordId}/archival-preview");

    private static Task<JsonObject> PreviewAsync(MemberClient member, string recordId) =>
        member.GetAsync<JsonObject>($"/api/web/records/{recordId}/archival-preview");

    private static async Task<JsonObject> DraftPreviewAsync(MemberClient member, params object[] items)
    {
        var draft = await member.CreateDraftAsync(items);
        var preview = await member.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });
        // A reactivation draft claims its record like an edit, so the next attempt needs this draft gone.
        await member.DiscardDraftAsync(draft.Id);
        return preview;
    }

    private static JsonNode ArchivedReference(JsonObject preview) =>
        preview["errors"]!.AsArray().Single(e => e!["code"]!.GetValue<string>() == "archived_reference")!;

    [Fact]
    [Trait("Case", "M3-09")]
    public async Task The_archival_preview_shows_moderators_what_archival_would_do_and_contributors_only_whether_links_block()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Heron Pictures" }),
            M2Scenario.Create("a", "video", new { title = "Lantern bay", studioIds = new[] { "s" } }),
            M2Scenario.Create("b", "video", new { title = "Quiet harbour", studioIds = new[] { "s" } }),
            M2Scenario.Create("k", "video", new { title = "Old reel" }));
        await world.Admin.SetRetentionDaysAsync(30);

        // A studio linked by two published videos: Moderators see which ones, Contributors only that two links block.
        var full = await PreviewAsync(world.Admin, ids["s"]);
        Assert.Equal((ids["s"], "studio", "Heron Pictures", true, 2),
            (full["recordId"]!.GetValue<string>(), full["type"]!.GetValue<string>(), full["title"]!.GetValue<string>(), full["blocked"]!.GetValue<bool>(), full["blockingLinkCount"]!.GetValue<int>()));
        Assert.Equal(new[] { (ids["a"], "video", "Lantern bay"), (ids["b"], "video", "Quiet harbour") }.OrderBy(b => b.Item1, StringComparer.Ordinal),
            full["blockingRecords"]!.AsArray().Select(b => (b!["recordId"]!.GetValue<string>(), b["type"]!.GetValue<string>(), b["name"]!.GetValue<string>())));
        var limited = await PreviewAsync(world.Carla, ids["s"]);
        Assert.Equal((true, 2), (limited["blocked"]!.GetValue<bool>(), limited["blockingLinkCount"]!.GetValue<int>()));
        foreach (var field in new[] { "blockingRecords", "closingSubmissionCount", "closingSubmissions", "reservedHashes", "retentionDays", "retainUntil" })
        {
            Assert.False(limited.ContainsKey(field), field);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await TryPreviewAsync(world.Reader, ids["s"])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await TryPreviewAsync(world.Carla, "missing-record")).StatusCode);

        // A video: never blocked by links; it shows its reserved hashes and the open work archival would close.
        var kept = HashScenario.Hash(950);
        var keptVersion = await world.Carla.AddVersionAsync(ids["a"], kept, "Cinema cut");
        await world.Cleo.ConfirmAsync(ids["a"], keptVersion);
        var reserved = HashScenario.Hash(951);
        await world.Carla.AddVersionAsync(ids["k"], reserved);
        await world.Admin.ArchiveAsync(ids["k"]);
        var edit = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Lantern bay at dusk", studioIds = new[] { ids["s"] } }));
        var archival = await world.Cleo.RequestArchivalAsync(ids["a"]);
        var reassignment = await world.Cleo.RequestReassignmentAsync(reserved, ids["a"]);

        var video = await PreviewAsync(world.Admin, ids["a"]);
        Assert.Equal((false, 0), (video["blocked"]!.GetValue<bool>(), video["blockingLinkCount"]!.GetValue<int>()));
        Assert.Empty(video["blockingRecords"]!.AsArray());
        Assert.Equal(3, video["closingSubmissionCount"]!.GetValue<int>());
        // Submitted at the same instant of the test clock, so ordered by ID.
        Assert.Equal(new[] { (edit, "edit", "carla"), (archival, "archival_request", "cleo"), (reassignment, "reassignment_request", "cleo") }.OrderBy(s => s.Item1),
            video["closingSubmissions"]!.AsArray().Select(s => (s!["submissionId"]!.GetValue<Guid>(), s["kind"]!.GetValue<string>(), s["author"]!["username"]!.GetValue<string>())));
        var hash = Assert.Single(video["reservedHashes"]!.AsArray())!;
        Assert.Equal((keptVersion, kept, "Cinema cut", 1),
            (hash["versionId"]!.GetValue<string>(), hash["oshash"]!.GetValue<string>(), hash["label"]!.GetValue<string>(), hash["confirmations"]!.GetValue<int>()));
        Assert.Equal(30, video["retentionDays"]!.GetValue<int>());
        var deadline = video["retainUntil"]!.GetValue<DateTimeOffset>();
        Assert.Equal(share.Clock.GetUtcNow().AddDays(30), deadline);
        // A Contributor learns nothing about other members' pending work.
        var own = await PreviewAsync(world.Carla, ids["a"]);
        Assert.False(own.ContainsKey("closingSubmissions") || own.ContainsKey("reservedHashes"));

        // The preview changes nothing; archiving the video does what it showed.
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["a"]));
        var archived = await world.Admin.ArchiveAsync(ids["a"]);
        Assert.Equal(deadline, archived["retainUntil"]!.GetValue<DateTimeOffset>());
        foreach (var submission in new[] { edit, archival, reassignment })
        {
            Assert.NotEqual("pending", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM submissions WHERE id = '{submission}'"));
        }
        Assert.False(await HashScenario.ResolvesAsync(share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret), kept));

        // An archived record has no archival preview: Moderators are told it is archived, others that it is not found.
        Assert.Equal("record_already_archived", (await ArchiveScenario.ExpectAsync(TryPreviewAsync(world.Admin, ids["a"]), HttpStatusCode.Conflict)).Code);
        Assert.Equal(HttpStatusCode.NotFound, (await TryPreviewAsync(world.Carla, ids["a"])).StatusCode);

        // The studio now has one blocking link; unlimited retention has no deadline.
        await world.Admin.SetRetentionDaysAsync(0);
        var studio = await PreviewAsync(world.Admin, ids["s"]);
        Assert.Equal((1, 0), (studio["blockingLinkCount"]!.GetValue<int>(), studio["retentionDays"]!.GetValue<int>()));
        Assert.False(studio.ContainsKey("retainUntil"));
    }

    [Fact]
    [Trait("Case", "M3-09")]
    public async Task The_direct_archive_rechecks_links_published_after_the_preview()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var studio = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = "Wren Studio" })))["s"];
        var preview = await PreviewAsync(world.Admin, studio);
        Assert.False(preview["blocked"]!.GetValue<bool>());

        // A link published between the preview and the archival still blocks it.
        await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Wren song", studioIds = new[] { studio } }));
        Assert.Equal("record_referenced", (await ArchiveScenario.ExpectAsync(world.Admin.TryArchiveAsync(studio), HttpStatusCode.Conflict)).Code);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, studio));
        Assert.True((await PreviewAsync(world.Admin, studio))["blocked"]!.GetValue<bool>());
    }

    [Fact]
    [Trait("Case", "M3-10")]
    public async Task An_archived_reference_names_its_target_and_whether_a_reactivation_can_be_requested()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Osprey Works" }));
        await world.Admin.SetRetentionDaysAsync(30);
        await world.Admin.ArchiveAsync(ids["s"]);
        var link = M2Scenario.Create("n", "video", new { title = "Salt marsh", studioIds = new[] { ids["s"] } });

        // The issue names the archived studio and offers a reactivation.
        var issue = ArchivedReference(await DraftPreviewAsync(world.Cleo, link));
        Assert.Equal(("n", "studioIds[0]"), (issue["ref"]!.GetValue<string>(), issue["field"]!.GetValue<string>()));
        var target = issue["target"]!;
        Assert.Equal((ids["s"], "studio", "Osprey Works", true),
            (target["recordId"]!.GetValue<string>(), target["type"]!.GetValue<string>(), target["name"]!.GetValue<string>(), target["reactivationAvailable"]!.GetValue<bool>()));
        Assert.Null(target["reactivationUnavailable"]);

        // While another member's submission reactivates the studio, no second reactivation can be requested.
        var revision = (await world.Carla.GetAsync<JsonObject>($"/api/web/archived-records/{ids["s"]}"))["revision"]!.GetValue<int>();
        var reactivation = await world.Carla.SubmitForReviewAsync(ArchiveScenario.Reactivate(ids["s"], "studio", revision));
        var blocked = ArchivedReference(await DraftPreviewAsync(world.Cleo, link))["target"]!;
        Assert.Equal((false, "reactivation_open"), (blocked["reactivationAvailable"]!.GetValue<bool>(), blocked["reactivationUnavailable"]!.GetValue<string>()));
        await world.Carla.WithdrawAsync(reactivation);

        // A preview passed, then the studio was archived: the submission fails with the target in the error details.
        var other = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("o", "studio", new { name = "Plover Films" })))["o"];
        var draft = await world.Cleo.CreateDraftAsync(M2Scenario.Create("m", "video", new { title = "Mudflat dawn", studioIds = new[] { other } }));
        var clean = await world.Cleo.PreviewAsync(draft);
        Assert.Empty(clean.Errors);
        await world.Admin.ArchiveAsync(other);
        var failed = await ArchiveScenario.ExpectAsync(world.Cleo.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version, previewToken = clean.PreviewToken }), HttpStatusCode.UnprocessableEntity);
        Assert.Contains(failed.Fields!, f => f.Code == "archived_reference");
        var detail = Assert.Single(failed.Details!["archivedReferences"].EnumerateArray());
        Assert.Equal(("m", "studioIds[0]", other, "Plover Films"), (detail.GetProperty("ref").GetString(), detail.GetProperty("field").GetString(),
            detail.GetProperty("target").GetProperty("recordId").GetString(), detail.GetProperty("target").GetProperty("name").GetString()));

        // A pending submission whose linked record is archived is flagged with the same target.
        var third = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("t", "studio", new { name = "Curlew House" })))["t"];
        var pending = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("p", "video", new { title = "Reed beds", studioIds = new[] { third } }));
        await world.Admin.ArchiveAsync(third);
        var flagged = (await world.Cleo.OwnAsync(pending))["issues"]!["issues"]!.AsArray().Single(i => i!["code"]!.GetValue<string>() == "archived_reference")!;
        Assert.Equal((third, "Curlew House", true), (flagged["target"]!["recordId"]!.GetValue<string>(), flagged["target"]!["name"]!.GetValue<string>(),
            flagged["target"]!["reactivationAvailable"]!.GetValue<bool>()));

        // Once the retention deadline passed, the archived studio can no longer be reactivated.
        await share.AdvanceAsync(TimeSpan.FromDays(31), world.Admin, world.Carla, world.Cleo);
        var expired = ArchivedReference(await DraftPreviewAsync(world.Cleo, link))["target"]!;
        Assert.Equal((false, "archive_expired"), (expired["reactivationAvailable"]!.GetValue<bool>(), expired["reactivationUnavailable"]!.GetValue<string>()));
    }

    [Fact]
    [Trait("Case", "M3-10")]
    public async Task A_video_archived_after_losing_its_last_version_returns_only_with_a_hash_that_is_not_blocked_reserved_or_live()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Kite festival" }),
            M2Scenario.Create("l", "video", new { title = "Live elsewhere" }),
            M2Scenario.Create("r", "video", new { title = "Reserved elsewhere" }),
            M2Scenario.Create("b", "video", new { title = "Blocked elsewhere" }));
        var (live, reservedHash, blockedHash) = (HashScenario.Hash(970), HashScenario.Hash(971), HashScenario.Hash(972));
        await world.Carla.AddVersionAsync(ids["l"], live);
        await world.Carla.AddVersionAsync(ids["r"], reservedHash);
        await world.Admin.ArchiveAsync(ids["r"]);
        var blockedVersion = await world.Carla.AddVersionAsync(ids["b"], blockedHash);
        await world.Cleo.ReportAsync(ids["b"], blockedVersion, "A known collision.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, blockedHash), new { decision = "block", reason = "Known collision of two films.", expectArchival = true });

        var lost = await world.Carla.AddVersionAsync(ids["v"], HashScenario.Hash(973));
        await world.Admin.RemoveVersionDirectlyAsync(ids["v"], lost, expectArchival: true);
        var revision = (await world.Carla.GetAsync<JsonObject>($"/api/web/archived-records/{ids["v"]}"))["revision"]!.GetValue<int>();

        // Without a hash: the refusal explains what is needed, for a request and for a direct reactivation alike.
        const string Required = "This video was archived after losing its last valid file version. Add a file version with a new valid OSHash to reactivate it.";
        var bare = (await DraftPreviewAsync(world.Carla, ArchiveScenario.Reactivate(ids["v"], "video", revision)))["errors"]!.AsArray()
            .Single(e => e!["code"]!.GetValue<string>() == "oshash_required")!;
        Assert.Equal(("versions", Required), (bare["field"]!.GetValue<string>(), bare["message"]!.GetValue<string>()));
        var direct = (await ArchiveScenario.ExpectAsync(world.Admin.TryReactivateAsync(ids["v"]), HttpStatusCode.UnprocessableEntity)).Fields!.Single(f => f.Code == "oshash_required");
        Assert.Equal(Required, direct.Message);

        // A hash live on another video, reserved for an archived one, or blocked is refused in both paths.
        foreach (var (hash, code) in new[] { (live, "hash_conflict"), (reservedHash, "hash_reserved"), (blockedHash, "hash_blocked") })
        {
            var versions = new[] { new { oshash = hash } };
            var errors = (await DraftPreviewAsync(world.Carla, ArchiveScenario.Reactivate(ids["v"], "video", revision, versions: versions)))["errors"]!.AsArray();
            Assert.Contains(errors, e => e!["code"]!.GetValue<string>() == code && e["field"]!.GetValue<string>() == "versions[0].oshash");
            // The direct action reports a hash refusal as a conflict with the same code, like any direct publication.
            Assert.Equal(code, (await ArchiveScenario.ExpectAsync(world.Admin.TryReactivateAsync(ids["v"], versions: versions), HttpStatusCode.Conflict)).Code);
            Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["v"]));
        }

        // Lifting the block does not bring the video back by itself; a reactivation with that hash then succeeds.
        var blockId = (await world.Admin.GetAsync<JsonObject>("/api/web/review/hash-blocks"))["items"]!.AsArray().Single()!["id"]!.GetValue<long>();
        await world.Admin.PostAsync<JsonObject>($"/api/web/review/hash-blocks/{blockId}/lift", new { reason = "The collision was resolved." });
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["v"]));
        await world.Admin.ReactivateAsync(ids["v"], versions: new[] { new { oshash = blockedHash } });
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["v"]));
        Assert.Equal([blockedHash], (await world.Reader.VisibleVersionsAsync(ids["v"]))!.Select(v => v.Oshash));
    }

    [Fact]
    [Trait("Case", "M3-10")]
    public async Task A_reactivation_must_meet_the_minimum_requirements_in_force_now()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Quay Pictures" }),
            M2Scenario.Create("v", "video", new { title = "Harbour Nights" }));
        await world.Admin.ArchiveAsync(ids["v"]);
        // The share starts to require a studio for videos after the video was archived without one.
        await world.Admin.SetRequirementsAsync(new JsonObject { ["video"] = new JsonArray("studioIds") });
        var revision = (await world.Carla.GetAsync<JsonObject>($"/api/web/archived-records/{ids["v"]}"))["revision"]!.GetValue<int>();

        // A reactivation request and a direct reactivation are both refused until the record meets the requirement.
        var missing = (await DraftPreviewAsync(world.Carla, ArchiveScenario.Reactivate(ids["v"], "video", revision)))["errors"]!.AsArray()
            .Single(e => e!["code"]!.GetValue<string>() == "requirement_missing")!;
        Assert.Equal((ids["v"], "studioIds"), (missing["ref"]!.GetValue<string>(), missing["field"]!.GetValue<string>()));
        var direct = await ArchiveScenario.ExpectAsync(world.Admin.TryReactivateAsync(ids["v"]), HttpStatusCode.UnprocessableEntity);
        Assert.Contains(direct.Fields!, f => f.Code == "requirement_missing" && f.Field.EndsWith("studioIds", StringComparison.Ordinal));
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["v"]));

        // With the studio added, the same reactivation publishes the record again.
        var complete = new { title = "Harbour Nights", studioIds = new[] { ids["s"] } };
        var errors = (await DraftPreviewAsync(world.Carla, ArchiveScenario.Reactivate(ids["v"], "video", revision, document: complete)))["errors"]!.AsArray();
        Assert.DoesNotContain(errors, e => e!["code"]!.GetValue<string>() == "requirement_missing");
        await world.Admin.ReactivateAsync(ids["v"], document: complete);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["v"]));
    }
}
