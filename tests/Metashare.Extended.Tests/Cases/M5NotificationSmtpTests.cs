using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-08 over a real SMTP server (Mailpit): an immediate notice reaches the verified address with a sign-in link and
/// without the private text it is about, and a daily summary groups the selected updates into one email and is skipped
/// on a day without updates.
/// </summary>
public sealed partial class M5NotificationSmtpTests(PostgresFixture postgres, MailpitFixture mailpit) : IClassFixture<MailpitFixture>
{
    [Fact]
    [Trait("Case", "M5-08")]
    public async Task An_immediate_notice_arrives_over_smtp_with_a_link_and_without_the_private_text()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableTestedEmailAsync(mailpit.Host, mailpit.SmtpPort, "founder-smtp@example.org");

        // Carla verifies a fresh address through the link Mailpit received.
        var address = $"carla-{Guid.NewGuid():N}@example.org";
        using (var change = await world.Carla.SendAsync(HttpMethod.Put, "/api/web/account/email",
            new { email = address, currentPassword = TestShare.PasswordFor("carla") }))
        {
            await MemberClient.Expect(change, HttpStatusCode.OK);
        }
        var verification = await mailpit.WaitForMessageAsync(address);
        var token = VerifyLink().Match(verification.Text).Groups["token"].Value;
        Assert.NotEmpty(token);
        await world.Carla.PostAsync<JsonObject>("/api/web/account/email/verify", new { token });

        // Administrative messages default to immediate email.
        const string secret = "Please cite a source for the founding dates of Harbour Pictures.";
        using var created = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/messages",
            new { username = "carla", subject = "Studio founding dates", body = secret });
        var id = (await M2Scenario.ReadCreatedAsync<JsonObject>(created))["id"]!.GetValue<string>();
        var result = await share.Services.GetRequiredService<NotificationEmailDispatcher>().RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, result.Sent);

        var (subject, text) = await mailpit.WaitForMessageAsync(address, "New message from the administrators");
        Assert.StartsWith("[", subject, StringComparison.Ordinal);
        Assert.Contains($"https://share.test/messages/{id}", text, StringComparison.Ordinal);
        Assert.Contains("https://share.test/account/notifications", text, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Studio founding dates", text + subject, StringComparison.Ordinal);
        Assert.Equal("sent", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT email_state FROM notifications WHERE kind = 'admin_message' AND member_id = '{world.Carla.Session!.Member.Id}'"));
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task A_daily_summary_arrives_over_smtp_once_with_every_selected_update_and_an_empty_day_sends_nothing()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableTestedEmailAsync(mailpit.Host, mailpit.SmtpPort, "founder-digest@example.org");
        var address = $"carla-{Guid.NewGuid():N}@example.org";
        await VerifyAsync(world.Carla, address);
        var dispatcher = share.Services.GetRequiredService<NotificationEmailDispatcher>();

        // Carla chooses the daily summary for announcements; two arrive during the day.
        await world.Carla.PutAsync<JsonObject>("/api/web/account/notification-settings",
            new { types = new Dictionary<string, string> { ["announcements"] = "digest" } });
        var ids = new List<string>();
        foreach (var (title, body) in new[] { ("Cleanup week", "Body text of the first announcement."), ("New rules", "Body text of the second announcement.") })
        {
            using var created = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/announcements", new { title, body });
            ids.Add((await M2Scenario.ReadCreatedAsync<JsonObject>(created))["id"]!.GetValue<string>());
        }
        var before = await mailpit.CountMessagesAsync(address);
        await dispatcher.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(before, await mailpit.CountMessagesAsync(address));

        // After the next summary time, one email lists both updates with links and without the announcement bodies.
        share.Clock.Advance(TimeSpan.FromHours(23));
        await dispatcher.RunAsync(TestContext.Current.CancellationToken);
        var (subject, text) = await mailpit.WaitForMessageAsync(address, "Daily summary");
        Assert.EndsWith("Daily summary: 2 updates", subject, StringComparison.Ordinal);
        foreach (var id in ids)
        {
            Assert.Contains($"https://share.test/announcements/{id}", text, StringComparison.Ordinal);
        }
        Assert.Contains("https://share.test/account/notifications", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Body text of the", text, StringComparison.Ordinal);
        await dispatcher.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(before + 1, await mailpit.CountMessagesAsync(address));

        // A day without updates sends nothing over SMTP.
        share.Clock.Advance(TimeSpan.FromDays(1));
        await dispatcher.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(before + 1, await mailpit.CountMessagesAsync(address));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share,
            $"SELECT count(*) FROM notification_digests WHERE member_id = '{world.Carla.Session!.Member.Id}' AND state = 'sent' AND item_count = 2"));
    }

    private async Task VerifyAsync(MemberClient member, string address)
    {
        using (var change = await member.SendAsync(HttpMethod.Put, "/api/web/account/email",
            new { email = address, currentPassword = TestShare.PasswordFor(member.Session!.Member.Username) }))
        {
            await MemberClient.Expect(change, HttpStatusCode.OK);
        }
        var verification = await mailpit.WaitForMessageAsync(address);
        var token = VerifyLink().Match(verification.Text).Groups["token"].Value;
        Assert.NotEmpty(token);
        await member.PostAsync<JsonObject>("/api/web/account/email/verify", new { token });
    }

    [GeneratedRegex("https://share\\.test/verify-email#(?<token>[A-Za-z0-9_-]+)")]
    private static partial Regex VerifyLink();
}
