using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-03: recovery through a verified email address, a personal code, and an Administrator's temporary code after
/// identity verification. Reuse fails, also concurrently. Unverified identity denies assisted recovery. A separate 2FA
/// reset is logged without secrets.
/// </summary>
public sealed class M2RecoveryTests(PostgresFixture postgres)
{
    private const string NewPassword = "a brand new passphrase";

    private static async Task<HttpStatusCode> PostStatusAsync(TestShare share, string path, object body)
    {
        using var client = share.NewMember();
        using var response = await client.SendAsync(HttpMethod.Post, path, body);
        return response.StatusCode;
    }

    [Fact]
    [Trait("Case", "M2-03")]
    public async Task Recovery_through_a_verified_email_address_works_once_and_reveals_no_accounts()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        var admin = await share.CompleteSetupAsync();
        await admin.EnableTestedEmailAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        await rhea.VerifyOwnEmailAsync(mail, "rhea@example.org");
        var unverified = await share.AddMemberWithEmailAsync(admin, "cass", "cass@example.org");
        var sentBefore = mail.Messages.Count;

        var visitor = share.NewMember();
        foreach (var username in new[] { "nobody", "cass", "rhea" })
        {
            using var response = await visitor.SendAsync(HttpMethod.Post, "/api/web/password-recovery/email", new { username });
            await MemberClient.Expect(response, HttpStatusCode.Accepted);
            Assert.Equal("""{"accepted":true}""", await response.Content.ReadAsStringAsync());
        }
        // Only the account with a verified address receives a link.
        Assert.Equal(sentBefore + 1, mail.Messages.Count);
        var token = mail.LastToken("rhea@example.org", "reset-password");

        await visitor.PostAsync<JsonObject>("/api/web/password-recovery/email/reset", new { token, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, await rhea.OrdinaryStatusAsync());
        Assert.Equal("reset_link_unavailable", (await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/email/reset",
            new { token, newPassword = "another new passphrase" }, HttpStatusCode.NotFound)).Code);
        await visitor.FailAsync(HttpMethod.Post, "/api/web/session", new { username = "rhea", password = TestShare.PasswordFor("rhea") }, HttpStatusCode.Unauthorized);
        await visitor.SignInAsync("rhea", NewPassword);

        // A link expires after an hour.
        using (var again = await visitor.SendAsync(HttpMethod.Post, "/api/web/password-recovery/email", new { username = "rhea" }))
        {
            await MemberClient.Expect(again, HttpStatusCode.Accepted);
        }
        var late = mail.LastToken("rhea@example.org", "reset-password");
        share.Clock.Advance(TimeSpan.FromMinutes(61));
        await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/email/reset", new { token = late, newPassword = "yet another passphrase" },
            HttpStatusCode.NotFound);
        _ = unverified;

        var audit = await admin.AuditAsync("password.recovered");
        var entry = Assert.Single(audit.Items, e => e.Outcome == "success");
        Assert.Equal("email", entry.Details!["method"]!.GetValue<string>());
        Assert.DoesNotContain(token, JsonSerializer.Serialize(audit), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M2-03")]
    public async Task Personal_recovery_codes_work_once_even_concurrently_and_a_new_set_replaces_the_old()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var other = share.NewMember();
        await other.SignInAsync("rhea");
        var codes = await rhea.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = TestShare.PasswordFor("rhea") });
        Assert.Equal(10, codes.RecoveryCodes.Count);
        Assert.Equal(10, (await rhea.GetAsync<AccountSecurityDto>("/api/web/account/security")).RecoveryCodesRemaining);

        // Username, code, and new password reset the password and end every session.
        var visitor = share.NewMember();
        await visitor.PostAsync<JsonObject>("/api/web/password-recovery/code", new { username = "RHEA", code = codes.RecoveryCodes[0], newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, await rhea.OrdinaryStatusAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await other.OrdinaryStatusAsync());
        await visitor.SignInAsync("rhea", NewPassword);

        // Reuse fails, with the same answer as an unknown account.
        var reused = await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = "rhea", code = codes.RecoveryCodes[0], newPassword = "another new passphrase" }, HttpStatusCode.UnprocessableEntity);
        var unknown = await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = "nobody", code = codes.RecoveryCodes[1], newPassword = "another new passphrase" }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(reused.Code, unknown.Code);
        Assert.Equal(reused.Message, unknown.Message);

        // Two concurrent redemptions of one code: exactly one succeeds.
        var statuses = await Task.WhenAll(Enumerable.Range(0, 2).Select(i =>
            PostStatusAsync(share, "/api/web/password-recovery/code", new { username = "rhea", code = codes.RecoveryCodes[1], newPassword = $"concurrent passphrase {i}" })));
        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.UnprocessableEntity));

        // A rejected new password does not use up the code.
        var weak = await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = "rhea", code = codes.RecoveryCodes[2], newPassword = "short" }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("newPassword", Assert.Single(weak.Fields!).Field);

        // A new set invalidates every earlier code.
        var signedIn = share.NewMember();
        var currentPassword = statuses[0] == HttpStatusCode.OK ? "concurrent passphrase 0" : "concurrent passphrase 1";
        await signedIn.SignInAsync("rhea", currentPassword);
        var replacement = await signedIn.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword });
        Assert.Empty(replacement.RecoveryCodes.Intersect(codes.RecoveryCodes));
        await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = "rhea", code = codes.RecoveryCodes[2], newPassword = "another new passphrase" }, HttpStatusCode.UnprocessableEntity);
        await visitor.PostAsync<JsonObject>("/api/web/password-recovery/code",
            new { username = "rhea", code = replacement.RecoveryCodes[0], newPassword = "another new passphrase" });
    }

    [Fact]
    [Trait("Case", "M2-03")]
    public async Task An_Administrator_issues_a_temporary_code_only_after_identity_verification()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await share.AddMemberAsync(admin, "reader", "rhea");
        var rheaId = await admin.MemberIdAsync("rhea");

        // Without the statement that the identity was verified, recovery is denied and the denial is logged.
        var denied = await admin.FailAsync(HttpMethod.Post, $"/api/web/admin/members/{rheaId}/recovery-code", new { identityVerified = false },
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("identity_not_verified", denied.Code);
        await admin.FailAsync(HttpMethod.Post, $"/api/web/admin/members/{rheaId}/recovery-code", new { }, HttpStatusCode.UnprocessableEntity);

        var issued = await admin.PostAsync<IssuedRecoveryCodeDto>($"/api/web/admin/members/{rheaId}/recovery-code", new { identityVerified = true });
        Assert.Equal(share.Clock.GetUtcNow().AddHours(24), issued.ExpiresAt);
        var visitor = share.NewMember();
        await visitor.PostAsync<JsonObject>("/api/web/password-recovery/code", new { username = "rhea", code = issued.Code, newPassword = NewPassword });
        await visitor.SignInAsync("rhea", NewPassword);
        await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = "rhea", code = issued.Code, newPassword = "another new passphrase" }, HttpStatusCode.UnprocessableEntity);

        // A temporary code expires, and a new one replaces an unused one.
        var expiring = await admin.PostAsync<IssuedRecoveryCodeDto>($"/api/web/admin/members/{rheaId}/recovery-code", new { identityVerified = true });
        share.Clock.Advance(TimeSpan.FromHours(25));
        await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = "rhea", code = expiring.Code, newPassword = "another new passphrase" }, HttpStatusCode.UnprocessableEntity);
        var first = await admin.PostAsync<IssuedRecoveryCodeDto>($"/api/web/admin/members/{rheaId}/recovery-code", new { identityVerified = true });
        var second = await admin.PostAsync<IssuedRecoveryCodeDto>($"/api/web/admin/members/{rheaId}/recovery-code", new { identityVerified = true });
        await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = "rhea", code = first.Code, newPassword = "another new passphrase" }, HttpStatusCode.UnprocessableEntity);
        await visitor.PostAsync<JsonObject>("/api/web/password-recovery/code", new { username = "rhea", code = second.Code, newPassword = "another new passphrase" });

        // Issuance and use are audited without the code; only Administrators can issue.
        var issuedEntries = (await admin.AuditAsync("password.recovery_code_issued")).Items;
        Assert.Contains(issuedEntries, e => e.Outcome == "failure" && e.Subject!.Label == "rhea" && e.Category == "security");
        Assert.Equal(4, issuedEntries.Count(e => e.Outcome == "success"));
        var used = (await admin.AuditAsync("password.recovered")).Items.Where(e => e.Outcome == "success").ToList();
        Assert.Equal(2, used.Count);
        Assert.All(used, e => Assert.Equal("assisted_code", e.Details!["method"]!.GetValue<string>()));
        var text = JsonSerializer.Serialize(await admin.AuditAsync());
        foreach (var code in new[] { issued.Code, expiring.Code, first.Code, second.Code })
        {
            Assert.DoesNotContain(code, text, StringComparison.Ordinal);
        }
        var moderator = await share.AddMemberAsync(admin, "trusted_contributor", "mira");
        await moderator.FailAsync(HttpMethod.Post, $"/api/web/admin/members/{rheaId}/recovery-code", new { identityVerified = true }, HttpStatusCode.Forbidden);
    }

    [Fact]
    [Trait("Case", "M2-03")]
    public async Task An_Administrator_cannot_issue_a_code_while_the_member_has_a_self_service_method()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var rheaId = await admin.MemberIdAsync("rhea");
        var path = $"/api/web/admin/members/{rheaId}/recovery-code";

        // Unused personal recovery codes are a self-service method: the Administrator is refused and nothing is issued.
        await rhea.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = TestShare.PasswordFor("rhea") });
        Assert.Equal("recovery_codes", (await admin.GetAsync<MemberDetailDto>($"/api/web/admin/members/{rheaId}")).SelfServiceRecovery);
        var refused = await admin.FailAsync(HttpMethod.Post, path, new { identityVerified = true }, HttpStatusCode.Conflict);
        Assert.Equal("recovery_codes_available", refused.Code);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM account_codes WHERE member_id = '{rheaId}' AND kind = 'assisted'"));
        Assert.DoesNotContain((await admin.AuditAsync("password.recovery_code_issued")).Items, e => e.Outcome == "success");

        // Once the codes are gone (here: deleted, as when the member used them all), the Administrator can help.
        await M2Scenario.ExecuteAsync(share.Database, $"DELETE FROM account_codes WHERE member_id = '{rheaId}' AND kind = 'recovery'");
        Assert.Null((await admin.GetAsync<MemberDetailDto>($"/api/web/admin/members/{rheaId}")).SelfServiceRecovery);
        await admin.PostAsync<IssuedRecoveryCodeDto>(path, new { identityVerified = true });

        // A verified address is a self-service method while the share can send recovery email.
        await admin.EnableTestedEmailAsync();
        await rhea.VerifyOwnEmailAsync(mail, "rhea@example.org");
        Assert.Equal("email", (await admin.GetAsync<MemberDetailDto>($"/api/web/admin/members/{rheaId}")).SelfServiceRecovery);
        Assert.Equal("email_recovery_available",
            (await admin.FailAsync(HttpMethod.Post, path, new { identityVerified = true }, HttpStatusCode.Conflict)).Code);

        // Without email delivery the address no longer helps, and the Administrator can issue a code again.
        await admin.UpdateSettingsAsync(new JsonObject { ["email.smtp.enabled"] = false });
        Assert.Null((await admin.GetAsync<MemberDetailDto>($"/api/web/admin/members/{rheaId}")).SelfServiceRecovery);
        await admin.PostAsync<IssuedRecoveryCodeDto>(path, new { identityVerified = true });
    }

    [Fact]
    [Trait("Case", "M2-03")]
    public async Task A_2FA_reset_is_a_separate_logged_decision_that_invalidates_the_factor_and_its_backup_codes()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.EnrollTwoFactorAsync(share);
        var milo = await share.AddMemberAsync(admin, "contributor", "milo");
        var miloId = await admin.MemberIdAsync("milo");
        await admin.ChangeRoleAsync(miloId, "moderator");
        var authenticator = await milo.EnrollTwoFactorAsync(share);
        await admin.SetSettingAsync("security.two_factor_policy", "privileged_accounts");

        // A recovery code alone keeps the factor; the reset needs its own decision with identity verification.
        var issued = await admin.PostAsync<IssuedRecoveryCodeDto>($"/api/web/admin/members/{miloId}/recovery-code", new { identityVerified = true });
        var visitor = share.NewMember();
        await visitor.PostAsync<JsonObject>("/api/web/password-recovery/code", new { username = "milo", code = issued.Code, newPassword = NewPassword });
        await visitor.StartSignInAsync("milo", NewPassword);
        await visitor.CompleteSignInAsync(authenticator.NextCode());

        Assert.Equal("identity_not_verified", (await admin.FailAsync(HttpMethod.Post, $"/api/web/admin/members/{miloId}/two-factor/reset",
            new { identityVerified = false }, HttpStatusCode.UnprocessableEntity)).Code);
        var detail = await admin.PostAsync<MemberDetailDto>($"/api/web/admin/members/{miloId}/two-factor/reset", new { identityVerified = true });
        Assert.False(detail.TwoFactorEnabled);
        Assert.True(detail.TwoFactorRequired);

        // Sessions ended; the old factor and the backup codes no longer matter; the policy requires a new enrollment.
        Assert.Equal(HttpStatusCode.Unauthorized, await visitor.OrdinaryStatusAsync());
        var browser = share.NewMember();
        await browser.SignInAsync("milo", NewPassword);
        Assert.Equal("two_factor_enrollment", (await browser.SecurityBootstrapAsync()).NextStep);
        Assert.Equal(HttpStatusCode.Forbidden, await browser.OrdinaryStatusAsync());
        var replacement = await browser.EnrollTwoFactorAsync(share, NewPassword);
        Assert.Empty(replacement.BackupCodes.Intersect(authenticator.BackupCodes));
        Assert.Equal(HttpStatusCode.OK, await browser.OrdinaryStatusAsync());
        var next = share.NewMember();
        await next.StartSignInAsync("milo", NewPassword);
        await next.FailAsync(HttpMethod.Post, "/api/web/session/second-factor", new { backupCode = authenticator.BackupCodes[1] }, HttpStatusCode.UnprocessableEntity);

        var resets = (await admin.AuditAsync("two_factor.reset")).Items;
        Assert.Contains(resets, e => e.Outcome == "failure");
        var reset = Assert.Single(resets, e => e.Outcome == "success");
        Assert.Equal("security", reset.Category);
        Assert.Equal(ShareScenario.AdministratorName, reset.Actor!.Username);
        Assert.Equal("milo", reset.Subject!.Label);
        var text = JsonSerializer.Serialize(await admin.AuditAsync());
        Assert.DoesNotContain(Metashare.Core.Accounts.Base32.Encode(authenticator.Secret), text, StringComparison.Ordinal);
        Assert.All(authenticator.BackupCodes, code => Assert.DoesNotContain(code, text, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Case", "M2-03")]
    public async Task A_web_reset_forces_a_new_enrollment_only_while_the_policy_covers_the_role()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.EnrollTwoFactorAsync(share);
        var milo = await share.AddMemberAsync(admin, "contributor", "milo");
        var miloId = await admin.MemberIdAsync("milo");
        await milo.EnrollTwoFactorAsync(share);

        // Under the optional policy a reset removes the factor, and the member signs in with the password alone.
        var detail = await admin.PostAsync<MemberDetailDto>($"/api/web/admin/members/{miloId}/two-factor/reset", new { identityVerified = true });
        Assert.Equal((false, false), (detail.TwoFactorEnabled, detail.TwoFactorRequired));
        var browser = share.NewMember();
        await browser.SignInAsync("milo");
        Assert.Null((await browser.SecurityBootstrapAsync()).NextStep);
        Assert.Equal(HttpStatusCode.OK, await browser.OrdinaryStatusAsync());
        Assert.False((await browser.GetAsync<AccountSecurityDto>("/api/web/account/security")).TwoFactor.Required);

        // Once a policy covers the role, the next request needs a new enrollment.
        await admin.SetSettingAsync("security.two_factor_policy", "all_accounts");
        Assert.Equal(HttpStatusCode.Forbidden, await browser.OrdinaryStatusAsync());
        Assert.Equal("two_factor_enrollment", (await browser.SecurityBootstrapAsync()).NextStep);
    }

    [Fact]
    [Trait("Case", "M2-03")]
    public async Task The_bootstrap_tells_signed_out_visitors_whether_email_recovery_is_available()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        var admin = await share.CompleteSetupAsync();
        var visitor = share.NewMember();
        async Task<bool> Available() => (await visitor.BootstrapAsync()).Share.EmailRecoveryAvailable;
        object Request() => new { username = ShareScenario.AdministratorName };

        // Optional email without delivery: only the code-based methods, and the email request says so.
        Assert.False(await Available());
        Assert.Equal("email_unavailable", (await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/email", Request(), HttpStatusCode.Conflict)).Code);

        await admin.EnableTestedEmailAsync(host: "smtp-relay.share.test");
        Assert.True(await Available());
        var text = await visitor.Http.GetStringAsync("/api/web/bootstrap");
        Assert.DoesNotContain("smtp-relay", text, StringComparison.Ordinal);
        Assert.DoesNotContain("share@example.org", text, StringComparison.Ordinal);
        await visitor.PostAsync<JsonObject>("/api/web/password-recovery/email", Request());

        // A disabled email policy collects no addresses, so email recovery is off although delivery works.
        await admin.UpdateSettingsAsync(new JsonObject { ["registration.email_policy"] = "disabled" });
        Assert.False(await Available());
        Assert.Equal("email_unavailable", (await visitor.FailAsync(HttpMethod.Post, "/api/web/password-recovery/email", Request(), HttpStatusCode.Conflict)).Code);

        // Switching delivery off ends it too.
        await admin.UpdateSettingsAsync(new JsonObject { ["registration.email_policy"] = "optional", ["email.smtp.enabled"] = false });
        Assert.False(await Available());
    }
}
