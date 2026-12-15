using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-09 through the moderation, request, review, and archive endpoints: Moderators and Administrators archive directly
/// with a written reason, also videos that never had an OSHash; other open edits close and unlock; reserved hashes stay
/// invisible; reactivation keeps unchanged confirmations; archival requests always wait for a manual decision and count
/// against the open-submission limit; an approved reassignment moves a reserved hash with zero confirmations, and a
/// later reactivation cannot reclaim it (decision record 0019).
/// </summary>
public sealed class M3ManualArchivalTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-09")]
    public async Task A_moderator_archives_directly_with_a_reason_and_reactivation_keeps_unchanged_confirmations()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Harbor lights" }),
            M2Scenario.Create("b", "video", new { title = "Quiet meadow" }));
        var hash = HashScenario.Hash(900);
        var versionId = await world.Carla.AddVersionAsync(ids["a"], hash);
        await world.Cleo.ConfirmAsync(ids["a"], versionId);
        var association = await HashScenario.LiveAssociationAsync(share, hash);
        var open = await world.Cleo.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Harbor lights (1961)" }));

        // Only Moderators and Administrators act directly, and only with a reason.
        Assert.Equal(HttpStatusCode.Forbidden, (await world.Carla.TryArchiveAsync(ids["a"])).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tara.TryArchiveAsync(ids["a"])).StatusCode);
        Assert.Equal("required", (await ArchiveScenario.ExpectAsync(mona.TryArchiveAsync(ids["a"], " "), HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["a"]));

        var archived = await mona.ArchiveAsync(ids["a"], "Duplicate of the restored print.");
        Assert.Equal([open.ToString()], archived["closedSubmissionIds"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["a"]));
        Assert.Equal($"Duplicate of the restored print.|{mona.Id()}", await ArchiveScenario.AuditedAsync(share, "moderation.record_archived", ids["a"]));
        Assert.Equal("closed", (await world.Cleo.OwnAsync(open))["status"]!.GetValue<string>());
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.Equal("archival", Assert.Single(await world.Cleo.NoticesAsync("submission_closed", open))["data"]!["reason"]!.GetValue<string>());
        // The hash stays reserved for its version and invisible to lookups; nobody can take it meanwhile.
        Assert.False(await HashScenario.ResolvesAsync(api, hash));
        Assert.Equal("live", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT state FROM hash_associations WHERE id = {association}"));
        var (status, _, taken) = await world.Carla.AddVersionAsync(ids["b"], new { oshash = hash });
        Assert.Equal((HttpStatusCode.Conflict, "request_reassignment"), (status, taken!.Details!["nextStep"].GetString()));
        // Archiving again is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await mona.TryArchiveAsync(ids["a"])).StatusCode);

        // A video that never had an OSHash can be archived too.
        await world.Admin.ArchiveAsync(ids["b"], "Created by mistake.");
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["b"]));

        // The archive shows reason, cause, time, acting member, and the reserved version with its confirmation.
        var list = (await mona.ArchiveListAsync())["items"]!.AsArray();
        Assert.Equal(2, list.Count);
        var entry = list.Single(i => i!["recordId"]!.GetValue<string>() == ids["a"])!;
        Assert.Equal(("manual", "Duplicate of the restored print.", "mona", false),
            (entry["cause"]!.GetValue<string>(), entry["reason"]!.GetValue<string>(), entry["archivedBy"]!["username"]!.GetValue<string>(), entry["requiresOshash"]!.GetValue<bool>()));
        Assert.Null(entry["retainUntil"]);
        var reserved = (await mona.ArchiveDetailAsync(ids["a"]))["reservedVersions"]!.AsArray().Single()!;
        Assert.Equal((hash, 1), (reserved["oshash"]!.GetValue<string>(), reserved["confirmations"]!.GetValue<int>()));
        Assert.Equal(HttpStatusCode.Forbidden, (await world.Carla.SendAsync(HttpMethod.Get, "/api/web/archive")).StatusCode);
        // A Contributor sees the permitted details by ID only, without the moderation details.
        var forContributor = await world.Carla.GetAsync<JsonObject>($"/api/web/archived-records/{ids["a"]}");
        Assert.Equal("Harbor lights", forContributor["title"]!.GetValue<string>());
        Assert.Null(forContributor["reason"]);

        // Reactivation brings back the unchanged match with its confirmation, as the same association.
        var reactivated = await mona.ReactivateAsync(ids["a"], "Archived by mistake.");
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["a"]));
        Assert.Equal(2, reactivated["revision"]!.GetValue<int>());
        Assert.True(await HashScenario.ResolvesAsync(api, hash));
        Assert.Equal(association, await HashScenario.LiveAssociationAsync(share, hash));
        Assert.Equal(1L, await HashScenario.CountedConfirmationsAsync(share, association));
        Assert.Equal($"Archived by mistake.|{mona.Id()}", await ArchiveScenario.AuditedAsync(share, "moderation.record_reactivated", ids["a"]));
        Assert.Equal("reactivated|Archived by mistake.", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT end_kind || '|' || end_reason FROM record_archivals WHERE record_id = '{ids["a"]}'"));
        Assert.Equal(HttpStatusCode.NotFound, (await mona.TryReactivateAsync(ids["a"])).StatusCode);
    }

    [Fact]
    [Trait("Case", "M3-09")]
    public async Task Archival_requests_wait_for_a_manual_decision_count_against_the_limit_and_leave_the_record_published()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "studio", new { name = "Lantern Works" }),
            M2Scenario.Create("b", "studio", new { name = "Northbound Pictures" }));

        // Every request needs an explanation; a Reader cannot request.
        Assert.Equal($"{ids["a"]}.explanation", (await ArchiveScenario.ExpectAsync(world.Carla.TryRequestArchivalAsync(ids["a"], " "), HttpStatusCode.UnprocessableEntity)).Fields![0].Field);
        Assert.Equal(HttpStatusCode.Forbidden, (await world.Reader.TryRequestArchivalAsync(ids["a"])).StatusCode);

        // A Trusted Contributor's request also waits for a decision, even with direct publication enabled.
        var fromTara = await tara.RequestArchivalAsync(ids["a"]);
        var own = await tara.OwnAsync(fromTara);
        Assert.Equal("pending", own["status"]!.GetValue<string>());
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["a"]));
        Assert.Equal(1, (await tara.GetAsync<JsonObject>("/api/web/contributions/limits"))["openSubmissions"]!["usage"]!.GetValue<int>());
        // One open request per record; the status shows it without naming its author.
        Assert.Equal("archival_request_open", (await ArchiveScenario.ExpectAsync(world.Carla.TryRequestArchivalAsync(ids["a"]), HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        var status = await world.Carla.GetAsync<JsonObject>($"/api/web/records/{ids["a"]}/archival-request");
        Assert.Equal((true, null), (status["open"]!.GetValue<bool>(), status["ownSubmissionId"]?.GetValue<string>()));
        // The request locks nothing: the record stays editable meanwhile.
        await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "studio", 1, new { name = "Lantern Works Ltd" }));

        // Automatic approval never applies to it, even when enabled.
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["review.automatic_approval.enabled"] = true, ["review.automatic_approval.hours"] = 1 });
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("pending", (await tara.OwnAsync(fromTara))["status"]!.GetValue<string>());

        // The approval archives the record and closes the other open edit.
        await world.Admin.ApproveAsync(fromTara, 1);
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["a"]));
        Assert.Equal($"manual|{world.Admin.Id()}|{fromTara}", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT cause || '|' || archived_by || '|' || submission_id FROM record_archivals WHERE record_id = '{ids["a"]}'"));
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM request_claims"));
        Assert.Equal(0, (await tara.GetAsync<JsonObject>("/api/web/contributions/limits"))["openSubmissions"]!["usage"]!.GetValue<int>());

        // Withdrawal releases the claim, so a new request is possible.
        var withdrawn = await world.Carla.RequestArchivalAsync(ids["b"]);
        await world.Carla.WithdrawAsync(withdrawn);
        Assert.False((await world.Carla.GetAsync<JsonObject>($"/api/web/records/{ids["b"]}/archival-request"))["open"]!.GetValue<bool>());
        var again = await world.Cleo.RequestArchivalAsync(ids["b"]);
        Assert.Equal(again.ToString(), (await world.Cleo.GetAsync<JsonObject>($"/api/web/records/{ids["b"]}/archival-request"))["ownSubmissionId"]!.GetValue<string>());

        // A direct archival makes the open request obsolete; its author learns why.
        await world.Admin.ArchiveAsync(ids["b"], "Spam record.");
        Assert.Equal("closed", (await world.Cleo.OwnAsync(again))["status"]!.GetValue<string>());
        Assert.Single(await world.Cleo.NoticesAsync("submission_closed", again));
    }

    [Fact]
    [Trait("Case", "M3-09")]
    public async Task An_approved_reassignment_moves_a_reserved_hash_with_zero_confirmations_and_reactivation_cannot_reclaim_it()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Saltwater diary" }),
            M2Scenario.Create("c", "video", new { title = "Ferry crossing" }));
        var (moved, kept) = (HashScenario.Hash(910), HashScenario.Hash(911));
        var movedVersion = await world.Carla.AddVersionAsync(ids["a"], moved, "Director's cut");
        await world.Carla.AddVersionAsync(ids["a"], kept);
        await world.Cleo.ConfirmAsync(ids["a"], movedVersion);
        var oldAssociation = await HashScenario.LiveAssociationAsync(share, moved);

        // Only a reserved hash of an archived video can be requested.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await world.Cleo.TryRequestReassignmentAsync(moved, ids["c"])).StatusCode);
        await world.Admin.ArchiveAsync(ids["a"]);
        var request = await world.Cleo.RequestReassignmentAsync(moved, ids["c"]);
        Assert.Equal("reassignment_request_open", (await ArchiveScenario.ExpectAsync(world.Carla.TryRequestReassignmentAsync(moved, ids["c"]), HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        Assert.True((await world.Admin.ArchiveDetailAsync(ids["a"]))["reservedVersions"]!.AsArray()
            .Single(v => v!["oshash"]!.GetValue<string>() == moved)!["reassignmentRequested"]!.GetValue<bool>());

        // Approval moves the match in one transaction: the new one starts with zero confirmations.
        await world.Admin.ApproveAsync(request, 1);
        var newAssociation = await HashScenario.LiveAssociationAsync(share, moved);
        Assert.NotEqual(oldAssociation, newAssociation);
        Assert.Equal($"{ids["c"]}|0", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT a.video_id || '|' || (SELECT count(*) FROM hash_confirmations c WHERE c.association_id = a.id AND c.removed_at IS NULL) FROM hash_associations a WHERE a.id = {newAssociation}"));
        Assert.Equal("reassigned", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT ended_kind FROM hash_associations WHERE id = {oldAssociation}"));
        Assert.Equal("Director's cut", (await world.Reader.VisibleVersionsAsync(ids["c"]))!.Single().Label);
        // The approving Administrator supplies the moved match, so lookups resolve it to the other video at once.
        Assert.Equal($"{world.Admin.Id()}|administrator", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT supplied_by || '|' || supplier_role FROM hash_associations WHERE id = {newAssociation}"));
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(api, moved));
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["a"]));

        // A later reactivation brings back only the hash that stayed reserved.
        await world.Admin.ReactivateAsync(ids["a"]);
        Assert.Equal([kept], (await world.Reader.VisibleVersionsAsync(ids["a"]))!.Select(v => v.Oshash));
        Assert.Equal(ids["c"], await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE hash = '{moved}' AND state = 'live'"));
    }

    [Fact]
    [Trait("Case", "M3-09")]
    public async Task A_direct_transfer_is_audited_and_reactivation_makes_open_reassignment_requests_obsolete()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Tidal clock" }),
            M2Scenario.Create("c", "video", new { title = "Mountain pass" }));
        var (first, second) = (HashScenario.Hash(920), HashScenario.Hash(921));
        await world.Carla.AddVersionAsync(ids["a"], first);
        await world.Carla.AddVersionAsync(ids["a"], second);
        await mona.ArchiveAsync(ids["a"]);

        var association = await HashScenario.LiveAssociationAsync(share, first);
        var transferred = await mona.TransferReservedAsync(association, ids["c"], "Verified against the source.");
        Assert.Equal(ids["c"], transferred["targetVideoId"]!.GetValue<string>());
        Assert.Equal($"Verified against the source.|{mona.Id()}", await ArchiveScenario.AuditedAsync(share, "moderation.reserved_hash_transferred", association.ToString()));
        // A transferred association is no longer reserved.
        Assert.Equal(HttpStatusCode.Conflict, (await mona.SendAsync(HttpMethod.Post, $"/api/web/moderation/associations/{association}/transfer",
            new { reason = "Again.", targetVideoId = ids["c"] })).StatusCode);

        // Reactivating the video ends the reservation, so the open request for the other hash becomes obsolete.
        var request = await world.Cleo.RequestReassignmentAsync(second, ids["c"]);
        await mona.ReactivateAsync(ids["a"]);
        Assert.Equal("closed", (await world.Cleo.OwnAsync(request))["status"]!.GetValue<string>());
        Assert.Equal("request_obsolete", Assert.Single(await world.Cleo.NoticesAsync("submission_closed", request))["data"]!["reason"]!.GetValue<string>());
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM request_claims"));
    }
    [Fact]
    [Trait("Case", "M3-09")]
    public async Task Archival_closes_edits_in_every_phase_releases_all_their_locks_cancels_their_timers_and_hides_reserved_hashes_from_batch_lookups()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(hours: 24);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Copper mine" }),
            M2Scenario.Create("b", "video", new { title = "Lowland river" }),
            M2Scenario.Create("c", "video", new { title = "Upland lake" }),
            M2Scenario.Create("d", "video", new { title = "Coastal road" }));
        var (reserved, other) = (HashScenario.Hash(940), HashScenario.Hash(941));
        await world.Carla.AddVersionAsync(ids["a"], reserved);
        await world.Carla.AddVersionAsync(ids["d"], other);

        // Cleo's edit awaits corrections and locks a and b; Carla's edit awaits review with its automatic approval and locks c only.
        var corrections = await world.Cleo.SubmitForReviewAsync(
            M2Scenario.Edit(ids["a"], "video", 1, new { title = "Copper mine (1950)" }),
            M2Scenario.Edit(ids["b"], "video", 1, new { title = "Lowland river (1950)" }));
        await world.Admin.RequestChangesAsync(corrections, 1);
        var timed = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["c"], "video", 1, new { title = "Upland lake (1950)" }));
        Assert.Equal(new[] { ids["a"], ids["b"] }.Order(StringComparer.Ordinal), (await M2Scenario.LockedRecordsAsync(share, corrections)).Order(StringComparer.Ordinal));
        Assert.Contains(await ReviewScenario.ActionsAsync(share, corrections), a => a.EndsWith(":pending", StringComparison.Ordinal));

        await world.Admin.ArchiveAsync(ids["a"], "Duplicate record.");

        // The edit that touched the archived record closes in its corrections phase; its locks and timers end with it.
        Assert.StartsWith("closed/", await ReviewScenario.SubmissionStateAsync(share, corrections), StringComparison.Ordinal);
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share, corrections));
        // Only the retention of the unsuccessful submission stays scheduled; the correction reminder and closure are cancelled.
        Assert.Equal(["retention.submission_delete:pending", "retention.submission_reminder:pending"],
            (await ReviewScenario.ActionsAsync(share, corrections)).Where(a => a.EndsWith(":pending", StringComparison.Ordinal)));
        Assert.Contains(await ReviewScenario.ActionsAsync(share, corrections), a => a.StartsWith("submission.correction", StringComparison.Ordinal));
        Assert.Equal("archival", Assert.Single(await world.Cleo.NoticesAsync("submission_closed", corrections))["data"]!["reason"]!.GetValue<string>());
        // The unrelated edit keeps its lock and its timer; video b is editable again.
        Assert.Equal([ids["c"]], await M2Scenario.LockedRecordsAsync(share, timed));
        Assert.Contains("submission.automatic_approval:pending", await ReviewScenario.ActionsAsync(share, timed));
        await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "Lowland river (restored)" }));

        // A batch lookup reports the reserved hash as missing while the other one matches.
        var batch = await SourceApi.LookupBatchAsync(api, (1, reserved), (2, other));
        Assert.Equal(["missing", "match"], batch.Results.OrderBy(r => r.Id).Select(r => r.Status));

        // Reactivation brings the hash back and never reopens the closed submission.
        await world.Admin.ReactivateAsync(ids["a"]);
        Assert.Equal(["match", "match"], (await SourceApi.LookupBatchAsync(api, (1, reserved), (2, other))).Results.OrderBy(r => r.Id).Select(r => r.Status));
        Assert.StartsWith("closed/", await ReviewScenario.SubmissionStateAsync(share, corrections), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M3-09")]
    public async Task The_approval_of_an_archival_request_rechecks_incoming_links_and_completes_the_request_as_approved()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var studio = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = "Gull Island Films" })))["s"];
        var request = await world.Carla.RequestArchivalAsync(studio);

        // A video that links the studio is published after the request.
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Gull island", studioIds = new[] { studio } })))["v"];
        using (var refused = await world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{request}/approve", new { revision = 1 }))
        {
            Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("record_referenced", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, studio));
        Assert.Equal("pending", (await world.Carla.OwnAsync(request))["status"]!.GetValue<string>());

        // Once the link is gone, the approval archives the studio and the request completes as approved.
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", 1, new { title = "Gull island", studioIds = Array.Empty<string>() }));
        await world.Admin.ApproveAsync(request, 1);
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, studio));
        Assert.Equal("approved", (await world.Carla.OwnAsync(request))["status"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M3-09")]
    public async Task A_rejected_reassignment_keeps_the_reservation_and_one_whose_target_leaves_publication_closes_as_obsolete()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Granary" }),
            M2Scenario.Create("b", "video", new { title = "Windmill" }),
            M2Scenario.Create("c", "video", new { title = "Watermill" }));
        var hash = HashScenario.Hash(950);
        var versionId = await world.Carla.AddVersionAsync(ids["a"], hash);
        await world.Cleo.ConfirmAsync(ids["a"], versionId);
        var association = await HashScenario.LiveAssociationAsync(share, hash);
        await world.Admin.ArchiveAsync(ids["a"]);

        // A rejected request leaves the reservation and its confirmation as they were.
        var rejected = await world.Cleo.RequestReassignmentAsync(hash, ids["b"]);
        await world.Admin.RejectAsync(rejected, 1);
        Assert.Equal(association, await HashScenario.LiveAssociationAsync(share, hash));
        Assert.Equal(ids["a"], await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE id = {association}"));
        Assert.Equal(1L, await HashScenario.CountedConfirmationsAsync(share, association));
        Assert.False(await HashScenario.ResolvesAsync(api, hash));

        // A request whose target is archived meanwhile can no longer apply: it closes and its author learns why.
        var obsolete = await world.Carla.RequestReassignmentAsync(hash, ids["c"]);
        await world.Admin.ArchiveAsync(ids["c"], "Duplicate record.");
        Assert.Equal("closed", (await world.Carla.OwnAsync(obsolete))["status"]!.GetValue<string>());
        Assert.Equal("request_obsolete", Assert.Single(await world.Carla.NoticesAsync("submission_closed", obsolete))["data"]!["reason"]!.GetValue<string>());
        Assert.Equal(association, await HashScenario.LiveAssociationAsync(share, hash));
        Assert.Equal(1L, await HashScenario.CountedConfirmationsAsync(share, association));
    }
}
