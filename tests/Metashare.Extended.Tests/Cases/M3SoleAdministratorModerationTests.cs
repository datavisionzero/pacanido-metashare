using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-18: on a share with one Administrator and no Moderator, archiving a record, reactivating it from the archive,
/// correcting an archived record's external ID, removing a video's last version, transferring a reserved hash, and
/// merging two duplicates take effect directly through the one direct moderation mechanism and record their reasons,
/// while the Administrator's own catalog edit still waits for another reviewer with direct publication disabled.
/// </summary>
public sealed class M3SoleAdministratorModerationTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-18")]
    public async Task A_sole_Administrator_carries_out_moderation_actions_directly_while_their_own_catalog_edit_waits()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["contributions.direct_publication"] = false });
        var submitted = await world.Carla.SubmitForReviewAsync(
            M2Scenario.Create("a", "video", new { title = "Copper kettle" }),
            M2Scenario.Create("b", "video", new { title = "Winding stair" }),
            M2Scenario.Create("c", "video", new { title = "Moss garden" }),
            M2Scenario.Create("d", "video", new { title = "Brass lantern" }));
        var ids = (await world.Admin.ApproveAsync(submitted, 1)).RecordIds!;
        var (reserved, last) = (HashScenario.Hash(980), HashScenario.Hash(981));
        await world.Carla.AddVersionAsync(ids["a"], reserved);
        var lastVersion = await world.Carla.AddVersionAsync(ids["d"], last);

        // The Administrator's own catalog edit needs another reviewer, and none exists.
        var own = await world.Admin.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "Winding stair (1964)" }));
        Assert.Equal("pending/awaiting_review/trusted_review_required", await ReviewScenario.SubmissionStateAsync(share, own));

        // Archive, transfer a reserved hash, and reactivate: each takes effect at once with its reason.
        await world.Admin.ArchiveAsync(ids["a"], "Duplicate of the restored print.");
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["a"]));
        var association = await HashScenario.LiveAssociationAsync(share, reserved);
        await world.Admin.TransferReservedAsync(association, ids["c"], "The file is the garden film.");
        Assert.Equal(ids["c"], await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE hash = '{reserved}' AND state = 'live'"));
        await world.Admin.ReactivateAsync(ids["a"], "The restored print was withdrawn.");
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["a"]));

        // Removing a video's last version archives it in the same direct action, once the consequence was seen.
        Assert.Equal("consequence_changed", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/moderation/videos/{ids["d"]}/versions/{lastVersion}/remove",
            new { reason = "Wrong film.", expectArchival = false }, HttpStatusCode.Conflict)).Code);
        await world.Admin.RemoveVersionDirectlyAsync(ids["d"], lastVersion, expectArchival: true, "Wrong film.");
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["d"]));
        Assert.Equal("last_version_lost|Wrong film.", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT cause || '|' || reason FROM record_archivals WHERE record_id = '{ids["d"]}'"));

        var admin = world.Admin.Id();
        Assert.Equal($"Duplicate of the restored print.|{admin}", await ArchiveScenario.AuditedAsync(share, "moderation.record_archived", ids["a"]));
        Assert.Equal($"The file is the garden film.|{admin}", await ArchiveScenario.AuditedAsync(share, "moderation.reserved_hash_transferred", association.ToString()));
        Assert.Equal($"The restored print was withdrawn.|{admin}", await ArchiveScenario.AuditedAsync(share, "moderation.record_reactivated", ids["a"]));
        Assert.Equal($"Wrong film.|{admin}", await ArchiveScenario.AuditedAsync(share, "moderation.version_removed", $"{ids["d"]}/{lastVersion}"));
        // A refused action leaves no audit entry.
        Assert.Equal(4L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM audit_log WHERE action LIKE 'moderation.%'"));

        // The Administrator's own edit is still waiting; nothing published it.
        Assert.Equal("pending/awaiting_review/trusted_review_required", await ReviewScenario.SubmissionStateAsync(share, own));
        Assert.Equal("Winding stair", (await M2Scenario.RecordAsync(world.Reader, ids["b"]))["title"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M3-18")]
    public async Task A_sole_Administrator_carries_out_all_six_moderation_actions_directly_while_their_own_edit_waits()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("kettle", "video", new { title = "Copper kettle" }),
            M2Scenario.Create("stair", "video", new { title = "Winding stair" }),
            M2Scenario.Create("garden", "video", new { title = "Moss garden" }),
            M2Scenario.Create("lantern", "video", new { title = "Brass lantern", externalId1 = "tt0400004" }),
            M2Scenario.Create("light1", "video", new { title = "Harbour light" }),
            M2Scenario.Create("light2", "video", new { title = "Harbor light", recordedOn = "1961-05-02" }));
        var (reserved, last) = (HashScenario.Hash(940), HashScenario.Hash(941));
        await world.Carla.AddVersionAsync(ids["kettle"], reserved);
        var lastVersion = await world.Carla.AddVersionAsync(ids["lantern"], last);
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["contributions.direct_publication"] = false });
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM members WHERE role = 'moderator'"));
        Assert.Equal(1L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM members WHERE role = 'administrator'"));

        // The Administrator's own catalog edit waits for another reviewer.
        var own = await world.Admin.SubmitForReviewAsync(M2Scenario.Edit(ids["stair"], "video", 1, new { title = "Winding stair (1964)" }));
        Assert.Equal("pending/awaiting_review/trusted_review_required", await ReviewScenario.SubmissionStateAsync(share, own));

        // 1. Archive a record.
        await world.Admin.ArchiveAsync(ids["kettle"], "Archived while the print is checked.");
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["kettle"]));
        // 2. Transfer its reserved hash.
        var association = await HashScenario.LiveAssociationAsync(share, reserved);
        await world.Admin.TransferReservedAsync(association, ids["garden"], "The file is the garden film.");
        Assert.Equal(ids["garden"], await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE hash = '{reserved}' AND state = 'live'"));
        // 3. Reactivate it from the archive.
        await world.Admin.ReactivateAsync(ids["kettle"], "The print checks out.");
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["kettle"]));
        // 4. Remove a video's last version, which archives it.
        await world.Admin.RemoveVersionDirectlyAsync(ids["lantern"], lastVersion, expectArchival: true, "The file is a different film.");
        Assert.Equal("last_version_lost|The file is a different film.", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT cause || '|' || reason FROM record_archivals WHERE record_id = '{ids["lantern"]}' AND ended_at IS NULL"));
        // 5. Correct the archived video's external ID: the claim moves, the archival and its reason stay.
        var archivedAt = await DatabaseSnapshot.ScalarAsync<DateTime>(share.Database, $"SELECT archived_at FROM record_archivals WHERE record_id = '{ids["lantern"]}'");
        var correction = await world.Admin.CorrectArchivedAsync(ids["lantern"], 1, new JsonObject { ["externalId1"] = "tt0400044" }, "The IMDb ID had a typo.");
        Assert.Equal(2, correction["revision"]!.GetValue<int>());
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["lantern"]));
        Assert.Equal((archivedAt, "The file is a different film."), (
            await DatabaseSnapshot.ScalarAsync<DateTime>(share.Database, $"SELECT archived_at FROM record_archivals WHERE record_id = '{ids["lantern"]}' AND ended_at IS NULL"),
            await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT reason FROM record_archivals WHERE record_id = '{ids["lantern"]}'")));
        Assert.Equal(ids["lantern"], await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT record_id FROM record_external_ids WHERE external_id = 'tt0400044'"));
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM record_external_ids WHERE external_id = 'tt0400004'"));
        // 6. Merge two duplicates.
        var mergePreview = await world.Admin.PostAsync<JsonObject>("/api/web/review/merges/preview", new { survivorId = ids["light1"], retiredId = ids["light2"] });
        var merged = await M2Scenario.ReadCreatedAsync<JsonObject>(await world.Admin.SendAsync(HttpMethod.Post, "/api/web/review/merges", new
        {
            survivorId = ids["light1"],
            retiredId = ids["light2"],
            reason = "Two spellings of one film.",
            previewToken = mergePreview["previewToken"]!.GetValue<string>(),
        }));
        Assert.Equal("retired", await HashScenario.RecordStateAsync(share, ids["light2"]));
        Assert.Equal("1961-05-02", (await world.Reader.RecordAsync(ids["light1"]))["recordedOn"]!.GetValue<string>());
        Assert.Equal("Two spellings of one film.", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT reason FROM record_merges WHERE id = '{merged["mergeId"]}'"));

        // Each action took effect at once and recorded its reason with the Administrator as actor; none became a submission.
        var admin = world.Admin.Id();
        Assert.Equal($"Archived while the print is checked.|{admin}", await ArchiveScenario.AuditedAsync(share, "moderation.record_archived", ids["kettle"]));
        Assert.Equal($"The file is the garden film.|{admin}", await ArchiveScenario.AuditedAsync(share, "moderation.reserved_hash_transferred", association.ToString()));
        Assert.Equal($"The print checks out.|{admin}", await ArchiveScenario.AuditedAsync(share, "moderation.record_reactivated", ids["kettle"]));
        Assert.Equal($"The file is a different film.|{admin}", await ArchiveScenario.AuditedAsync(share, "moderation.version_removed", $"{ids["lantern"]}/{lastVersion}"));
        Assert.Equal($"The IMDb ID had a typo.|{admin}", await ArchiveScenario.AuditedAsync(share, "moderation.archived_external_id_corrected", ids["lantern"]));
        Assert.Equal($"Two spellings of one film.|{admin}", await ArchiveScenario.AuditedAsync(share, "moderation.duplicates_merged", ids["light1"]));
        Assert.Equal(6L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM audit_log WHERE action LIKE 'moderation.%'"));
        Assert.Equal(1L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM submissions"));
        Assert.Equal("The print checks out.", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT end_reason FROM record_archivals WHERE record_id = '{ids["kettle"]}'"));

        // The Administrator's own edit still waits; nothing published it.
        Assert.Equal("pending/awaiting_review/trusted_review_required", await ReviewScenario.SubmissionStateAsync(share, own));
        Assert.Equal("Winding stair", (await world.Reader.RecordAsync(ids["stair"]))["title"]!.GetValue<string>());
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M3-18")]
    public async Task Direct_moderation_is_checked_on_the_server_for_every_action()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Iron bridge" }),
            M2Scenario.Create("b", "video", new { title = "Stone well" }));
        var versionId = await world.Carla.AddVersionAsync(ids["a"], HashScenario.Hash(990));
        var association = await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(990));

        foreach (var member in new[] { world.Reader, world.Carla, tara })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await member.TryArchiveAsync(ids["a"])).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.TryReactivateAsync(ids["a"])).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.SendAsync(HttpMethod.Post, $"/api/web/moderation/videos/{ids["a"]}/versions/{versionId}/remove",
                new { reason = "Wrong film.", expectArchival = true })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.SendAsync(HttpMethod.Post, $"/api/web/moderation/associations/{association}/transfer",
                new { reason = "Wrong film.", targetVideoId = ids["b"] })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.SendAsync(HttpMethod.Get, "/api/web/archive")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.TryCorrectArchivedAsync(ids["a"], 1, new JsonObject { ["externalId1"] = null })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.SendAsync(HttpMethod.Get, $"/api/web/moderation/records/{ids["a"]}/archived-correction")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.SendAsync(HttpMethod.Post, "/api/web/review/merges",
                new { survivorId = ids["a"], retiredId = ids["b"], reason = "Duplicates.", previewToken = "x" })).StatusCode);
        }
        // Signed out and with an API key, nothing is reachable either.
        Assert.Equal(HttpStatusCode.Unauthorized, (await share.NewMember().TryArchiveAsync(ids["a"])).StatusCode);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        using var viaKey = await api.PostAsync($"/api/web/moderation/records/{ids["a"]}/archive", System.Net.Http.Json.JsonContent.Create(new { reason = "Spam." }));
        Assert.Equal(HttpStatusCode.Unauthorized, viaKey.StatusCode);
        // A hash that is not reserved cannot be transferred.
        Assert.Equal(HttpStatusCode.Conflict, (await world.Admin.SendAsync(HttpMethod.Post, $"/api/web/moderation/associations/{association}/transfer",
            new { reason = "Wrong film.", targetVideoId = ids["b"] })).StatusCode);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["a"]));
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM audit_log WHERE action LIKE 'moderation.%'"));
    }
}
