using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-02: the four 2FA policies across all five roles, enrollment before ordinary web or API use including existing
/// sessions and keys, the two-step sign-in, password resets that keep 2FA, and backup codes that cannot reset a password.
/// </summary>
public sealed class M2TwoFactorTests(PostgresFixture postgres)
{
    private sealed record Account(string Role, MemberClient Client, string Key);

    private static async Task<HttpStatusCode> AccessOf(TestShare share, Account account) => await account.Client.OrdinaryStatusAsync();

    [Fact]
    [Trait("Case", "M2-02")]
    public async Task Each_policy_requires_enrollment_for_exactly_its_roles_including_existing_sessions_and_keys()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        // The Administrator enrolls first, so the stricter policies never limit the session that changes them.
        await admin.EnrollTwoFactorAsync(share);

        var accounts = new List<Account>();
        foreach (var (role, name) in new[] { ("reader", "rhea"), ("contributor", "cass"), ("trusted_contributor", "tove"), ("contributor", "milo") })
        {
            var member = await share.AddMemberAsync(admin, role, name);
            accounts.Add(new Account(role, member, (await member.CreateApiKeyAsync("Library")).Secret));
        }
        await admin.ChangeRoleAsync(await admin.MemberIdAsync("milo"), "moderator");
        accounts[3] = accounts[3] with { Role = "moderator" };

        var expected = new Dictionary<string, string[]>
        {
            ["optional"] = [],
            ["privileged_accounts"] = ["moderator"],
            ["trusted_accounts"] = ["trusted_contributor", "moderator"],
            ["all_accounts"] = ["reader", "contributor", "trusted_contributor", "moderator"],
        };
        foreach (var policy in new[] { "privileged_accounts", "trusted_accounts", "all_accounts", "optional" })
        {
            await admin.SetSettingAsync("security.two_factor_policy", policy);
            foreach (var account in accounts)
            {
                var covered = expected[policy].Contains(account.Role);
                Assert.Equal(covered ? HttpStatusCode.Forbidden : HttpStatusCode.OK, await AccessOf(share, account));
                Assert.Equal(covered ? HttpStatusCode.Forbidden : HttpStatusCode.OK, await share.KeyStatusAsync(account.Key));
                var bootstrap = await account.Client.SecurityBootstrapAsync();
                Assert.NotNull(bootstrap.Session);
                Assert.Equal(covered ? "two_factor_enrollment" : null, bootstrap.NextStep);
                Assert.Equal(covered, bootstrap.Access!.TwoFactorEnrollmentRequired);
                var status = (await account.Client.GetAsync<AccountSecurityDto>("/api/web/account/security")).TwoFactor;
                Assert.Equal(covered, status.Required);
                Assert.Equal(policy, status.Policy);
            }
            // The enrolled Administrator keeps regular access under every policy and is covered from the privileged one up.
            Assert.Equal(HttpStatusCode.OK, await admin.OrdinaryStatusAsync());
            Assert.Equal(policy != "optional", (await admin.GetAsync<AccountSecurityDto>("/api/web/account/security")).TwoFactor.Required);
        }

        // A covered member enrolls in the limited session and regains regular access; their key works again.
        await admin.SetSettingAsync("security.two_factor_policy", "all_accounts");
        var reader = accounts[0];
        var blocked = await reader.Client.FailAsync(HttpMethod.Get, "/api/web/home", null, HttpStatusCode.Forbidden);
        Assert.Equal("two_factor_enrollment_required", blocked.Code);
        await reader.Client.EnrollTwoFactorAsync(share);
        Assert.Equal(HttpStatusCode.OK, await AccessOf(share, reader));
        Assert.Equal(HttpStatusCode.OK, await share.KeyStatusAsync(reader.Key));
        Assert.Null((await reader.Client.SecurityBootstrapAsync()).NextStep);

        // A covered member cannot switch 2FA off, and a new sign-in without a factor gets only the enrollment step.
        var off = await reader.Client.FailAsync(HttpMethod.Post, "/api/web/account/two-factor/disable",
            new { currentPassword = TestShare.PasswordFor("rhea") }, HttpStatusCode.Conflict);
        Assert.Equal("two_factor_required", off.Code);
        var fresh = share.NewMember();
        await fresh.SignInAsync("cass");
        Assert.Equal("two_factor_enrollment", (await fresh.SecurityBootstrapAsync()).NextStep);
        Assert.Equal(HttpStatusCode.Forbidden, await fresh.OrdinaryStatusAsync());
        // Signing out stays possible.
        await fresh.SignOutAsync();
    }

    [Fact]
    [Trait("Case", "M2-02")]
    public async Task A_role_change_that_makes_2FA_mandatory_limits_the_existing_session_and_keys_at_the_next_request()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.EnrollTwoFactorAsync(share);
        await admin.SetSettingAsync("security.two_factor_policy", "privileged_accounts");
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        var key = await cass.CreateApiKeyAsync("Library");
        Assert.Equal(HttpStatusCode.OK, await cass.OrdinaryStatusAsync());

        await admin.ChangeRoleAsync(await admin.MemberIdAsync("cass"), "moderator");
        Assert.Equal(HttpStatusCode.Forbidden, await cass.OrdinaryStatusAsync());
        Assert.Equal(HttpStatusCode.Forbidden, await share.KeyStatusAsync(key.Secret));
        Assert.Equal("two_factor_enrollment", (await cass.SecurityBootstrapAsync()).NextStep);

        await cass.EnrollTwoFactorAsync(share);
        Assert.Equal(HttpStatusCode.OK, await cass.OrdinaryStatusAsync());
        Assert.Equal(HttpStatusCode.OK, await share.KeyStatusAsync(key.Secret));
    }

    [Fact]
    [Trait("Case", "M2-02")]
    public async Task Registration_under_the_all_accounts_policy_requires_enrollment_before_ordinary_use()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.EnrollTwoFactorAsync(share);
        await admin.SetSettingAsync("security.two_factor_policy", "all_accounts");

        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        Assert.Equal("two_factor_enrollment", (await rhea.SecurityBootstrapAsync()).NextStep);
        Assert.Equal(HttpStatusCode.Forbidden, await rhea.OrdinaryStatusAsync());
        await rhea.EnrollTwoFactorAsync(share);
        Assert.Equal(HttpStatusCode.OK, await rhea.OrdinaryStatusAsync());
    }

    [Fact]
    [Trait("Case", "M2-02")]
    public async Task Sign_in_takes_the_password_then_a_fresh_code_or_a_single_use_backup_code()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var authenticator = await rhea.EnrollTwoFactorAsync(share);
        Assert.Equal(10, authenticator.BackupCodes.Count);
        var enrollmentCode = authenticator.CurrentCode();

        var browser = share.NewMember();
        var step = await browser.StartSignInAsync("rhea");
        Assert.Equal("two_factor_code", step.Step);
        // The password alone grants nothing.
        Assert.Equal(HttpStatusCode.Unauthorized, await browser.OrdinaryStatusAsync());
        var waiting = await browser.SecurityBootstrapAsync();
        Assert.Null(waiting.Session);
        Assert.Equal("two_factor_code", waiting.NextStep);
        Assert.Equal("two_factor_code", waiting.SignIn!.Step);

        // A wrong code and a replay of the code used at enrollment fail.
        Assert.Equal("invalid_code", (await browser.FailAsync(HttpMethod.Post, "/api/web/session/second-factor",
            new { code = "000000" }, HttpStatusCode.UnprocessableEntity)).Code);
        Assert.Equal("invalid_code", (await browser.FailAsync(HttpMethod.Post, "/api/web/session/second-factor",
            new { code = enrollmentCode }, HttpStatusCode.UnprocessableEntity)).Code);
        var code = authenticator.NextCode();
        var session = await browser.CompleteSignInAsync(code);
        Assert.Equal("rhea", session.Member.Username);
        Assert.Equal(HttpStatusCode.OK, await browser.OrdinaryStatusAsync());

        // The same code cannot complete another sign-in.
        var second = share.NewMember();
        await second.StartSignInAsync("rhea");
        Assert.Equal("invalid_code", (await second.FailAsync(HttpMethod.Post, "/api/web/session/second-factor",
            new { code }, HttpStatusCode.UnprocessableEntity)).Code);

        // A backup code completes a sign-in once.
        var backup = authenticator.BackupCodes[0];
        await second.CompleteSignInAsync(backupCode: backup.ToLowerInvariant());
        Assert.Equal(HttpStatusCode.OK, await second.OrdinaryStatusAsync());
        var third = share.NewMember();
        await third.StartSignInAsync("rhea");
        Assert.Equal("invalid_code", (await third.FailAsync(HttpMethod.Post, "/api/web/session/second-factor",
            new { backupCode = backup }, HttpStatusCode.UnprocessableEntity)).Code);
        Assert.Equal(9, (await rhea.GetAsync<AccountSecurityDto>("/api/web/account/security")).TwoFactor.BackupCodesRemaining);

        // A sign-in waiting for the second factor expires.
        share.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal("sign_in_expired", (await third.FailAsync(HttpMethod.Post, "/api/web/session/second-factor",
            new { code = authenticator.NextCode() }, HttpStatusCode.Unauthorized)).Code);

        // The audit log records the failed codes and the backup code use, never a code.
        var audit = await admin.AuditAsync();
        Assert.Contains(audit.Items, e => e.Action == "session.second_factor_failed" && e.Category == "security");
        Assert.Contains(audit.Items, e => e.Action == "two_factor.backup_code_used");
        var text = System.Text.Json.JsonSerializer.Serialize(audit);
        Assert.DoesNotContain(backup, text, StringComparison.Ordinal);
        Assert.DoesNotContain(code, text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M2-02")]
    public async Task A_password_reset_keeps_2FA_and_a_backup_code_cannot_reset_a_password()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var authenticator = await rhea.EnrollTwoFactorAsync(share);
        var recovery = await rhea.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = TestShare.PasswordFor("rhea") });
        const string newPassword = "a fresh passphrase for rhea";

        var visitor = share.NewMember();
        foreach (var backup in authenticator.BackupCodes.Take(2))
        {
            var refused = await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
                new { username = "rhea", code = backup, newPassword }, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("invalid_recovery_code", refused.Code);
        }
        // The refused backup codes still complete a sign-in: the attempt did not consume them.
        await visitor.StartSignInAsync("rhea");
        await visitor.CompleteSignInAsync(backupCode: authenticator.BackupCodes[0]);
        await visitor.SignOutAsync();

        await visitor.PostAsync<JsonObject>("/api/web/password-recovery/code", new { username = "rhea", code = recovery.RecoveryCodes[0], newPassword });
        var step = await visitor.StartSignInAsync("rhea", newPassword);
        Assert.Equal("two_factor_code", step.Step);
        await visitor.CompleteSignInAsync(authenticator.NextCode());
        Assert.True((await visitor.GetAsync<AccountSecurityDto>("/api/web/account/security")).TwoFactor.Enabled);
    }
}
