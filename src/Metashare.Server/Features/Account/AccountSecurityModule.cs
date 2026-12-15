using Metashare.Core.Settings;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Account;

public sealed record AccountSecurityView(TwoFactorStatusView TwoFactor, int RecoveryCodesRemaining);

/// <summary>
/// The member's account security: password, display name, recovery codes, two-factor authentication, account
/// deletion, and the anonymous password recovery flows.
/// </summary>
public sealed class AccountSecurityModule : IFeatureModule
{
    /// <summary>The settings group for the 2FA policy and the deletion grace period.</summary>
    public static readonly SettingsGroup SecurityGroup = new("security", "Account security", 25,
        [ShareSettings.TwoFactorPolicy, ShareSettings.DeletionGraceDays]);

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<TwoFactorSecrets>();
        services.AddSingleton<Reauthentication>();
        services.AddScoped<AccountCodeStore>();
        services.AddScoped<TwoFactorService>();
        services.AddScoped<PasswordRecoveryService>();
        services.AddScoped<AccountDeletionService>();
        services.AddScoped<IScheduledActionHandler, AccountDeletionHandler>();
        services.AddScoped<IMemberAccessCheck, TwoFactorEnrollmentCheck>();
        services.AddSingleton(SecurityGroup);
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var account = routes.Web.MapGroup("/account");
        account.MapGet("/security", async (RequestActor current, TwoFactorService twoFactor, PasswordRecoveryService passwords, CancellationToken ct) =>
        {
            var actor = current.Require();
            return new AccountSecurityView(await twoFactor.GetStatusAsync(actor, ct), await passwords.RecoveryCodesRemainingAsync(actor, ct));
        }).WithMetadata(new AllowWhileRestrictedAttribute());

        account.MapPut("/password", async (ChangePasswordRequest request, RequestActor current, HttpContext http, PasswordRecoveryService service, CancellationToken ct) =>
        {
            await service.ChangePasswordAsync(current.Require(), current.Session!.Id, request, http.Connection.RemoteIpAddress, ct);
            return Results.NoContent();
        }).WithMetadata(new ExemptFromWriteChecksAttribute());
        account.MapPut("/display-name", (ChangeDisplayNameRequest request, RequestActor current, PasswordRecoveryService service, CancellationToken ct) =>
            service.ChangeDisplayNameAsync(current.Require(), request, ct));
        account.MapPost("/recovery-codes", (PasswordConfirmation request, RequestActor current, HttpContext http, PasswordRecoveryService service, CancellationToken ct) =>
            service.GenerateRecoveryCodesAsync(current.Require(), request.CurrentPassword, http.Connection.RemoteIpAddress, ct))
            .WithMetadata(new ExemptFromWriteChecksAttribute());

        var twoFactor = account.MapGroup("/two-factor");
        twoFactor.MapPost("/enrollment", (PasswordConfirmation request, RequestActor current, TwoFactorService service, CancellationToken ct) =>
            service.StartEnrollmentAsync(current.Require(), request.CurrentPassword, ct))
            .WithMetadata(new AllowWhileRestrictedAttribute(), new ExemptFromWriteChecksAttribute());
        twoFactor.MapPost("/enrollment/verify", (TwoFactorCodeRequest request, RequestActor current, HttpContext http, TwoFactorService service, CancellationToken ct) =>
            service.CompleteEnrollmentAsync(current.Require(), request.Code, http.Connection.RemoteIpAddress, ct))
            .WithMetadata(new AllowWhileRestrictedAttribute(), new ExemptFromWriteChecksAttribute());
        twoFactor.MapPost("/disable", async (PasswordConfirmation request, RequestActor current, HttpContext http, TwoFactorService service, CancellationToken ct) =>
        {
            await service.DisableAsync(current.Require(), request.CurrentPassword, http.Connection.RemoteIpAddress, ct);
            return Results.NoContent();
        }).WithMetadata(new ExemptFromWriteChecksAttribute());
        twoFactor.MapPost("/backup-codes", (PasswordConfirmation request, RequestActor current, HttpContext http, TwoFactorService service, CancellationToken ct) =>
            service.RegenerateBackupCodesAsync(current.Require(), request.CurrentPassword, http.Connection.RemoteIpAddress, ct))
            .WithMetadata(new ExemptFromWriteChecksAttribute());

        var deletion = account.MapGroup("/deletion");
        deletion.MapGet("", (RequestActor current, AccountDeletionService service, CancellationToken ct) => service.PreviewAsync(current.Require(), ct))
            .WithMetadata(new AllowWhileRestrictedAttribute(RestrictionCodes.DeletionPending));
        deletion.MapPost("", async (DeletionRequest request, RequestActor current, HttpContext http, AccountDeletionService service,
            MetashareOptions options, CancellationToken ct) =>
        {
            var result = await service.RequestAsync(current.Require(), request, http.Connection.RemoteIpAddress, ct);
            Sessions.SessionCookies.Delete(http, options);
            return result;
        }).WithMetadata(new ExemptFromWriteChecksAttribute());
        deletion.MapPost("/cancel", async (RequestActor current, HttpContext http, AccountDeletionService service, CancellationToken ct) =>
        {
            await service.CancelAsync(current.Require(), http.Connection.RemoteIpAddress, ct);
            return Results.NoContent();
        }).WithMetadata(new AllowWhileRestrictedAttribute(RestrictionCodes.DeletionPending), new ExemptFromWriteChecksAttribute());

        // Anonymous password recovery. Each answer is the same whether or not the account exists.
        var recovery = routes.Web.MapGroup("/password-recovery")
            .WithMetadata(new AllowWithoutForgeryTokenAttribute(), new AllowWhileRestrictedAttribute(RestrictionCodes.DeletionPending),
                new ExemptFromWriteChecksAttribute());
        recovery.MapPost("/email", async (EmailRecoveryRequest request, HttpContext http, PasswordRecoveryService service, CancellationToken ct) =>
            Results.Json(await service.RequestEmailResetAsync(request, AttemptThrottle.AddressKey(http.Connection.RemoteIpAddress), ct),
                statusCode: StatusCodes.Status202Accepted));
        recovery.MapPost("/email/reset", (EmailResetRequest request, HttpContext http, PasswordRecoveryService service, CancellationToken ct) =>
            service.ResetWithEmailTokenAsync(request, AttemptThrottle.AddressKey(http.Connection.RemoteIpAddress), http.Connection.RemoteIpAddress, ct));
        recovery.MapPost("/code", (CodeRecoveryRequest request, HttpContext http, PasswordRecoveryService service, CancellationToken ct) =>
            service.ResetWithCodeAsync(request, AttemptThrottle.AddressKey(http.Connection.RemoteIpAddress), http.Connection.RemoteIpAddress, ct));
    }
}
