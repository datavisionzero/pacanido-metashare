using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-18 for the actions of this strand: on a share with one Administrator and no Moderator, archiving a record,
/// reactivating it from the archive, removing a video's last version, and transferring a reserved hash take effect
/// directly and record their reasons, while the Administrator's own catalog edit still waits for another reviewer with
/// direct publication disabled. Correcting an archived record's external ID and merging duplicates use the same direct
/// moderation mechanism and are covered by their own strands.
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
