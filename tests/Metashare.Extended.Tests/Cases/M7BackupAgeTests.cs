using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M7-08: after <c>backup create</c> the administration dashboard shows the time of the last backup, a share that was
/// never backed up says so, a restore shows the creation time of the restored backup, and the command still writes
/// no secret to its output (decision records 0027 #5 and 0034 #3).
/// </summary>
public sealed class M7BackupAgeTests(PostgresFixture postgres)
{
    private const string Dashboard = "/api/web/admin/dashboard?range=7";

    [Fact]
    [Trait("Case", "M7-08")]
    public async Task The_dashboard_shows_the_last_backup_and_the_restored_one()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var key = await admin.CreateApiKeyAsync("Admin tools");
        Assert.Equal((null, false), Backup(await admin.GetAsync<JsonObject>(Dashboard)));

        using var directory = new BackupDirectory();
        share.Clock.Advance(TimeSpan.FromHours(1));
        var first = await share.RunCliAsync(["backup", "create", "--output-dir", directory.Path, "--json"]);
        Assert.Equal(0, first.ExitCode);
        var firstResult = JsonNode.Parse(first.Out)!.AsObject();
        Assert.True(firstResult["recorded"]!.GetValue<bool>());
        var firstAt = firstResult["createdAt"]!.GetValue<DateTimeOffset>();
        Assert.Equal((firstAt, false), Backup(await admin.GetAsync<JsonObject>(Dashboard)));

        // A later backup replaces the time; the human-readable output still names no secret.
        share.Clock.Advance(TimeSpan.FromDays(2));
        var second = await share.RunCliAsync(["backup", "create", "--output-dir", directory.Path]);
        Assert.Equal(0, second.ExitCode);
        var dashboard = await admin.GetAsync<JsonObject>(Dashboard);
        var (secondAt, restored) = Backup(dashboard);
        Assert.False(restored);
        Assert.Equal(firstAt.AddDays(2), secondAt);
        var hash = await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT password_hash FROM members");
        var output = string.Join("\n", first.Out, first.Error, second.Out, second.Error);
        foreach (var secret in new[] { hash!, key.Secret, share.Database.Password, TestShare.PasswordFor(ShareScenario.AdministratorName) })
        {
            Assert.DoesNotContain(secret, output, StringComparison.Ordinal);
        }

        // Restoring the first backup shows its creation time as the last backup, marked as the restored one.
        var target = await postgres.CreateDatabaseAsync();
        await BackupScenario.RestoreAsync(target, firstResult["file"]!.GetValue<string>(), share.Clock);
        await using var fresh = await TestShare.StartAsync(postgres, new TestShareOptions { Database = target, StartAt = share.Clock.GetUtcNow().AddMinutes(5) });
        var restoredAdmin = fresh.NewMember();
        await restoredAdmin.SignInAsync(ShareScenario.AdministratorName);
        Assert.Equal((firstAt, true), Backup(await restoredAdmin.GetAsync<JsonObject>(Dashboard)));
    }

    private static (DateTimeOffset? At, bool Restored) Backup(JsonObject dashboard)
    {
        var backup = dashboard["backup"]!;
        return (backup["lastBackupAt"]?.GetValue<DateTimeOffset>(), backup["restored"]!.GetValue<bool>());
    }
}
