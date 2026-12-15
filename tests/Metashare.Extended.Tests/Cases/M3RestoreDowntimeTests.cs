using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data.Migrations;
using Metashare.Server.Features.Backup;
using Metashare.Server.Features.Members;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-17 (restore across versions and downtime): a backup from an older version restores, migrates forward, and the
/// scheduled-action worker then handles the deadlines that passed while the share was down, once per event and in
/// order of consequence (Vision: deadlines and recovery after downtime).
/// </summary>
public sealed class M3RestoreDowntimeTests(PostgresFixture postgres)
{
    /// <summary>The newest migration of the older version this test simulates: before review policy and restore review.</summary>
    private const string OlderSchema = "202612150300_account_security.sql";

    [Fact]
    [Trait("Case", "M3-17")]
    public async Task An_older_backup_restores_migrates_forward_and_the_worker_runs_the_deadlines_missed_during_downtime()
    {
        // An older version's database: its migrations only, with a deletion and a suspension end due in the future.
        var old = await postgres.CreateDatabaseAsync();
        var scripts = MigrationPlanner.LoadEmbedded(typeof(MigrationPlanner).Assembly);
        var olderScripts = scripts.Where(s => string.CompareOrdinal(s.Name, OlderSchema) <= 0).ToList();
        Assert.True(olderScripts.Count < scripts.Count);
        await using (var dataSource = NpgsqlDataSource.Create(old.ConnectionString))
        {
            await new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance).ApplyAsync(olderScripts, CancellationToken.None);
        }
        var t0 = TestShare.Epoch;
        var adminId = Guid.CreateVersion7(t0);
        var doraId = Guid.CreateVersion7(t0.AddSeconds(1));
        var svenId = Guid.CreateVersion7(t0.AddSeconds(2));
        var requested = t0.AddHours(1);
        var deletionDue = t0.AddDays(14);
        var suspendedUntil = t0.AddDays(3);
        var passwords = new MemberPasswords();
        string Hash(string username) => passwords.Hash(TestShare.PasswordFor(username));
        await M2Scenario.ExecuteAsync(old, $"""
            INSERT INTO members (id, username, username_normalized, password_hash, role, created_at, password_changed_at) VALUES
                ('{adminId}', 'founder', 'founder', '{Hash("founder")}', 'administrator', '{t0:O}', '{t0:O}'),
                ('{doraId}', 'dora', 'dora', '{Hash("dora")}', 'contributor', '{t0:O}', '{t0:O}'),
                ('{svenId}', 'sven', 'sven', '{Hash("sven")}', 'reader', '{t0:O}', '{t0:O}');
            UPDATE members SET status = 'deletion_pending', deletion_requested_at = '{requested:O}', deletion_due_at = '{deletionDue:O}' WHERE id = '{doraId}';
            UPDATE members SET suspended_at = '{t0:O}', suspended_until = '{suspendedUntil:O}', suspended_by = '{adminId}' WHERE id = '{svenId}';
            INSERT INTO setup_state (id, completed_at, completed_by, updated_at) VALUES (1, '{t0:O}', '{adminId}', '{t0:O}');
            INSERT INTO share_settings (key, value, updated_at) VALUES ('share.name', '"Old Archive"', '{t0:O}');
            INSERT INTO scheduled_actions (kind, subject_id, subject_revision, due_at, created_at) VALUES
                ('account_deletion', '{doraId}', {requested.ToUnixTimeMilliseconds()}, '{deletionDue:O}', '{requested:O}'),
                ('suspension_end', '{svenId}', {suspendedUntil.ToUnixTimeMilliseconds()}, '{suspendedUntil:O}', '{t0:O}');
            """);

        using var directory = new BackupDirectory();
        var path = directory.File("older.zip");
        await using (var connection = new NpgsqlConnection(old.ConnectionString))
        {
            await connection.OpenAsync();
            await using var file = File.Create(path);
            await BackupWriter.WriteAsync(connection, file, "0.0.9", t0.AddDays(1), CancellationToken.None);
        }

        // This version accepts it and names the migrations it will apply.
        var target = await postgres.CreateDatabaseAsync();
        var verify = await OperatorCli.RunAsync(target, ["backup", "verify", path, "--json"]);
        Assert.Equal(0, verify.ExitCode);
        var pending = scripts.Skip(olderScripts.Count).Select(s => s.Name).ToList();
        Assert.Equal(pending, verify.Json["pendingMigrations"]!.AsArray().Select(n => n!.GetValue<string>()));
        var restored = await BackupScenario.RestoreAsync(target, path);
        Assert.Equal(pending, restored["migrationsApplied"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(scripts.Select(s => $"{s.Name}|{s.Checksum}"),
            await DatabaseSnapshot.TakeAsync(target, "SELECT name || '|' || checksum FROM schema_migrations ORDER BY name"));

        // The share was down for twenty days. On start, the worker runs the missed deadlines once each.
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { Database = target, StartAt = t0.AddDays(20) });
        Assert.True(await share.RunDueActionsAsync() >= 2);
        Assert.Equal(0, await share.RunDueActionsAsync());
        Assert.Equal(["deleted|Deleted User", "active|sven"],
            await DatabaseSnapshot.TakeAsync(target, $"SELECT status || '|' || username FROM members WHERE id IN ('{doraId}', '{svenId}') ORDER BY id"));
        Assert.True(await DatabaseSnapshot.ScalarAsync<bool>(target, $"SELECT suspended_at IS NULL FROM members WHERE id = '{svenId}'"));
        Assert.Equal(["account_deletion|done|done", "suspension_end|done|done"],
            await DatabaseSnapshot.TakeAsync(target, "SELECT kind || '|' || state || '|' || coalesce(outcome, '-') FROM scheduled_actions WHERE kind IN ('account_deletion', 'suspension_end') ORDER BY kind, id"));

        // The Administrator signs in; the lifted suspension still waits for the review to end.
        var admin = share.NewMember();
        await admin.SignInAsync("founder");
        Assert.Equal((HttpStatusCode.Forbidden, RestoreReviewCheck.Code), await share.TrySignInAsync("sven"));
        await admin.PostAsync<JsonObject>("/api/web/admin/restore-review/reopen", new { });
        Assert.Equal(HttpStatusCode.OK, (await share.TrySignInAsync("sven")).Status);
    }

    [Fact]
    [Trait("Case", "M3-17")]
    public async Task After_a_restore_overdue_reminder_and_closure_close_once_and_automatic_approval_waits_for_the_reopening()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Lighthouse keeper" }));
        var corrected = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["v"], "video", 1, new { title = "Lighthouse keepers" }));
        await world.Admin.RequestChangesAsync(corrected, 1, "Keep the singular title.");
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var timed = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("n", "video", new { title = "Harbour lights" }));
        Assert.Contains("submission.automatic_approval:pending", await ReviewScenario.ActionsAsync(share, timed));
        using var directory = new BackupDirectory();
        var (path, _) = await share.CreateBackupAsync(directory);

        var target = await postgres.CreateDatabaseAsync();
        await BackupScenario.RestoreAsync(target, path, share.Clock);
        // The share comes back three days later: both correction deadlines and the approval deadline have passed.
        await using var restored = await TestShare.StartAsync(postgres, new TestShareOptions { Database = target, StartAt = share.Clock.GetUtcNow().AddDays(3) });
        await restored.RunDueActionsAsync();
        await restored.RunDueActionsAsync();

        Assert.Equal("closed", (await ReviewScenario.SubmissionStateAsync(restored, corrected)).Split('/')[0]);
        Assert.Equal(1, await IntegrationScenario.StoredNoticeCountAsync(restored, world.Carla.Id(), "submission_closed", corrected));
        Assert.Equal(0, await IntegrationScenario.StoredNoticeCountAsync(restored, world.Carla.Id(), "submission_correction_reminder", corrected));
        Assert.Empty(await M2Scenario.LockedRecordsAsync(restored, corrected));

        // During the review the author's work does not publish automatically; after the reopening it does.
        Assert.StartsWith("pending", await ReviewScenario.SubmissionStateAsync(restored, timed), StringComparison.Ordinal);
        var admin = restored.NewMember();
        await admin.SignInAsync(ShareScenario.AdministratorName);
        await admin.PostAsync<JsonObject>("/api/web/admin/restore-review/reopen", new { });
        restored.Clock.Advance(TimeSpan.FromMinutes(20));
        await restored.RunDueActionsAsync();
        Assert.StartsWith("approved", await ReviewScenario.SubmissionStateAsync(restored, timed), StringComparison.Ordinal);
        Assert.Equal(1, await IntegrationScenario.StoredNoticeCountAsync(restored, world.Carla.Id(), "submission_closed", corrected));
    }

    [Fact]
    [Trait("Case", "M3-17")]
    public async Task Under_review_only_Administrators_moderate_and_archive_retention_and_history_expiry_still_run_on_schedule()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        await world.Admin.SetRetentionDaysAsync(1);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "person", new { name = "Ada Keeper" }),
            M2Scenario.Create("b", "person", new { name = "Bea Keeper" }, "A different person."),
            M2Scenario.Create("t1", "tag", new { name = "Harbors" }),
            M2Scenario.Create("t2", "tag", new { name = "Ports" }),
            M2Scenario.Create("v", "video", new { title = "Lighthouse keeper" }));
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(ids["v"], "video", 1, new { title = "Lighthouse keepers" }));
        await mona.ArchiveAsync(ids["a"], "A test entry.");
        var request = await world.Carla.RequestArchivalAsync(ids["b"]);
        using var directory = new BackupDirectory();
        var (path, _) = await share.CreateBackupAsync(directory);

        var target = await postgres.CreateDatabaseAsync();
        await BackupScenario.RestoreAsync(target, path, share.Clock);
        // The share comes back 31 days later, still under review.
        await using var restored = await TestShare.StartAsync(postgres, new TestShareOptions { Database = target, StartAt = share.Clock.GetUtcNow().AddDays(31) });
        await Task.WhenAll(restored.RunDueActionsAsync(), restored.RunDueActionsAsync());

        // Retention deletion and history expiry follow their schedule; the open request waits for a reviewer.
        Assert.Equal("deleted", await HashScenario.RecordStateAsync(restored, ids["a"]));
        Assert.Equal(1L, await ArchiveScenario.CountAsync(restored, $"SELECT count(*) FROM record_revisions WHERE record_id = '{ids["v"]}' AND revision = 1 AND document IS NULL"));
        Assert.Equal(1L, await ArchiveScenario.CountAsync(restored, $"SELECT count(*) FROM audit_log WHERE action = 'archive.record_deleted' AND subject_id = '{ids["a"]}'"));
        Assert.StartsWith("pending", await ReviewScenario.SubmissionStateAsync(restored, request), StringComparison.Ordinal);

        // A Moderator's and a Contributor's restored sessions no longer work for any M3 action, and neither can sign in.
        var oldMona = restored.WithCookiesOf(mona);
        foreach (var (method, url, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Post, $"/api/web/moderation/records/{ids["v"]}/archive", new { reason = "Duplicate." }),
            (HttpMethod.Post, "/api/web/review/merges/preview", new { survivorId = ids["t1"], retiredId = ids["t2"] }),
            (HttpMethod.Get, $"/api/web/moderation/records/{ids["a"]}/archived-correction", null),
            (HttpMethod.Get, "/api/web/review/match-reports", null),
            (HttpMethod.Get, $"/api/web/records/{ids["v"]}/history", null),
        })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await oldMona.SendAsync(method, url, body)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await restored.WithCookiesOf(world.Carla).SendAsync(HttpMethod.Post, $"/api/web/records/{ids["t1"]}/archival-requests", new { reason = "Duplicate." })).StatusCode);
        Assert.Equal((HttpStatusCode.Forbidden, RestoreReviewCheck.Code), await restored.TrySignInAsync("mona"));
        Assert.Equal((HttpStatusCode.Forbidden, RestoreReviewCheck.Code), await restored.TrySignInAsync("carla"));

        // The Administrator moderates during the review: the open request is decided and duplicates are merged.
        var admin = restored.NewMember();
        await admin.SignInAsync(ShareScenario.AdministratorName);
        await admin.ApproveAsync(request, 1);
        Assert.Equal("archived", await HashScenario.RecordStateAsync(restored, ids["b"]));
        var merge = await admin.PostAsync<JsonObject>("/api/web/review/merges/preview", new { survivorId = ids["t1"], retiredId = ids["t2"] });
        await M2Scenario.ReadCreatedAsync<JsonObject>(await admin.SendAsync(HttpMethod.Post, "/api/web/review/merges", new
        {
            survivorId = ids["t1"],
            retiredId = ids["t2"],
            reason = "Same tag twice.",
            previewToken = merge["previewToken"]!.GetValue<string>(),
        }));
        Assert.Equal("retired", await HashScenario.RecordStateAsync(restored, ids["t2"]));
    }
}
