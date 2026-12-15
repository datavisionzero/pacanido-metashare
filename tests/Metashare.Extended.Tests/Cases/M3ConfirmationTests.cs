using System.Net;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.ApiKeys;
using Metashare.Server.Features.HashModeration;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-06 through the confirm endpoint and Remote Lookup: one confirmation per member and association across sessions and
/// keys, never by the supplier, the threshold that turns a probable match exact, trusted matches by the supplier's role
/// at submission, and consented technical details that fill only empty fields. Anonymous confirmations after final
/// deletion are covered by <see cref="M2DeletionTests"/>.
/// </summary>
public sealed class M3ConfirmationTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-06")]
    public async Task Each_member_counts_once_the_supplier_never_and_the_threshold_turns_a_probable_match_exact()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetMinimumConfirmationsAsync(2);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Carla, world.Admin, "Signal study");
        var hash = HashScenario.Hash(1);
        var versionId = await world.Carla.AddVersionAsync(videoId, hash);
        var association = await HashScenario.LiveAssociationAsync(share, hash);
        Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(api, hash));

        // The supplier cannot confirm their own match.
        Assert.Equal("own_match", (await M2Scenario.ExpectErrorAsync(await world.Carla.TryConfirmAsync(videoId, versionId), HttpStatusCode.Forbidden)).Code);

        // A second member's confirmation counts once, however often it is repeated.
        var first = await world.Cleo.ConfirmAsync(videoId, versionId);
        Assert.Equal(("confirmed", 1), (first["outcome"]!.GetValue<string>(), first["version"]!["confirmations"]!.GetValue<int>()));
        var again = await world.Cleo.ConfirmAsync(videoId, versionId);
        Assert.Equal(("already_confirmed", 1), (again["outcome"]!.GetValue<string>(), again["version"]!["confirmations"]!.GetValue<int>()));
        Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(api, hash));

        // Two sessions of one Reader confirm at the same time: exactly one counts.
        var rheaElsewhere = share.NewMember();
        await rheaElsewhere.SignInAsync("rhea");
        var raced = await Task.WhenAll(world.Reader.TryConfirmAsync(videoId, versionId), rheaElsewhere.TryConfirmAsync(videoId, versionId));
        var outcomes = new List<string>();
        foreach (var response in raced)
        {
            outcomes.Add((await MemberClient.Read<JsonObject>(response))["outcome"]!.GetValue<string>());
        }
        Assert.Equal(["already_confirmed", "confirmed"], outcomes.Order(StringComparer.Ordinal));
        Assert.Equal(2L, await HashScenario.CountedConfirmationsAsync(share, association));

        // The threshold is met: the match is exact. Lookups never confirm.
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(api, hash));
        Assert.Equal(2L, await HashScenario.CountedConfirmationsAsync(share, association));
        Assert.Equal(2, (await world.Reader.VisibleVersionsAsync(videoId))!.Single().Confirmations);
        Assert.Equal("exact", (await world.Reader.VisibleVersionsAsync(videoId))!.Single().Confidence);

        // Raising the threshold applies to the stored confirmations at once.
        await world.Admin.SetMinimumConfirmationsAsync(3);
        Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(api, hash));

        // An unknown version or an unpublished match is not found and stores nothing.
        Assert.Equal("match_not_found", (await M2Scenario.ExpectErrorAsync(await world.Cleo.TryConfirmAsync(videoId, "nope"), HttpStatusCode.NotFound)).Code);
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_confirmations"));
    }

    [Fact]
    [Trait("Case", "M3-06")]
    public async Task Two_api_keys_of_one_member_count_once_even_when_they_confirm_at_the_same_time()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Carla, world.Admin, "Relay notes");
        var hash = HashScenario.Hash(2);
        var versionId = await world.Carla.AddVersionAsync(videoId, hash);
        var association = await HashScenario.LiveAssociationAsync(share, hash);
        var library = await world.Cleo.CreateApiKeyAsync("Library", "read", "confirm");
        var laptop = await world.Cleo.CreateApiKeyAsync("Laptop", "read", "confirm");

        // The Contribution API (M4) exposes no confirm route yet; both keys authenticate for real and call the shared service.
        async Task<string> ConfirmWithKeyAsync(string secret)
        {
            await using var scope = share.Services.CreateAsyncScope();
            var actor = await scope.ServiceProvider.GetRequiredService<ApiKeyAuthenticator>().AuthenticateAsync($"Bearer {secret}", CancellationToken.None);
            Assert.Equal(AccessChannel.ApiKey, actor.Channel);
            var result = await scope.ServiceProvider.GetRequiredService<MatchService>()
                .ConfirmAsync(actor, videoId, versionId, new ConfirmMatchRequest(null, null, null, null, null), CancellationToken.None);
            return result.Outcome;
        }

        for (var round = 0; round < 3; round++)
        {
            var outcomes = await Task.WhenAll(ConfirmWithKeyAsync(library.Secret), ConfirmWithKeyAsync(laptop.Secret));
            Assert.Equal(round == 0 ? ["already_confirmed", "confirmed"] : ["already_confirmed", "already_confirmed"], outcomes.Order(StringComparer.Ordinal));
            Assert.Equal(1L, await HashScenario.CountedConfirmationsAsync(share, association));
        }
        // The web session of the same member also finds the confirmation already counted.
        Assert.Equal("already_confirmed", (await world.Cleo.ConfirmAsync(videoId, versionId))["outcome"]!.GetValue<string>());
        Assert.Equal(1L, await HashScenario.CountedConfirmationsAsync(share, association));
    }

    [Fact]
    [Trait("Case", "M3-06")]
    public async Task Trusted_matches_follow_the_supplier_role_at_submission_not_the_current_role()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        await world.Admin.SetMinimumConfirmationsAsync(3);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Carla, world.Admin, "Beacon");
        var trustedHash = HashScenario.Hash(3);
        var plainHash = HashScenario.Hash(4);
        await tara.AddVersionAsync(videoId, trustedHash);
        await world.Carla.AddVersionAsync(videoId, plainHash);
        Assert.Equal(("exact", "probable"), (await HashScenario.LookupConfidenceAsync(api, trustedHash), await HashScenario.LookupConfidenceAsync(api, plainHash)));

        // Demoting the trusted supplier and promoting the other changes neither match.
        await world.Admin.ChangeRoleAsync(tara.Id(), "contributor");
        await world.Admin.ChangeRoleAsync(world.Carla.Id(), "trusted_contributor");
        Assert.Equal(("exact", "probable"), (await HashScenario.LookupConfidenceAsync(api, trustedHash), await HashScenario.LookupConfidenceAsync(api, plainHash)));
        Assert.Equal(["contributor", "trusted_contributor"],
            await DatabaseSnapshot.TakeAsync(share.Database, $"SELECT supplier_role FROM hash_associations WHERE hash IN ('{trustedHash}', '{plainHash}') ORDER BY hash DESC"));
    }

    [Fact]
    [Trait("Case", "M3-06")]
    public async Task Matches_published_through_review_take_the_role_of_the_original_submitter_not_of_the_reviewer()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        await world.Admin.SetMinimumConfirmationsAsync(3);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Quiet harbor" }),
            M2Scenario.Create("b", "video", new { title = "Lantern bridge" }));
        await M2Scenario.SetSettingAsync(share, "contributions.direct_publication", "false");
        var (plainHash, trustedHash) = (HashScenario.Hash(7), HashScenario.Hash(8));

        // A Contributor's match approved by the Administrator stays probable and keeps the Contributor as supplier.
        var plain = await world.Carla.SubmitForReviewAsync(new
        {
            @ref = ids["a"],
            type = "video",
            action = "edit",
            baseRevision = 1,
            document = new JsonObject { ["title"] = "Quiet harbor" },
            versions = new[] { new { oshash = plainHash } }
        });
        // A Trusted Contributor's match waits for review; the author is demoted before the approval.
        var trusted = await tara.SubmitForReviewAsync(new
        {
            @ref = ids["b"],
            type = "video",
            action = "edit",
            baseRevision = 1,
            document = new JsonObject { ["title"] = "Lantern bridge" },
            versions = new[] { new { oshash = trustedHash } }
        });
        await world.Admin.ChangeRoleAsync(tara.Id(), "contributor");
        await world.Admin.ApproveAsync(plain, 1);
        await world.Admin.ApproveAsync(trusted, 1);

        Assert.Equal(("probable", "exact"), (await HashScenario.LookupConfidenceAsync(api, plainHash), await HashScenario.LookupConfidenceAsync(api, trustedHash)));
        Assert.Equal([$"carla|contributor", $"tara|trusted_contributor"], await DatabaseSnapshot.TakeAsync(share.Database, $"""
            SELECT m.username || '|' || a.supplier_role FROM hash_associations a JOIN members m ON m.id = a.supplied_by
            WHERE a.hash IN ('{plainHash}', '{trustedHash}') ORDER BY a.hash
            """));
    }

    [Fact]
    [Trait("Case", "M3-06")]
    public async Task Consented_technical_details_fill_only_fields_that_are_still_empty()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Carla, world.Admin, "Glass harbor");
        var hash = HashScenario.Hash(5);
        var (_, added, _) = await world.Carla.AddVersionAsync(videoId, new { oshash = hash, fileSize = 200_000 });
        var versionId = added!.Version.Id;

        // Without consent no detail is accepted; details are validated like a new version.
        var details = new { fileSize = 300_000, width = 1920, height = 1080, durationSeconds = 61.5 };
        Assert.Equal("consent_required", (await M2Scenario.ExpectErrorAsync(await world.Cleo.TryConfirmAsync(videoId, versionId, details), HttpStatusCode.UnprocessableEntity)).Fields!.Single().Code);
        Assert.Equal(("height", "required"), Single(await M2Scenario.ExpectErrorAsync(
            await world.Cleo.TryConfirmAsync(videoId, versionId, new { shareTechnicalDetails = true, width = 1920 }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(("fileSize", "file_too_small"), Single(await M2Scenario.ExpectErrorAsync(
            await world.Cleo.TryConfirmAsync(videoId, versionId, new { shareTechnicalDetails = true, fileSize = 131_071 }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_confirmations"));

        // With consent the empty resolution and duration are filled; the existing file size stays.
        var confirmed = await world.Cleo.ConfirmAsync(videoId, versionId, new { shareTechnicalDetails = true, details.fileSize, details.width, details.height, details.durationSeconds });
        Assert.Equal(["resolution", "durationSeconds"], confirmed["filledFields"]!.AsArray().Select(f => f!.GetValue<string>()));
        var version = (await world.Reader.VisibleVersionsAsync(videoId))!.Single();
        Assert.Equal((200_000L, 1920, 1080, 61.5), (version.FileSize!.Value, version.Width!.Value, version.Height!.Value, version.DurationSeconds!.Value));

        // A later confirmation with other values changes nothing it has already got.
        var later = await world.Reader.ConfirmAsync(videoId, versionId, new { shareTechnicalDetails = true, width = 1280, height = 720, durationSeconds = 70.0 });
        Assert.Empty(later["filledFields"]!.AsArray());
        Assert.Equal((1920, 61.5), ((await world.Reader.VisibleVersionsAsync(videoId))!.Single().Width!.Value, (await world.Reader.VisibleVersionsAsync(videoId))!.Single().DurationSeconds!.Value));

        // Two members race to fill the same empty field: exactly one value is published.
        var raceHash = HashScenario.Hash(6);
        var raceVersion = await world.Carla.AddVersionAsync(videoId, raceHash);
        var raced = await Task.WhenAll(
            world.Cleo.TryConfirmAsync(videoId, raceVersion, new { shareTechnicalDetails = true, durationSeconds = 10.0 }),
            world.Reader.TryConfirmAsync(videoId, raceVersion, new { shareTechnicalDetails = true, durationSeconds = 20.0 }));
        var filled = 0;
        foreach (var response in raced)
        {
            filled += (await MemberClient.Read<JsonObject>(response))["filledFields"]!.AsArray().Count;
        }
        Assert.Equal(1, filled);
        var duration = (await world.Reader.VisibleVersionsAsync(videoId))!.Single(v => v.Id == raceVersion).DurationSeconds;
        Assert.Contains(duration, new double?[] { 10.0, 20.0 });
    }

    private static (string, string) Single(ErrorDto error)
    {
        var field = Assert.Single(error.Fields!);
        return (field.Field!, field.Code);
    }
}
