using System.Net;
using System.Text.Json.Nodes;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>Membership workflows through the real web API: settings, documents, registration, and email.</summary>
public static class MembershipScenario
{
    /// <summary>Changes settings by key and returns the settings response.</summary>
    public static Task<SettingsDto> UpdateSettingsAsync(this MemberClient admin, JsonObject values) =>
        admin.PatchAsync<SettingsDto>("/api/web/admin/settings", new { values });

    public static async Task<T> PatchAsync<T>(this MemberClient member, string path, object body)
    {
        using var response = await member.SendAsync(HttpMethod.Patch, path, body);
        return await MemberClient.Read<T>(response);
    }

    /// <summary>Configures SMTP delivery through the recording transport's host and sends a successful test message.</summary>
    public static async Task EnableTestedEmailAsync(this MemberClient admin, string host = "mail.share.test", int port = 25, string recipient = "founder@example.org")
    {
        await admin.UpdateSettingsAsync(new JsonObject
        {
            ["email.smtp.enabled"] = true,
            ["email.smtp.host"] = host,
            ["email.smtp.port"] = port,
            ["email.smtp.security"] = "none",
            ["email.smtp.sender"] = "share@example.org",
        });
        await admin.PostAsync<JsonObject>("/api/web/admin/settings/email/test", new { recipient });
    }

    /// <summary>Sets the member's address and redeems the verification link the recording transport captured.</summary>
    public static async Task VerifyOwnEmailAsync(this MemberClient member, RecordingEmailTransport mail, string email)
    {
        using var change = await member.SendAsync(HttpMethod.Put, "/api/web/account/email", new { email, currentPassword = TestShare.PasswordFor(member.Username) });
        await MemberClient.Expect(change, HttpStatusCode.OK);
        await member.PostAsync<JsonObject>("/api/web/account/email/verify", new { token = mail.LastToken(email, "verify-email") });
    }

    public static Task<PublishedDocumentDto> PublishDocumentAsync(this MemberClient admin, string kind, string body, string acknowledgment = "none") =>
        admin.PostAsync<PublishedDocumentDto>($"/api/web/admin/documents/{kind}/publish", new { body, acknowledgment });

    public static Task<AcknowledgedDto> AcknowledgeAsync(this MemberClient member, string kind, int revision) =>
        member.PostAsync<AcknowledgedDto>($"/api/web/documents/{kind}/acknowledgment", new { revision });

    public static Task<MembershipBootstrapDto> BootstrapAsync(this MemberClient member) =>
        member.GetAsync<MembershipBootstrapDto>("/api/web/bootstrap");

    /// <summary>Registers without an invitation while registration is open.</summary>
    public static async Task<MemberClient> RegisterOpenAsync(this TestShare share, string username, string? email = null, object? acknowledgedDocuments = null)
    {
        var member = share.NewMember();
        var session = await member.PostAsync<SessionDto>("/api/web/registration", new
        {
            username,
            password = TestShare.PasswordFor(username),
            email,
            acknowledgedDocuments,
        });
        member.Adopt(session);
        return member;
    }

    /// <summary>Reads the audit log as an Administrator, optionally filtered by action.</summary>
    public static Task<AuditPageDto> AuditAsync(this MemberClient admin, string? action = null) =>
        admin.GetAsync<AuditPageDto>(action is null ? "/api/web/admin/audit" : $"/api/web/admin/audit?action={Uri.EscapeDataString(action)}");

    public static async Task ExpectStatusAsync(this MemberClient member, HttpMethod method, string path, object? body, HttpStatusCode status)
    {
        using var response = await member.SendAsync(method, path, body);
        await MemberClient.Expect(response, status);
    }
}

/// <summary>Registration helpers with an email address.</summary>
public static class MembershipRegistration
{
    /// <summary>Invites a Reader and registers them with the given address.</summary>
    public static async Task<MemberClient> AddMemberWithEmailAsync(this TestShare share, MemberClient admin, string username, string email, string role = "reader")
    {
        var invitation = await admin.InviteAsync(role);
        return await share.RegisterAsync(invitation.Token, username, email);
    }
}
