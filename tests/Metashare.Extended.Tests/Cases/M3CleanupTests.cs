using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-19 through the review endpoints: a suspended member's matches and confirmations keep counting; Moderators and
/// Administrators list them since a date, preview a selection with the marks for matches confirmed by others and videos
/// that would be archived, and remove it with one reason. Removed matches stop resolving, removed confirmations lower
/// the count, unselected entries stay, Contributors and Readers are refused, and the list lasts until final deletion.
/// </summary>
public sealed class M3CleanupTests(PostgresFixture postgres)
{
    private const string Base = "/api/web/review/members/sam/hash-contributions";

    [Fact]
    [Trait("Case", "M3-19")]
    public async Task A_suspended_members_matches_and_confirmations_are_listed_previewed_and_removed_with_one_reason()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var sam = await share.AddMemberAsync(world.Admin, "contributor", "sam");
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Signal study" }),
            M2Scenario.Create("b", "video", new { title = "Relay notes" }),
            M2Scenario.Create("c", "video", new { title = "Beacon" }));
        var (a, b, c) = (ids["a"], ids["b"], ids["c"]);

        // An older match before the chosen date, then the misuse a day later.
        var older = HashScenario.Hash(90);
        await sam.AddVersionAsync(c, older);
        var olderConfirmed = await world.Carla.AddVersionAsync(c, HashScenario.Hash(96));
        await sam.ConfirmAsync(c, olderConfirmed);
        var olderConfirmedAssociation = await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(96));
        share.Clock.Advance(TimeSpan.FromDays(1));
        var since = share.Clock.GetUtcNow().AddHours(-1);
        var (onlyOnA, plainOnB, confirmedOnB) = (HashScenario.Hash(91), HashScenario.Hash(92), HashScenario.Hash(93));
        var onlyOnAVersion = await sam.AddVersionAsync(a, onlyOnA);
        var obsoleteReport = await world.Reader.ReportAsync(a, onlyOnAVersion, "Supplied in bulk without checking.");
        await sam.AddVersionAsync(b, plainOnB);
        var confirmedVersion = await sam.AddVersionAsync(b, confirmedOnB);
        await world.Cleo.ConfirmAsync(b, confirmedVersion);
        var carlaOnB = await world.Carla.AddVersionAsync(b, HashScenario.Hash(94));
        var carlaOnC = await world.Carla.AddVersionAsync(c, HashScenario.Hash(95));
        await sam.ConfirmAsync(b, carlaOnB);
        await sam.ConfirmAsync(c, carlaOnC);
        var carlaOnBAssociation = await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(94));
        var carlaOnCAssociation = await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(95));

        // Suspension changes nothing: the matches resolve and the confirmations count.
        await world.Admin.SuspendAsync(sam.Id(), new { });
        Assert.True(await HashScenario.ResolvesAsync(api, onlyOnA));
        Assert.Equal(1L, await HashScenario.CountedConfirmationsAsync(share, carlaOnBAssociation));

        // Only Moderators and Administrators can open the list, preview, or remove.
        foreach (var member in new[] { world.Carla, tara, world.Reader })
        {
            await member.FailAsync(HttpMethod.Get, Base, null, HttpStatusCode.Forbidden);
            await member.FailAsync(HttpMethod.Post, $"{Base}/preview", new { associationIds = new[] { 1 } }, HttpStatusCode.Forbidden);
            await member.FailAsync(HttpMethod.Post, $"{Base}/remove", new { associationIds = new[] { 1 }, reason = "Spam." }, HttpStatusCode.Forbidden);
        }

        // The list since the date holds the three new matches and both confirmations, not the older match.
        var list = await mona.GetAsync<JsonObject>($"{Base}?since={Uri.EscapeDataString(since.ToString("O"))}");
        Assert.True(list["member"]!["suspended"]!.GetValue<bool>());
        var matches = list["matches"]!.AsArray().ToDictionary(m => m!["oshash"]!.GetValue<string>(), m => m!);
        Assert.Equal([onlyOnA, plainOnB, confirmedOnB], matches.Keys.Order(StringComparer.Ordinal));
        Assert.Equal((true, false), (matches[onlyOnA]["lastValidVersion"]!.GetValue<bool>(), matches[onlyOnA]["confirmedByOthers"]!.GetValue<bool>()));
        Assert.Equal((false, true), (matches[confirmedOnB]["lastValidVersion"]!.GetValue<bool>(), matches[confirmedOnB]["confirmedByOthers"]!.GetValue<bool>()));
        var confirmations = list["confirmations"]!.AsArray().ToDictionary(x => x!["associationId"]!.GetValue<long>(), x => x!["confirmationId"]!.GetValue<long>());
        Assert.Equal([carlaOnBAssociation, carlaOnCAssociation], confirmations.Keys.Order());
        var everything = await mona.GetAsync<JsonObject>(Base);
        Assert.Equal(4, everything["matches"]!.AsArray().Count);
        Assert.Equal([olderConfirmedAssociation, carlaOnBAssociation, carlaOnCAssociation],
            everything["confirmations"]!.AsArray().Select(x => x!["associationId"]!.GetValue<long>()).Order());

        // The preview of a selection marks the confirmed match and the video that would be archived.
        var selection = new
        {
            associationIds = new[] { matches[onlyOnA]["associationId"]!.GetValue<long>(), matches[confirmedOnB]["associationId"]!.GetValue<long>() },
            confirmationIds = new[] { confirmations[carlaOnBAssociation] },
        };
        var preview = await mona.PostAsync<JsonObject>($"{Base}/preview", selection);
        Assert.Equal([a], preview["archivedVideos"]!.AsArray().Select(v => v!["id"]!.GetValue<string>()));
        Assert.Contains(preview["matches"]!.AsArray(), m => m!["confirmedByOthers"]!.GetValue<bool>());
        Assert.Single(preview["confirmations"]!.AsArray());

        // A removal must name the consequence it saw and give a reason.
        await mona.FailAsync(HttpMethod.Post, $"{Base}/remove", new { selection.associationIds, selection.confirmationIds, expectedArchivedVideoIds = new[] { a } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("consequence_changed", (await mona.FailAsync(HttpMethod.Post, $"{Base}/remove",
            new { selection.associationIds, selection.confirmationIds, reason = "Matches supplied in bulk without checking.", expectedArchivedVideoIds = Array.Empty<string>() }, HttpStatusCode.Conflict)).Code);
        Assert.True(await HashScenario.ResolvesAsync(api, onlyOnA));

        var removed = await mona.PostAsync<JsonObject>($"{Base}/remove",
            new { selection.associationIds, selection.confirmationIds, reason = "Matches supplied in bulk without checking.", expectedArchivedVideoIds = new[] { a } });
        Assert.Equal((2, 1), (removed["removedMatches"]!.GetValue<int>(), removed["removedConfirmations"]!.GetValue<int>()));
        Assert.Equal([a], removed["archivedVideoIds"]!.AsArray().Select(v => v!.GetValue<string>()));

        // Removed matches stop resolving, the removed confirmation stops counting, and the rest stays.
        Assert.Equal((false, false, true, true), (
            await HashScenario.ResolvesAsync(api, onlyOnA), await HashScenario.ResolvesAsync(api, confirmedOnB),
            await HashScenario.ResolvesAsync(api, plainOnB), await HashScenario.ResolvesAsync(api, older)));
        Assert.Equal((0L, 1L), (await HashScenario.CountedConfirmationsAsync(share, carlaOnBAssociation), await HashScenario.CountedConfirmationsAsync(share, carlaOnCAssociation)));
        // Each removed match follows Remove Match: its open report closes and the reporter is told.
        Assert.Equal("obsolete", await HashScenario.ReportStatusAsync(share, obsoleteReport));
        Assert.Single(await world.Reader.NoticesAsync("hash_report_closed", obsoleteReport));
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, a));
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, b));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM hash_confirmations WHERE removed_by = '{mona.Id()}' AND removal_reason = 'Matches supplied in bulk without checking.'"));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM hash_associations WHERE ended_by = '{mona.Id()}' AND ended_kind = 'removed'"));

        // The same selection cannot be removed twice; the list shows what remains.
        Assert.Equal("selection_changed", (await mona.FailAsync(HttpMethod.Post, $"{Base}/remove",
            new { selection.associationIds, reason = "Again.", expectedArchivedVideoIds = Array.Empty<string>() }, HttpStatusCode.Conflict)).Code);
        var after = await world.Admin.GetAsync<JsonObject>(Base);
        Assert.Equal([older, plainOnB], after["matches"]!.AsArray().Select(m => m!["oshash"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal([olderConfirmedAssociation, carlaOnCAssociation], after["confirmations"]!.AsArray().Select(x => x!["associationId"]!.GetValue<long>()).Order());

        // The list stays available while deletion is pending and is gone after final deletion.
        await world.Admin.LiftSuspensionAsync(sam.Id());
        await sam.SignInAsync("sam");
        await sam.RequestDeletionAsync();
        Assert.Equal(2, (await mona.GetAsync<JsonObject>(Base))["matches"]!.AsArray().Count);
        share.Clock.Advance(TimeSpan.FromDays(14));
        await share.RunDueActionsAsync();
        Assert.Equal("member_not_found", (await mona.FailAsync(HttpMethod.Get, Base, null, HttpStatusCode.NotFound)).Code);
        Assert.True(await HashScenario.ResolvesAsync(api, plainOnB));
        Assert.Equal(1L, await HashScenario.CountedConfirmationsAsync(share, carlaOnCAssociation));
    }
}
