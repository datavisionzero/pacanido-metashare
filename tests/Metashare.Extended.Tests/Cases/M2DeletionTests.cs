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
/// M2-07 through the account endpoints and the scheduled deletion: the default 14-day grace period and zero days,
/// cancellation that restores eligible access without reviving keys or closed submissions, and final deletion that
/// removes personal data, notifications, private drafts, and unsuccessful work from every table that references the
/// member, while published work and OSHash associations stay and the history shows Deleted User. The member's hash
/// confirmations keep counting without the link to the account (M3-06). Private administrative messages (M5) are
/// recorded as remaining work.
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
        var videoId = await CatalogScenario.PublishVideoAsync(cass, admin, "Harbor Lights");
        var open = await cass.SubmitForReviewAsync(M2Scenario.Edit(videoId, "video", 1, new { title = "Harbour Lights" }));
        var draft = await cass.CreateDraftAsync(M2Scenario.Create("d", "video", new { title = "Glass harbor" }));

        var preview = await cass.GetAsync<DeletionPreviewDto>("/api/web/account/deletion");
        Assert.True(preview.Immediate);
        Assert.Equal(1, preview.PublishedRevisions);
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

        // The open submission closed and was removed with the private draft; the published video survives.
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id = '{open}' OR (author_id = '{cassId}' AND status <> 'approved')"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM drafts WHERE id = '{draft.Id}'"));
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        var record = await admin.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}");
        Assert.Equal(("Harbor Lights", "Deleted User"), (record.Document["title"]!.GetValue<string>(), record.Attribution.Author!.Username));
        Assert.Empty(await IntegrationScenario.StoredNoticesAsync(share, cassId));
    }

    [Fact]
    [Trait("Case", "M2-07")]
    public async Task Cancellation_restores_access_but_revives_neither_keys_nor_closed_submissions()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Clockwork owl" }),
            M2Scenario.Create("b", "video", new { title = "Velvet curtain" }));
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var carlaId = world.Carla.Id();
        var key = await world.Carla.CreateApiKeyAsync("Library");
        var waiting = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Clockwork owls" }));
        var correcting = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "Velvet curtains" }));
        await world.Admin.RequestChangesAsync(correcting, 1);

        // Confirmation stops sessions and keys, closes open submissions with one notice each, and releases the locks.
        var requested = await world.Carla.RequestDeletionAsync();
        Assert.Equal("deletion_pending", requested.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, await world.Carla.OrdinaryStatusAsync());
        Assert.Equal(IntegrationScenario.All(HttpStatusCode.Unauthorized), await share.SourceApiAsync(key.Secret));
        foreach (var id in new[] { waiting, correcting })
        {
            Assert.Equal("account_deletion", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT closed_reason FROM submissions WHERE id = '{id}'"));
            Assert.Empty(await IntegrationScenario.PendingSubmissionActionsAsync(share, id));
            Assert.Equal(1, await IntegrationScenario.StoredNoticeCountAsync(share, carlaId, "submission_closed", id));
        }
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));

        // Cancellation within the grace period restores access; the keys and the submissions stay as they were.
        share.Clock.Advance(TimeSpan.FromDays(2));
        await world.Carla.SignInAsync("carla");
        await world.Carla.ExpectStatusAsync(HttpMethod.Post, "/api/web/account/deletion/cancel", new { }, HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.OK, await world.Carla.OrdinaryStatusAsync());
        Assert.Equal(IntegrationScenario.All(HttpStatusCode.Unauthorized), await share.SourceApiAsync(key.Secret));
        foreach (var id in new[] { waiting, correcting })
        {
            Assert.Equal("closed", (await world.Carla.OwnAsync(id))["status"]!.GetValue<string>());
        }
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("Clockwork owl", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
        Assert.Equal("Velvet curtain", (await world.Admin.RecordAsync(ids["b"]))["title"]!.GetValue<string>());
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE author_id = '{carlaId}' AND status = 'pending'"));

        // The member contributes again with fresh work and a new key.
        var fresh = await world.Carla.CreateApiKeyAsync("Library again");
        Assert.Equal(HttpStatusCode.OK, (await share.SourceApiAsync(fresh.Secret)).Discovery);
        await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Clockwork owls" }));
        Assert.Equal("account.deletion_cancelled", (await world.Admin.AuditAsync("account.deletion_cancelled")).Items.Single().Action);
    }

    private const string Leaving = "zephyrine";
    private const string LeavingEmail = "zephyrine@example.org";
    private const string LeavingDisplayName = "Zephyrine Example";
    private const string LeavingReviewer = "mayabelle";

    [Fact]
    [Trait("Case", "M2-07")]
    [Trait("Case", "M3-06")]
    public async Task Final_deletion_removes_every_personal_row_and_keeps_published_work_and_hash_associations()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        var admin = await share.CompleteSetupAsync();
        await admin.EnableTestedEmailAsync();
        var founderId = admin.Id();
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");

        // The leaving member joins through an invitation restricted to their address and verifies it.
        var invitation = await admin.PostAsync<CreatedInvitationWithEmailDto>("/api/web/admin/invitations", new { role = "contributor", email = LeavingEmail });
        var zeph = await share.RegisterAsync(invitation.Token, Leaving, LeavingEmail);
        var zephId = zeph.Id();
        await share.NewMember().PostAsync<JsonObject>("/api/web/account/email/verify", new { token = mail.LastToken(LeavingEmail, "verify-email") });
        await zeph.PutAsync<JsonObject>("/api/web/account/display-name", new { displayName = LeavingDisplayName });
        await zeph.EnrollTwoFactorAsync(share);
        await zeph.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = TestShare.PasswordFor(Leaving) });
        await admin.PublishDocumentAsync("community_rules", "Be kind.", "read_only");
        await zeph.AcknowledgeAsync("community_rules", 1);

        // Published work with a file version and an OSHash, plus open, rejected, and private work.
        var videoId = await CatalogScenario.PublishVideoAsync(zeph, admin, "Harbor Lights");
        var (versionStatus, _, _) = await zeph.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash });
        Assert.Equal(HttpStatusCode.Created, versionStatus);
        // The leaving member confirms another member's match, and another member confirms theirs.
        var pierId = await CatalogScenario.PublishVideoAsync(cleo, admin, "Quiet Pier");
        var (_, pierVersion, _) = await admin.AddVersionAsync(pierId, new { oshash = PacanidoFixture.NewUnknownOsHash() });
        await zeph.PostAsync<JsonObject>($"/api/web/records/{pierId}/versions/{pierVersion!.Version.Id}/confirm", new { });
        var harborVersion = (await admin.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}")).Versions!.Single().Id;
        await cleo.PostAsync<JsonObject>($"/api/web/records/{videoId}/versions/{harborVersion}/confirm", new { });
        var key = await zeph.CreateApiKeyAsync("Library");
        Assert.Equal(IntegrationScenario.AllOk, await share.SourceApiAsync(key.Secret));
        var open = await zeph.SubmitForReviewAsync(M2Scenario.Edit(videoId, "video", 1, new { title = "Harbour Lights" }));
        await zeph.CommentAsync(open, "The spelling follows the poster.", asReviewer: false);
        var rejected = await zeph.SubmitForReviewAsync(M2Scenario.Create("r", "video", new { title = "Tin soldier" }));
        await admin.RejectAsync(rejected, 1);
        var draft = await zeph.CreateDraftAsync(M2Scenario.Create("d", "video", new { title = "Glass harbor" }));
        // A saved search and list preferences (M5) leave with the member.
        await zeph.PostAsync<JsonObject>("/api/web/saved-searches", new { name = "Harbor videos", collection = "videos", parameters = new { q = "harbor" } });
        await zeph.PutAsync<JsonObject>("/api/web/list-preferences", new { pageSize = 25, views = new { videos = "table" } });

        // A second leaving member is an Administrator who was recovered from the console and reviewed Cleo's work.
        var maya = await share.AddMemberAsync(admin, "trusted_contributor", LeavingReviewer);
        var mayaId = maya.Id();
        await admin.ChangeRoleAsync(mayaId, "administrator");
        var passwordFile = Path.Combine(Path.GetTempPath(), $"metashare-recover-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(passwordFile, TestShare.PasswordFor(LeavingReviewer) + "\n", TestContext.Current.CancellationToken);
        try
        {
            Assert.Equal(0, (await share.RunCliAsync(["admin", "recover", "--username", LeavingReviewer, "--password-file", passwordFile])).ExitCode);
        }
        finally
        {
            File.Delete(passwordFile);
        }
        Assert.Single(await admin.NoticesAsync("administrator_recovered"));
        await maya.SignInAsync(LeavingReviewer);
        var cleos = await cleo.SubmitForReviewAsync(M2Scenario.Create("c", "video", new { title = "Paper lantern" }));
        await maya.PutAsync<JsonObject>("/api/web/review/preferences", new { sort = "submitted_asc" });
        await maya.ExpectStatusAsync(HttpMethod.Post, $"/api/web/review/submissions/{cleos}/presence", new { revision = 1 }, HttpStatusCode.OK);
        await maya.CommentAsync(cleos, "Which year is this from?", asReviewer: true);
        await maya.RequestChangesAsync(cleos, 1);
        await cleo.ReviseAsync(cleos, 1, M2Scenario.Create("c", "video", new { title = "Paper lantern (1950)" }));
        Assert.Equal(mayaId.ToString(), await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT preferred_reviewer_id::text FROM submissions WHERE id = '{cleos}'"));
        var mayaReviewed = await zeph.SubmitForReviewAsync(M2Scenario.Create("m", "video", new { title = "Marble staircase" }));
        await maya.ApproveAsync(mayaReviewed, 1);

        var hashBefore = await DatabaseSnapshot.TakeAsync(share.Database,
            "SELECT video_id || '|' || version_id || '|' || state || '|' || supplier_role || '|' || (SELECT count(*) FROM hash_confirmations c WHERE c.association_id = hash_associations.id AND c.removed_at IS NULL) FROM hash_associations ORDER BY id");
        Assert.NotEmpty(await IntegrationScenario.StoredNoticesAsync(share, zephId));
        // The scan below finds personal data where it exists.
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM members t WHERE t::text ILIKE '%{LeavingDisplayName}%'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM invitations t WHERE t::text ILIKE '%{LeavingEmail}%'"));
        await zeph.RequestDeletionAsync();
        await maya.RequestDeletionAsync();
        share.Clock.Advance(TimeSpan.FromDays(14));
        Assert.True(await share.RunDueActionsAsync() >= 2);

        // Every table that references a member removed or anonymized the leaving members' rows.
        foreach (var memberId in new[] { zephId, mayaId })
        {
            Assert.Equal("deleted", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM members WHERE id = '{memberId}'"));
            foreach (var (column, treatment) in MemberReferences)
            {
                if (treatment is Treatment.Removed or Treatment.Cleared)
                {
                    var (table, name) = Split(column);
                    var filter = column == "notifications.subject_id" ? $"subject_type = 'member' AND {name} = '{memberId}'" : $"{name}::text = '{memberId}'";
                    Assert.True(await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM {table} WHERE {filter}") == 0, $"{column} still references a deleted member.");
                }
            }
        }

        // No row anywhere holds the username, the address, or the display name.
        foreach (var table in await TablesAsync(share))
        {
            foreach (var value in new[] { Leaving, LeavingEmail, LeavingDisplayName, LeavingReviewer })
            {
                var count = await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM {table} t WHERE t::text ILIKE '%{value}%'");
                Assert.True(count == 0, $"Table {table} still holds personal data of a deleted member.");
            }
        }

        // Published work, its file version, and the OSHash association stay; the hash keeps its counts without the link.
        var record = await admin.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}");
        Assert.Equal(("Harbor Lights", "Deleted User"), (record.Document["title"]!.GetValue<string>(), record.Attribution.Author!.Username));
        Assert.Equal(HttpStatusCode.OK, (await SourceApi.LookupAsync(share.NewApiClient((await admin.CreateApiKeyAsync("Check")).Secret), PacanidoFixture.KnownOsHash)).Status);
        Assert.Equal(hashBefore, await DatabaseSnapshot.TakeAsync(share.Database,
            "SELECT video_id || '|' || version_id || '|' || state || '|' || supplier_role || '|' || (SELECT count(*) FROM hash_confirmations c WHERE c.association_id = hash_associations.id AND c.removed_at IS NULL) FROM hash_associations ORDER BY id"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM hash_associations WHERE supplied_by = '{zephId}'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM hash_confirmations WHERE member_id IS NULL AND removed_at IS NULL"));
        var pier = await admin.GetAsync<RecordDetailDto>($"/api/web/records/{pierId}");
        Assert.Equal(1, pier.Versions!.Single().Confirmations);
        Assert.Equal(zephId.ToString(), await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT created_by::text FROM video_versions WHERE video_id = '{videoId}'"));
        var marbleId = await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT id FROM records WHERE document->>'title' = 'Marble staircase'");
        var marble = (await admin.GetAsync<RecordDetailDto>($"/api/web/records/{marbleId}")).Attribution;
        Assert.Equal(("Deleted User", "Deleted User"), (marble.Author!.Username, marble.Reviewer!.Username));

        // Private and unsuccessful work is gone; approved submissions stay as history.
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id IN ('{open}', '{rejected}')"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM drafts WHERE id = '{draft.Id}'"));
        Assert.Equal(2L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE author_id = '{zephId}' AND status = 'approved'"));

        // Cleo's submission keeps the reviewer's feedback as Deleted User and loses the preferred reviewer.
        var thread = await cleo.GetAsync<JsonObject>($"/api/web/contributions/submissions/{cleos}/comments");
        Assert.All(thread["items"]!.AsArray().Where(c => c!["kind"]!.GetValue<string>() == "comment"),
            c => Assert.Equal("Deleted User", c!["author"]!["username"]!.GetValue<string>()));
        Assert.Null(await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT preferred_reviewer_id::text FROM submissions WHERE id = '{cleos}'"));
        Assert.Equal("pending", (await cleo.OwnAsync(cleos))["status"]!.GetValue<string>());

        // The founder's notice about the recovered Administrator is gone; their other notices stay.
        Assert.Empty(await admin.NoticesAsync("administrator_recovered"));
        Assert.NotEmpty(await admin.NoticesAsync());
        Assert.Empty(await IntegrationScenario.StoredNoticesAsync(share, zephId));
        Assert.Empty(await IntegrationScenario.StoredNoticesAsync(share, mayaId));
    }

    [Fact]
    [Trait("Case", "M2-07")]
    public async Task Every_member_reference_in_the_schema_has_a_deletion_treatment()
    {
        await using var share = await TestShare.StartAsync(postgres);

        // Every uuid column, every column with a foreign key to members, and every polymorphic subject column.
        var columns = await DatabaseSnapshot.TakeAsync(share.Database, """
            SELECT DISTINCT c.table_name || '.' || c.column_name
            FROM information_schema.columns c
            WHERE c.table_schema = 'public' AND (c.data_type = 'uuid' OR c.column_name = 'subject_id')
            UNION
            SELECT DISTINCT kcu.table_name || '.' || kcu.column_name
            FROM information_schema.referential_constraints rc
            JOIN information_schema.key_column_usage kcu ON kcu.constraint_name = rc.constraint_name AND kcu.constraint_schema = rc.constraint_schema
            JOIN information_schema.constraint_column_usage ccu ON ccu.constraint_name = rc.unique_constraint_name AND ccu.constraint_schema = rc.unique_constraint_schema
            WHERE ccu.table_name = 'members' AND kcu.table_schema = 'public'
            ORDER BY 1
            """);
        var unclassified = columns.Except(MemberReferences.Keys.Concat(NotMemberReferences)).ToList();
        Assert.True(unclassified.Count == 0,
            "Classify each new column in MemberReferences (and handle it at final deletion) or in NotMemberReferences: " + string.Join(", ", unclassified));
        Assert.Empty(MemberReferences.Keys.Concat(NotMemberReferences).Except(columns));
    }

    /// <summary>What final deletion does with a column that can hold a member's ID.</summary>
    private enum Treatment
    {
        /// <summary>The rows of the member are deleted.</summary>
        Removed,

        /// <summary>The column is cleared, the row stays.</summary>
        Cleared,

        /// <summary>The column keeps pointing to the tombstone, which shows as Deleted User and holds no personal data.</summary>
        Tombstone,
    }

    private static readonly Dictionary<string, Treatment> MemberReferences = new(StringComparer.Ordinal)
    {
        ["members.id"] = Treatment.Tombstone,
        ["members.suspended_by"] = Treatment.Tombstone,
        ["setup_state.completed_by"] = Treatment.Tombstone,
        ["share_settings.updated_by"] = Treatment.Tombstone,
        ["sessions.member_id"] = Treatment.Removed,
        ["api_keys.member_id"] = Treatment.Removed,
        ["api_usage_daily.member_id"] = Treatment.Removed,
        ["api_request_allowance.member_id"] = Treatment.Removed,
        ["api_operation_receipts.member_id"] = Treatment.Removed,
        ["submission_events.member_id"] = Treatment.Removed,
        ["account_codes.member_id"] = Treatment.Removed,
        ["account_codes.issued_by"] = Treatment.Tombstone,
        ["email_verifications.member_id"] = Treatment.Removed,
        ["document_acknowledgments.member_id"] = Treatment.Removed,
        ["community_documents.draft_updated_by"] = Treatment.Tombstone,
        ["community_document_revisions.published_by"] = Treatment.Tombstone,
        ["invitations.created_by"] = Treatment.Tombstone,
        ["invitations.redeemed_by"] = Treatment.Tombstone,
        ["invitations.revoked_by"] = Treatment.Tombstone,
        ["audit_log.actor_id"] = Treatment.Tombstone,
        ["audit_log.subject_id"] = Treatment.Tombstone,
        ["record_revisions.author_id"] = Treatment.Tombstone,
        ["record_revisions.reviewer_id"] = Treatment.Tombstone,
        ["video_versions.created_by"] = Treatment.Tombstone,
        ["hash_associations.supplied_by"] = Treatment.Cleared,
        ["hash_associations.ended_by"] = Treatment.Tombstone,
        ["hash_confirmations.member_id"] = Treatment.Cleared,
        ["hash_confirmations.removed_by"] = Treatment.Tombstone,
        ["hash_reports.reporter_id"] = Treatment.Cleared,
        ["hash_reports.decided_by"] = Treatment.Tombstone,
        ["hash_blocks.blocked_by"] = Treatment.Tombstone,
        ["hash_blocks.lifted_by"] = Treatment.Tombstone,
        ["record_archivals.archived_by"] = Treatment.Tombstone,
        ["record_archivals.ended_by"] = Treatment.Tombstone,
        ["record_merges.merged_by"] = Treatment.Tombstone,
        ["drafts.author_id"] = Treatment.Removed,
        ["draft_records.author_id"] = Treatment.Removed,
        ["submissions.author_id"] = Treatment.Tombstone,
        ["submissions.decided_by"] = Treatment.Tombstone,
        ["submissions.changes_requested_by"] = Treatment.Tombstone,
        ["submissions.preferred_reviewer_id"] = Treatment.Cleared,
        ["submission_comments.author_id"] = Treatment.Cleared,
        ["review_queue_preferences.member_id"] = Treatment.Removed,
        ["saved_searches.member_id"] = Treatment.Removed,
        ["list_preferences.member_id"] = Treatment.Removed,
        ["review_presence.member_id"] = Treatment.Removed,
        ["notifications.member_id"] = Treatment.Removed,
        ["notifications.subject_id"] = Treatment.Removed,
        ["scheduled_actions.subject_id"] = Treatment.Tombstone,
        ["profiles.published_by"] = Treatment.Tombstone,
        ["profile_revisions.published_by"] = Treatment.Tombstone,
        ["profile_drafts.created_by"] = Treatment.Tombstone,
        ["profile_drafts.updated_by"] = Treatment.Tombstone,
        ["image_references.member_id"] = Treatment.Removed,
        ["image_uses.uploaded_by"] = Treatment.Tombstone,
        ["image_uses.hidden_by"] = Treatment.Tombstone,
        ["object_storage_state.verified_by"] = Treatment.Tombstone,
        ["share_logo.updated_by"] = Treatment.Tombstone,
        ["content_reports.reporter_id"] = Treatment.Cleared,
        ["content_reports.member_id"] = Treatment.Tombstone,
        ["content_decisions.member_id"] = Treatment.Tombstone,
        ["content_decisions.decided_by"] = Treatment.Tombstone,
        ["content_decisions.reversed_by"] = Treatment.Tombstone,
        ["content_restrictions.member_id"] = Treatment.Tombstone,
        ["content_restrictions.lifted_by"] = Treatment.Tombstone,
        ["announcements.author_id"] = Treatment.Tombstone,
        ["announcements.updated_by"] = Treatment.Tombstone,
        ["admin_conversations.member_id"] = Treatment.Removed,
        ["admin_conversations.started_by"] = Treatment.Cleared,
        ["admin_messages.author_id"] = Treatment.Removed,
        ["notification_preferences.member_id"] = Treatment.Removed,
        ["notification_digests.member_id"] = Treatment.Removed,
        ["onboarding_progress.member_id"] = Treatment.Removed,
    };

    /// <summary>uuid columns that never hold a member ID.</summary>
    private static readonly string[] NotMemberReferences =
    [
        // Public discovery UUIDs are generated independently and never store a members.id reference.
        "members.contribution_id",
        "setup_state.share_id",
        "hash_index_state.generation",
        "drafts.id",
        "drafts.source_submission_id",
        "draft_records.draft_id",
        "email_verifications.id",
        "hash_reports.id",
        "record_archivals.submission_id",
        "record_archivals.ended_submission_id",
        "request_claims.submission_id",
        "account_codes.id",
        "invitations.id",
        "notifications.id",
        "record_external_ids.submission_id",
        "record_locks.submission_id",
        "submission_events.submission_id",
        "submission_events.comment_id",
        "record_merges.id",
        "record_revisions.submission_id",
        "review_presence.submission_id",
        "sessions.id",
        "submission_comments.id",
        "submission_comments.parent_id",
        "submission_comments.submission_id",
        "submission_names.submission_id",
        "submission_revisions.submission_id",
        "submissions.id",
        "submissions.reuses_submission_id",
        "image_references.draft_id",
        "image_references.submission_id",
        "content_reports.id",
        "content_reports.decision_id",
        "content_decisions.id",
        "content_restrictions.decision_id",
        "announcements.id",
        "admin_conversations.id",
        "admin_messages.id",
        "admin_messages.conversation_id",
        "saved_searches.id",
    ];

    private static (string Table, string Column) Split(string column) => (column[..column.IndexOf('.')], column[(column.IndexOf('.') + 1)..]);

    private static async Task<IReadOnlyList<string>> TablesAsync(TestShare share) =>
        await DatabaseSnapshot.TakeAsync(share.Database,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' ORDER BY 1");
}
