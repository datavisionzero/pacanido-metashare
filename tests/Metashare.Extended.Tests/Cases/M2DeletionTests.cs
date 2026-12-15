using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Account;
using Metashare.Server.Features.ApiKeys;
using Metashare.Server.Features.Documents;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Sessions;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-07 as far as it concerns accounts: deletion with the default 14-day grace period and with zero days, cancellation
/// that restores eligible access without reviving keys, and final deletion that removes personal data while published
/// work stays attributed to Deleted User. Submissions, notifications, private messages, and hash confirmations are
/// removed or anonymized by their features' lifecycle handlers; their stubs are below.
/// </summary>
public sealed class M2DeletionTests(PostgresFixture postgres)
{
    private static object Confirm(string username) => new { currentPassword = TestShare.PasswordFor(username), confirm = true };

    [Fact]
    [Trait("Case", "M2-07")]
    public async Task Deletion_with_the_default_grace_period_deactivates_at_once_and_cancellation_restores_access_without_keys()
    {
        var recorder = new LifecycleRecorder();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = recorder.Install });
        var admin = await share.CompleteSetupAsync();
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        var key = await cass.CreateApiKeyAsync("Library");
        var cassId = await admin.MemberIdAsync("cass");
        var now = share.Clock.GetUtcNow();

        var preview = await cass.GetAsync<DeletionPreviewDto>("/api/web/account/deletion");
        Assert.Equal((14, now.AddDays(14), false, "active"), (preview.GraceDays, preview.FinalAt, preview.Immediate, preview.Status));
        Assert.NotEmpty(preview.Removed);
        Assert.Contains(preview.Remains, r => r.Contains("Deleted User", StringComparison.Ordinal));
        Assert.Null(preview.Blocked);

        // Re-authentication and an explicit confirmation are required.
        Assert.Equal("invalid_password", Assert.Single((await cass.FailAsync(HttpMethod.Post, "/api/web/account/deletion",
            new { currentPassword = "not my password at all", confirm = true }, HttpStatusCode.UnprocessableEntity)).Fields!).Code);
        await cass.FailAsync(HttpMethod.Post, "/api/web/account/deletion", new { currentPassword = TestShare.PasswordFor("cass") },
            HttpStatusCode.UnprocessableEntity);

        var result = await cass.PostAsync<DeletionResultDto>("/api/web/account/deletion", Confirm("cass"));
        Assert.Equal(("deletion_pending", now.AddDays(14)), (result.Status, result.FinalAt));
        Assert.Equal(HttpStatusCode.Unauthorized, await cass.OrdinaryStatusAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await share.KeyStatusAsync(key.Secret));
        var call = Assert.Single(recorder.Calls);
        Assert.Equal(("deletion_requested", cassId, true, "deletion_pending"), (call.Event, call.MemberId, call.InTransaction, call.StoredStatus));

        // During the grace period the member can sign in only to cancel, also without an email address.
        var back = share.NewMember();
        await back.SignInAsync("cass");
        var bootstrap = await back.SecurityBootstrapAsync();
        Assert.Equal("deletion_pending", bootstrap.NextStep);
        Assert.Equal(now.AddDays(14), bootstrap.Access!.DeletionFinalAt);
        Assert.Equal("deletion_pending", (await back.FailAsync(HttpMethod.Get, "/api/web/home", null, HttpStatusCode.Forbidden)).Code);
        await back.ExpectStatusAsync(HttpMethod.Get, "/api/web/account/security", null, HttpStatusCode.Forbidden);
        await back.ExpectStatusAsync(HttpMethod.Get, "/api/web/account", null, HttpStatusCode.Forbidden);
        Assert.Equal("deletion_pending", (await back.GetAsync<DeletionPreviewDto>("/api/web/account/deletion")).Status);
        Assert.Equal("deletion_pending", (await admin.GetAsync<MemberDetailDto>($"/api/web/admin/members/{cassId}")).Status);

        share.Clock.Advance(TimeSpan.FromDays(13));
        await back.ExpectStatusAsync(HttpMethod.Post, "/api/web/account/deletion/cancel", new { }, HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.OK, await back.OrdinaryStatusAsync());
        Assert.Null((await back.SecurityBootstrapAsync()).NextStep);
        // Revoked keys stay revoked.
        Assert.Equal(HttpStatusCode.Unauthorized, await share.KeyStatusAsync(key.Secret));

        // The cancelled deadline never erases the account.
        share.Clock.Advance(TimeSpan.FromDays(2));
        await share.RunDueActionsAsync();
        Assert.Equal(HttpStatusCode.OK, await back.OrdinaryStatusAsync());
        Assert.Equal(["account.deletion_cancelled", "account.deletion_requested"],
            (await admin.AuditAsync("account.")).Items.Select(e => e.Action));
    }

    [Fact]
    [Trait("Case", "M2-07")]
    public async Task Cancellation_while_suspended_keeps_the_account_locked_until_the_suspension_ends()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        var cassId = await admin.MemberIdAsync("cass");
        await cass.PostAsync<DeletionResultDto>("/api/web/account/deletion", Confirm("cass"));
        await admin.SuspendAsync(cassId, new { until = share.Clock.GetUtcNow().AddDays(2) });

        var back = share.NewMember();
        await back.SignInAsync("cass");
        await back.ExpectStatusAsync(HttpMethod.Post, "/api/web/account/deletion/cancel", new { }, HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.Unauthorized, await back.OrdinaryStatusAsync());
        await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/session", new { username = "cass", password = TestShare.PasswordFor("cass") },
            HttpStatusCode.Forbidden);
        share.Clock.Advance(TimeSpan.FromDays(2));
        var later = share.NewMember();
        await later.SignInAsync("cass");
        Assert.Equal(HttpStatusCode.OK, await later.OrdinaryStatusAsync());
    }

    [Fact]
    [Trait("Case", "M2-07")]
    public async Task Final_deletion_removes_personal_data_and_published_work_stays_attributed_to_Deleted_User()
    {
        var recorder = new LifecycleRecorder();
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services =>
            {
                recorder.Install(services);
                mail.Install(services);
            },
        });
        var admin = await share.CompleteSetupAsync();
        await admin.EnableTestedEmailAsync();
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        var cassId = await admin.MemberIdAsync("cass");
        await cass.VerifyOwnEmailAsync(mail, "cass@example.org");
        await cass.PutAsync<JsonObject>("/api/web/account/display-name", new { displayName = "Cass Example" });
        await cass.EnrollTwoFactorAsync(share);
        await cass.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = TestShare.PasswordFor("cass") });
        await cass.CreateApiKeyAsync("Library");
        var videoId = await CatalogScenario.PublishVideoAsync(cass, admin, "Harbor Lights");
        await admin.PublishDocumentAsync("community_rules", "Be kind.", "read_only");
        await cass.AcknowledgeAsync("community_rules", 1);

        await cass.PostAsync<DeletionResultDto>("/api/web/account/deletion", Confirm("cass"));
        share.Clock.Advance(TimeSpan.FromDays(13));
        await share.RunDueActionsAsync();
        Assert.Equal("deletion_pending", (await admin.GetAsync<MemberDetailDto>($"/api/web/admin/members/{cassId}")).Status);
        share.Clock.Advance(TimeSpan.FromDays(1));
        Assert.True(await share.RunDueActionsAsync() >= 1);

        // The account is a tombstone: no username, email, display name, credentials, or personal rows remain.
        var tombstone = await share.QueryAsync(db => db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == cassId));
        Assert.Equal(("deleted", "Deleted User", null, null, ""), (tombstone.Status, tombstone.Username, tombstone.Email, tombstone.DisplayName, tombstone.PasswordHash));
        Assert.Null(tombstone.TotpSecret);
        Assert.DoesNotContain("cass", tombstone.UsernameNormalized, StringComparison.Ordinal);
        Assert.Equal(0, await share.QueryAsync(db => db.Set<SessionEntity>().CountAsync(s => s.MemberId == cassId)));
        Assert.Equal(0, await share.QueryAsync(db => db.Set<ApiKeyEntity>().CountAsync(k => k.MemberId == cassId)));
        Assert.Equal(0, await share.QueryAsync(db => db.Set<AccountCodeEntity>().CountAsync(c => c.MemberId == cassId)));
        Assert.Equal(0, await share.QueryAsync(db => db.Set<EmailVerificationEntity>().CountAsync(v => v.MemberId == cassId)));
        Assert.Equal(0, await share.QueryAsync(db => db.Set<DocumentAcknowledgmentEntity>().CountAsync(a => a.MemberId == cassId)));
        Assert.Equal(["deletion_requested", "deleted"], recorder.Calls.Where(c => c.MemberId == cassId).Select(c => c.Event));
        var deleted = recorder.Calls.Single(c => c.Event == "deleted");
        Assert.True(deleted.InTransaction);
        Assert.Equal("Deleted User", deleted.StoredUsername);

        // Nobody can sign in as the deleted member, and the name is free for a new account.
        await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/session", new { username = "cass", password = TestShare.PasswordFor("cass") },
            HttpStatusCode.Unauthorized);
        await share.AddMemberAsync(admin, "reader", "cass");

        // Published work stays and is attributed to Deleted User.
        var record = await admin.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}");
        Assert.Equal("Deleted User", record.Attribution.Author!.Username);

        // The audit log shows Deleted User without any identifier.
        var audit = await admin.AuditAsync();
        var aboutCass = audit.Items.Where(e => e.Action.StartsWith("account.", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(aboutCass);
        Assert.All(aboutCass, e => Assert.Equal(new AuditSubjectDto("member", null, "Deleted User"), e.Subject));
        Assert.Contains(audit.Items, e => e.Actor is { Username: "Deleted User", Deleted: true });
        var text = JsonSerializer.Serialize(audit);
        Assert.DoesNotContain(cassId.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain("cass@example.org", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Cass Example", text, StringComparison.Ordinal);
        var members = await admin.GetAsync<MemberListDto>("/api/web/admin/members");
        Assert.DoesNotContain(members.Items, m => m.Id == cassId);
    }

    [Fact]
    [Trait("Case", "M2-07")]
    public async Task A_zero_day_grace_period_deletes_immediately_and_irreversibly()
    {
        var recorder = new LifecycleRecorder();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = recorder.Install });
        var admin = await share.CompleteSetupAsync();
        await admin.SetSettingAsync("accounts.deletion_grace_days", 0);
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        var cassId = await admin.MemberIdAsync("cass");

        var preview = await cass.GetAsync<DeletionPreviewDto>("/api/web/account/deletion");
        Assert.True(preview.Immediate);
        Assert.Equal(share.Clock.GetUtcNow(), preview.FinalAt);
        var result = await cass.PostAsync<DeletionResultDto>("/api/web/account/deletion", Confirm("cass"));
        Assert.Equal(("deleted", (DateTimeOffset?)null), (result.Status, result.FinalAt));

        await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/session", new { username = "cass", password = TestShare.PasswordFor("cass") },
            HttpStatusCode.Unauthorized);
        var tombstone = await share.QueryAsync(db => db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == cassId));
        Assert.Equal("deleted", tombstone.Status);
        Assert.Equal(["deletion_requested", "deleted"], recorder.Calls.Select(c => c.Event));
        Assert.All(recorder.Calls, c => Assert.True(c.InTransaction));
        await admin.ExpectStatusAsync(HttpMethod.Get, $"/api/web/admin/members/{cassId}", null, HttpStatusCode.NotFound);
    }

    [Fact(Skip = "Needs the contribution engine's IMemberLifecycleHandler: closing open submissions and releasing locks on a deletion request.")]
    [Trait("Case", "M2-07")]
    public void Cancellation_does_not_revive_closed_submissions()
    {
    }

    [Fact(Skip = "Needs the notification and administrative message features: their OnDeletedAsync removes both copies.")]
    [Trait("Case", "M2-07")]
    public void Final_deletion_removes_notifications_and_private_administrative_messages()
    {
    }

    [Fact(Skip = "Needs the contribution engine's IMemberLifecycleHandler: hash confirmations keep counting without a member link.")]
    [Trait("Case", "M2-07")]
    public void Anonymous_hash_confirmations_survive_final_deletion()
    {
    }
}
