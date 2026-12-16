using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Npgsql;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-10: the audit log is for Administrators only; it records credential recovery and setting changes without
/// secrets, document bodies, or lookup histories; security events carry the client address and no other stored record
/// does; deleted members are anonymized; retention is configurable with a 90-day default and enforced after downtime;
/// and no entry point edits or deletes a single entry.
/// </summary>
public sealed class M5AuditLogTests(PostgresFixture postgres)
{
    private const string Audit = "/api/web/admin/audit";
    private const string Marker = "203.0.113.77";

    [Fact]
    [Trait("Case", "M5-10")]
    public async Task Only_Administrators_read_the_audit_log()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        foreach (var member in new[] { world.Reader, world.Carla, moderator })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await member.SendAsync(HttpMethod.Get, Audit)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await share.NewMember().SendAsync(HttpMethod.Get, Audit)).StatusCode);
        using var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Everything", "read", "confirm", "contribute", "manage_submissions")).Secret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync("web/admin/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync("v1/admin/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync("contributions/v1/audit")).StatusCode);
        Assert.NotEmpty((await world.Admin.AuditAsync()).Items);
    }

    [Fact]
    [Trait("Case", "M5-10")]
    public async Task Credential_recovery_and_setting_changes_are_recorded_without_secrets_bodies_or_lookups()
    {
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = ClientAddressStartupFilter.Install });
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        foreach (var member in new[] { admin, world.Carla, world.Cleo, world.Reader })
        {
            member.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, Marker);
        }
        const string NewPassword = "a fresh passphrase after recovery";
        const string ConsolePassword = "the console sets this passphrase";
        const string SmtpPassword = "smtp-secret-never-logged";
        const string DocumentBody = "Treat every member with patience and respect.";

        var key = await world.Reader.CreateApiKeyAsync("Library");

        // Personal recovery codes, then a recovery with one of them from another address.
        var codes = await world.Reader.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = TestShare.PasswordFor("rhea") });
        var visitor = share.NewMember();
        visitor.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, "198.51.100.23");
        await visitor.PostAsync<JsonObject>("/api/web/password-recovery/code", new { username = "rhea", code = codes.RecoveryCodes[0], newPassword = NewPassword });

        // Emergency Administrator recovery on the server console.
        var run = await share.RunCliAsync(["admin", "recover", "--username", ShareScenario.AdministratorName, "--password-file", "-"], ConsolePassword + "\n");
        Assert.Equal(0, run.ExitCode);
        admin = share.NewMember();
        await admin.SignInAsync(ShareScenario.AdministratorName, ConsolePassword);
        admin.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, Marker);

        // Setting changes: a daily API limit, the retention period, and a secret.
        await admin.UpdateSettingsAsync(new JsonObject { ["api.daily_limit.contributor"] = 1000 });
        await admin.UpdateSettingsAsync(new JsonObject { ["api.daily_limit.contributor"] = 2000 });
        await admin.UpdateSettingsAsync(new JsonObject { ["audit.retention_days"] = 120 });
        await admin.UpdateSettingsAsync(new JsonObject
        {
            ["email.smtp.host"] = "smtp.example.org",
            ["email.smtp.sender"] = "share@example.org",
            ["email.smtp.username"] = "mailer",
            ["email.smtp.password"] = SmtpPassword,
        });
        await admin.PublishDocumentAsync("community_rules", DocumentBody);

        // Lookups add no audit entry.
        var entriesBefore = (await admin.GetAsync<AuditPageDto>($"{Audit}?limit=200")).Items.Count;
        var unknown = PacanidoFixture.NewUnknownOsHash();
        using (var api = share.NewApiClient(key.Secret))
        {
            api.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, Marker);
            Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, unknown)).Status);
            using var batch = await api.PostAsJsonAsync("v1/lookup/batch", new { items = new[] { new { id = 1, hashes = new { oshash = unknown } } } });
            Assert.Equal(HttpStatusCode.OK, batch.StatusCode);
        }
        var page = await admin.GetAsync<AuditPageDto>($"{Audit}?limit=200");
        Assert.Equal(entriesBefore, page.Items.Count);

        // Credential recovery: the event, its method, and the address, never the code or the password.
        var generated = Assert.Single(page.Items, e => e.Action == "password.recovery_codes_generated");
        Assert.Equal(("security", Marker), (generated.Category, generated.ClientAddress));
        var recovered = Assert.Single(page.Items, e => e.Action == "password.recovered");
        Assert.Equal(("security", "success", "198.51.100.23"), (recovered.Category, recovered.Outcome, recovered.ClientAddress));
        Assert.Equal("rhea", recovered.Subject!.Label);
        Assert.NotNull(recovered.Details!["method"]);
        var console = Assert.Single(page.Items, e => e.Action == "admin.recovered");
        Assert.Equal(("security", "cli"), (console.Category, console.Source));
        Assert.Null(console.Actor);
        Assert.Null(console.ClientAddress);

        // Setting changes with before and after values; the secret only as changed.
        var limits = page.Items.Where(e => e.Action == "setting.changed" && e.Subject!.Id == "api.daily_limit.contributor").ToList();
        Assert.Equal([(1000, 2000), (10000, 1000)], limits.Select(e => (Before(e), After(e))));
        var retention = Assert.Single(page.Items, e => e.Action == "setting.changed" && e.Subject!.Id == "audit.retention_days");
        Assert.Equal((90, 120), (Before(retention), After(retention)));
        var secret = Assert.Single(page.Items, e => e.Action == "setting.changed" && e.Subject!.Id == "email.smtp.password");
        Assert.True(Assert.Single(secret.Changes!)!["redacted"]!.GetValue<bool>());
        var document = Assert.Single(page.Items, e => e.Action == "document.published");
        var revision = Assert.Single(document.Changes!)!;
        Assert.Equal(1, revision["after"]!.GetValue<int>());
        Assert.Null(revision["before"]);

        // Administrative entries never carry an address; every web security event does.
        Assert.All(page.Items.Where(e => e.Category == "administration"), e => Assert.Null(e.ClientAddress));
        Assert.All(page.Items.Where(e => e.Category == "security" && e.Source != "cli"), e => Assert.NotNull(e.ClientAddress));

        var text = await admin.Http.GetStringAsync($"{Audit}?limit=200");
        var stored = (await StateInspection.DumpTablesAsync(share.Database))["audit_log"];
        foreach (var forbidden in new[] { codes.RecoveryCodes[0], NewPassword, ConsolePassword, SmtpPassword, DocumentBody, key.Secret, unknown, "v1/lookup" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(forbidden, stored, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    [Trait("Case", "M5-10")]
    public async Task The_client_address_is_stored_on_security_events_and_in_no_other_column_or_record()
    {
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = ClientAddressStartupFilter.Install });

        // Schema: one column holds an address, and a check constraint limits it to security events.
        var columns = await DatabaseSnapshot.TakeAsync(share.Database, """
            SELECT table_name || '.' || column_name FROM information_schema.columns
            WHERE table_schema = 'public' AND (
                data_type IN ('inet', 'cidr', 'macaddr', 'macaddr8')
                OR column_name ~ '(^|_)(ip|ips|ip_address|ipaddr|client_address|remote_address|remote_ip|forwarded|forwarded_for|user_agent)($|_)')
            ORDER BY 1
            """);
        Assert.Equal(["audit_log.client_address"], columns);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => M2Scenario.ExecuteAsync(share.Database, """
            INSERT INTO audit_log (occurred_at, category, action, outcome, source, client_address)
            VALUES (now(), 'administration', 'setting.changed', 'success', 'web', '192.0.2.1')
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);

        // Behaviour: every kind of request from one address leaves it in security events only.
        var admin = await share.CompleteSetupAsync();
        admin.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, Marker);
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        carla.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, Marker);
        var ids = await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor at dusk" }));
        await admin.AddVersionAsync(ids["v"], HashScenario.Hash(4001));
        await carla.SubmitForReviewAsync(M2Scenario.Create("p", "video", new { title = "Quay at dawn" }));
        await carla.GetAsync<JsonObject>("/api/web/catalog/videos");
        await carla.GetAsync<JsonObject>("/api/web/statistics/community");
        await admin.UpdateSettingsAsync(new JsonObject { ["share.name"] = "Harbor Archive" });
        using (var failed = new HttpRequestMessage(HttpMethod.Post, "/api/web/session") { Content = JsonContent.Create(new { username = "carla", password = "not the password at all" }) })
        {
            failed.Headers.Add(ClientAddressStartupFilter.Header, Marker);
            Assert.Equal(HttpStatusCode.Unauthorized, (await share.NewMember().Http.SendAsync(failed)).StatusCode);
        }
        await ChangePasswordAsync(carla, new { currentPassword = TestShare.PasswordFor("carla"), newPassword = "carla has a new passphrase" });
        using (var api = share.NewApiClient((await admin.CreateApiKeyAsync("Library", "read", "contribute")).Secret))
        {
            api.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, Marker);
            Assert.Equal(HttpStatusCode.OK, (await SourceApi.LookupAsync(api, HashScenario.Hash(4001))).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, PacanidoFixture.NewUnknownOsHash())).Status);
            (await api.GetAsync("contributions/v1/capabilities")).Dispose();
        }

        // A successful sign-in from the same address is routine activity: it starts a session and records no address.
        using (var signIn = new HttpRequestMessage(HttpMethod.Post, "/api/web/session") { Content = JsonContent.Create(new { username = "carla", password = "carla has a new passphrase" }) })
        {
            signIn.Headers.Add(ClientAddressStartupFilter.Header, Marker);
            using var signedIn = await share.NewMember().Http.SendAsync(signIn);
            Assert.True(signedIn.IsSuccessStatusCode, $"Sign-in answered {signedIn.StatusCode}.");
        }

        var tables = await StateInspection.DumpTablesAsync(share.Database);
        var holding = tables.Where(t => t.Value.Contains(Marker, StringComparison.Ordinal)).Select(t => t.Key).ToList();
        Assert.Equal(["audit_log"], holding);
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM audit_log WHERE client_address IS NOT NULL AND category <> 'security'"));
        Assert.True(await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM audit_log WHERE client_address = '{Marker}'") >= 2);
        // The address is visible to Administrators only, in the audit log.
        var page = await admin.GetAsync<AuditPageDto>($"{Audit}?category=security");
        Assert.Contains(page.Items, e => e.Action == "session.sign_in_failed" && e.ClientAddress == Marker);
        Assert.Contains(page.Items, e => e.Action == "password.changed" && e.ClientAddress == Marker);
        Assert.DoesNotContain(Marker, await carla.Http.GetStringAsync("/api/web/account"), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M5-10")]
    public async Task Entries_about_a_deleted_member_show_Deleted_User_without_identifiers()
    {
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = ClientAddressStartupFilter.Install });
        var admin = await share.CompleteSetupAsync();
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        var cassId = (await cass.GetAsync<AccountDto>("/api/web/account")).Id;
        cass.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, Marker);
        await cass.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = TestShare.PasswordFor("cass") });
        await admin.ChangeRoleAsync(cassId, "trusted_contributor");
        // A failed sign-in names the account without a verified actor.
        using (var failed = new HttpRequestMessage(HttpMethod.Post, "/api/web/session") { Content = JsonContent.Create(new { username = "cass", password = "not the password at all" }) })
        {
            failed.Headers.Add(ClientAddressStartupFilter.Header, Marker);
            Assert.Equal(HttpStatusCode.Unauthorized, (await share.NewMember().Http.SendAsync(failed)).StatusCode);
        }
        // An Administrator's own security event from another address is not the deleted member's identifier.
        const string AdministratorAddress = "192.0.2.44";
        admin.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, AdministratorAddress);
        await admin.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = TestShare.PasswordFor(admin.Username) });
        Assert.Equal(2L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM audit_log WHERE client_address = '{Marker}'"));

        // The deletion preview names the addresses among the removed data.
        var preview = await cass.GetAsync<JsonObject>("/api/web/account/deletion");
        Assert.Contains(preview["removed"]!.AsArray(), item => item!.GetValue<string>().StartsWith("IP addresses", StringComparison.Ordinal));
        await cass.RequestDeletionAsync();
        Assert.Equal(3L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM audit_log WHERE client_address = '{Marker}'"));
        share.Clock.Advance(TimeSpan.FromDays(15));
        await share.RunDueActionsAsync();
        await admin.SignInAsync(admin.Username);

        // Final deletion removed the address from every one of the member's security events, and only there.
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM audit_log WHERE client_address = '{Marker}'"));
        Assert.Equal(1L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM audit_log WHERE client_address = '{AdministratorAddress}'"));

        var page = await admin.GetAsync<AuditPageDto>($"{Audit}?limit=200");
        var aboutCass = page.Items.Where(e => e.Action is "password.recovery_codes_generated" or "member.role_changed" or "account.deletion_requested" or "account.deleted" or "session.sign_in_failed"
            && e.Subject?.Label != admin.Username).ToList();
        Assert.Equal(5, aboutCass.Count);
        Assert.All(aboutCass, e => Assert.Equal(new AuditSubjectDto("member", null, "Deleted User"), e.Subject));
        Assert.Contains(page.Items, e => e.Actor is { Username: "Deleted User", Deleted: true });
        var text = JsonSerializer.Serialize(page);
        Assert.DoesNotContain(cassId.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"cass\"", text, StringComparison.Ordinal);
        // The username filter finds nothing for the deleted account.
        Assert.Empty((await admin.GetAsync<AuditPageDto>($"{Audit}?actor=cass")).Items);
        Assert.Empty((await admin.GetAsync<AuditPageDto>($"{Audit}?account=cass")).Items);
    }

    [Fact]
    [Trait("Case", "M5-10")]
    public async Task Retention_defaults_to_90_days_is_configurable_and_is_enforced_after_downtime()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        Assert.Equal(90, (await admin.AuditAsync()).RetentionDays);
        await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings", new { values = new JsonObject { ["audit.retention_days"] = 0 } }, HttpStatusCode.UnprocessableEntity);

        await admin.UpdateSettingsAsync(new JsonObject { ["audit.retention_days"] = 30 });
        var change = Assert.Single((await admin.AuditAsync("setting.changed")).Items, e => e.Subject!.Id == "audit.retention_days");
        Assert.Equal((90, 30), (Before(change), After(change)));
        Assert.Equal(30, (await admin.AuditAsync()).RetentionDays);

        await share.AdvanceAsync(TimeSpan.FromDays(20), admin);
        await admin.UpdateSettingsAsync(new JsonObject { ["share.name"] = "Kept Archive" });
        var newer = Assert.Single((await admin.AuditAsync("setting.changed")).Items, e => e.Subject!.Id == "share.name").Id;

        // The share is down for 15 days. After the restart the overdue cleanup removes what passed 30 days, measured
        // from each event, and keeps the newer entry.
        share.Clock.Advance(TimeSpan.FromDays(15));
        await share.RestartAsync();
        await share.RunDueActionsAsync();
        Assert.False(await ExistsAsync(share, change.Id));
        Assert.True(await ExistsAsync(share, newer));
        Assert.Equal(1L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM scheduled_actions WHERE kind = 'audit_retention' AND state = 'pending'"));
        var admin2 = share.NewMember();
        await admin2.SignInAsync(ShareScenario.AdministratorName);
        var visible = (await admin2.AuditAsync()).Items;
        Assert.DoesNotContain(visible, e => e.Id == change.Id);
        Assert.Contains(visible, e => e.Id == newer);
    }

    [Fact]
    [Trait("Case", "M5-10")]
    public async Task No_web_API_or_CLI_entry_point_edits_or_deletes_a_single_entry()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.UpdateSettingsAsync(new JsonObject { ["share.name"] = "Kept Archive" });
        var entry = (await admin.AuditAsync("setting.changed")).Items.Single();
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete, HttpMethod.Post })
        {
            foreach (var path in new[] { $"{Audit}/{entry.Id}", Audit, $"{Audit}/{entry.Id}/delete" })
            {
                using var response = await admin.SendAsync(method, path, new { action = "x", outcome = "failure" });
                Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
            }
        }
        using (var api = share.NewApiClient((await admin.CreateApiKeyAsync("Everything", "read", "confirm", "contribute", "manage_submissions")).Secret))
        {
            foreach (var path in new[] { $"v1/audit/{entry.Id}", $"contributions/v1/audit/{entry.Id}" })
            {
                using var delete = await api.DeleteAsync(path);
                Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
            }
        }
        var help = await share.RunCliAsync(["--help"]);
        Assert.DoesNotContain("audit", help.Out + help.Error, StringComparison.OrdinalIgnoreCase);
        // None of the eight commands offers to change or remove audit entries, and no audit command exists.
        string[][] commands = [["setup", "code"], ["setup", "init"], ["status"], ["version"], ["backup", "create"], ["backup", "verify"], ["backup", "restore"], ["admin", "recover"]];
        foreach (var command in commands)
        {
            var text = await share.RunCliAsync([.. command, "--help"]);
            Assert.True(text.ExitCode == 0, $"{string.Join(' ', command)} --help exited {text.ExitCode}.");
            Assert.DoesNotMatch(@"(?is)(delete|edit|remove|purge|change)\W+(an?\W+|the\W+)?audit|audit\W+(log\W+)?(entr\w*\W+)?(delete|edit|remove|purge)", text.Out + text.Error);
        }
        foreach (var unknown in new[] { new[] { "audit" }, ["audit", "delete"], ["admin", "audit"] })
        {
            Assert.NotEqual(0, (await share.RunCliAsync(unknown)).ExitCode);
        }
        Assert.Equal(JsonSerializer.Serialize(entry), JsonSerializer.Serialize((await admin.AuditAsync("setting.changed")).Items.Single()));
    }

    private static async Task ChangePasswordAsync(MemberClient member, object body)
    {
        using var response = await member.SendAsync(HttpMethod.Put, "/api/web/account/password", body);
        Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
    }

    private static int Before(AuditEntryDto entry) => Assert.Single(entry.Changes!)!["before"]!.GetValue<int>();

    private static int After(AuditEntryDto entry) => Assert.Single(entry.Changes!)!["after"]!.GetValue<int>();

    private static async Task<bool> ExistsAsync(TestShare share, long id) =>
        await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM audit_log WHERE id = {id}") == 1;
}
