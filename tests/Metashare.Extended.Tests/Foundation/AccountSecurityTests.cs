using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>Self-service account security: password change, display name, disabling 2FA, and code throttling.</summary>
public sealed class AccountSecurityTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Changing_the_password_needs_the_current_one_and_ends_only_the_other_sessions()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await share.AddMemberAsync(admin, "contributor", "cass");
        var desk = share.NewMember();
        await desk.SignInAsync("cass");
        var phone = share.NewMember();
        await phone.SignInAsync("cass");

        var wrong = await desk.FailAsync(HttpMethod.Put, "/api/web/account/password",
            new { currentPassword = "not the password", newPassword = "a fresh passphrase" }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("currentPassword", Assert.Single(wrong.Fields!).Field);
        await desk.FailAsync(HttpMethod.Put, "/api/web/account/password",
            new { currentPassword = TestShare.PasswordFor("cass"), newPassword = "short" }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(HttpStatusCode.OK, await phone.OrdinaryStatusAsync());

        using var changed = await desk.SendAsync(HttpMethod.Put, "/api/web/account/password",
            new { currentPassword = TestShare.PasswordFor("cass"), newPassword = "a fresh passphrase" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await desk.OrdinaryStatusAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await phone.OrdinaryStatusAsync());
        await share.NewMember().SignInAsync("cass", "a fresh passphrase");
        Assert.Single((await admin.AuditAsync("password.changed")).Items);

        var renamed = await desk.PutAsync<MemberDto>("/api/web/account/display-name", new { displayName = "Cass R." });
        Assert.Equal("Cass R.", renamed.DisplayName);
    }

    [Fact]
    public async Task A_member_disables_2FA_only_where_the_policy_allows_and_wrong_codes_are_throttled()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var authenticator = await admin.EnrollTwoFactorAsync(share);
        Assert.True((await admin.GetAsync<AccountSecurityDto>("/api/web/account/security")).TwoFactor.MayDisable);

        // Repeated wrong codes during sign-in hit the per-account limit even with the right code afterwards.
        var browser = share.NewMember();
        await browser.StartSignInAsync(ShareScenario.AdministratorName);
        for (var attempt = 0; attempt < 10; attempt++)
        {
            await browser.FailAsync(HttpMethod.Post, "/api/web/session/second-factor", new { code = "000000" }, HttpStatusCode.UnprocessableEntity);
        }

        await browser.FailAsync(HttpMethod.Post, "/api/web/session/second-factor", new { code = authenticator.NextCode() },
            HttpStatusCode.TooManyRequests);
        Assert.Equal(10, (await admin.AuditAsync("session.second_factor_failed")).Items.Count);

        // Under the privileged policy an Administrator cannot remove the factor.
        await admin.SetSettingAsync("security.two_factor_policy", "privileged_accounts");
        var refused = await admin.FailAsync(HttpMethod.Post, "/api/web/account/two-factor/disable",
            new { currentPassword = TestShare.PasswordFor(ShareScenario.AdministratorName) }, HttpStatusCode.Conflict);
        Assert.Equal("two_factor_required", refused.Code);

        await admin.SetSettingAsync("security.two_factor_policy", "optional");
        using var disabled = await admin.SendAsync(HttpMethod.Post, "/api/web/account/two-factor/disable",
            new { currentPassword = TestShare.PasswordFor(ShareScenario.AdministratorName) });
        Assert.Equal(HttpStatusCode.NoContent, disabled.StatusCode);
        Assert.False((await admin.GetAsync<AccountSecurityDto>("/api/web/account/security")).TwoFactor.Enabled);
        await share.NewMember().SignInAsync(ShareScenario.AdministratorName);
        Assert.Single((await admin.AuditAsync("two_factor.disabled")).Items);
    }
}
