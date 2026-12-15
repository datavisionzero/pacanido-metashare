using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The Metadata Source API follows every account restriction of the key's owner on each request, without new keys:
/// mandatory 2FA enrollment (M2-02), a full acknowledgment restriction (M2-05), and suspension (M2-06) stop discovery,
/// catalog reads, and lookups; a read-only restriction keeps them (M2-05); access returns as soon as the restriction ends.
/// </summary>
public sealed class M2SourceApiAccessTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-02")]
    [Trait("Case", "M2-05")]
    [Trait("Case", "M2-06")]
    public async Task Each_account_restriction_stops_or_keeps_the_source_api_for_existing_keys()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var video = (await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Signal study" })))["v"];
        Assert.Equal(HttpStatusCode.Created, (await admin.AddVersionAsync(video, new { oshash = PacanidoFixture.KnownOsHash })).Status);
        var rhea = await share.AddMemberAsync(admin, "contributor", "rhea");
        var rheaId = rhea.Id();
        var key = (await rhea.CreateApiKeyAsync("Library")).Secret;
        Assert.Equal(IntegrationScenario.AllOk, await share.SourceApiAsync(key));

        // A read-only acknowledgment request keeps full read access through existing library connections.
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var rules = await admin.PublishDocumentAsync("community_rules", "# Rules", "read_only");
        Assert.Equal(IntegrationScenario.AllOk, await share.SourceApiAsync(key));

        // Full restriction stops the API; acknowledging the strictest request restores it with the same key.
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var privacy = await admin.PublishDocumentAsync("privacy_policy", "# Privacy", "full");
        Assert.Equal(IntegrationScenario.All(HttpStatusCode.Forbidden), await share.SourceApiAsync(key));
        await rhea.AcknowledgeAsync("privacy_policy", privacy.Revision);
        Assert.Equal(IntegrationScenario.AllOk, await share.SourceApiAsync(key));
        await rhea.AcknowledgeAsync("community_rules", rules.Revision);

        // Mandatory 2FA stops the key until the owner enrolls.
        await admin.SetSettingAsync("security.two_factor_policy", "all_accounts");
        Assert.Equal(IntegrationScenario.All(HttpStatusCode.Forbidden), await share.SourceApiAsync(key));
        await rhea.EnrollTwoFactorAsync(share);
        Assert.Equal(IntegrationScenario.AllOk, await share.SourceApiAsync(key));
        await admin.EnrollTwoFactorAsync(share);

        // Suspension stops the key at once; lifting it restores the same key.
        await admin.SuspendAsync(rheaId, new { });
        Assert.Equal(IntegrationScenario.All(HttpStatusCode.Forbidden), await share.SourceApiAsync(key));
        await admin.LiftSuspensionAsync(rheaId);
        Assert.Equal(IntegrationScenario.AllOk, await share.SourceApiAsync(key));

        // A demotion keeps reading: every role may use the read-only Metadata Source API.
        await admin.ChangeRoleAsync(rheaId, "reader");
        Assert.Equal(IntegrationScenario.AllOk, await share.SourceApiAsync(key));
    }

    [Fact]
    [Trait("Case", "M2-05")]
    [Trait("Case", "M2-06")]
    public async Task Membership_notices_are_stored_by_the_real_notifier()
    {
        await using var share = await TestShare.StartAsync(postgres);
        await using (var scope = share.Services.CreateAsyncScope())
        {
            var notifier = scope.ServiceProvider.GetRequiredService<Metashare.Server.Features.Notifications.INotifier>();
            Assert.IsType<Metashare.Server.Features.Notifications.DatabaseNotifier>(notifier);
            Assert.Single(scope.ServiceProvider.GetServices<Metashare.Server.Features.Notifications.INotifier>());
        }
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var rheaId = rhea.Id();

        await admin.ChangeRoleAsync(rheaId, "contributor");
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await admin.PublishDocumentAsync("community_rules", "# Rules", "read_only");
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await admin.SuspendAsync(rheaId, new { until = share.Clock.GetUtcNow().AddHours(1) });
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await admin.LiftSuspensionAsync(rheaId);
        await rhea.SignInAsync("rhea");

        var kinds = (await rhea.NoticesAsync()).Select(n => n["kind"]!.GetValue<string>()).Reverse().ToList();
        Assert.Equal(["role_changed", "document_acknowledgment_required", "account_suspended", "account_suspension_lifted"], kinds);
        var page = await rhea.GetAsync<JsonObject>("/api/web/notifications/unread-count");
        Assert.Equal(4, page["unread"]!.GetValue<int>());
    }
}
