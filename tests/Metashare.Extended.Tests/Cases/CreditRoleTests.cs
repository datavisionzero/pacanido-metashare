using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-08, community profiles off: other members see the username, optional profile picture, and role wherever a member
/// is credited. While profiles are on, the profile page shows the role and credits do not repeat it.
/// </summary>
public sealed class CreditRoleTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Credits_carry_the_role_while_community_profiles_are_off()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        var video = await CatalogScenario.PublishVideoAsync(carla, mona, "Harbor Lights");
        async Task<(JsonNode? Author, JsonNode? Reviewer)> Credits()
        {
            var entry = (await rhea.GetAsync<JsonObject>($"/api/web/records/{video}/history"))["entries"]!.AsArray().Single()!;
            return (entry["author"], entry["reviewer"]);
        }

        // Profiles on: the credit is the username alone, and the profile page names the role.
        var (author, reviewer) = await Credits();
        Assert.Equal("carla", author!["username"]!.GetValue<string>());
        Assert.Null(author["role"]);
        Assert.Null(reviewer!["role"]);

        // Profiles off: the profile page is gone, so each credit names the member's role.
        await admin.SetSettingAsync("profiles.community_enabled", false);
        (author, reviewer) = await Credits();
        Assert.Equal(("carla", "contributor"), (author!["username"]!.GetValue<string>(), author["role"]!.GetValue<string>()));
        Assert.Equal(("mona", "moderator"), (reviewer!["username"]!.GetValue<string>(), reviewer["role"]!.GetValue<string>()));

        // The credit follows the member's current role.
        await admin.ChangeRoleAsync(await admin.MemberIdAsync("carla"), "trusted_contributor");
        (author, _) = await Credits();
        Assert.Equal("trusted_contributor", author!["role"]!.GetValue<string>());
    }
}
