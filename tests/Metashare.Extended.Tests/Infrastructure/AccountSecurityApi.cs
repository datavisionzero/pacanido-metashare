using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Accounts;
using Metashare.Server.Cli;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.Extended.Tests.Infrastructure;

// Records that mirror the account security part of /api/web: 2FA, recovery, deletion, member management, bootstrap.

public sealed record TwoFactorStatusDto(bool Enabled, DateTimeOffset? EnabledAt, bool Required, bool MayDisable, bool EnrollmentPending, int BackupCodesRemaining, string Policy);

public sealed record AccountSecurityDto(TwoFactorStatusDto TwoFactor, int RecoveryCodesRemaining);

public sealed record TwoFactorEnrollmentDto(string Secret, string OtpauthUri, int Digits, int PeriodSeconds);

public sealed record BackupCodesDto(List<string> BackupCodes);

public sealed record RecoveryCodesDto(List<string> RecoveryCodes);

public sealed record SignInStepDto(string Step, DateTimeOffset ExpiresAt);

public sealed record SecurityAccessDto(
    string Restriction, bool EmailVerificationRequired, List<PendingAcknowledgmentDto> PendingAcknowledgments, string? LimitedTo,
    bool TwoFactorEnrollmentRequired, DateTimeOffset? DeletionFinalAt);

public sealed record SecurityBootstrapDto(ShareDto Share, string Setup, SessionDto? Session, SecurityAccessDto? Access, string? NextStep, SignInStepDto? SignIn);

public sealed record DeletionPreviewDto(
    string Status, int GraceDays, DateTimeOffset FinalAt, bool Immediate, List<string> Removed, List<string> Remains, int PublishedRevisions, string? Blocked);

public sealed record DeletionResultDto(string Status, DateTimeOffset? FinalAt);

public sealed record SuspensionDto(DateTimeOffset Since, DateTimeOffset? Until);

public sealed record MemberListItemDto(
    Guid Id, string Username, string? DisplayName, string Role, string Status, DateTimeOffset CreatedAt, DateTimeOffset? LastSignInAt,
    bool TwoFactorEnabled, SuspensionDto? Suspension, DateTimeOffset? DeletionFinalAt);

public sealed record MemberListDto(List<MemberListItemDto> Items, int Total, int Page, int PageSize);

public sealed record MemberDetailDto(
    Guid Id, string Username, string? DisplayName, string Role, string Status, string? Email, bool EmailVerified, DateTimeOffset CreatedAt,
    DateTimeOffset? LastSignInAt, DateTimeOffset PasswordChangedAt, bool TwoFactorEnabled, bool TwoFactorRequired, int ActiveApiKeys,
    SuspensionDto? Suspension, DateTimeOffset? DeletionFinalAt);

public sealed record IssuedRecoveryCodeDto(string Code, DateTimeOffset ExpiresAt);

/// <summary>An authenticator app for one member: the enrolled secret and the backup codes shown at enrollment.</summary>
public sealed class TestAuthenticator(byte[] secret, IReadOnlyList<string> backupCodes, TestShare share)
{
    public byte[] Secret { get; } = secret;

    public IReadOnlyList<string> BackupCodes { get; } = backupCodes;

    /// <summary>The code for the current time of the share's clock.</summary>
    public string CurrentCode() => Totp.Compute(Secret, Totp.StepAt(share.Clock.GetUtcNow()));

    /// <summary>Moves the clock to the next time step, so a fresh code is not a replay of the last one.</summary>
    public string NextCode()
    {
        share.Clock.Advance(Totp.Step);
        return CurrentCode();
    }
}

/// <summary>Account security workflows through the real web API.</summary>
public static class AccountSecurityScenario
{
    public static Task<SecurityBootstrapDto> SecurityBootstrapAsync(this MemberClient member) =>
        member.GetAsync<SecurityBootstrapDto>("/api/web/bootstrap");

    /// <summary>Enrolls an authenticator and returns it with the backup codes.</summary>
    public static async Task<TestAuthenticator> EnrollTwoFactorAsync(this MemberClient member, TestShare share, string? password = null)
    {
        var enrollment = await member.PostAsync<TwoFactorEnrollmentDto>("/api/web/account/two-factor/enrollment",
            new { currentPassword = password ?? TestShare.PasswordFor(member.Username) });
        var secret = Base32.Decode(enrollment.Secret);
        var code = Totp.Compute(secret, Totp.StepAt(share.Clock.GetUtcNow()));
        var backup = await member.PostAsync<BackupCodesDto>("/api/web/account/two-factor/enrollment/verify", new { code });
        return new TestAuthenticator(secret, backup.BackupCodes, share);
    }

    /// <summary>Sends the password and expects the second-factor step.</summary>
    public static async Task<SignInStepDto> StartSignInAsync(this MemberClient member, string username, string? password = null)
    {
        using var response = await member.Http.PostAsJsonAsync("/api/web/session",
            new { username, password = password ?? TestShare.PasswordFor(username) }, MemberClient.Json);
        await MemberClient.Expect(response, HttpStatusCode.Accepted);
        return (await response.Content.ReadFromJsonAsync<SignInStepDto>(MemberClient.Json))!;
    }

    /// <summary>Completes a sign-in with a TOTP code or a backup code and adopts the session.</summary>
    public static async Task<SessionDto> CompleteSignInAsync(this MemberClient member, string? code = null, string? backupCode = null)
    {
        var session = await member.PostAsync<SessionDto>("/api/web/session/second-factor", new { code, backupCode });
        member.Adopt(session);
        return session;
    }

    /// <summary>Signs in with the password and the authenticator's next code.</summary>
    public static async Task<SessionDto> SignInWithTwoFactorAsync(this MemberClient member, string username, TestAuthenticator authenticator)
    {
        await member.StartSignInAsync(username);
        return await member.CompleteSignInAsync(authenticator.NextCode());
    }

    public static async Task<Guid> MemberIdAsync(this MemberClient admin, string username)
    {
        var list = await admin.GetAsync<MemberListDto>($"/api/web/admin/members?query={Uri.EscapeDataString(username)}");
        return list.Items.Single(m => m.Username == username).Id;
    }

    public static Task<MemberDetailDto> ChangeRoleAsync(this MemberClient admin, Guid memberId, string role) =>
        admin.PutAsync<MemberDetailDto>($"/api/web/admin/members/{memberId}/role", new { role });

    public static Task<MemberDetailDto> SuspendAsync(this MemberClient admin, Guid memberId, object body) =>
        admin.PostAsync<MemberDetailDto>($"/api/web/admin/members/{memberId}/suspension", body);

    public static async Task<T> PutAsync<T>(this MemberClient member, string path, object body)
    {
        using var response = await member.SendAsync(HttpMethod.Put, path, body);
        return await MemberClient.Read<T>(response);
    }

    /// <summary>Sets one share setting as an Administrator.</summary>
    public static Task<SettingsDto> SetSettingAsync(this MemberClient admin, string key, JsonNode? value) =>
        admin.UpdateSettingsAsync(new JsonObject { [key] = value });

    /// <summary>Whether the bearer key can call discovery.</summary>
    public static async Task<HttpStatusCode> KeyStatusAsync(this TestShare share, string key)
    {
        using var api = share.NewApiClient(key);
        using var response = await api.GetAsync("v1/capabilities");
        return response.StatusCode;
    }

    /// <summary>Calls an ordinary member endpoint and returns the status: 200 when the session has regular access.</summary>
    public static async Task<HttpStatusCode> OrdinaryStatusAsync(this MemberClient member)
    {
        using var response = await member.Http.GetAsync("/api/web/account/api-keys");
        return response.StatusCode;
    }

    /// <summary>
    /// Runs a CLI command in process like <see cref="TestShare.RunCliAsync"/>, with extra service registrations such as a
    /// recording notifier.
    /// </summary>
    public static async Task<CliRun> RunCliWithAsync(this TestShare share, string[] args, string standardInput, Action<IServiceCollection> configure)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var environment = new CliEnvironment
        {
            Out = output,
            Error = error,
            In = new StringReader(standardInput),
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(share.Configuration).Build(),
            HttpHandlerFactory = () => share.Factory.Server.CreateHandler(),
            ConfigureServices = services =>
            {
                services.Replace(ServiceDescriptor.Singleton<TimeProvider>(share.Clock));
                configure(services);
            },
        };
        var code = await CliApp.RunAsync(args, environment);
        return new CliRun(code, output.ToString(), error.ToString());
    }
}
