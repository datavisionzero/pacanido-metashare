using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Client;

/// <summary>Drive pacanido Server 0.3.0 through its admin API. Only the server worker sends observations.</summary>
[Trait("Suite", "client")]
[Collection(ClientCollection.Name)]
public sealed class M4ClientObservationTests(PostgresFixture postgres)
{
    private const string WritePath = "/api/contributions/v1/match-observations";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Case", "M4-02")]
    public async Task Denied_or_revoked_consent_keeps_import_read_only(bool canConfirm)
    {
        await using var client = await ClientShare.StartAsync(postgres);
        using var member = await client.Share.AddMemberAsync(client.Admin, "reader", "rhea");
        var key = await member.CreateApiKeyAsync("Source", canConfirm ? ["read", "confirm"] : ["read"]);
        var video = (await client.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor" })))["v"];
        await using var sender = await PacanidoInstance.StartSenderAsync();
        var library = await sender.AddLibraryAsync("films");
        var source = (await sender.AddSourceAsync(client, key.Secret, [library])).Str("id");
        var route = Route(library, source);
        if (canConfirm)
        {
            await EnableAsync(sender, route, client.Endpoint);
            await DisableAsync(sender, route);
        }
        else
        {
            var denied = await sender.CallAsync(HttpMethod.Put, route, new { enabled = true, endpoint = client.Endpoint });
            Assert.Equal("denied", denied.Str("permission"));
            Assert.False(denied!["enabled"]!.GetValue<bool>());
        }

        var hash = sender.AddMediaFile("films/feature.mp4", 410);
        await client.Admin.AddVersionAsync(video, hash);
        await ScanNewFileAsync(sender, library);
        var matches = await sender.WaitForMatchesAsync(source, 1);
        Assert.Equal("applied", matches["feature.mp4"].State);
        Assert.Equal("Harbor", PacanidoAdmin.Title(await sender.VideoOfAsync(library, "feature.mp4")));
        var status = await sender.CallAsync(HttpMethod.Get, route);
        Assert.False(status!["enabled"]!.GetValue<bool>());
        Assert.Equal(0, status["pending"]!.GetValue<int>());
        Assert.DoesNotContain(client.Requests, r => r.Path == WritePath);
        Assert.Equal(0, await HashScenario.CountedConfirmationsAsync(client.Share, await HashScenario.LiveAssociationAsync(client.Share, hash)));
    }

    [Fact]
    [Trait("Case", "M3-06")]
    [Trait("Case", "M3-07")]
    public async Task Opt_in_counts_present_files_across_servers_and_a_report_prevents_automatic_reentry()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        await client.Admin.SetMinimumConfirmationsAsync(2);
        using var supplier = await client.Share.AddMemberAsync(client.Admin, "contributor", "carla");
        using var first = await client.Share.AddMemberAsync(client.Admin, "reader", "rhea");
        using var second = await client.Share.AddMemberAsync(client.Admin, "reader", "sam");
        var key = (await first.CreateApiKeyAsync("Library", "read", "confirm")).Secret;
        using var api = new ContributionClient(client.Share, key);
        var video = (await client.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor" })))["v"];
        await using var sender = await PacanidoInstance.StartSenderAsync();
        var hash = sender.AddMediaFile("films/feature.mp4", 310);
        var version = await supplier.AddVersionAsync(video, hash);
        await supplier.AddVersionAsync(video, sender.AddMediaFile("films/removed.mp4", 311));
        await supplier.AddVersionAsync(video, sender.AddMediaFile("other/extra.mp4", 312));
        var library = await sender.AddLibraryAsync("films");
        var other = await sender.AddLibraryAsync("other");
        var source = (await sender.AddSourceAsync(client, key, [library, other])).Str("id");
        var route = Route(library, source);
        await sender.SettleAsync(3);
        var matches = await sender.WaitForMatchesAsync(source, 3);
        Assert.All(matches.Values, m => Assert.Equal("suggested", m.State));
        Assert.DoesNotContain(client.Requests, r => r.Path.Contains("/contributions/", StringComparison.Ordinal));
        Assert.False((await sender.CallAsync(HttpMethod.Get, route))!["enabled"]!.GetValue<bool>());
        await CheckAsync(0, "probable");

        // The initial pass must recheck the disk even if the scanner still knows the removed file.
        File.Delete(Path.Combine(sender.MediaDirectory, "films", "removed.mp4"));
        await EnableAsync(sender, route, client.Endpoint);
        await ExpectResultAsync(sender, route, "counted");
        Assert.False((await sender.CallAsync(HttpMethod.Get, Route(other, source)))!["enabled"]!.GetValue<bool>());
        Assert.Contains(client.Requests, r => r.Path == "/api/contributions/v1/records/batch" && r.Status == 200);
        Assert.Single(client.Requests, r => r.Path == WritePath);
        await CheckAsync(1, "probable");

        // A second pass on this installation uses its receipt. A fresh installation has no such cache.
        await DisableAsync(sender, route);
        await EnableAsync(sender, route, client.Endpoint);
        await ExpectResultAsync(sender, route, "already_counted");
        Assert.Single(client.Requests, r => r.Path == WritePath);
        await DisableAsync(sender, route);
        await FreshScanAsync(first, "already_counted");
        await CheckAsync(1, "probable");
        await FreshScanAsync(second, "counted");
        await CheckAsync(2, "exact");
        await first.ReportAsync(video, version, "Different cut.");
        await FreshScanAsync(first, "disputed");
        await CheckAsync(1, "probable");
        Assert.Equal(4, client.Requests.Count(r => r.Path == WritePath && r.Status == 200));
        Assert.DoesNotContain(client.Requests, r => r.Path.EndsWith("/confirmations", StringComparison.Ordinal));

        async Task FreshScanAsync(MemberClient member, string expected)
        {
            await using var fresh = await PacanidoInstance.StartSenderAsync();
            var folder = await fresh.AddLibraryAsync("copies");
            var secret = (await member.CreateApiKeyAsync("Source " + expected, "read", "confirm")).Secret;
            var id = (await fresh.AddSourceAsync(client, secret, [folder], autoApply: false)).Str("id");
            var settings = Route(folder, id);
            await EnableAsync(fresh, settings, client.Endpoint);
            fresh.AddMediaFile("copies/another.mp4", 310);
            await ScanNewFileAsync(fresh, folder);
            await ExpectResultAsync(fresh, settings, expected);
        }

        async Task CheckAsync(int total, string confidence)
        {
            var versions = (await api.GetAsync($"records/{video}")).Json["versions"]!.AsArray();
            Assert.Equal(3, versions.Count);
            foreach (var row in versions)
            {
                var expected = row.Str("id") == version ? total : 0;
                Assert.Equal(expected, row!["confirmations"]!.GetValue<int>());
                Assert.Equal(expected, row["automaticObservations"]?.GetValue<int>() ?? 0);
            }
            Assert.Equal(confidence, await HashScenario.LookupConfidenceAsync(api.Http, hash));
        }
    }

    private static async Task ScanNewFileAsync(PacanidoInstance sender, string library)
    {
        // The first scheduled scan can finish before the test adds the file. Request a normal scan
        // through the admin API so the next pass does not depend on the hourly schedule.
        await sender.CallAsync(HttpMethod.Post, $"admin/libraries/{library}/scan");
        await sender.SettleAsync(1);
    }

    private static string Route(string library, string source) => $"admin/libraries/{library}/references/{source}/match-observations";

    private static async Task EnableAsync(PacanidoInstance sender, string route, string endpoint)
    {
        var settings = await sender.CallAsync(HttpMethod.Put, route, new { enabled = true, endpoint });
        Assert.Equal("allowed", settings.Str("permission"));
        Assert.True(settings!["enabled"]!.GetValue<bool>());
    }

    private static async Task DisableAsync(PacanidoInstance sender, string route)
    {
        var settings = await sender.CallAsync(HttpMethod.Put, route, new { enabled = false });
        Assert.False(settings!["enabled"]!.GetValue<bool>());
        Assert.Equal(0, settings["pending"]!.GetValue<int>());
    }

    private static async Task ExpectResultAsync(PacanidoInstance sender, string route, string expected)
    {
        await PacanidoInstance.WaitAsync(async () =>
        {
            var status = (await sender.CallAsync(HttpMethod.Get, route))!;
            Assert.Null(status["error"]);
            if (status["lastAt"] is null || status["pending"]!.GetValue<int>() != 0)
            {
                return false;
            }
            Assert.Equal(1, status["results"]![expected]?.GetValue<int>() ?? 0);
            return true;
        }, $"the sender to report {expected}", TimeSpan.FromSeconds(60));
    }
}
