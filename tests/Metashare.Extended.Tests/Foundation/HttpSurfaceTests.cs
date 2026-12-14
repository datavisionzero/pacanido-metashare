using System.Net;
using System.Net.Http.Json;
using System.Text;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Foundation;

public sealed class HttpSurfaceTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Health_and_readiness_report_the_setup_state()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var client = share.NewMember().Http;
        var health = await client.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        var ready = await client.GetFromJsonAsync<ReadinessDto>("/readyz", MemberClient.Json);
        Assert.Equal(("ready", "pending"), (ready!.Status, ready.Setup));

        var status = await share.RunCliAsync(["status", "--json"]);
        Assert.Equal(6, status.ExitCode);
        Assert.Contains("\"state\":\"awaiting_setup\"", status.Out, StringComparison.Ordinal);

        await share.CompleteSetupAsync();
        status = await share.RunCliAsync(["status"]);
        Assert.Equal(0, status.ExitCode);
        Assert.Contains("ready for sign-in", status.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_api_routes_and_bad_bodies_use_the_json_error_format()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var member = share.NewMember();
        Assert.Equal("not_found", (await member.FailAsync(HttpMethod.Get, "/api/web/nothing-here", null, HttpStatusCode.NotFound)).Code);

        using var malformed = new StringContent("{ not json", Encoding.UTF8, "application/json");
        using var response = await member.Http.PostAsync("/api/web/session", malformed);
        Assert.Equal("invalid_request", (await MemberClient.ReadError(response, HttpStatusCode.BadRequest)).Code);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
    }

    [Fact]
    public async Task Without_a_web_app_directory_the_apis_still_work()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var client = share.NewMember().Http;
        var page = await client.GetAsync("/catalog");
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        Assert.Contains("not installed", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/web/bootstrap")).StatusCode);
    }

    [Fact]
    public async Task The_built_web_app_is_served_with_a_fallback_to_index()
    {
        var root = Directory.CreateTempSubdirectory("metashare-web-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "assets"));
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "index.html"), "<!doctype html><title>Metashare</title>");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "assets", "app-1234.js"), "console.log('app');");
            await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
            {
                Settings = new Dictionary<string, string?> { ["WEB_ROOT"] = root.FullName },
            });
            var client = share.NewMember().Http;

            var route = await client.GetAsync("/catalog/videos/abc");
            Assert.Equal(HttpStatusCode.OK, route.StatusCode);
            Assert.Contains("<title>Metashare</title>", await route.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal("no-cache", route.Headers.CacheControl!.ToString());

            var asset = await client.GetAsync("/assets/app-1234.js");
            Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
            Assert.Contains("immutable", asset.Headers.CacheControl!.ToString(), StringComparison.Ordinal);

            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/nothing")).StatusCode);
            Assert.Equal("application/json; charset=utf-8", (await client.GetAsync("/api/web/nothing")).Content.Headers.ContentType!.ToString());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
