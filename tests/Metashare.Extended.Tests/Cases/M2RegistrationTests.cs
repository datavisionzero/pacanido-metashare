using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-01: both registration modes, all three email policies, invitation role restrictions and unusable states, verified
/// email that needs working delivery, and the confirmation recommendation that never changes the setting.
/// </summary>
public sealed class M2RegistrationTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-01")]
    public async Task Open_registration_defaults_to_Reader_and_the_default_role_can_be_Contributor()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();

        // Invitation only is the default: registration without an invitation is refused.
        var visitor = share.NewMember();
        Assert.Equal("invitation", (await visitor.BootstrapAsync()).Share.Registration);
        var refused = await visitor.FailAsync(HttpMethod.Post, "/api/web/registration",
            new { username = "drifter", password = TestShare.PasswordFor("drifter") }, HttpStatusCode.NotFound);
        Assert.Equal("invitation_unavailable", refused.Code);

        var settings = await admin.UpdateSettingsAsync(new JsonObject { ["registration.mode"] = "open" });
        Assert.Equal("open", settings.Value("registration.mode")!.GetValue<string>());
        Assert.Equal("open", (await visitor.BootstrapAsync()).Share.Registration);

        var reader = await share.RegisterOpenAsync("rhea");
        Assert.Equal("reader", reader.Session!.Member.Role);
        Assert.Equal(HttpStatusCode.OK, (await reader.Http.GetAsync("/api/web/catalog/videos")).StatusCode);

        await admin.UpdateSettingsAsync(new JsonObject { ["registration.default_role"] = "contributor" });
        var contributor = await share.RegisterOpenAsync("cass");
        Assert.Equal("contributor", contributor.Session!.Member.Role);

        // Only Reader and Contributor can be the default role.
        var error = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new { values = new { registration_default_role = "x" } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("unknown_setting", Assert.Single(error.Fields!).Code);
        var privileged = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new JsonObject { ["values"] = new JsonObject { ["registration.default_role"] = "moderator" } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("registration.default_role", Assert.Single(privileged.Fields!).Field);

        // An invitation still decides the role while registration is open.
        var invitation = await admin.InviteAsync("trusted_contributor");
        var trusted = await share.RegisterAsync(invitation.Token, "tove");
        Assert.Equal("trusted_contributor", trusted.Session!.Member.Role);
    }

    [Fact]
    [Trait("Case", "M2-01")]
    public async Task Open_registration_or_a_Contributor_default_recommends_a_confirmation_without_changing_it()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var initial = await admin.GetAsync<SettingsDto>("/api/web/admin/settings");
        Assert.Empty(initial.Warnings);

        var open = await admin.UpdateSettingsAsync(new JsonObject { ["registration.mode"] = "open" });
        var warning = Assert.Single(open.Warnings);
        Assert.Equal("minimum_confirmations_recommended", warning.Code);
        Assert.Equal(["matches.minimum_confirmations"], warning.Keys);
        Assert.Equal(0, open.Value("matches.minimum_confirmations")!.GetValue<int>());

        await admin.UpdateSettingsAsync(new JsonObject { ["registration.mode"] = "invitation", ["registration.default_role"] = "contributor" });
        var contributorDefault = await admin.GetAsync<SettingsDto>("/api/web/admin/settings");
        Assert.Equal("minimum_confirmations_recommended", Assert.Single(contributorDefault.Warnings).Code);
        Assert.Equal(0, contributorDefault.Value("matches.minimum_confirmations")!.GetValue<int>());

        var followed = await admin.UpdateSettingsAsync(new JsonObject { ["matches.minimum_confirmations"] = 1 });
        Assert.Empty(followed.Warnings);
    }

    [Fact]
    [Trait("Case", "M2-01")]
    public async Task Unattended_setup_reports_the_recommendation_and_keeps_the_setting()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var input = Path.Combine(Path.GetTempPath(), $"metashare-setup-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(input, new JsonObject
        {
            ["setupCode"] = TestShare.DefaultSetupCode,
            ["shareName"] = ShareScenario.ShareName,
            ["administrator"] = new JsonObject { ["username"] = "founder", ["password"] = TestShare.PasswordFor("founder") },
            ["settings"] = new JsonObject { ["registration"] = "open", ["defaultRole"] = "contributor" },
        }.ToJsonString());
        try
        {
            var run = await share.RunCliAsync(["setup", "init", "--input", input, "--json"]);
            Assert.Equal(0, run.ExitCode);
            var result = JsonNode.Parse(run.Out)!;
            Assert.Equal("minimum_confirmations_recommended", result["warnings"]![0]!["code"]!.GetValue<string>());
            Assert.DoesNotContain(TestShare.PasswordFor("founder"), run.Out, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(input);
        }

        var admin = share.NewMember();
        await admin.SignInAsync("founder");
        var settings = await admin.GetAsync<SettingsDto>("/api/web/admin/settings");
        Assert.Equal("open", settings.Value("registration.mode")!.GetValue<string>());
        Assert.Equal("contributor", settings.Value("registration.default_role")!.GetValue<string>());
        Assert.Equal(0, settings.Value("matches.minimum_confirmations")!.GetValue<int>());
    }

    [Fact]
    [Trait("Case", "M2-01")]
    public async Task Invitations_expire_after_seven_days_and_every_unusable_state_refuses_registration()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        var admin = await share.CompleteSetupAsync();

        // Role restrictions: only Reader, Contributor, and Trusted Contributor can be invited.
        foreach (var role in new[] { "moderator", "administrator", "owner" })
        {
            var error = await admin.FailAsync(HttpMethod.Post, "/api/web/admin/invitations", new { role }, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("invalid_role", Assert.Single(error.Fields!).Code);
        }

        var expiring = await admin.InviteAsync("reader");
        Assert.Equal(share.Clock.GetUtcNow().AddDays(7), expiring.ExpiresAt);
        var revoked = await admin.InviteAsync("reader");
        await admin.ExpectStatusAsync(HttpMethod.Post, $"/api/web/admin/invitations/{revoked.Id}/revoke", null, HttpStatusCode.NoContent);
        var redeemed = await admin.InviteAsync("reader");
        await share.RegisterAsync(redeemed.Token, "first");

        // A day before expiry the invitation still works for inspection.
        share.Clock.Advance(TimeSpan.FromDays(6));
        await share.NewMember().PostAsync<InvitationPreviewDto>("/api/web/invitations/inspect", new { token = expiring.Token });
        share.Clock.Advance(TimeSpan.FromDays(1));

        async Task<ErrorDto> Refused(string token, string username, string? email, HttpStatusCode status) =>
            await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/registration",
                new { invitationToken = token, username, password = TestShare.PasswordFor(username), email }, status);

        Assert.Equal("invitation_unavailable", (await Refused(expiring.Token, "late", null, HttpStatusCode.NotFound)).Code);
        Assert.Equal("invitation_unavailable", (await Refused(revoked.Token, "revoked", null, HttpStatusCode.NotFound)).Code);
        Assert.Equal("invitation_unavailable", (await Refused(redeemed.Token, "second", null, HttpStatusCode.NotFound)).Code);

        // An invitation restricted to one address refuses any other address, or none.
        var fresh = await admin.PostAsync<CreatedInvitationWithEmailDto>("/api/web/admin/invitations", new { role = "contributor", email = "Invitee@Example.org" });
        Assert.True(fresh.EmailRestricted);
        var mismatch = await Refused(fresh.Token, "other", "someone@example.org", HttpStatusCode.UnprocessableEntity);
        Assert.Equal("email_mismatch", Assert.Single(mismatch.Fields!).Code);
        var missing = await Refused(fresh.Token, "other", null, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("email_mismatch", Assert.Single(missing.Fields!).Code);
        var invitee = await share.RegisterAsync(fresh.Token, "invitee", "INVITEE@example.org");
        Assert.Equal("contributor", invitee.Session!.Member.Role);

        var statuses = (await admin.GetAsync<InvitationListDto>("/api/web/admin/invitations")).Items.ToDictionary(i => i.Id, i => i.Status);
        Assert.Equal("expired", statuses[expiring.Id]);
        Assert.Equal("revoked", statuses[revoked.Id]);
        Assert.Equal("redeemed", statuses[redeemed.Id]);
        Assert.Equal("redeemed", statuses[fresh.Id]);

        // The seven days are only the default: an Administrator can change the share's validity for new invitations,
        // and an invitation created earlier keeps its expiry.
        var earlier = await admin.InviteAsync("reader");
        await admin.UpdateSettingsAsync(new JsonObject { ["invitations.validity_days"] = 3 });
        Assert.Equal(share.Clock.GetUtcNow().AddDays(3), (await admin.InviteAsync("reader")).ExpiresAt);
        Assert.Equal(earlier.ExpiresAt, (await admin.GetAsync<InvitationListDto>("/api/web/admin/invitations")).Items.Single(i => i.Id == earlier.Id).ExpiresAt);
    }

    [Fact]
    [Trait("Case", "M2-01")]
    public async Task Disabled_and_optional_email_policies_work_without_smtp()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();

        // Optional (default): an address may be given or left blank, and nothing needs SMTP.
        var withAddress = await share.AddMemberWithEmailAsync(admin, "olga", "olga@example.org");
        var account = await withAddress.GetAsync<AccountDto>("/api/web/account");
        Assert.Equal(("olga@example.org", false, "optional", false), (account.Email, account.EmailVerified, account.EmailPolicy, account.EmailDeliveryAvailable));
        var withoutAddress = await share.AddMemberAsync(admin, "reader", "nobody");
        Assert.Null((await withoutAddress.GetAsync<AccountDto>("/api/web/account")).Email);
        Assert.Equal(HttpStatusCode.OK, (await withoutAddress.Http.GetAsync("/api/web/catalog/videos")).StatusCode);

        // Disabled: registration collects no address and refuses one.
        await admin.UpdateSettingsAsync(new JsonObject { ["registration.email_policy"] = "disabled" });
        var invitation = await admin.InviteAsync("reader");
        var refused = await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/registration",
            new { invitationToken = invitation.Token, username = "dana", password = TestShare.PasswordFor("dana"), email = "dana@example.org" },
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("email_disabled", Assert.Single(refused.Fields!).Code);
        var dana = await share.RegisterAsync(invitation.Token, "dana");
        Assert.Equal(HttpStatusCode.OK, (await dana.Http.GetAsync("/api/web/catalog/videos")).StatusCode);
        var restricted = await admin.FailAsync(HttpMethod.Post, "/api/web/admin/invitations", new { role = "reader", email = "x@example.org" }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("email_disabled", Assert.Single(restricted.Fields!).Code);
    }

    [Fact]
    [Trait("Case", "M2-01")]
    public async Task While_email_is_required_new_smtp_settings_must_deliver_a_test_message_before_they_are_saved()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        var admin = await share.CompleteSetupAsync();
        await admin.EnableTestedEmailAsync();
        await admin.VerifyOwnEmailAsync(mail, "founder@example.org");
        await admin.UpdateSettingsAsync(new JsonObject { ["registration.email_policy"] = "required" });
        var sentBefore = mail.Messages.Count;

        // A server that cannot deliver is refused and the stored settings stay as they were; the failed test is audited.
        var failed = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new { values = new JsonObject { ["email.smtp.host"] = RecordingEmailTransport.FailingHost } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("email_delivery_failed", failed.Code);
        Assert.Equal(("email.smtp.host", "email_delivery_failed"), (Assert.Single(failed.Fields!).Field, failed.Fields![0].Code));
        var unchanged = await admin.GetAsync<SettingsDto>("/api/web/admin/settings");
        Assert.Equal("mail.share.test", unchanged.Value("email.smtp.host")!.GetValue<string>());
        Assert.True(unchanged.Email.DeliveryTested);
        Assert.Contains((await admin.AuditAsync("email.test_delivery")).Items, e => e.Outcome == "failure");

        // A working server delivers the test to the Administrator's own address, is saved, and counts as tested.
        var moved = await admin.UpdateSettingsAsync(new JsonObject { ["email.smtp.host"] = "relay.share.test", ["email.smtp.password"] = "new relay secret" });
        Assert.Equal("relay.share.test", moved.Value("email.smtp.host")!.GetValue<string>());
        Assert.True(moved.Email.DeliveryTested);
        Assert.Equal(sentBefore + 1, mail.Messages.Count);
        Assert.Equal(("founder@example.org", "Metashare test message"), (mail.Messages[^1].To, mail.Messages[^1].Subject));
        Assert.Equal("relay.share.test", mail.Servers[^1].Host);
        Assert.Equal("new relay secret", mail.Servers[^1].Password);
        var audit = System.Text.Json.JsonSerializer.Serialize(await admin.AuditAsync());
        Assert.DoesNotContain("new relay secret", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("email.smtp.tested_fingerprint", audit, StringComparison.Ordinal);

        // Settings outside SMTP, and re-sending the same password, need no new test.
        await admin.UpdateSettingsAsync(new JsonObject { ["invitations.validity_days"] = 14, ["email.smtp.password"] = "new relay secret" });
        Assert.Equal(sentBefore + 1, mail.Messages.Count);
    }

    [Fact]
    [Trait("Case", "M2-01")]
    public async Task Required_verification_needs_working_delivery_and_limits_access_until_verified()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        var admin = await share.CompleteSetupAsync();
        var required = new JsonObject { ["registration.email_policy"] = "required" };

        // Without delivery, then with untested delivery, then after a failed test: refused each time.
        var noSmtp = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings", new { values = required }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("smtp_required", Assert.Single(noSmtp.Fields!).Code);
        await admin.UpdateSettingsAsync(new JsonObject
        {
            ["email.smtp.enabled"] = true,
            ["email.smtp.host"] = RecordingEmailTransport.FailingHost,
            ["email.smtp.security"] = "none",
            ["email.smtp.sender"] = "share@example.org",
        });
        var untested = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings", new { values = required.DeepClone() }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("smtp_test_required", Assert.Single(untested.Fields!).Code);
        var failed = await admin.FailAsync(HttpMethod.Post, "/api/web/admin/settings/email/test", new { recipient = "founder@example.org" }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("email_delivery_failed", failed.Code);
        await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings", new { values = required.DeepClone() }, HttpStatusCode.UnprocessableEntity);

        // A successful test with the current settings unlocks the policy, once the Administrator verified their own
        // address so the change cannot lock them out.
        await admin.EnableTestedEmailAsync();
        Assert.Equal("Metashare test message", mail.Messages.Single().Subject);
        var unverified = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings", new { values = required.DeepClone() }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("own_email_unverified", Assert.Single(unverified.Fields!).Code);
        await admin.VerifyOwnEmailAsync(mail, "founder@example.org");
        var enabled = await admin.UpdateSettingsAsync((JsonObject)required.DeepClone());
        Assert.True(enabled.Email.DeliveryTested);
        Assert.Equal("required", (await share.NewMember().BootstrapAsync()).Share.EmailPolicy);

        // Delivery cannot be turned off while verification is required.
        var off = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new JsonObject { ["values"] = new JsonObject { ["email.smtp.enabled"] = false } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("email_required", Assert.Single(off.Fields!).Code);

        // Registration needs an address, and access waits for verification.
        var invitation = await admin.InviteAsync("contributor");
        var noAddress = await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/registration",
            new { invitationToken = invitation.Token, username = "vera", password = TestShare.PasswordFor("vera") }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("required", Assert.Single(noAddress.Fields!).Code);
        var vera = await share.RegisterAsync(invitation.Token, "vera", "vera@example.org");
        var limited = await vera.BootstrapAsync();
        Assert.Equal("email_verification_required", limited.Access!.LimitedTo);
        Assert.True(limited.Access.EmailVerificationRequired);
        Assert.Equal("email_verification_required", (await vera.FailAsync(HttpMethod.Get, "/api/web/catalog/videos", null, HttpStatusCode.Forbidden)).Code);
        var key = await vera.FailAsync(HttpMethod.Post, "/api/web/account/api-keys", new { name = "Library" }, HttpStatusCode.Forbidden);
        Assert.Equal("email_verification_required", key.Code);

        // Signing in again leads only to the verification step.
        await vera.SignOutAsync();
        await vera.SignInAsync("vera");
        Assert.Equal("email_verification_required", (await vera.BootstrapAsync()).Access!.LimitedTo);

        // Resending is throttled; the latest link verifies the address and restores access.
        for (var i = 0; i < 4; i++)
        {
            await vera.PostAsync<VerificationSentDto>("/api/web/account/email/verification", new { });
        }
        Assert.Equal("too_many_attempts", (await vera.FailAsync(HttpMethod.Post, "/api/web/account/email/verification", new { }, HttpStatusCode.TooManyRequests)).Code);
        var token = mail.LastToken("vera@example.org", "verify-email");
        var anonymous = share.NewMember();
        await anonymous.PostAsync<JsonObject>("/api/web/account/email/verify", new { token });
        Assert.Equal("verification_unavailable", (await anonymous.FailAsync(HttpMethod.Post, "/api/web/account/email/verify", new { token }, HttpStatusCode.NotFound)).Code);
        Assert.Null((await vera.BootstrapAsync()).Access!.LimitedTo);
        Assert.Equal(HttpStatusCode.OK, (await vera.Http.GetAsync("/api/web/catalog/videos")).StatusCode);

        // Changing the address keeps the verified one until the new one is verified.
        share.Clock.Advance(TimeSpan.FromHours(1));
        var change = await vera.SendAsync(HttpMethod.Put, "/api/web/account/email", new { email = "vera.new@example.org", currentPassword = TestShare.PasswordFor("vera") });
        await MemberClient.Expect(change, HttpStatusCode.OK);
        var pending = await vera.GetAsync<AccountDto>("/api/web/account");
        Assert.Equal(("vera@example.org", true, "vera.new@example.org"), (pending.Email, pending.EmailVerified, pending.PendingEmail));
        await anonymous.PostAsync<JsonObject>("/api/web/account/email/verify", new { token = mail.LastToken("vera.new@example.org", "verify-email") });
        var changed = await vera.GetAsync<AccountDto>("/api/web/account");
        Assert.Equal(("vera.new@example.org", true, (string?)null), (changed.Email, changed.EmailVerified, changed.PendingEmail));
    }

    [Fact]
    [Trait("Case", "M2-01")]
    public async Task Verification_links_expire_after_a_day()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        var admin = await share.CompleteSetupAsync();
        await admin.EnableTestedEmailAsync();
        var member = await share.AddMemberWithEmailAsync(admin, "ines", "ines@example.org");
        var token = mail.LastToken("ines@example.org", "verify-email");
        share.Clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal("verification_unavailable", (await member.FailAsync(HttpMethod.Post, "/api/web/account/email/verify", new { token }, HttpStatusCode.NotFound)).Code);
        Assert.False((await member.GetAsync<AccountDto>("/api/web/account")).EmailVerified);
    }

    [Fact]
    [Trait("Case", "M2-01")]
    public async Task Setup_can_require_verified_email_only_after_a_successful_test_delivery()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        object Request(string host) => new
        {
            setupCode = TestShare.DefaultSetupCode,
            shareName = ShareScenario.ShareName,
            administrator = new { username = "founder", password = TestShare.PasswordFor("founder"), email = "founder@example.org" },
            settings = new
            {
                emailPolicy = "required",
                smtp = new { host, port = 25, security = "none", senderAddress = "share@example.org", password = "relay secret" },
            },
        };
        var visitor = share.NewMember();
        var failed = await visitor.FailAsync(HttpMethod.Post, "/api/web/setup", Request(RecordingEmailTransport.FailingHost), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("settings.smtp", Assert.Single(failed.Fields!).Field);
        Assert.Equal("pending", (await visitor.BootstrapAsync()).Setup);

        await visitor.ExpectStatusAsync(HttpMethod.Post, "/api/web/setup", Request("mail.share.test"), HttpStatusCode.Created);
        Assert.Equal("founder@example.org", mail.Messages.Single().To);
        // The administrator verifies their own address after signing in.
        var admin = share.NewMember();
        await admin.SignInAsync("founder");
        Assert.Equal("email_verification_required", (await admin.BootstrapAsync()).Access!.LimitedTo);
        var settings = await DatabaseSnapshot.TakeAsync(share.Database, "SELECT value::text FROM share_settings WHERE key = 'email.smtp.password'");
        Assert.DoesNotContain("relay secret", Assert.Single(settings), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M2-01")]
    [Trait("Case", "M1-02")]
    public async Task The_registration_body_cannot_choose_the_role()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var invitation = await admin.InviteAsync("reader");
        var member = share.NewMember();
        var session = await member.PostAsync<SessionDto>("/api/web/registration", new
        {
            invitationToken = invitation.Token,
            username = "mallory",
            password = TestShare.PasswordFor("mallory"),
            role = "administrator",
        });
        Assert.Equal("reader", session.Member.Role);

        await admin.UpdateSettingsAsync(new JsonObject { ["registration.mode"] = "open" });
        var open = await share.NewMember().PostAsync<SessionDto>("/api/web/registration", new
        {
            username = "trudy",
            password = TestShare.PasswordFor("trudy"),
            role = "administrator",
        });
        Assert.Equal("reader", open.Member.Role);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Http.GetAsync("/api/web/admin/invitations")).StatusCode);
    }
}
