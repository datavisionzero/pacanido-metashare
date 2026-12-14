using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>Working delivery through a real SMTP server: test message, verification, and invitation email.</summary>
public sealed class EmailDeliveryTests(PostgresFixture postgres, MailpitFixture mailpit) : IClassFixture<MailpitFixture>
{
    private static string Address(string name) => $"{name}-{Guid.NewGuid():N}@example.org";

    private static string Token(string text, string path)
    {
        var match = Regex.Match(text, $"https://share\\.test/{Regex.Escape(path)}#(?<token>[A-Za-z0-9_-]+)");
        Assert.True(match.Success, "The message contains no link of the expected kind.");
        return match.Groups["token"].Value;
    }

    private async Task ConfigureAsync(MemberClient admin, int? port = null) =>
        await admin.UpdateSettingsAsync(new JsonObject
        {
            ["email.smtp.enabled"] = true,
            ["email.smtp.host"] = mailpit.Host,
            ["email.smtp.port"] = port ?? mailpit.SmtpPort,
            ["email.smtp.security"] = "none",
            ["email.smtp.sender"] = "share@example.org",
        });

    [Fact]
    [Trait("Case", "M2-01")]
    public async Task Verified_email_works_end_to_end_through_a_real_smtp_server()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();

        // An unreachable server fails the test delivery with a readable reason.
        await ConfigureAsync(admin, port: 5219);
        var unreachable = await admin.FailAsync(HttpMethod.Post, "/api/web/admin/settings/email/test", new { recipient = Address("nobody") }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("email_delivery_failed", unreachable.Code);
        Assert.Contains("could not be reached", unreachable.Message, StringComparison.Ordinal);

        await ConfigureAsync(admin);
        var adminAddress = Address("founder");
        await admin.PostAsync<JsonObject>("/api/web/admin/settings/email/test", new { recipient = adminAddress });
        Assert.Equal("Metashare test message", (await mailpit.WaitForMessageAsync(adminAddress)).Subject);

        using (var change = await admin.SendAsync(HttpMethod.Put, "/api/web/account/email", new { email = adminAddress, currentPassword = TestShare.PasswordFor(admin.Username) }))
        {
            await MemberClient.Expect(change, HttpStatusCode.OK);
        }
        var adminLink = await mailpit.WaitForMessageAsync(adminAddress, "Verify");
        await admin.PostAsync<JsonObject>("/api/web/account/email/verify", new { token = Token(adminLink.Text, "verify-email") });
        await admin.UpdateSettingsAsync(new JsonObject { ["registration.email_policy"] = "required" });

        // An invitation sent by email arrives with a working link.
        var inviteeAddress = Address("invitee");
        var invitation = await admin.PostAsync<CreatedInvitationWithEmailDto>("/api/web/admin/invitations",
            new { role = "reader", email = inviteeAddress, sendEmail = true });
        Assert.Equal("sent", invitation.EmailDelivery);
        var invitationMail = await mailpit.WaitForMessageAsync(inviteeAddress, "Invitation");
        var token = Token(invitationMail.Text, "join");
        Assert.Equal(invitation.Token, token);

        var member = await share.RegisterAsync(token, "ivo", inviteeAddress);
        Assert.Equal("email_verification_required", (await member.BootstrapAsync()).Access!.LimitedTo);
        var verification = await mailpit.WaitForMessageAsync(inviteeAddress, "Verify");
        await share.NewMember().PostAsync<JsonObject>("/api/web/account/email/verify", new { token = Token(verification.Text, "verify-email") });
        Assert.Null((await member.BootstrapAsync()).Access!.LimitedTo);
        Assert.Equal(HttpStatusCode.OK, (await member.Http.GetAsync("/api/web/catalog/videos")).StatusCode);
    }
}
