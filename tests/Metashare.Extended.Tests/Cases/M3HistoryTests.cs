using System.Net;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.History;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-12 through the web endpoints: the history shows who changed a record and when, with deleted members as Deleted
/// User; the latest revision is kept regardless of age while older detail and completed feedback expire 30 days after
/// publication, also with competing workers and after downtime; Moderators and Administrators compare and restore
/// revisions through the regular proposal path; and restoration never touches file versions or hash evidence and is
/// blocked, with the obstacle named, by an archived link or restricted artwork.
/// </summary>
public sealed class M3HistoryTests(PostgresFixture postgres)
{
    private static string History(string id) => $"/api/web/records/{id}/history";

    private static async Task<JsonObject> PreviewRestoreAsync(MemberClient member, string id, int revision) =>
        await member.PostAsync<JsonObject>($"{History(id)}/{revision}/restore/preview", new { });

    private static async Task<HttpResponseMessage> TryRestoreAsync(MemberClient member, string id, int revision, JsonObject preview) =>
        await member.SendAsync(HttpMethod.Post, $"{History(id)}/{revision}/restore", new
        {
            currentRevision = preview["currentRevision"]!.GetValue<int>(),
            previewToken = preview["previewToken"]?.GetValue<string>(),
        });

    private static async Task<SubmitResultDto> RestoreAsync(MemberClient member, string id, int revision)
    {
        var preview = await PreviewRestoreAsync(member, id, revision);
        Assert.True(preview["obstacles"]!.AsArray().Count == 0, preview["obstacles"]!.ToJsonString());
        return await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await TryRestoreAsync(member, id, revision, preview));
    }

    private static JsonObject Entry(JsonObject history, int revision) =>
        history["entries"]!.AsArray().Single(e => e!["revision"]!.GetValue<int>() == revision)!.AsObject();

    private static Task<string> RevisionStateAsync(TestShare share, string id, int revision) =>
        DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT CASE WHEN document IS NULL THEN 'expired' ELSE 'detailed' END || '|' || coalesce(kind, '-') || '|' || (expired_at IS NOT NULL) FROM record_revisions WHERE record_id = '{id}' AND revision = {revision}")!;

    private static async Task<long> CountAsync(TestShare share, string sql) => await ReviewScenario.CountAsync(share, sql);

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task History_shows_who_and_when_keeps_the_latest_revision_and_expires_older_detail_and_feedback_after_30_days()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var start = share.Clock.GetUtcNow();
        var id = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Signal studdy", description = "First text" })))["a"];

        // A day later Carla's correction is approved with feedback; it becomes revision 2.
        share.Clock.Advance(TimeSpan.FromDays(1));
        var submissionId = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(id, "video", 1, new { title = "Signal study", description = "Second text" }));
        await world.Carla.CommentAsync(submissionId, "The spelling follows the opening credits.", asReviewer: false);
        await world.Admin.ApproveAsync(submissionId, 1, comment: "Thanks for the careful correction.");

        // Every catalog reader sees who changed the record and when; only reviewers open documents and comparisons.
        var history = await world.Reader.JsonAsync(History(id));
        Assert.Equal([2, 1], history["entries"]!.AsArray().Select(e => e!["revision"]!.GetValue<int>()));
        var latest = Entry(history, 2);
        Assert.Equal(("carla", "founder", "manual", true, true), (latest["author"]!["username"]!.GetValue<string>(), latest["reviewer"]!["username"]!.GetValue<string>(),
            latest["kind"]!.GetValue<string>(), latest["detailed"]!.GetValue<bool>(), latest["current"]!.GetValue<bool>()));
        Assert.Equal(("founder", "direct"), (Entry(history, 1)["author"]!["username"]!.GetValue<string>(), Entry(history, 1)["kind"]!.GetValue<string>()));
        await world.Reader.FailAsync(HttpMethod.Get, $"{History(id)}/1", null, HttpStatusCode.Forbidden);
        await world.Carla.FailAsync(HttpMethod.Get, $"{History(id)}/compare?from=1", null, HttpStatusCode.Forbidden);
        Assert.Equal("Signal studdy", (await world.Admin.JsonAsync($"{History(id)}/1"))["document"]!["title"]!.GetValue<string>());
        var comparison = await world.Admin.JsonAsync($"{History(id)}/compare?from=1");
        Assert.Equal((1, 2), (comparison["from"]!.GetValue<int>(), comparison["to"]!.GetValue<int>()));
        Assert.Equal(["description", "title"], comparison["changes"]!.AsArray().Select(c => c!["field"]!.GetValue<string>()).Order(StringComparer.Ordinal));

        // Carla deletes her account; after the grace period her revision shows Deleted User.
        await world.Carla.RequestDeletionAsync();
        share.Clock.Advance(TimeSpan.FromDays(15));
        await share.RunDueActionsAsync();
        Assert.Equal("Deleted User", Entry(await world.Reader.JsonAsync(History(id)), 2)["author"]!["username"]!.GetValue<string>());

        // Just before 30 days after its publication, revision 1 keeps its detail; the expiry timer is postponed.
        share.Clock.AdjustTime(start + TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
        await share.RunDueActionsAsync();
        Assert.Equal("detailed|direct|false", await RevisionStateAsync(share, id, 1));

        // The server is down for 12 days past the due time. Two workers then compete for the due actions.
        share.Clock.AdjustTime(start + TimeSpan.FromDays(42));
        await Task.WhenAll(share.RunDueActionsAsync(), share.RunDueActionsAsync(), share.RunDueActionsAsync());
        Assert.Equal("expired|-|true", await RevisionStateAsync(share, id, 1));
        Assert.Equal("detailed|manual|false", await RevisionStateAsync(share, id, 2));
        await world.Admin.SignInAsync("founder");
        var expired = Entry(await world.Admin.JsonAsync(History(id)), 1);
        Assert.Equal((false, null, "founder"), (expired["detailed"]!.GetValue<bool>(), expired["kind"], expired["author"]!["username"]!.GetValue<string>()));
        Assert.Equal("revision_expired", (await world.Admin.FailAsync(HttpMethod.Get, $"{History(id)}/1", null, HttpStatusCode.NotFound)).Code);
        Assert.Equal("revision_expired", (await world.Admin.FailAsync(HttpMethod.Get, $"{History(id)}/compare?from=1", null, HttpStatusCode.NotFound)).Code);
        Assert.Equal("revision_expired", (await world.Admin.FailAsync(HttpMethod.Post, $"{History(id)}/1/restore/preview", new { }, HttpStatusCode.NotFound)).Code);

        // The approved submission's detailed comparison and completed feedback are gone; its decision remains.
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM submission_comments WHERE submission_id = '{submissionId}'"));
        Assert.Equal(1L, await CountAsync(share, $"""
            SELECT count(*) FROM submissions WHERE id = '{submissionId}' AND status = 'approved' AND decided_by IS NOT NULL
              AND decision_comment IS NULL AND details_expired_at IS NOT NULL
            """));
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM submission_revisions WHERE submission_id = '{submissionId}' AND proposal::text LIKE '%Signal%'"));
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM scheduled_actions WHERE kind LIKE 'history.%' AND state = 'pending' AND due_at <= '{share.Clock.GetUtcNow():O}'"));

        // The latest revision is kept regardless of age.
        share.Clock.Advance(TimeSpan.FromDays(400));
        await share.RunDueActionsAsync();
        Assert.Equal("detailed|manual|false", await RevisionStateAsync(share, id, 2));
        await world.Admin.SignInAsync("founder");
        Assert.Equal("Signal study", (await world.Admin.JsonAsync($"{History(id)}/2"))["document"]!["title"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task Restoring_a_previous_title_after_a_version_was_added_publishes_a_new_revision_and_keeps_every_hash_record()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Harbor lights", description = "Original text" }),
            M2Scenario.Create("b", "video", new { title = "Night ferry" }));
        var id = ids["a"];

        // After revision 1, versions are added, confirmed, reported, and a hash is blocked; then the title changes.
        var (kept, reported) = (HashScenario.Hash(60), HashScenario.Hash(61));
        var keptVersion = await world.Carla.AddVersionAsync(id, kept);
        var reportedVersion = await world.Carla.AddVersionAsync(id, reported);
        await world.Cleo.ConfirmAsync(id, keptVersion);
        var reportId = await world.Cleo.ReportAsync(id, reportedVersion, "This file belongs to the ferry video.", ids["b"]);
        var reportStatus = await HashScenario.ReportStatusAsync(share, reportId);
        var collided = await world.Carla.AddVersionAsync(id, HashScenario.Hash(62));
        await world.Cleo.ReportAsync(id, collided, "Known collision.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(62)),
            new { decision = "block", reason = "Known collision of two films.", expectArchival = false });
        var visibleBefore = (await world.Reader.VisibleVersionsAsync(id))!.Count;
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(id, "video", 1, new { title = "Harbour lights (restored)", description = "Changed text" }));
        const string evidence = """
            SELECT (SELECT count(*) FROM hash_associations WHERE state = 'live') || '|' || (SELECT count(*) FROM hash_confirmations WHERE removed_at IS NULL)
              || '|' || (SELECT count(*) FROM hash_reports) || '|' || (SELECT count(*) FROM video_versions)
              || '|' || (SELECT count(*) FROM hash_blocks WHERE lifted_at IS NULL)
            """;
        var before = await DatabaseSnapshot.ScalarAsync<string>(share.Database, evidence);

        // The moderator restores revision 1: the preview names the regular review route, and the restoration publishes revision 3.
        var preview = await PreviewRestoreAsync(moderator, id, 1);
        Assert.Equal((2, "publish_directly"), (preview["currentRevision"]!.GetValue<int>(), preview["proposal"]!["review"]!["route"]!.GetValue<string>()));
        Assert.Empty(preview["obstacles"]!.AsArray());
        var restored = await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await TryRestoreAsync(moderator, id, 1, preview));
        Assert.Equal("published", restored.Outcome);
        var record = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{id}");
        Assert.Equal((3, "Harbor lights", "Original text"), (record.Revision, record.Document["title"]!.GetValue<string>(), record.Document["description"]!.GetValue<string>()));
        Assert.Equal(before, await DatabaseSnapshot.ScalarAsync<string>(share.Database, evidence));
        Assert.Equal(visibleBefore, record.Versions!.Count);
        Assert.EndsWith("|1", before, StringComparison.Ordinal);
        Assert.True(await HashScenario.ResolvesAsync(api, kept));
        Assert.Equal(reportStatus, await HashScenario.ReportStatusAsync(share, reportId));
        var entry = Entry(await world.Reader.JsonAsync(History(id)), 3);
        Assert.Equal(("mona", "direct"), (entry["author"]!["username"]!.GetValue<string>(), entry["kind"]!.GetValue<string>()));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);

        // The token is single-purpose: a stale restoration of the same preview is rejected.
        Assert.Equal("preview_outdated", (await MemberClient.ReadError(await TryRestoreAsync(moderator, id, 1, preview), HttpStatusCode.Conflict)).Code);
        // Contributors cannot restore, and the current revision is not restorable.
        await world.Carla.FailAsync(HttpMethod.Post, $"{History(id)}/1/restore/preview", new { }, HttpStatusCode.Forbidden);
        Assert.Equal(RestorationService.RevisionIsCurrent, (await moderator.FailAsync(HttpMethod.Post, $"{History(id)}/3/restore/preview", new { }, HttpStatusCode.Conflict)).Code);
    }

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task Restoration_follows_the_review_rules_when_direct_publication_is_off_and_respects_record_locks()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        var id = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "person", new { name = "Ada Byron" })))["a"];
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(id, "person", 1, new { name = "Ada Lovelace" }));
        await M2Scenario.SetSettingAsync(share, "contributions.direct_publication", "false");

        // The restoration waits for another reviewer like any catalog edit.
        var preview = await PreviewRestoreAsync(moderator, id, 1);
        Assert.Equal("submit_for_review", preview["proposal"]!["outcome"]!.GetValue<string>());
        var restored = await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await TryRestoreAsync(moderator, id, 1, preview));
        Assert.Equal("submitted", restored.Outcome);
        Assert.Equal("Ada Lovelace", (await world.Reader.RecordAsync(id))["name"]!.GetValue<string>());

        // The open restoration locks the record: a second restoration is refused until it is decided.
        var locked = await PreviewRestoreAsync(world.Admin, id, 1);
        Assert.Contains(locked["proposal"]!["errors"]!.AsArray(), e => e!["code"]!.GetValue<string>() == "record_locked");
        await world.Admin.ApproveAsync(restored.SubmissionId!.Value, 1);
        Assert.Equal("Ada Byron", (await world.Reader.RecordAsync(id))["name"]!.GetValue<string>());
        var entry = Entry(await world.Reader.JsonAsync(History(id)), 3);
        Assert.Equal(("mona", "founder"), (entry["author"]!["username"]!.GetValue<string>(), entry["reviewer"]!["username"]!.GetValue<string>()));
    }

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task An_archived_link_or_restricted_artwork_blocks_restoration_and_names_the_obstacle()
    {
        var restriction = new RestrictedArtwork();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services => services.AddSingleton<IRevisionRestorationCheck>(restriction),
        });
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Tidewater Films" }),
            M2Scenario.Create("v", "video", new { title = "Salt marsh", studioIds = new[] { "s" } }));
        var (studio, video) = (ids["s"], ids["v"]);
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", 1, new { title = "Salt marsh at dawn" }));

        // The studio is archived later; the current revision of the video no longer links it.
        await world.Admin.ArchiveAsync(studio, "Removed at the studio's request.");

        var preview = await PreviewRestoreAsync(world.Admin, video, 1);
        var obstacle = Assert.Single(preview["obstacles"]!.AsArray())!;
        Assert.Equal((RestorationService.ReferenceArchived, studio, "studioIds[0]"),
            (obstacle["code"]!.GetValue<string>(), obstacle["recordId"]!.GetValue<string>(), obstacle["field"]!.GetValue<string>()));
        Assert.Contains(studio, obstacle["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Null(preview["previewToken"]);
        var blocked = await MemberClient.ReadError(await TryRestoreAsync(world.Admin, video, 1, preview), HttpStatusCode.Conflict);
        Assert.Equal(RestorationService.Blocked, blocked.Code);
        Assert.Contains(studio, blocked.Details!["obstacles"].GetRawText(), StringComparison.Ordinal);

        // Restricted artwork of a revision blocks it too, also when the restriction appears between preview and confirmation.
        var person = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Ines Marlow" })))["p"];
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(person, "person", 1, new { name = "Ines Marlowe" }));
        var open = await PreviewRestoreAsync(world.Admin, person, 1);
        Assert.NotNull(open["previewToken"]);
        restriction.Restricted.Add((person, 1));
        var late = await MemberClient.ReadError(await TryRestoreAsync(world.Admin, person, 1, open), HttpStatusCode.Conflict);
        Assert.Equal(RestorationService.Blocked, late.Code);
        Assert.Contains(RestrictedArtwork.Code, late.Details!["obstacles"].GetRawText(), StringComparison.Ordinal);
        var shown = Assert.Single((await PreviewRestoreAsync(world.Admin, person, 1))["obstacles"]!.AsArray())!;
        Assert.Equal((RestrictedArtwork.Code, "images"), (shown["code"]!.GetValue<string>(), shown["field"]!.GetValue<string>()));
        Assert.Equal("Ines Marlowe", (await world.Reader.RecordAsync(person))["name"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task Expiry_racing_a_restoration_never_restores_an_expired_revision_and_never_deadlocks()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var start = share.Clock.GetUtcNow();
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "person", new { name = "Ruth Calder" }),
            M2Scenario.Create("b", "person", new { name = "Owen Pike" }));
        share.Clock.Advance(TimeSpan.FromDays(10));
        foreach (var (id, name) in new[] { (ids["a"], "Ruth Calder-Hale"), (ids["b"], "Owen Pike Jr.") })
        {
            await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(id, "person", 1, new { name }));
            await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(id, "person", 2, new { name = name + " (2)" }));
        }

        // Before revision 1 expires: the expiry worker and a restoration of revision 2 run together on the same record.
        share.Clock.AdjustTime(start + TimeSpan.FromDays(30) - TimeSpan.FromSeconds(1));
        var preview = await PreviewRestoreAsync(world.Admin, ids["a"], 1);
        share.Clock.AdjustTime(start + TimeSpan.FromDays(30) + TimeSpan.FromSeconds(1));
        var early = await PreviewRestoreAsync(world.Admin, ids["b"], 2);
        var restore = TryRestoreAsync(world.Admin, ids["b"], 2, early);
        var late = TryRestoreAsync(world.Admin, ids["a"], 1, preview);
        await Task.WhenAll(restore, late, share.RunDueActionsAsync(), share.RunDueActionsAsync());

        // Revision 2 of b was restored while revision 1 of b expired; revision 1 of a expired and could not be restored.
        Assert.Equal("published", (await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await restore)).Outcome);
        Assert.Equal("Owen Pike Jr.", (await world.Admin.RecordAsync(ids["b"]))["name"]!.GetValue<string>());
        Assert.Equal("revision_expired", (await MemberClient.ReadError(await late, HttpStatusCode.NotFound)).Code);
        Assert.Equal("Ruth Calder-Hale (2)", (await world.Admin.RecordAsync(ids["a"]))["name"]!.GetValue<string>());
        await share.RunDueActionsAsync();
        Assert.Equal("expired|-|true", await RevisionStateAsync(share, ids["a"], 1));
        Assert.Equal("expired|-|true", await RevisionStateAsync(share, ids["b"], 1));
        Assert.Equal("detailed|direct|false", await RevisionStateAsync(share, ids["b"], 4));
    }

    /// <summary>A test double for the image strand's check: the listed revisions have restricted artwork.</summary>
    private sealed class RestrictedArtwork : IRevisionRestorationCheck
    {
        public const string Code = "artwork_restricted";

        public HashSet<(string RecordId, int Revision)> Restricted { get; } = [];

        public Task<IReadOnlyList<RestorationRestriction>> FindRestrictionsAsync(
            string recordId, int revision, RecordType type, JsonObject document, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RestorationRestriction>>(Restricted.Contains((recordId, revision))
                ? [new RestorationRestriction(Code, "The profile image of this revision was hidden by a reviewer.", "images")]
                : []);
    }
    [Fact]
    [Trait("Case", "M3-12")]
    public async Task Older_revisions_keep_expiring_while_the_record_is_archived_and_the_latest_stays_readable()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var id = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = "Breakwater Films" })))["s"];
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(id, "studio", 1, new { name = "Breakwater Pictures" }));
        await world.Admin.ArchiveAsync(id, "Duplicate record.");

        await share.AdvanceAsync(TimeSpan.FromDays(31), world.Admin);
        await share.RunDueActionsAsync();

        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, id));
        Assert.StartsWith("expired|", await RevisionStateAsync(share, id, 1), StringComparison.Ordinal);
        var latest = (int)await CountAsync(share, $"SELECT max(revision)::bigint FROM record_revisions WHERE record_id = '{id}'");
        Assert.StartsWith("detailed|", await RevisionStateAsync(share, id, latest), StringComparison.Ordinal);
        Assert.Contains("Breakwater Pictures", (await world.Admin.ArchiveDetailAsync(id)).ToJsonString(), StringComparison.Ordinal);
    }
}
