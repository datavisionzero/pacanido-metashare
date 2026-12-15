using System.Net;
using System.Text.Json;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Cli;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M6-02, the emergency recovery part: <c>admin recover</c> affects only an existing Administrator, works with a single
/// Administrator and no recovery codes, ends sessions, invalidates recovery and backup codes, logs the event with the
/// server console as the source, notifies the other Administrators, and resets 2FA only when asked.
/// </summary>
public sealed class M6AdminRecoverTests(PostgresFixture postgres)
{
    private const string NewPassword = "an emergency passphrase";

    [Fact]
    [Trait("Case", "M6-02")]
    public async Task Recovery_resets_the_password_of_a_sole_Administrator_and_keeps_the_authenticator_without_the_flag()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var authenticator = await admin.EnrollTwoFactorAsync(share);
        var recovery = await admin.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes",
            new { currentPassword = TestShare.PasswordFor(ShareScenario.AdministratorName) });
        var other = share.NewMember();
        await other.SignInWithTwoFactorAsync(ShareScenario.AdministratorName, authenticator);
        var membersBefore = await share.QueryAsync(db => db.Set<MemberEntity>().CountAsync());

        var run = await share.RunCliAsync(["admin", "recover", "--username", ShareScenario.AdministratorName, "--password-file", "-"], NewPassword + "\n");
        Assert.Equal(ExitCodes.Success, run.ExitCode);
        Assert.Contains("2 session(s) ended", run.Out, StringComparison.Ordinal);
        Assert.Contains("left unchanged", run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(NewPassword, run.Out + run.Error, StringComparison.Ordinal);

        // Every session ended; the recovery codes and backup codes no longer work.
        Assert.Equal(HttpStatusCode.Unauthorized, await admin.OrdinaryStatusAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await other.OrdinaryStatusAsync());
        var visitor = share.NewMember();
        await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = ShareScenario.AdministratorName, code = recovery.RecoveryCodes[0], newPassword = "something else entirely" },
            HttpStatusCode.UnprocessableEntity);
        await visitor.StartSignInAsync(ShareScenario.AdministratorName, NewPassword);
        await visitor.FailAsync(HttpMethod.Post, "/api/web/session/second-factor", new { backupCode = authenticator.BackupCodes[0] },
            HttpStatusCode.UnprocessableEntity);
        // The authenticator stays, so the new password still needs the second factor.
        await visitor.CompleteSignInAsync(authenticator.NextCode());
        Assert.Equal(HttpStatusCode.OK, await visitor.OrdinaryStatusAsync());

        // No account was created and the role is unchanged. The audit entry names the server console.
        Assert.Equal(membersBefore, await share.QueryAsync(db => db.Set<MemberEntity>().CountAsync()));
        var entry = Assert.Single((await visitor.AuditAsync("admin.recovered")).Items);
        Assert.Equal(("security", "cli", null), (entry.Category, entry.Source, entry.Actor));
        Assert.Equal(ShareScenario.AdministratorName, entry.Subject!.Label);
        Assert.False(entry.Details!["twoFactorReset"]!.GetValue<bool>());
        var audit = JsonSerializer.Serialize(await visitor.AuditAsync());
        Assert.DoesNotContain(NewPassword, audit, StringComparison.Ordinal);
        Assert.All(recovery.RecoveryCodes, code => Assert.DoesNotContain(code, audit, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Case", "M6-02")]
    public async Task Resetting_2FA_needs_the_flag_forces_a_new_enrollment_and_notifies_the_other_Administrators()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var authenticator = await admin.EnrollTwoFactorAsync(share);
        var vale = await share.AddMemberAsync(admin, "trusted_contributor", "vale");
        var valeId = await admin.MemberIdAsync("vale");
        await admin.ChangeRoleAsync(valeId, "administrator");
        var founderId = await admin.MemberIdAsync(ShareScenario.AdministratorName);
        var passwordFile = Path.Combine(Path.GetTempPath(), $"metashare-recover-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(passwordFile, NewPassword + "\n", TestContext.Current.CancellationToken);
        try
        {
            var run = await share.RunCliAsync(
                ["admin", "recover", "--username", ShareScenario.AdministratorName, "--password-file", passwordFile, "--reset-2fa", "--json"]);
            Assert.Equal(ExitCodes.Success, run.ExitCode);
            using var json = JsonDocument.Parse(run.Out);
            Assert.True(json.RootElement.GetProperty("twoFactorReset").GetBoolean());
            Assert.Equal(1, json.RootElement.GetProperty("administratorsNotified").GetInt32());
            Assert.DoesNotContain(NewPassword, run.Out, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(passwordFile);
        }

        // The other Administrator finds the notice in the real notification center.
        await vale.SignInAsync("vale");
        var notice = Assert.Single(await vale.NoticesAsync(MemberNotices.AdministratorRecovered));
        Assert.Equal((MemberNotices.AdministratorRecovered, "member", founderId.ToString()),
            (notice["kind"]!.GetValue<string>(), notice["subjectType"]!.GetValue<string>(), notice["subjectId"]!.GetValue<string>()));
        Assert.True(notice["data"]!["twoFactorReset"]!.GetValue<bool>());

        // The policy is optional, yet the next sign-in must enroll a new authenticator before regular access.
        var browser = share.NewMember();
        await browser.SignInAsync(ShareScenario.AdministratorName, NewPassword);
        Assert.Equal("two_factor_enrollment", (await browser.SecurityBootstrapAsync()).NextStep);
        Assert.Equal(HttpStatusCode.Forbidden, await browser.OrdinaryStatusAsync());
        var replacement = await browser.EnrollTwoFactorAsync(share, NewPassword);
        Assert.NotEqual(authenticator.Secret, replacement.Secret);
        Assert.Equal(HttpStatusCode.OK, await browser.OrdinaryStatusAsync());

        var entry = Assert.Single((await vale.AuditAsync("admin.recovered")).Items);
        Assert.True(entry.Details!["twoFactorReset"]!.GetValue<bool>());
        Assert.Equal("cli", entry.Source);
    }

    [Fact]
    [Trait("Case", "M6-02")]
    public async Task Recovery_cannot_create_accounts_grant_roles_or_take_secrets_from_arguments()
    {
        await using var share = await TestShare.StartAsync(postgres);

        // Before setup there is nothing to recover.
        var pending = await share.RunCliAsync(["admin", "recover", "--username", "founder", "--password-file", "-", "--json"], NewPassword);
        Assert.Equal(ExitCodes.AwaitingSetup, pending.ExitCode);

        var admin = await share.CompleteSetupAsync();
        await share.AddMemberAsync(admin, "trusted_contributor", "tove");
        var membersBefore = await share.QueryAsync(db => db.Set<MemberEntity>().CountAsync());

        var unknown = await share.RunCliAsync(["admin", "recover", "--username", "newcomer", "--password-file", "-", "--json"], NewPassword);
        Assert.Equal(ExitCodes.Failure, unknown.ExitCode);
        Assert.Equal("administrator_not_found", JsonDocument.Parse(unknown.Out).RootElement.GetProperty("error").GetProperty("code").GetString());

        var notAdministrator = await share.RunCliAsync(["admin", "recover", "--username", "tove", "--password-file", "-"], NewPassword);
        Assert.Equal(ExitCodes.Failure, notAdministrator.ExitCode);
        Assert.Equal("trusted_contributor", (await admin.GetAsync<MemberDetailDto>($"/api/web/admin/members/{await admin.MemberIdAsync("tove")}")).Role);

        var weak = await share.RunCliAsync(["admin", "recover", "--username", ShareScenario.AdministratorName, "--password-file", "-"], "short");
        Assert.Equal(ExitCodes.InvalidInput, weak.ExitCode);
        var inline = await share.RunCliAsync(["admin", "recover", "--username", ShareScenario.AdministratorName, "--password", NewPassword]);
        Assert.Equal(ExitCodes.InvalidInput, inline.ExitCode);
        var missingFile = await share.RunCliAsync(["admin", "recover", "--username", ShareScenario.AdministratorName, "--password-file", "/nonexistent/password"]);
        Assert.Equal(ExitCodes.InvalidInput, missingFile.ExitCode);

        Assert.Equal(membersBefore, await share.QueryAsync(db => db.Set<MemberEntity>().CountAsync()));
        Assert.Equal(HttpStatusCode.OK, await admin.OrdinaryStatusAsync());
        Assert.Empty((await admin.AuditAsync("admin.recovered")).Items);

        var help = await share.RunCliAsync(["admin", "recover", "--help"]);
        Assert.Equal(ExitCodes.Success, help.ExitCode);
        foreach (var option in new[] { "--username", "--password-file", "--reset-2fa", "--json" })
        {
            Assert.Contains(option, help.Out, StringComparison.Ordinal);
        }
    }
}
