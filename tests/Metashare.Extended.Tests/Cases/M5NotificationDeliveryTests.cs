using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-08 notification delivery (decision record 0028): in-app notices without SMTP, per-type delivery, email only to
/// verified addresses, daily digests that skip empty days, a recheck of permissions and deadlines at send time, and
/// exactly-once sending across competing workers and downtime on the fixture clock.
/// </summary>
public sealed class M5NotificationDeliveryTests(PostgresFixture postgres)
{
    private static object EditTitle(string videoId, string title, int baseRevision = 1) => M2Scenario.Edit(videoId, "video", baseRevision, new { title });

    private static Task<DispatchResult> DispatchAsync(TestShare share) =>
        share.Services.GetRequiredService<NotificationEmailDispatcher>().RunAsync(TestContext.Current.CancellationToken);

    private static Task<JsonObject> SetDeliveryAsync(MemberClient member, string type, string delivery) =>
        member.PutAsync<JsonObject>("/api/web/account/notification-settings", new { types = new Dictionary<string, string> { [type] = delivery } });

    private static async Task<string> EmailStateAsync(TestShare share, Guid memberId, string kind) =>
        string.Join(",", await DatabaseSnapshot.TakeAsync(share.Database,
            $"SELECT email_state || coalesce(':' || email_skip_reason, '') FROM notifications WHERE member_id = '{memberId}' AND kind = '{kind}' ORDER BY created_at, id"));

    private static async Task<(TestShare Share, RecordingEmailTransport Mail, M2World World, string Video)> StartAsync(PostgresFixture postgres, bool smtp = true)
    {
        var mail = new RecordingEmailTransport();
        var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = mail.Install });
        var world = await M2World.CreateAsync(share);
        if (smtp)
        {
            await world.Admin.EnableTestedEmailAsync();
            await world.Carla.VerifyOwnEmailAsync(mail, "carla@example.org");
        }
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Salt marsh" })))["v"];
        return (share, mail, world, video);
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Without_smtp_every_notice_arrives_in_the_app_and_no_email_is_sent_or_kept_for_later()
    {
        var (share, mail, world, video) = await StartAsync(postgres, smtp: false);
        await using var _ = share;
        var id = await world.Carla.SubmitForReviewAsync(EditTitle(video, "Salt marsh at dawn"));
        await world.Admin.CommentAsync(id, "Which dawn?", asReviewer: true);
        await world.Admin.RequestChangesAsync(id, 1, "Name the year.");
        using (var created = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/announcements", new { title = "Welcome", body = "Hello everyone." }))
        {
            await MemberClient.Expect(created, HttpStatusCode.Created);
        }

        // In-app notices arrive at once and the bell counts them.
        Assert.Single(await world.Carla.NoticesAsync("submission_comment", id));
        Assert.Single(await world.Carla.NoticesAsync("submission_changes_requested", id));
        Assert.Single(await world.Carla.NoticesAsync("announcement"));
        Assert.Equal(3, (await world.Carla.GetAsync<JsonObject>("/api/web/notifications/unread-count"))["unread"]!.GetValue<int>());

        // Email delivery is unavailable, and choosing email is refused.
        var settings = await world.Carla.GetAsync<JsonObject>("/api/web/account/notification-settings");
        Assert.False(settings["emailAvailable"]!.GetValue<bool>());
        var refused = await world.Carla.FailAsync(HttpMethod.Put, "/api/web/account/notification-settings",
            new { types = new { submission_comments = "immediate" } }, HttpStatusCode.Conflict);
        Assert.Equal("email_unavailable", refused.Code);

        await DispatchAsync(share);
        Assert.Empty(mail.Messages);
        Assert.Equal("skipped:email_off,skipped:email_off", string.Join(",",
            await EmailStateAsync(share, world.Carla.Id(), "submission_comment"), await EmailStateAsync(share, world.Carla.Id(), "submission_changes_requested")));

        // Turning SMTP on later does not mail the old notices.
        await world.Admin.EnableTestedEmailAsync();
        var before = mail.Messages.Count;
        await world.Carla.VerifyOwnEmailAsync(mail, "carla@example.org");
        await DispatchAsync(share);
        Assert.Equal(before + 1, mail.Messages.Count);
        Assert.Contains("Verify", mail.Messages.Last().Subject, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Each_type_follows_the_members_choice_and_only_verified_addresses_receive_email()
    {
        var (share, mail, world, video) = await StartAsync(postgres);
        await using var _ = share;
        // Cleo has an address but never verified it.
        using (var change = await world.Cleo.SendAsync(HttpMethod.Put, "/api/web/account/email", new { email = "cleo@example.org", currentPassword = TestShare.PasswordFor("cleo") }))
        {
            await MemberClient.Expect(change, HttpStatusCode.OK);
        }
        var notVerified = await world.Cleo.FailAsync(HttpMethod.Put, "/api/web/account/notification-settings", new { types = new { changes_requested = "immediate" } }, HttpStatusCode.Conflict);
        Assert.Equal("email_not_verified", notVerified.Code);

        // Carla's settings: the defaults, then comments by digest and decisions in the app only.
        var settings = await world.Carla.GetAsync<JsonObject>("/api/web/account/notification-settings");
        Assert.True(settings["emailAvailable"]!.GetValue<bool>() && settings["emailVerified"]!.GetValue<bool>());
        Assert.DoesNotContain(settings["types"]!.AsArray(), t => t!["type"]!.GetValue<string>() == "review_new");
        Assert.Equal("immediate", settings["types"]!.AsArray().Single(t => t!["type"]!.GetValue<string>() == "changes_requested")!["delivery"]!.GetValue<string>());
        await SetDeliveryAsync(world.Carla, "submission_comments", "digest");
        await SetDeliveryAsync(world.Carla, "submission_decisions", "in_app");
        var unknownType = await world.Carla.FailAsync(HttpMethod.Put, "/api/web/account/notification-settings", new { types = new { review_new = "immediate" } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("unknown_type", unknownType.Fields!.Single().Code);

        var id = await world.Carla.SubmitForReviewAsync(EditTitle(video, "Salt marsh at dawn"));
        var cleos = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("s", "studio", new { name = "Heron Films" }));
        await world.Admin.CommentAsync(id, "Private remark about the dawn light.", asReviewer: true);
        await world.Admin.RequestChangesAsync(id, 1, "Secret reason: name the year.");
        await world.Admin.RequestChangesAsync(cleos, 1, "Use the registered name.");
        var sent = mail.Messages.Count;
        await DispatchAsync(share);

        // One immediate email: Carla's request for changes, with the deadline and a link, without the reason text.
        var email = Assert.Single(mail.Messages.Skip(sent));
        Assert.Equal("carla@example.org", email.To);
        Assert.Contains("requested changes", email.Subject, StringComparison.Ordinal);
        Assert.Contains($"https://share.test/contributions/submissions/{id}", email.Body, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"Resubmit by \w+day, \d+ \w+ 2027 at \d\d:\d\d UTC"), email.Body);
        Assert.DoesNotContain("Secret reason", email.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Private remark", email.Body, StringComparison.Ordinal);
        Assert.Equal("digest", await EmailStateAsync(share, world.Carla.Id(), "submission_comment"));
        Assert.Equal("skipped:no_verified_email", await EmailStateAsync(share, world.Cleo.Id(), "submission_changes_requested"));

        // Running again sends nothing more.
        await DispatchAsync(share);
        Assert.Equal(sent + 1, mail.Messages.Count);

        // The digest goes out after the next 07:00 UTC with the comment notice only, once.
        share.Clock.Advance(TimeSpan.FromHours(23));
        await DispatchAsync(share);
        var digest = Assert.Single(mail.Messages.Skip(sent + 1));
        Assert.Contains("Daily summary: 1 update", digest.Subject, StringComparison.Ordinal);
        Assert.Contains("A reviewer commented on your submission", digest.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("requested changes", digest.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Private remark", digest.Body, StringComparison.Ordinal);
        await DispatchAsync(share);
        Assert.Equal(sent + 2, mail.Messages.Count);
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM notification_digests WHERE member_id = '{world.Carla.Id()}' AND state = 'sent' AND item_count = 1"));

        // In-app delivery for decisions: the approval is in the bell and never mailed.
        await world.Carla.ReviseAsync(id, 1, EditTitle(video, "Salt marsh at dawn (1999)"));
        await world.Admin.ApproveAsync(id, 2);
        await DispatchAsync(share);
        Assert.Single(await world.Carla.NoticesAsync("submission_approved", id));
        Assert.Equal("skipped:in_app_only", await EmailStateAsync(share, world.Carla.Id(), "submission_approved"));
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Permissions_and_deadlines_are_rechecked_at_send_time_and_empty_digests_are_skipped()
    {
        var (share, mail, world, video) = await StartAsync(postgres);
        await using var _ = share;
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        await maya.VerifyOwnEmailAsync(mail, "maya@example.org");
        await SetDeliveryAsync(maya, "review_new", "immediate");
        await SetDeliveryAsync(maya, "review_revised", "digest");
        await SetDeliveryAsync(world.Carla, "correction_reminders", "digest");
        // The authors read change requests in the app, so only the notices under test can reach the mailbox.
        await SetDeliveryAsync(world.Carla, "changes_requested", "in_app");
        await SetDeliveryAsync(world.Cleo, "changes_requested", "in_app");
        var sent = mail.Messages.Count;

        // A new submission notifies Maya, but she loses the Moderator role before the email goes out: nothing is sent.
        var first = await world.Carla.SubmitForReviewAsync(EditTitle(video, "Salt marsh at noon"));
        Assert.Single(await maya.NoticesAsync("review_submitted", first));
        await world.Admin.ChangeRoleAsync(maya.Id(), "trusted_contributor");
        await DispatchAsync(share);
        Assert.Equal(sent, mail.Messages.Count);
        Assert.Equal("skipped:permission_changed", await EmailStateAsync(share, maya.Id(), "review_submitted"));
        await world.Admin.ChangeRoleAsync(maya.Id(), "moderator");

        // Maya gets the next one immediately; a second Moderator decides it before anything else happens.
        await world.Admin.ApproveAsync(first, 1);
        var second = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("s", "studio", new { name = "Heron Films" }));
        await DispatchAsync(share);
        var immediate = Assert.Single(mail.Messages.Skip(sent));
        Assert.Equal(("maya@example.org", true), (immediate.To, immediate.Subject.Contains("New submission to review", StringComparison.Ordinal)));
        sent = mail.Messages.Count;

        // Maya's revised-submission notice waits for the digest, but the submission is decided first: the digest is
        // empty and skipped.
        await maya.RequestChangesAsync(second, 1, "Use the registered name.");
        await world.Cleo.ReviseAsync(second, 1, M2Scenario.Create("s", "studio", new { name = "Heron Films Ltd." }));
        Assert.Single(await maya.NoticesAsync("review_resubmitted_to_you", second));
        await DispatchAsync(share);
        Assert.Equal("digest", await EmailStateAsync(share, maya.Id(), "review_resubmitted_to_you"));
        await world.Admin.ApproveAsync(second, 2);

        // Carla's correction reminder waits for the digest; she resubmits first, so it is omitted.
        var third = await world.Carla.SubmitForReviewAsync(EditTitle(video, "Salt marsh in March", 2));
        await world.Admin.SetCorrectionHoursAsync(2, 30);
        await world.Admin.RequestChangesAsync(third, 1, "Which year?");
        share.Clock.Advance(TimeSpan.FromHours(3));
        await share.RunDueActionsAsync();
        Assert.Single(await world.Carla.NoticesAsync("submission_correction_reminder", third));
        await DispatchAsync(share);
        // Only Maya's immediate notice about the new submission goes out now; the reminder waits for the digest.
        Assert.Equal(["maya@example.org"], mail.Messages.Skip(sent).Select(m => m.To));
        sent = mail.Messages.Count;
        await world.Carla.ReviseAsync(third, 1, EditTitle(video, "Salt marsh in March 2001", 2));
        await world.Admin.ApproveAsync(third, 2);

        share.Clock.Advance(TimeSpan.FromHours(24));
        await DispatchAsync(share);
        Assert.Empty(mail.Messages.Skip(sent).Select(m => $"{m.To}: {m.Subject}"));
        Assert.Equal("skipped:already_decided", await EmailStateAsync(share, maya.Id(), "review_resubmitted_to_you"));
        Assert.Equal("skipped:action_no_longer_pending", await EmailStateAsync(share, world.Carla.Id(), "submission_correction_reminder"));
        Assert.Equal(2L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM notification_digests WHERE state = 'empty' AND item_count = 0"));
        // In the app everything stays.
        Assert.Single(await world.Carla.NoticesAsync("submission_correction_reminder", third));
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Competing_workers_send_each_notice_and_each_digest_exactly_once()
    {
        var (share, mail, world, _) = await StartAsync(postgres);
        await using var __ = share;
        await world.Cleo.VerifyOwnEmailAsync(mail, "cleo@example.org");
        await SetDeliveryAsync(world.Cleo, "announcements", "digest");
        using var created = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/messages", new { username = "carla", subject = "Sources", body = "Please cite sources." });
        var conversation = (await M2Scenario.ReadCreatedAsync<JsonObject>(created))["id"]!.GetValue<string>();
        for (var i = 0; i < 24; i++)
        {
            await world.Admin.PostAsync<JsonObject>($"/api/web/admin/messages/{conversation}/messages", new { body = $"Follow-up {i}." });
        }
        for (var i = 0; i < 3; i++)
        {
            using var announcement = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/announcements", new { title = $"News {i}", body = "Hello." });
            await MemberClient.Expect(announcement, HttpStatusCode.Created);
        }
        var sent = mail.Messages.Count;

        // Four workers at once: 25 administrative messages to Carla go out once each.
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => DispatchAsync(share)));
        Assert.Equal(25, mail.Messages.Skip(sent).Count(m => m.To == "carla@example.org"));
        Assert.Equal(25L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM notifications WHERE member_id = '{world.Carla.Id()}' AND kind = 'admin_message' AND email_state = 'sent'"));

        // Four workers at the digest time: Cleo gets one digest with three announcements.
        share.Clock.Advance(TimeSpan.FromDays(1));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => DispatchAsync(share)));
        var digest = Assert.Single(mail.Messages.Skip(sent), m => m.To == "cleo@example.org");
        Assert.Contains("3 updates", digest.Subject, StringComparison.Ordinal);
        Assert.Equal(25, mail.Messages.Skip(sent).Count(m => m.To == "carla@example.org"));
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task After_downtime_each_event_is_emailed_once_obsolete_reminders_never_and_crashed_claims_not_again()
    {
        var (share, mail, world, video) = await StartAsync(postgres);
        await using var _ = share;
        await SetDeliveryAsync(world.Carla, "submission_decisions", "immediate");
        await SetDeliveryAsync(world.Carla, "announcements", "digest");
        var id = await world.Carla.SubmitForReviewAsync(EditTitle(video, "Salt marsh in fog"));
        await world.Admin.RequestChangesAsync(id, 1, "Which fog?");
        await DispatchAsync(share);
        var sent = mail.Messages.Count;

        // The service is down for three days: the reminder and the closure are both due, and several digest days pass.
        using (var announcement = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/announcements", new { title = "Fog season", body = "Hello." }))
        {
            await MemberClient.Expect(announcement, HttpStatusCode.Created);
        }
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        await DispatchAsync(share);
        await share.RunDueActionsAsync();
        await DispatchAsync(share);

        // The submission closed once; only the closure is mailed, and one digest covers the missed days.
        var mails = mail.Messages.Skip(sent).ToList();
        Assert.Single(mails, m => m.Subject.Contains("was closed", StringComparison.Ordinal));
        Assert.DoesNotContain(mails, m => m.Subject.Contains("due soon", StringComparison.Ordinal));
        Assert.Single(mails, m => m.Subject.Contains("Daily summary", StringComparison.Ordinal));
        Assert.Equal(2, mails.Count);
        Assert.Empty(await world.Carla.NoticesAsync("submission_correction_reminder", id));

        // A worker that crashed after claiming a notice leaves it unsent for good: it becomes unknown, never resent.
        using (var created = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/messages", new { username = "carla", subject = "Fog", body = "About the fog." }))
        {
            await MemberClient.Expect(created, HttpStatusCode.Created);
        }
        var crashedAt = share.Clock.GetUtcNow();
        await M2Scenario.ExecuteAsync(share.Database,
            $"UPDATE notifications SET email_state = 'sending', email_claimed_at = '{crashedAt:O}', email_attempts = 1 WHERE kind = 'admin_message'");
        share.Clock.Advance(TimeSpan.FromMinutes(20));
        var count = mail.Messages.Count;
        await DispatchAsync(share);
        await DispatchAsync(share);
        Assert.Equal(count, mail.Messages.Count);
        Assert.Equal("unknown", await EmailStateAsync(share, world.Carla.Id(), "admin_message"));
        Assert.Single(await world.Carla.NoticesAsync("admin_message"));
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task A_failed_delivery_is_retried_a_limited_number_of_times_and_the_notice_stays_in_the_app()
    {
        var (share, mail, world, _) = await StartAsync(postgres);
        await using var __ = share;
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["email.smtp.host"] = RecordingEmailTransport.FailingHost });
        using (var created = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/messages", new { username = "carla", subject = "Hi", body = "Hello." }))
        {
            await MemberClient.Expect(created, HttpStatusCode.Created);
        }
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await DispatchAsync(share);
            share.Clock.Advance(TimeSpan.FromMinutes(30));
        }
        Assert.Equal("failed:delivery_failed", await EmailStateAsync(share, world.Carla.Id(), "admin_message"));
        Assert.Equal(3L, await ReviewScenario.CountAsync(share, "SELECT email_attempts::bigint FROM notifications WHERE kind = 'admin_message'"));
        Assert.Single(await world.Carla.NoticesAsync("admin_message"));
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Moderators_and_Administrators_learn_of_a_reported_OSHash_conflict_once_without_the_hash()
    {
        var (share, mail, world, video) = await StartAsync(postgres);
        await using var _ = share;
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        await maya.VerifyOwnEmailAsync(mail, "maya@example.org");
        await SetDeliveryAsync(maya, "hash_reports", "immediate");
        var hash = HashScenario.Hash(40);
        var versionId = await world.Carla.AddVersionAsync(video, hash);
        var association = await HashScenario.LiveAssociationAsync(share, hash);
        var sent = mail.Messages.Count;

        async Task<List<JsonObject>> ReportNotices(MemberClient member) =>
            [.. (await member.NoticesAsync()).Where(n => n["kind"]!.GetValue<string>() == "hash_report_received")];

        // The first report notifies every Moderator and Administrator once, linking to the reported match by its ID.
        await world.Cleo.ReportAsync(video, versionId, "This file is the trailer, not the film.");
        await world.Reader.ReportAsync(video, versionId, "The file shows a different film.");
        foreach (var handler in new[] { maya, world.Admin })
        {
            var notice = Assert.Single(await ReportNotices(handler));
            Assert.Equal((association.ToString(System.Globalization.CultureInfo.InvariantCulture), $"/review/hash-reports/{association}"),
                (notice["subjectId"]!.GetValue<string>(), notice["link"]!.GetValue<string>()));
            Assert.DoesNotContain(hash, notice.ToJsonString(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("trailer", notice.ToJsonString(), StringComparison.Ordinal);
        }
        foreach (var member in new[] { world.Carla, world.Cleo, world.Reader })
        {
            Assert.Empty(await ReportNotices(member));
        }
        await DispatchAsync(share);
        var email = Assert.Single(mail.Messages.Skip(sent), m => m.To == "maya@example.org");
        Assert.Contains("New match report to review", email.Subject, StringComparison.Ordinal);
        Assert.Contains($"/review/hash-reports/{association}", email.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(hash, email.Body, StringComparison.OrdinalIgnoreCase);

        // Once decided, a new report notifies again; a notice waiting for the digest is dropped when the report is
        // decided before delivery.
        await world.Admin.DecideAsync(association, new { decision = "dismiss", reason = "The match is correct." });
        await SetDeliveryAsync(maya, "hash_reports", "digest");
        await world.Cleo.ReportAsync(video, versionId, "Still the trailer.");
        Assert.Equal(2, (await ReportNotices(maya)).Count);
        await DispatchAsync(share);
        await world.Admin.DecideAsync(association, new { decision = "dismiss", reason = "Checked again; the match is correct." });
        share.Clock.Advance(TimeSpan.FromHours(24));
        sent = mail.Messages.Count;
        await DispatchAsync(share);
        Assert.DoesNotContain(mail.Messages.Skip(sent), m => m.To == "maya@example.org");
        // Both notices share one instant on the fixture clock, so compare their states without their order.
        Assert.Equal(["sent", "skipped:already_decided"],
            (await EmailStateAsync(share, maya.Id(), "hash_report_received")).Split(',').Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task A_correction_reminder_in_the_daily_summary_shows_the_current_deadline()
    {
        var (share, mail, world, video) = await StartAsync(postgres);
        await using var _ = share;
        await SetDeliveryAsync(world.Carla, "correction_reminders", "digest");
        await SetDeliveryAsync(world.Carla, "changes_requested", "in_app");
        var submission = await world.Carla.SubmitForReviewAsync(EditTitle(video, "Salt marsh at dusk"));
        await world.Admin.SetCorrectionHoursAsync(2, 30);
        await world.Admin.RequestChangesAsync(submission, 1, "Which year?");
        var closeAt = (await world.Carla.OwnAsync(submission))["correctionCloseAt"]!.GetValue<DateTimeOffset>();
        share.Clock.Advance(TimeSpan.FromHours(3));
        await share.RunDueActionsAsync();
        Assert.Single(await world.Carla.NoticesAsync("submission_correction_reminder", submission));
        var sent = mail.Messages.Count;
        await DispatchAsync(share);
        Assert.DoesNotContain(mail.Messages.Skip(sent), m => m.To == "carla@example.org");

        // The summary of the next day still lists the reminder, because the revision is still due, with its deadline.
        share.Clock.Advance(TimeSpan.FromHours(24));
        await DispatchAsync(share);
        var summary = Assert.Single(mail.Messages.Skip(sent), m => m.To == "carla@example.org");
        Assert.Contains("Your daily summary", summary.Body, StringComparison.Ordinal);
        Assert.Contains($"Resubmit by {NotificationEmailText.Format(closeAt)}", summary.Body, StringComparison.Ordinal);
    }
}
