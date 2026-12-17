using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>Grouped administration settings, the append-only audit log, its retention, and the landing page.</summary>
public sealed class SettingsAndAuditTests(PostgresFixture postgres)
{
    private const string SmtpPassword = "smtp-password-for-tests-71";

    [Fact]
    public async Task Only_Administrators_read_and_change_settings_and_invalid_values_change_nothing()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var moderator = await share.AddMemberAsync(admin, "trusted_contributor", "mira");

        await moderator.ExpectStatusAsync(HttpMethod.Get, "/api/web/admin/settings", null, HttpStatusCode.Forbidden);
        await moderator.ExpectStatusAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new JsonObject { ["values"] = new JsonObject { ["share.name"] = "Taken" } }, HttpStatusCode.Forbidden);
        await moderator.ExpectStatusAsync(HttpMethod.Get, "/api/web/admin/audit", null, HttpStatusCode.Forbidden);

        var settings = await admin.GetAsync<SettingsDto>("/api/web/admin/settings");
        Assert.Equal(["general", "registration", "security", "email", "landing", "moderation", "contributions", "review", "archive", "member_profiles", "api_access", "audit"], settings.Groups.Select(g => g.Id));
        Assert.Equal(90, settings.Value("audit.retention_days")!.GetValue<int>());

        // One invalid value rejects the whole request.
        var error = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings", new JsonObject
        {
            ["values"] = new JsonObject { ["share.name"] = "Renamed", ["email.smtp.port"] = 70000, ["audit.retention_days"] = 0 },
        }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(["audit.retention_days", "email.smtp.port"], error.Fields!.Select(f => f.Field).Order(StringComparer.Ordinal));
        Assert.Equal(ShareScenario.ShareName, (await admin.GetAsync<SettingsDto>("/api/web/admin/settings")).Value("share.name")!.GetValue<string>());

        // Cross-setting rules: an enabled server needs a host and a sender.
        var incomplete = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new JsonObject { ["values"] = new JsonObject { ["email.smtp.enabled"] = true } }, HttpStatusCode.UnprocessableEntity);
        Assert.Contains(incomplete.Fields!, f => f.Field == "email.smtp.host" && f.Code == "required");
        Assert.Contains(incomplete.Fields!, f => f.Field == "email.smtp.sender" && f.Code == "required");
    }

    [Fact]
    public async Task Setting_changes_are_audited_with_before_and_after_and_secrets_never_leave_the_server()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();

        var changed = await admin.UpdateSettingsAsync(new JsonObject
        {
            ["share.name"] = "Late Archive",
            ["email.smtp.host"] = "mail.share.test",
            ["email.smtp.password"] = SmtpPassword,
            ["audit.retention_days"] = 30,
        });
        Assert.Equal(["audit.retention_days", "email.smtp.host", "email.smtp.password", "share.name"], changed.Changed!.Order(StringComparer.Ordinal));
        var password = changed.Groups.SelectMany(g => g.Settings).Single(s => s.Key == "email.smtp.password");
        Assert.True(password.Secret);
        Assert.True(password.IsSet);
        Assert.Null(password.Value);

        var page = await admin.AuditAsync("setting.changed");
        Assert.Equal(4, page.Items.Count);
        Assert.Equal(30, page.RetentionDays);
        var name = page.Items.Single(e => e.Subject!.Id == "share.name");
        Assert.Equal("administration", name.Category);
        Assert.Equal("web", name.Source);
        Assert.Equal(ShareScenario.AdministratorName, name.Actor!.Username);
        Assert.Null(name.ClientAddress);
        var change = Assert.Single(name.Changes!)!;
        Assert.Equal(ShareScenario.ShareName, change["before"]!.GetValue<string>());
        Assert.Equal("Late Archive", change["after"]!.GetValue<string>());

        // The retention change is itself logged.
        var retention = Assert.Single(page.Items.Single(e => e.Subject!.Id == "audit.retention_days").Changes!)!;
        Assert.Equal(90, retention["before"]!.GetValue<int>());
        Assert.Equal(30, retention["after"]!.GetValue<int>());

        var secret = Assert.Single(page.Items.Single(e => e.Subject!.Id == "email.smtp.password").Changes!)!;
        Assert.True(secret["redacted"]!.GetValue<bool>());
        Assert.Null(secret["after"]);

        // Resending the same secret is not a change.
        var resent = await admin.UpdateSettingsAsync(new JsonObject { ["email.smtp.password"] = SmtpPassword });
        Assert.Empty(resent.Changed!);

        // The plaintext appears nowhere: not in the settings table, the audit log, or any response.
        var stored = await share.QueryAsync(db => db.Database.SqlQueryRaw<string>("SELECT value::text AS \"Value\" FROM share_settings").ToListAsync());
        Assert.DoesNotContain(stored, v => v.Contains(SmtpPassword, StringComparison.Ordinal));
        var audit = await share.QueryAsync(db => db.Database.SqlQueryRaw<string>("SELECT coalesce(changes::text, '') AS \"Value\" FROM audit_log").ToListAsync());
        Assert.DoesNotContain(audit, v => v.Contains(SmtpPassword, StringComparison.Ordinal));
        Assert.DoesNotContain(SmtpPassword, await admin.Http.GetStringAsync("/api/web/admin/settings"), StringComparison.Ordinal);
        Assert.DoesNotContain(SmtpPassword, await admin.Http.GetStringAsync("/api/web/admin/audit"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Security_and_administration_events_are_recorded_and_filtered()
    {
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = ClientAddressStartupFilter.Install });
        var admin = await share.CompleteSetupAsync();
        Assert.Equal("setup.completed", Assert.Single((await admin.AuditAsync("setup.completed")).Items).Action);

        // Failed sign-ins: no actor, the client address, and the account only when it exists.
        foreach (var username in new[] { ShareScenario.AdministratorName, "nobody-here" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/web/session")
            {
                Content = JsonContent.Create(new { username, password = "wrong password for sure" }),
            };
            request.Headers.Add(ClientAddressStartupFilter.Header, "203.0.113.9");
            using var response = await share.NewMember().Http.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        var failures = await admin.AuditAsync("session.sign_in_failed");
        Assert.Equal(2, failures.Items.Count);
        Assert.All(failures.Items, e =>
        {
            Assert.Equal("security", e.Category);
            Assert.Equal("failure", e.Outcome);
            Assert.Null(e.Actor);
            Assert.Equal("203.0.113.9", e.ClientAddress);
        });
        Assert.Equal(ShareScenario.AdministratorName, failures.Items[1].Subject!.Label);
        Assert.Null(failures.Items[0].Subject);
        Assert.DoesNotContain("nobody-here", await admin.Http.GetStringAsync("/api/web/admin/audit"), StringComparison.Ordinal);

        // Invitations: issued with role and expiry, revoked; never with the address.
        var invitation = await admin.PostAsync<CreatedInvitationWithEmailDto>("/api/web/admin/invitations", new { role = "reader", email = "guest@example.org" });
        await admin.ExpectStatusAsync(HttpMethod.Post, $"/api/web/admin/invitations/{invitation.Id}/revoke", new { }, HttpStatusCode.NoContent);
        var invitations = await admin.AuditAsync("invitation.");
        Assert.Equal(2, invitations.Total);
        var older = await admin.GetAsync<AuditPageDto>($"/api/web/admin/audit?action=invitation.&limit=1&cursor={invitations.Items[0].Id}");
        Assert.Equal(2, older.Total);
        Assert.Equal("invitation.issued", Assert.Single(older.Items).Action);
        Assert.Equal(["invitation.revoked", "invitation.issued"], invitations.Items.Select(e => e.Action));
        Assert.All(invitations.Items, e => Assert.Equal(invitation.Id.ToString(), e.Subject!.Id));
        Assert.Equal("reader", invitations.Items[1].Details!["role"]!.GetValue<string>());
        Assert.DoesNotContain("guest@example.org", await admin.Http.GetStringAsync("/api/web/admin/audit"), StringComparison.Ordinal);

        // Document publication: revision numbers only, never the body.
        await admin.PublishDocumentAsync("community_rules", "Be kind to each other.");
        await admin.PublishDocumentAsync("community_rules", "Be kind and precise.", "read_only");
        var publications = await admin.AuditAsync("document.published");
        Assert.Equal([2, 1], publications.Items.Select(e => Assert.Single(e.Changes!)!["after"]!.GetValue<int>()));
        Assert.Equal(1, Assert.Single(publications.Items[0].Changes!)!["before"]!.GetValue<int>());
        Assert.Equal("read_only", publications.Items[0].Details!["acknowledgment"]!.GetValue<string>());
        Assert.DoesNotContain("Be kind", await admin.Http.GetStringAsync("/api/web/admin/audit"), StringComparison.Ordinal);

        // Filters and keyset paging.
        Assert.All((await admin.GetAsync<AuditPageDto>("/api/web/admin/audit?category=security")).Items, e => Assert.Equal("security", e.Category));
        Assert.All((await admin.GetAsync<AuditPageDto>($"/api/web/admin/audit?actor={ShareScenario.AdministratorName}")).Items,
            e => Assert.Equal(ShareScenario.AdministratorName, e.Actor!.Username));
        var all = await admin.GetAsync<AuditPageDto>("/api/web/admin/audit?limit=200");
        var seen = new List<long>();
        string? cursor = null;
        do
        {
            var page = await admin.GetAsync<AuditPageDto>($"/api/web/admin/audit?limit=2{(cursor is null ? "" : $"&cursor={cursor}")}");
            Assert.Equal(all.Items.Count, page.Total);
            Assert.True(page.Items.Count <= 2);
            seen.AddRange(page.Items.Select(e => e.Id));
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.Equal(all.Items.Select(e => e.Id), seen);
        await admin.ExpectStatusAsync(HttpMethod.Get, "/api/web/admin/audit?limit=500", null, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Entries_cannot_be_edited_or_deleted_and_expire_after_the_retention_period()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.UpdateSettingsAsync(new JsonObject { ["share.name"] = "Kept Archive" });
        var entry = (await admin.AuditAsync("setting.changed")).Items.Single();

        // No endpoint edits or deletes an entry.
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            using var response = await admin.SendAsync(method, $"/api/web/admin/audit/{entry.Id}", new { action = "x" });
            Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
            using var collection = await admin.SendAsync(method, "/api/web/admin/audit", new { action = "x" });
            Assert.Contains(collection.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        }

        // The database refuses updates even from the application's own account.
        var refused = await Assert.ThrowsAsync<PostgresException>(() => share.QueryAsync(db =>
            db.Database.ExecuteSqlRawAsync("UPDATE audit_log SET outcome = 'failure' WHERE id = {0}", entry.Id)));
        Assert.Contains("cannot be changed", refused.MessageText, StringComparison.Ordinal);
        // The one sanctioned update clears a stored client address and changes nothing else (account deletion).
        var security = await share.QueryAsync(db => db.Database.SqlQueryRaw<long>(
            "INSERT INTO audit_log (occurred_at, category, action, outcome, source, client_address) VALUES (now(), 'security', 'password.changed', 'success', 'web', '192.0.2.9') RETURNING id AS \"Value\"").ToListAsync());
        foreach (var sql in new[]
        {
            "UPDATE audit_log SET client_address = '192.0.2.10' WHERE id = {0}",
            "UPDATE audit_log SET client_address = NULL, outcome = 'failure' WHERE id = {0}",
        })
        {
            var changed = await Assert.ThrowsAsync<PostgresException>(() => share.QueryAsync(db => db.Database.ExecuteSqlRawAsync(sql, security[0])));
            Assert.Contains("cannot be changed", changed.MessageText, StringComparison.Ordinal);
        }
        Assert.Equal(1, await share.QueryAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE audit_log SET client_address = NULL WHERE id = {0}", security[0])));
        var again = await Assert.ThrowsAsync<PostgresException>(() => share.QueryAsync(db => db.Database.ExecuteSqlRawAsync(
            "UPDATE audit_log SET client_address = NULL WHERE id = {0}", security[0])));
        Assert.Contains("cannot be changed", again.MessageText, StringComparison.Ordinal);

        // Past the retention period the entry is hidden at once and removed by the daily cleanup.
        share.Clock.Advance(TimeSpan.FromDays(91));
        await admin.SignInAsync(ShareScenario.AdministratorName);
        Assert.DoesNotContain((await admin.AuditAsync()).Items, e => e.Id == entry.Id);
        Assert.Equal(0, (await admin.AuditAsync("setting.changed")).Total);
        Assert.True(await share.QueryAsync(db => db.Database.SqlQueryRaw<long>("SELECT id AS \"Value\" FROM audit_log WHERE id = {0}", entry.Id).AnyAsync()));

        await share.RunDueActionsAsync();
        Assert.False(await share.QueryAsync(db => db.Database.SqlQueryRaw<long>("SELECT id AS \"Value\" FROM audit_log WHERE id = {0}", entry.Id).AnyAsync()));
        Assert.Equal(1, await share.QueryAsync(db => db.Database.SqlQueryRaw<int>(
            "SELECT count(*)::int AS \"Value\" FROM scheduled_actions WHERE kind = 'audit_retention' AND state = 'pending'").SingleAsync()));
    }

    [Fact]
    public async Task The_landing_page_is_minimal_until_the_Administrator_chooses_what_it_shows()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.PublishDocumentAsync("community_description", "A share for late-night archivists.");
        await admin.PublishDocumentAsync("community_rules", "Be kind to each other.");
        await admin.PublishDocumentAsync("privacy_policy", "We keep only what the share needs.");

        var visitor = share.NewMember();
        var minimal = (await visitor.BootstrapAsync()).Landing;
        Assert.Null(minimal.Description);
        Assert.Empty(minimal.Documents);
        Assert.Null(minimal.Counts);
        await visitor.ExpectStatusAsync(HttpMethod.Get, "/api/web/documents/community_rules", null, HttpStatusCode.NotFound);

        await admin.UpdateSettingsAsync(new JsonObject
        {
            ["landing.show_description"] = true,
            ["landing.documents"] = new JsonArray("privacy_policy"),
            ["landing.counts"] = new JsonArray("videos", "members"),
        });
        var landing = (await visitor.BootstrapAsync()).Landing;
        Assert.Equal("A share for late-night archivists.", landing.Description);
        Assert.Equal("privacy_policy", Assert.Single(landing.Documents).Kind);
        Assert.Equal(0, landing.Counts!.Videos);
        Assert.Equal(1, landing.Counts.Members);
        Assert.Null(landing.Counts.People);
        Assert.Equal("We keep only what the share needs.", (await visitor.GetAsync<DocumentDto>("/api/web/documents/privacy_policy")).Body);
        await visitor.ExpectStatusAsync(HttpMethod.Get, "/api/web/documents/community_rules", null, HttpStatusCode.NotFound);

        var invalid = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new JsonObject { ["values"] = new JsonObject { ["landing.counts"] = new JsonArray("secrets") } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("landing.counts", Assert.Single(invalid.Fields!).Field);
    }
}
