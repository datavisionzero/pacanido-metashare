using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>M1-01 and M1-07: initial setup through the web wizard and the CLI.</summary>
public sealed class M1SetupTests(PostgresFixture postgres)
{
    private static object SetupBody(string code, string username = ShareScenario.AdministratorName, object? settings = null) => new
    {
        setupCode = code,
        shareName = ShareScenario.ShareName,
        administrator = new { username, password = TestShare.PasswordFor(username), email = "founder@example.org" },
        settings,
    };

    [Fact]
    [Trait("Case", "M1-01")]
    public async Task Setup_creates_one_administrator_with_defaults_and_survives_restart_and_replay()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var visitor = share.NewMember();

        var before = await visitor.RefreshAsync();
        Assert.Equal("pending", before.Setup);
        Assert.Null(before.Share.Name);
        Assert.Null(before.Session);
        var readiness = await ReadinessAsync(visitor);
        Assert.Equal(("ready", "pending"), (readiness.Status, readiness.Setup));

        // Artwork stays disabled without object storage: asking for it fails and leaves setup pending.
        var artwork = await visitor.FailAsync(HttpMethod.Post, "/api/web/setup",
            SetupBody(TestShare.DefaultSetupCode, settings: new { artworkEnabled = true }), HttpStatusCode.UnprocessableEntity);
        Assert.Contains(artwork.Fields!, f => f is { Field: "settings.artworkEnabled", Code: "object_storage_required" });
        Assert.Equal("pending", (await visitor.RefreshAsync()).Setup);

        // Complete setup with the defaults. No SMTP or object storage is configured.
        var admin = await share.CompleteSetupAsync();
        var after = await admin.RefreshAsync();
        Assert.Equal("complete", after.Setup);
        Assert.Equal(new ShareDto(ShareScenario.ShareName, false, "invitation", "optional", false, false), after.Share);
        Assert.Equal("administrator", after.Session!.Member.Role);
        Assert.Equal("complete", (await ReadinessAsync(visitor)).Setup);

        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM members"));
        Assert.Equal("administrator", await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT role FROM members"));
        Assert.Equal("\"org.pacanido.standard\"", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            "SELECT value::text FROM share_settings WHERE key = 'profile.active_id'"));
        Assert.Equal("Standard", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            "SELECT name FROM profiles WHERE id = 'org.pacanido.standard'"));
        Assert.Equal("\"invitation\"", await SettingAsync(share, "registration.mode"));
        Assert.Equal("\"optional\"", await SettingAsync(share, "registration.email_policy"));
        Assert.Equal("false", await SettingAsync(share, "artwork.enabled"));
        Assert.True(await DatabaseSnapshot.ScalarAsync<bool>(share.Database,
            "SELECT code_hash IS NULL AND code_protected IS NULL AND completed_at IS NOT NULL FROM setup_state"));

        // The catalog is empty: every live collection returns no records, and no catalog rows exist.
        var key = await admin.CreateApiKeyAsync("Setup check");
        using (var api = share.NewApiClient(key.Secret))
        {
            var capabilities = await MemberClient.Read<CapabilitiesDto>(await api.GetAsync("v1/capabilities"));
            Assert.Equal(["hashLookup", "batchLookup", "catalog", "search"], capabilities.Capabilities);
            Assert.Equal(["*"], capabilities.Profiles);
            foreach (var collection in capabilities.Collections!)
            {
                var page = await SourceApi.CatalogAsync(api, new { collection, limit = 100 });
                Assert.Empty(page.Items);
                Assert.Null(page.NextCursor);
            }
        }
        foreach (var table in new[] { "records", "record_revisions", "video_versions", "hash_associations", "drafts", "submissions" })
        {
            Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM {table}"));
        }
        await admin.SendAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{key.Key.Id}");

        var configured = await DatabaseSnapshot.TakeAsync(share.Database);

        // Restart with the same database while the configured setup code is still present, then replay setup.
        await share.RestartAsync();
        visitor = share.NewMember();
        readiness = await ReadinessAsync(visitor);
        Assert.Equal(("ready", "complete"), (readiness.Status, readiness.Setup));

        var replay = await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/setup",
            SetupBody(TestShare.DefaultSetupCode, "intruder"), HttpStatusCode.Conflict);
        Assert.Equal("setup_complete", replay.Code);

        var cliReplay = await RunSetupInitAsync(share, TestShare.DefaultSetupCode, "intruder");
        Assert.Equal(3, cliReplay.ExitCode);
        Assert.Equal("setup_complete", ErrorCode(cliReplay));

        Assert.Equal(configured, await DatabaseSnapshot.TakeAsync(share.Database));
        var again = share.NewMember();
        Assert.Equal("administrator", (await again.SignInAsync(ShareScenario.AdministratorName)).Member.Role);
    }

    [Fact]
    [Trait("Case", "M1-07")]
    public async Task Guided_and_unattended_setup_apply_the_same_rules_and_defaults()
    {
        await using var guided = await TestShare.StartAsync(postgres);
        await using var unattended = await TestShare.StartAsync(postgres, new TestShareOptions { SetupCode = null });

        // Invalid codes fail on both paths and change nothing.
        var browser = guided.NewMember();
        Assert.Equal("invalid_setup_code", (await browser.FailAsync(HttpMethod.Post, "/api/web/setup",
            SetupBody("WRONG-CODE"), HttpStatusCode.Forbidden)).Code);
        Assert.Equal("invalid_setup_code", (await browser.FailAsync(HttpMethod.Post, "/api/web/setup",
            SetupBody(""), HttpStatusCode.Forbidden)).Code);
        var wrongCli = await RunSetupInitAsync(unattended, "WRONG-CODE");
        Assert.Equal(5, wrongCli.ExitCode);
        Assert.Equal("invalid_setup_code", ErrorCode(wrongCli));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(guided.Database, "SELECT count(*) FROM members"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(unattended.Database, "SELECT count(*) FROM members"));

        // A configured code is never revealed; a generated one is revealed only through `setup code` while pending.
        Assert.Equal(5, (await guided.RunCliAsync(["setup", "code"])).ExitCode);
        var reveal = await unattended.RunCliAsync(["setup", "code"]);
        Assert.Equal(0, reveal.ExitCode);
        var generatedCode = reveal.Out.Trim();
        Assert.Matches("^[A-HJ-NP-Z2-9]{5}(-[A-HJ-NP-Z2-9]{5}){3}$", generatedCode);
        var codeFile = Path.Combine(Path.GetTempPath(), $"metashare-code-{Guid.NewGuid():N}");
        try
        {
            var toFile = await unattended.RunCliAsync(["setup", "code", "--output-file", codeFile, "--json"]);
            Assert.Equal(0, toFile.ExitCode);
            Assert.DoesNotContain(generatedCode, toFile.Out, StringComparison.Ordinal);
            Assert.Equal(generatedCode, (await File.ReadAllTextAsync(codeFile)).Trim());
        }
        finally
        {
            File.Delete(codeFile);
        }

        // Equivalent inputs through both paths.
        using (var response = await browser.SendAsync(HttpMethod.Post, "/api/web/setup", SetupBody(TestShare.DefaultSetupCode)))
        {
            await MemberClient.Expect(response, HttpStatusCode.Created);
        }
        var cli = await RunSetupInitAsync(unattended, generatedCode);
        Assert.Equal(0, cli.ExitCode);
        using (var result = JsonDocument.Parse(cli.Out))
        {
            Assert.Equal("configured", result.RootElement.GetProperty("result").GetString());
            Assert.DoesNotContain(TestShare.PasswordFor(ShareScenario.AdministratorName), cli.Out, StringComparison.Ordinal);
        }

        // Both shares have the same administrator and the same settings in effect.
        const string comparable = """
            SELECT 'member|' || username || '|' || role || '|' || coalesce(email, '') FROM members
            UNION ALL SELECT 'setting|' || key || '|' || value::text FROM share_settings
            UNION ALL SELECT 'profile|' || id || '|' || definition::text FROM profiles
            ORDER BY 1
            """;
        var guidedState = await DatabaseSnapshot.TakeAsync(guided.Database, comparable);
        Assert.Equal(guidedState, await DatabaseSnapshot.TakeAsync(unattended.Database, comparable));
        Assert.Contains("setting|registration.mode|\"invitation\"", guidedState);
        Assert.Contains("setting|registration.email_policy|\"optional\"", guidedState);
        Assert.Contains("setting|artwork.enabled|false", guidedState);

        // The code is spent on both paths.
        Assert.Equal(3, (await unattended.RunCliAsync(["setup", "code"])).ExitCode);
        Assert.Equal(3, (await RunSetupInitAsync(unattended, generatedCode, "second")).ExitCode);
        Assert.Equal("setup_complete", (await browser.FailAsync(HttpMethod.Post, "/api/web/setup",
            SetupBody(TestShare.DefaultSetupCode, "second"), HttpStatusCode.Conflict)).Code);
    }

    [Fact]
    [Trait("Case", "M1-07")]
    public async Task Competing_valid_attempts_configure_the_share_once()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var webAttempts = Enumerable.Range(0, 4).Select(async i =>
        {
            using var browser = share.NewMember();
            using var response = await browser.SendAsync(HttpMethod.Post, "/api/web/setup", SetupBody(TestShare.DefaultSetupCode, $"web{i}"));
            return (int)response.StatusCode;
        });
        var cliAttempts = Enumerable.Range(0, 2).Select(async i =>
            (await RunSetupInitAsync(share, TestShare.DefaultSetupCode, $"cli{i}")).ExitCode switch
            {
                0 => 201,
                3 => 409,
                var other => other,
            });
        var outcomes = await Task.WhenAll(webAttempts.Concat(cliAttempts));

        Assert.Single(outcomes, o => o == 201);
        Assert.All(outcomes.Where(o => o != 201), o => Assert.Equal(409, o));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM members"));
        Assert.True(await DatabaseSnapshot.ScalarAsync<bool>(share.Database,
            "SELECT code_hash IS NULL AND completed_at IS NOT NULL FROM setup_state"));
        Assert.Equal("\"invitation\"", await SettingAsync(share, "registration.mode"));
        Assert.Equal("\"optional\"", await SettingAsync(share, "registration.email_policy"));
        Assert.Equal("false", await SettingAsync(share, "artwork.enabled"));
        Assert.Equal("setup_complete", (await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/setup",
            SetupBody(TestShare.DefaultSetupCode, "late"), HttpStatusCode.Conflict)).Code);
    }

    private static async Task<ReadinessDto> ReadinessAsync(MemberClient client) =>
        (await (await client.Http.GetAsync("/readyz")).Content.ReadFromJsonAsync<ReadinessDto>(MemberClient.Json))!;

    private static Task<string?> SettingAsync(TestShare share, string key) =>
        DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT value::text FROM share_settings WHERE key = '{key}'");

    /// <summary>Runs `setup init` with the settings in a file, the code in another file, and the password on standard input.</summary>
    private static async Task<CliRun> RunSetupInitAsync(TestShare share, string code, string username = ShareScenario.AdministratorName)
    {
        var directory = Directory.CreateTempSubdirectory("metashare-setup-");
        try
        {
            var input = Path.Combine(directory.FullName, "setup.json");
            var codeFile = Path.Combine(directory.FullName, "code");
            await File.WriteAllTextAsync(input, JsonSerializer.Serialize(new
            {
                shareName = ShareScenario.ShareName,
                administrator = new { username, email = "founder@example.org" },
            }));
            await File.WriteAllTextAsync(codeFile, code + "\n");
            return await share.RunCliAsync(
                ["setup", "init", "--input", input, "--setup-code-file", codeFile, "--admin-password-file", "-", "--json"],
                TestShare.PasswordFor(username) + "\n");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string? ErrorCode(CliRun run)
    {
        using var document = JsonDocument.Parse(run.Out);
        return document.RootElement.GetProperty("error").GetProperty("code").GetString();
    }
}
