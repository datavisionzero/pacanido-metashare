using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Catalog rules the reconciliation listed as built without a dedicated test: social links do not depend on the
/// profile and survive a profile switch, and a contribution preview goes stale once a profile is published.
/// </summary>
public sealed class ClosureCatalogRuleTests(PostgresFixture postgres)
{
    private const string Site = "https://example.org/ada";
    private const string Feed = "https://social.example/@ada";

    [Fact]
    [Trait("Case", "M3-06")]
    public async Task Social_links_survive_a_profile_switch_and_a_later_edit()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var ada = (await admin.PublishDirectlyAsync(M2Scenario.Create("p", "person",
            new { name = "Ada Example", customSocialUrl1 = Site, customSocialUrl2 = Feed })))["p"];

        // Switch the share to another profile ID with its own labels, external IDs, and codes.
        await admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film catalog");
        var record = await carla.RecordAsync(ada);
        Assert.Equal((Site, Feed), (record["customSocialUrl1"]!.GetValue<string>(), record["customSocialUrl2"]!.GetValue<string>()));
        using (var api = share.NewApiClient((await carla.CreateApiKeyAsync("Library", "read")).Secret))
        {
            var people = await SourceApi.CatalogAsync(api, new { collection = "people", limit = 10 });
            var published = Assert.Single(people.Items).ToJsonString();
            Assert.Contains(Site, published, StringComparison.Ordinal);
            Assert.Contains(Feed, published, StringComparison.Ordinal);
        }

        // An edit under the new profile keeps the links it does not touch.
        var revision = (await carla.GetAsync<JsonObject>($"/api/web/records/{ada}"))["revision"]!.GetValue<int>();
        var draft = await carla.CreateDraftAsync(M2Scenario.Edit(ada, "person", revision,
            new { name = "Ada Example", customSocialUrl1 = Site, customSocialUrl2 = Feed, customString1 = "Countess" }));
        var submitted = await carla.PreviewAndSubmitAsync(draft);
        await admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        record = await carla.RecordAsync(ada);
        Assert.Equal((Site, Feed, "Countess"),
            (record["customSocialUrl1"]!.GetValue<string>(), record["customSocialUrl2"]!.GetValue<string>(), record["customString1"]!.GetValue<string>()));
    }

    [Fact]
    [Trait("Case", "M3-06")]
    public async Task A_contribution_preview_goes_stale_once_a_profile_is_published()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var draft = await carla.CreateDraftAsync(M2Scenario.Create("new-1", "person", new { name = "Grace Hopper" }));
        var preview = await carla.PreviewAsync(draft);
        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.PreviewToken);

        await admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film catalog");

        using (var stale = await carla.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version, previewToken = preview.PreviewToken }))
        {
            var error = await MemberClient.ReadError(stale, HttpStatusCode.Conflict);
            Assert.Equal("preview_outdated", error.Code);
        }
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions"));

        // A fresh preview under the new profile submits.
        Assert.Equal("submitted", (await carla.PreviewAndSubmitAsync(draft)).Outcome);
    }
}
