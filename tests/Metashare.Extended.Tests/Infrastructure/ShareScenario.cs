using System.Net;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>Common member workflows for scenario tests. Every step goes through the real HTTP surfaces.</summary>
public static class ShareScenario
{
    public const string AdministratorName = "founder";
    public const string ShareName = "Night Archive";

    /// <summary>Completes setup through the web wizard and returns the Administrator, signed in.</summary>
    public static async Task<MemberClient> CompleteSetupAsync(this TestShare share, string username = AdministratorName, string shareName = ShareName)
    {
        var admin = share.NewMember();
        using var response = await admin.SendAsync(HttpMethod.Post, "/api/web/setup", new
        {
            setupCode = TestShare.DefaultSetupCode,
            shareName,
            administrator = new { username, password = TestShare.PasswordFor(username) },
        });
        await MemberClient.Expect(response, HttpStatusCode.Created);
        await admin.SignInAsync(username);
        return admin;
    }

    /// <summary>Issues an invitation as an Administrator.</summary>
    public static Task<CreatedInvitationDto> InviteAsync(this MemberClient admin, string role, int? validDays = null) =>
        admin.PostAsync<CreatedInvitationDto>("/api/web/admin/invitations", new { role, validDays });

    /// <summary>Registers a new member through an invitation token and returns their signed-in browser.</summary>
    public static async Task<MemberClient> RegisterAsync(this TestShare share, string token, string username, string? email = null, string? address = null)
    {
        var member = share.NewMember();
        if (address is not null)
        {
            member.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, address);
        }
        var session = await member.PostAsync<SessionDto>("/api/web/registration", new
        {
            invitationToken = token,
            username,
            password = TestShare.PasswordFor(username),
            email,
        });
        member.Adopt(session);
        return member;
    }

    /// <summary>Invites and registers a member with the given role in one step.</summary>
    public static async Task<MemberClient> AddMemberAsync(this TestShare share, MemberClient admin, string role, string username)
    {
        var invitation = await admin.InviteAsync(role);
        return await share.RegisterAsync(invitation.Token, username);
    }

    /// <summary>Creates a personal API key for the member. Without permissions only Read is selected.</summary>
    public static Task<CreatedApiKeyDto> CreateApiKeyAsync(this MemberClient member, string name, params string[] permissions) =>
        member.PostAsync<CreatedApiKeyDto>("/api/web/account/api-keys",
            permissions.Length == 0 ? new { name } : (object)new { name, permissions });
}
