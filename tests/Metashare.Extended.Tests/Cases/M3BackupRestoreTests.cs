using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Backup;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-17: back up an active share while it serves requests, verify the file, and restore it into a fresh environment
/// without further key material. Setup stays closed; 2FA, SMTP settings, the profile, records, and their associations
/// survive; restored sessions fail; keys are revoked by default and survive with the keep option; only Administrators
/// sign in until one reopens the share; a non-empty target needs confirmation; a backup from a newer version is rejected.
/// </summary>
public sealed class M3BackupRestoreTests(PostgresFixture postgres)
{
    private const string SmtpPassword = "relay passphrase for the share";

    /// <summary>A populated share: members with 2FA, SMTP settings, records, submissions, notifications, timers, and keys.</summary>
    private sealed record World(
        MemberClient Admin,
        TestAuthenticator AdminFactor,
        MemberClient Maya,
        TestAuthenticator MayaFactor,
        MemberClient Carla,
        MemberClient Rhea,
        string AdminKey,
        string RheaKey,
        string VideoId,
        Guid PendingSubmission,
        Guid CorrectionSubmission,
        string HiddenPersonId);

    private static async Task<World> PopulateAsync(TestShare share)
    {
        var admin = await share.CompleteSetupAsync();
        var adminFactor = await admin.EnrollTwoFactorAsync(share);
        await admin.UpdateSettingsAsync(new JsonObject
        {
            ["email.smtp.enabled"] = true,
            ["email.smtp.host"] = "mail.share.test",
            ["email.smtp.port"] = 2525,
            ["email.smtp.security"] = "none",
            ["email.smtp.username"] = "night-archive",
            ["email.smtp.password"] = SmtpPassword,
            ["email.smtp.sender"] = "share@example.org",
        });
        await admin.PostAsync<JsonObject>("/api/web/admin/settings/email/test", new { recipient = "founder@example.org" });

        var maya = await share.AddModeratorAsync(admin, "maya");
        var mayaFactor = await maya.EnrollTwoFactorAsync(share);
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        // Every merged M3 strand leaves real rows: profile revisions and a draft, external IDs, confirmations, reports,
        // blocks, archivals, an archival request's claim, and a merge.
        await admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive");
        await admin.StartProfileDraftAsync();
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Lighthouse keeper", externalId1 = "tt0700001", tagIds = new[] { "t2" } }),
            M2Scenario.Create("p", "person", new { name = "Ada Keeper", externalId1 = "nm0700001" }),
            M2Scenario.Create("gone", "person", new { name = "Wren Archer" }),
            M2Scenario.Create("asked", "person", new { name = "Yara Quill" }),
            M2Scenario.Create("t1", "tag", new { name = "Harbors" }),
            M2Scenario.Create("t2", "tag", new { name = "Ports" }));
        var (versionStatus, _, _) = await admin.AddVersionAsync(ids["v"], new { oshash = PacanidoFixture.KnownOsHash, label = "1080p" });
        Assert.Equal(HttpStatusCode.Created, versionStatus);
        var knownVersion = (await rhea.VisibleVersionsAsync(ids["v"]))!.Single().Id;
        await maya.ConfirmAsync(ids["v"], knownVersion);
        var reported = await carla.AddVersionAsync(ids["v"], HashScenario.Hash(701));
        await maya.ReportAsync(ids["v"], reported, "This file is a different film.");
        var collided = await carla.AddVersionAsync(ids["v"], HashScenario.Hash(702));
        await maya.ReportAsync(ids["v"], collided, "Known collision.");
        await admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(702)),
            new { decision = "block", reason = "Known collision of two films.", expectArchival = false });
        await maya.ArchiveAsync(ids["gone"], "Placeholder entry.");
        await carla.RequestArchivalAsync(ids["asked"]);
        var merge = await maya.PostAsync<JsonObject>("/api/web/review/merges/preview", new { survivorId = ids["t1"], retiredId = ids["t2"] });
        await M2Scenario.ReadCreatedAsync<JsonObject>(await maya.SendAsync(HttpMethod.Post, "/api/web/review/merges", new
        {
            survivorId = ids["t1"],
            retiredId = ids["t2"],
            reason = "Same tag twice.",
            previewToken = merge["previewToken"]!.GetValue<string>(),
        }));
        var pending = await carla.SubmitForReviewAsync(M2Scenario.Edit(ids["v"], "video", 2, new { title = "Lighthouse keepers", externalId1 = "tt0700001", tagIds = new[] { ids["t1"] } }));
        var correction = await carla.SubmitForReviewAsync(M2Scenario.Create("n", "video", new { title = "Harbour lights" }));
        await maya.RequestChangesAsync(correction, 1, "Add the release year.");
        // Content reports: one decided with a restriction, one catalog report and one profile report still open.
        var hidden = await rhea.ReportRecordAsync(ids["p"], "This person record is spam.");
        await rhea.ReportRecordAsync(ids["v"], "The title is misspelled on purpose.");
        await rhea.ReportProfileAsync("carla");
        await maya.DecideAsync(hidden["subjectKey"]!.GetValue<string>(), "hide", "Spam record.");

        var adminKey = await admin.CreateApiKeyAsync("Admin tools");
        var rheaKey = await rhea.CreateApiKeyAsync("Library");
        Assert.Equal(IntegrationScenario.AllOk, await share.SourceApiAsync(rheaKey.Secret));
        return new World(admin, adminFactor, maya, mayaFactor, carla, rhea, adminKey.Secret, rheaKey.Secret, ids["v"], pending, correction, ids["p"]);
    }

    /// <summary>Members keep using the share while the backup runs: reads, drafts, source API calls, and notices.</summary>
    private static async Task GenerateTrafficAsync(TestShare share, World world, CancellationToken stop)
    {
        async Task Loop(Func<int, Task> step)
        {
            for (var i = 0; !stop.IsCancellationRequested; i++)
            {
                await step(i);
            }
        }
        await Task.WhenAll(
            Loop(async i =>
            {
                var draft = await world.Carla.CreateDraftAsync(CatalogScenario.NewVideo($"Traffic draft {i}", $"t{i}"));
                if (i % 2 == 0)
                {
                    (await world.Carla.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{draft.Id}")).Dispose();
                }
            }),
            Loop(async _ => await world.Rhea.RecordAsync(world.VideoId)),
            Loop(async _ => await share.SourceApiAsync(world.RheaKey)),
            Loop(async _ => await world.Carla.NoticesAsync()));
    }

    [Fact]
    [Trait("Case", "M3-17")]
    public async Task A_backup_taken_under_load_restores_into_a_fresh_environment_with_sessions_ended_keys_revoked_and_administrators_only()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        var world = await PopulateAsync(share);
        using var directory = new BackupDirectory();

        // The backup runs while four members keep the share busy; the share stays online.
        using var stop = new CancellationTokenSource();
        var traffic = GenerateTrafficAsync(share, world, stop.Token);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        var (busyPath, busyResult) = await share.CreateBackupAsync(directory);
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        await stop.CancelAsync();
        await traffic;
        Assert.Equal(HttpStatusCode.OK, await world.Rhea.OrdinaryStatusAsync());

        var verify = await OperatorCli.RunAsync(share.Database, ["backup", "verify", busyPath, "--sha256", busyResult["sha256"]!.GetValue<string>(), "--json"]);
        Assert.True(verify.ExitCode == 0, verify.Out + verify.Error);
        Assert.Equal((true, true), (verify.Json["intact"]!.GetValue<bool>(), verify.Json["restorable"]!.GetValue<bool>()));
        Assert.Equal(busyResult["rows"]!.GetValue<long>(), verify.Json["rows"]!.GetValue<long>());
        Assert.Empty(verify.Json["pendingMigrations"]!.AsArray());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(busyPath));
        }

        // The snapshot taken under load is consistent: it loads with every constraint checked, and each table holds
        // exactly the rows the manifest counted, plus the restore's own audit entry and its image check.
        var busyTarget = await postgres.CreateDatabaseAsync();
        await BackupScenario.RestoreAsync(busyTarget, busyPath);
        var busyManifest = BackupScenario.ReadManifest(busyPath);
        var counts = await BackupScenario.CountsAsync(busyTarget, busyManifest.Tables.Select(t => t.Table));
        Assert.All(busyManifest.Tables, t => Assert.Equal((t.Table, t.Rows + (t.Table is "audit_log" or "scheduled_actions" ? 1 : 0)), (t.Table, counts[t.Table])));

        // A quiet backup restores into a fresh environment exactly: every included table is identical, apart from the
        // revocation of keys, the review state, and the restore's own audit entry.
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var (path, _) = await share.CreateBackupAsync(directory);
        var before = await BackupScenario.DigestAsync(share.Database);
        var target = await postgres.CreateDatabaseAsync();
        var restored = await BackupScenario.RestoreAsync(target, path, share.Clock);
        Assert.Equal((false, 2L, 0L, "administrators_only"), (
            restored["replacedExisting"]!.GetValue<bool>(),
            restored["apiKeysRevoked"]!.GetValue<long>(),
            restored["apiKeysKept"]!.GetValue<long>(),
            restored["access"]!.GetValue<string>()));
        Assert.Empty(restored["migrationsApplied"]!.AsArray());
        // Sessions are never in the file; the report counts the sessions the backed-up share had, all of them ended.
        var sessionsInBackup = BackupScenario.ReadManifest(path).ExcludedTables.Single(e => e.Table == "sessions").Rows;
        Assert.True(sessionsInBackup >= 4);
        Assert.Equal(sessionsInBackup, restored["sessionsEnded"]!.GetValue<long>());
        Assert.Equal(["end_sessions", "revoke_api_keys", "enter_review", "audit", "images", "rebuild_hash_index"], restored["postRestoreSteps"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Equal(before, await BackupScenario.DigestAsync(target));
        string[] strandTables = ["profile_revisions", "profile_drafts", "record_external_ids", "hash_confirmations", "hash_reports", "hash_blocks",
            "record_archivals", "request_claims", "record_merges", "record_revisions", "record_links", "video_versions",
            "content_reports", "content_decisions", "content_restrictions"];
        Assert.All(strandTables, t => Assert.False(before[t].StartsWith("0:", StringComparison.Ordinal), $"{t} has no rows to compare"));
        Assert.Equal("3|1|1", await DatabaseSnapshot.ScalarAsync<string>(target,
            "SELECT (SELECT count(*) FROM content_reports) || '|' || (SELECT count(*) FROM content_decisions) || '|' || (SELECT count(*) FROM content_restrictions WHERE lifted_at IS NULL)"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(target, "SELECT count(*) FROM sessions"));

        // The fresh environment starts on the restored database with its own server and no key material of its own.
        var restoredMail = new RecordingEmailTransport();
        await using var fresh = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            Database = target,
            StartAt = share.Clock.GetUtcNow().AddMinutes(5),
            ConfigureServices = restoredMail.Install,
        });

        // Setup stays closed.
        Assert.Equal("complete", (await fresh.NewMember().RefreshAsync()).Setup);
        Assert.Equal(3, (await fresh.RunCliAsync(["setup", "init", "--setup-code-file", "-", "--share-name", "Other", "--json"], TestShare.DefaultSetupCode)).ExitCode);

        // Restored sessions and keys fail; nothing regains access automatically.
        Assert.Equal(HttpStatusCode.Unauthorized, await fresh.WithCookiesOf(world.Admin).OrdinaryStatusAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await fresh.WithCookiesOf(world.Rhea).OrdinaryStatusAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await fresh.KeyStatusAsync(world.AdminKey));
        Assert.Equal(HttpStatusCode.Unauthorized, await fresh.KeyStatusAsync(world.RheaKey));

        // Only Administrators can sign in: others are refused even with the right password.
        Assert.Equal((HttpStatusCode.Forbidden, RestoreReviewCheck.Code), await fresh.TrySignInAsync("rhea"));
        Assert.Equal((HttpStatusCode.Forbidden, RestoreReviewCheck.Code), await fresh.TrySignInAsync("carla"));
        Assert.Equal((HttpStatusCode.Forbidden, RestoreReviewCheck.Code), await fresh.TrySignInAsync("maya"));

        // The Administrator completes 2FA with the restored authenticator: the key ring came back with the backup.
        var admin = fresh.NewMember();
        var adminFactor = new TestAuthenticator(world.AdminFactor.Secret, world.AdminFactor.BackupCodes, fresh);
        var session = await admin.SignInWithTwoFactorAsync("founder", adminFactor);
        Assert.Equal("administrator", session.Member.Role);
        var review = await admin.GetAsync<JsonObject>("/api/web/admin/restore-review");
        Assert.True(review["underReview"]!.GetValue<bool>());
        // The banner learns from the review state whether keys were kept, without reading the audit log.
        Assert.Equal(0, review["apiKeysKept"]!.GetValue<long>());
        Assert.Equal(BackupScenario.ReadManifest(path).CreatedAt, review["backupCreatedAt"]!.GetValue<DateTimeOffset>());

        // Content and profile reports follow the review access rule: the Administrator handles both queues, while the
        // restored session of a reporter fails like every other member endpoint.
        Assert.Single((await admin.GetAsync<JsonObject>("/api/web/review/content-reports"))["items"]!.AsArray());
        Assert.Single((await admin.GetAsync<JsonObject>("/api/web/admin/profile-reports"))["items"]!.AsArray());
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.WithCookiesOf(world.Rhea).SendAsync(HttpMethod.Get, "/api/web/content-reports")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.WithCookiesOf(world.Rhea).SendAsync(HttpMethod.Post, "/api/web/content-reports",
            new { kind = "record", recordId = world.VideoId, explanation = "Reported during review." })).StatusCode);

        // SMTP settings are intact and the encrypted password still decrypts.
        var settings = await admin.GetAsync<SettingsDto>("/api/web/admin/settings");
        var smtp = settings.Groups.SelectMany(g => g.Settings).ToDictionary(s => s.Key);
        Assert.Equal("mail.share.test", smtp["email.smtp.host"].Value!.GetValue<string>());
        Assert.True(smtp["email.smtp.password"].IsSet);
        await admin.PostAsync<JsonObject>("/api/web/admin/settings/email/test", new { recipient = "founder@example.org" });
        Assert.Equal(SmtpPassword, Assert.Single(restoredMail.Servers).Password);

        // Records, links, open submissions, timers, and notices are intact.
        Assert.Equal("Lighthouse keeper", (await admin.RecordAsync(world.VideoId))["title"]!.GetValue<string>());
        Assert.Equal([world.VideoId], await M2Scenario.LockedRecordsAsync(fresh, world.PendingSubmission));
        var due = await ReviewScenario.PendingDueAsync(fresh, world.CorrectionSubmission);
        Assert.Contains("submission.correction_closure", due.Keys);

        // New members cannot join during the review.
        var invitation = await admin.InviteAsync("reader");
        using (var joining = fresh.NewMember())
        {
            var refused = await joining.FailAsync(HttpMethod.Post, "/api/web/registration",
                new { invitationToken = invitation.Token, username = "nora", password = TestShare.PasswordFor("nora") }, HttpStatusCode.Forbidden);
            Assert.Equal(RestoreReviewCheck.Code, refused.Code);
        }

        // An Administrator reopens the share; a second reopening is a conflict; other members sign in again.
        var reopened = await admin.PostAsync<JsonObject>("/api/web/admin/restore-review/reopen", new { });
        Assert.False(reopened["underReview"]!.GetValue<bool>());
        Assert.Equal("not_under_review", (await admin.FailAsync(HttpMethod.Post, "/api/web/admin/restore-review/reopen", new { }, HttpStatusCode.Conflict)).Code);
        var rhea = fresh.NewMember();
        await rhea.SignInAsync("rhea");
        Assert.Equal(HttpStatusCode.Forbidden, (await rhea.SendAsync(HttpMethod.Get, "/api/web/admin/restore-review")).StatusCode);
        var maya = fresh.NewMember();
        await maya.SignInWithTwoFactorAsync("maya", new TestAuthenticator(world.MayaFactor.Secret, world.MayaFactor.BackupCodes, fresh));
        // The restored share still enforces its restrictions: the hidden person stays withheld from members, and the
        // Moderator, not the reader, reaches the catalog report queue; profile reports stay with Administrators.
        Assert.Equal(HttpStatusCode.NotFound, (await rhea.SendAsync(HttpMethod.Get, $"/api/web/records/{world.HiddenPersonId}")).StatusCode);
        Assert.DoesNotContain(world.HiddenPersonId, (await rhea.GetAsync<JsonObject>("/api/web/catalog/people")).ToJsonString(), StringComparison.Ordinal);
        Assert.True((await maya.GetAsync<JsonObject>($"/api/web/review/content/records/{world.HiddenPersonId}"))["withheld"]!.GetValue<bool>());
        Assert.Single(await ContentReportScenario.OwnReportsAsync(rhea), r => r.Str("status") == "hidden");
        Assert.Equal(HttpStatusCode.Forbidden, (await rhea.SendAsync(HttpMethod.Get, "/api/web/review/content-reports")).StatusCode);
        Assert.Single((await maya.GetAsync<JsonObject>("/api/web/review/content-reports"))["items"]!.AsArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await maya.SendAsync(HttpMethod.Get, "/api/web/admin/profile-reports")).StatusCode);
        // The revoked keys stay revoked after the reopening: members create new keys.
        Assert.Equal(HttpStatusCode.Unauthorized, await fresh.KeyStatusAsync(world.RheaKey));
        var audit = await admin.AuditAsync();
        Assert.Contains(audit.Items, e => e.Action == AuditNames.Restored);
        Assert.Contains(audit.Items, e => e.Action == AuditNames.Reopened);
    }

    [Fact]
    [Trait("Case", "M3-17")]
    public async Task Kept_keys_survive_a_planned_move_but_only_administrators_use_them_until_the_share_reopens()
    {
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = new RecordingEmailTransport().Install });
        var world = await PopulateAsync(share);
        using var directory = new BackupDirectory();
        var (path, _) = await share.CreateBackupAsync(directory);

        var target = await postgres.CreateDatabaseAsync();
        var restored = await BackupScenario.RestoreAsync(target, path, share.Clock, "--keep-api-keys");
        Assert.Equal((0L, 2L), (restored["apiKeysRevoked"]!.GetValue<long>(), restored["apiKeysKept"]!.GetValue<long>()));

        await using var fresh = await TestShare.StartAsync(postgres, new TestShareOptions { Database = target, StartAt = share.Clock.GetUtcNow().AddMinutes(5) });
        Assert.Equal(HttpStatusCode.OK, await fresh.KeyStatusAsync(world.AdminKey));
        Assert.Equal(HttpStatusCode.Forbidden, await fresh.KeyStatusAsync(world.RheaKey));
        Assert.Equal(HttpStatusCode.Unauthorized, await fresh.WithCookiesOf(world.Admin).OrdinaryStatusAsync());

        var admin = fresh.NewMember();
        await admin.SignInWithTwoFactorAsync("founder", new TestAuthenticator(world.AdminFactor.Secret, world.AdminFactor.BackupCodes, fresh));
        Assert.Equal(2, (await admin.GetAsync<JsonObject>("/api/web/admin/restore-review"))["apiKeysKept"]!.GetValue<long>());
        var reopened = await admin.PostAsync<JsonObject>("/api/web/admin/restore-review/reopen", new { });
        Assert.Equal((false, 2L), (reopened["underReview"]!.GetValue<bool>(), reopened["apiKeysKept"]!.GetValue<long>()));
        Assert.Equal(HttpStatusCode.OK, await fresh.KeyStatusAsync(world.RheaKey));
        Assert.Equal(IntegrationScenario.AllOk, await fresh.SourceApiAsync(world.RheaKey));
    }

    [Fact]
    [Trait("Case", "M3-17")]
    public async Task A_target_that_is_not_empty_needs_confirmation_and_a_running_server_blocks_the_restore()
    {
        await using var source = await TestShare.StartAsync(postgres);
        await source.CompleteSetupAsync("origin", "Origin Share");
        using var directory = new BackupDirectory();
        var (path, _) = await source.CreateBackupAsync(directory);

        var target = await postgres.CreateDatabaseAsync();
        await using (var existing = await TestShare.StartAsync(postgres, new TestShareOptions { Database = target }))
        {
            await existing.CompleteSetupAsync("resident", "Resident Share");

            // While its server runs, the target refuses any restore.
            var running = await OperatorCli.RunAsync(target, ["backup", "restore", path, "--replace-existing", "--json"]);
            Assert.Equal((11, "share_running"), (running.ExitCode, running.ErrorCode));
        }
        var unchanged = await DatabaseSnapshot.TakeAsync(target);

        var refused = await OperatorCli.RunAsync(target, ["backup", "restore", path, "--json"]);
        Assert.Equal((10, "confirmation_required"), (refused.ExitCode, refused.ErrorCode));
        // In JSON mode the warning also comes before anything changes: one JSON line on standard error, so standard
        // output keeps the single result document.
        using (var warning = System.Text.Json.JsonDocument.Parse(refused.Error.Trim()))
        {
            Assert.Equal("removed_access_may_reappear", warning.RootElement.GetProperty("warning").GetProperty("code").GetString());
            Assert.Contains("may reappear", warning.RootElement.GetProperty("warning").GetProperty("message").GetString(), StringComparison.Ordinal);
        }
        var text = await OperatorCli.RunAsync(target, ["backup", "restore", path]);
        Assert.Equal(10, text.ExitCode);
        Assert.Contains("Warning: Accounts deleted and API keys revoked since the backup was created may reappear", text.Error, StringComparison.Ordinal);
        Assert.Contains("--replace-existing", text.Error, StringComparison.Ordinal);
        Assert.Equal(unchanged, await DatabaseSnapshot.TakeAsync(target));

        var replaced = await BackupScenario.RestoreAsync(target, path, null, "--replace-existing");
        Assert.True(replaced["replacedExisting"]!.GetValue<bool>());
        Assert.Equal(["origin"], await DatabaseSnapshot.TakeAsync(target, "SELECT username FROM members ORDER BY username"));
        Assert.Equal(await BackupScenario.DigestAsync(source.Database), await BackupScenario.DigestAsync(target));

        // A database where a server started once but setup is still pending counts as empty.
        var started = await postgres.CreateDatabaseAsync();
        await using (await TestShare.StartAsync(postgres, new TestShareOptions { Database = started }))
        {
        }
        Assert.False((await BackupScenario.RestoreAsync(started, path))["replacedExisting"]!.GetValue<bool>());
    }

    [Fact]
    [Trait("Case", "M3-17")]
    public async Task A_backup_taken_before_setup_restores_with_setup_pending_and_without_the_old_setup_code()
    {
        // The source generated its own setup code; the backup must not carry it to the new server.
        await using var source = await TestShare.StartAsync(postgres, new TestShareOptions { SetupCode = null });
        Assert.True(await DatabaseSnapshot.ScalarAsync<bool>(source.Database, "SELECT code_hash IS NOT NULL FROM setup_state"));
        using var directory = new BackupDirectory();
        var (path, _) = await source.CreateBackupAsync(directory);

        var target = await postgres.CreateDatabaseAsync();
        var restored = await BackupScenario.RestoreAsync(target, path);
        Assert.Equal("setup_pending", restored["access"]!.GetValue<string>());
        Assert.Equal(["||"], await DatabaseSnapshot.TakeAsync(target,
            "SELECT coalesce(code_source, '') || '|' || coalesce(restore_review_since::text, '') || '|' || coalesce(code_protected, '') FROM setup_state"));

        // The new server applies its configured code, and setup completes with it.
        await using var fresh = await TestShare.StartAsync(postgres, new TestShareOptions { Database = target });
        await fresh.CompleteSetupAsync();
        Assert.Equal((HttpStatusCode.OK, null), await fresh.TrySignInAsync(ShareScenario.AdministratorName));
    }

    [Fact]
    [Trait("Case", "M3-17")]
    public async Task A_backup_from_a_newer_version_or_another_build_and_a_damaged_file_are_rejected_without_changes()
    {
        await using var share = await TestShare.StartAsync(postgres);
        await share.CompleteSetupAsync();
        using var directory = new BackupDirectory();
        var (path, result) = await share.CreateBackupAsync(directory);
        var target = await postgres.CreateDatabaseAsync();

        // Newer version: an unknown migration and a higher version number.
        var newer = await BackupScenario.RewriteAsync(path, directory.File("newer.zip"), m => m with
        {
            MetashareVersion = "99.0.0",
            Schema = new BackupSchema("209912312359_future_feature.sql",
                [.. m.Schema.Migrations, new BackupMigration("209912312359_future_feature.sql", new string('a', 64), m.CreatedAt)]),
        });
        foreach (var command in new[] { "verify", "restore" })
        {
            var run = await OperatorCli.RunAsync(target, ["backup", command, newer, "--json"]);
            Assert.Equal((9, "backup_newer_version"), (run.ExitCode, run.ErrorCode));
        }
        var newerNumber = await BackupScenario.RewriteAsync(path, directory.File("newer-number.zip"), m => m with { MetashareVersion = "99.0.0" });
        Assert.Equal(9, (await OperatorCli.RunAsync(target, ["backup", "restore", newerNumber])).ExitCode);

        // Another build: a migration with the same name but different content.
        var other = await BackupScenario.RewriteAsync(path, directory.File("other.zip"), m => m with
        {
            Schema = m.Schema with { Migrations = [m.Schema.Migrations[0] with { Checksum = new string('b', 64) }, .. m.Schema.Migrations.Skip(1)] },
        });
        Assert.Equal((9, "backup_different_build"), Pick(await OperatorCli.RunAsync(target, ["backup", "restore", other, "--json"])));

        // A newer format.
        var format = await BackupScenario.RewriteAsync(path, directory.File("format.zip"), m => m with { FormatVersion = BackupFormat.CurrentFormatVersion + 1 });
        Assert.Equal((9, "backup_newer_format"), Pick(await OperatorCli.RunAsync(target, ["backup", "verify", format, "--json"])));

        // Damage: a truncated file, a byte appended, the same entries rezipped without the seal, a wrong expected checksum,
        // and a missing file. A changed byte anywhere in the file is covered by the next test.
        var bytes = await File.ReadAllBytesAsync(path);
        var truncated = directory.File("truncated.zip");
        await File.WriteAllBytesAsync(truncated, bytes[..(bytes.Length * 2 / 3)]);
        var extended = directory.File("extended.zip");
        await File.WriteAllBytesAsync(extended, [.. bytes, (byte)'\n']);
        var rezipped = directory.File("rezipped.zip");
        using (var source = ZipFile.OpenRead(path))
        using (var copy = ZipFile.Open(rezipped, ZipArchiveMode.Create))
        {
            foreach (var entry in source.Entries)
            {
                using var from = entry.Open();
                using var to = copy.CreateEntry(entry.FullName).Open();
                from.CopyTo(to);
            }
        }
        foreach (var damaged in new[] { truncated, extended, rezipped })
        {
            Assert.Equal((8, "backup_damaged"), Pick(await OperatorCli.RunAsync(target, ["backup", "verify", damaged, "--json"])));
            Assert.Equal((8, "backup_damaged"), Pick(await OperatorCli.RunAsync(target, ["backup", "restore", damaged, "--json"])));
        }
        Assert.Equal(8, (await OperatorCli.RunAsync(target, ["backup", "verify", path, "--sha256", new string('0', 64)])).ExitCode);
        Assert.Equal((2, "file_unreadable"), Pick(await OperatorCli.RunAsync(target, ["backup", "verify", directory.File("missing.zip"), "--json"])));

        // Nothing reached the target, and the original still verifies with its reported checksum.
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(target, "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'"));
        Assert.Equal(0, (await OperatorCli.RunAsync(target, ["backup", "verify", path, "--sha256", result["sha256"]!.GetValue<string>()])).ExitCode);
    }

    [Fact]
    [Trait("Case", "M3-17")]
    public async Task A_changed_byte_anywhere_in_the_file_is_rejected_as_damaged_without_changes()
    {
        await using var share = await TestShare.StartAsync(postgres);
        await share.CompleteSetupAsync();
        using var directory = new BackupDirectory();
        var (path, _) = await share.CreateBackupAsync(directory);
        var target = await postgres.CreateDatabaseAsync();
        var bytes = await File.ReadAllBytesAsync(path);

        // Every structure of the ZIP file and a sample over the whole file, each with a different change of the byte.
        // Without the seal, a change to a ZIP field that .NET does not read, or to deflate data of the manifest that
        // still inflates to valid JSON, went unnoticed.
        var masks = new byte[] { 0x5A, 0x01, 0x80, 0xFF };
        var positions = BackupScenario.DamagePositions(bytes, sample: 48);
        var changed = directory.File("changed.zip");
        var failures = new List<string>();
        for (var i = 0; i < positions.Count; i++)
        {
            var (structure, position) = positions[i];
            var copy = (byte[])bytes.Clone();
            copy[position] ^= masks[i % masks.Length];
            await File.WriteAllBytesAsync(changed, copy);
            foreach (var command in new[] { "verify", "restore" })
            {
                var outcome = Pick(await OperatorCli.RunAsync(target, ["backup", command, changed, "--json"]));
                if (outcome != (8, "backup_damaged"))
                {
                    failures.Add($"{command}: byte {position} of {bytes.Length} ({structure}) gave {outcome}");
                }
            }
        }
        Assert.Empty(failures);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(target, "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'"));
        Assert.Equal(0, (await OperatorCli.RunAsync(target, ["backup", "verify", path])).ExitCode);
    }

    [Fact]
    [Trait("Case", "M3-17")]
    public async Task Backup_to_standard_output_is_a_valid_file_and_command_output_contains_no_secrets()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var key = await admin.CreateApiKeyAsync("Admin tools");
        using var directory = new BackupDirectory();

        var run = await OperatorCli.RunAsync(share.Database, ["backup", "create", "--output-file", "-", "--json"], share.Clock);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Out);
        var result = JsonNode.Parse(run.Error)!.AsObject();
        Assert.Equal(("-", (long)run.Data.Length), (result["file"]!.GetValue<string>(), result["bytes"]!.GetValue<long>()));
        var file = directory.File("piped.zip");
        await File.WriteAllBytesAsync(file, run.Data);
        var verify = await OperatorCli.RunAsync(share.Database, ["backup", "verify", file, "--sha256", result["sha256"]!.GetValue<string>()]);
        Assert.Equal(0, verify.ExitCode);

        var create = await share.RunCliAsync(["backup", "create", "--output-dir", directory.Path]);
        var restore = await OperatorCli.RunAsync(await postgres.CreateDatabaseAsync(), ["backup", "restore", file]);
        Assert.Equal((0, 0), (create.ExitCode, restore.ExitCode));
        var hash = await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT password_hash FROM members");
        var output = string.Join("\n", run.Error, verify.Out, verify.Error, create.Out, create.Error, restore.Out, restore.Error);
        foreach (var secret in new[] { hash!, key.Secret, share.Database.Password, TestShare.PasswordFor(ShareScenario.AdministratorName) })
        {
            Assert.DoesNotContain(secret, output, StringComparison.Ordinal);
        }
        Assert.Contains("store it as a secret", create.Out, StringComparison.Ordinal);

        Assert.Equal(2, (await share.RunCliAsync(["backup", "create", "--output-dir", directory.File("absent")])).ExitCode);
        Assert.Equal(2, (await share.RunCliAsync(["backup", "create", "--output-dir", directory.Path, "--output-file", file])).ExitCode);
        Assert.Equal(2, (await share.RunCliAsync(["backup", "create", "--output-file", file])).ExitCode);
        Assert.Empty(Directory.GetFiles(directory.Path, "*.partial"));
    }

    private static (int, string?) Pick(OperatorRun run) => (run.ExitCode, run.ErrorCode);

    private static class AuditNames
    {
        public const string Restored = "share.restored";
        public const string Reopened = "share.reopened_after_restore";
    }
}
