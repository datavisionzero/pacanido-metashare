using System.Text.Json;
using System.Text.Json.Serialization;
using Metashare.Core.Settings;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Settings;
using Metashare.Server.Features.Setup;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Sessions;

public sealed record ShareView(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Name,
    bool HasLogo,
    string Registration,
    string EmailPolicy,
    bool ArtworkEnabled,
    bool EmailRecoveryAvailable,
    bool ProfilePicturesAvailable = false,
    bool CommunityProfiles = false);

/// <summary>
/// The web app's starting point. <paramref name="Landing"/> holds what signed-out visitors may see;
/// <paramref name="Access"/> tells a signed-in member what is pending, such as email verification or acknowledgments.
/// <paramref name="NextStep"/> names the step the browser must complete next, or is null:
/// <c>two_factor_code</c> (a sign-in waits for the second factor; <paramref name="SignIn"/> is set and
/// <paramref name="Session"/> is null), <c>two_factor_enrollment</c>, <c>email_verification</c>,
/// <c>acknowledgment</c>, or <c>deletion_pending</c>.
/// </summary>
public sealed record BootstrapView(
    ShareView Share,
    string Setup,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] SessionView? Session,
    LandingView Landing,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] AccessStateView? Access,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? NextStep = null,
    SignInStepView? SignIn = null);

public sealed record SignInRequest(string? Username, string? Password);

/// <summary>The second sign-in step: a code from the authenticator app, or one of the backup codes.</summary>
public sealed record SecondFactorRequest(string? Code, string? BackupCode);

public sealed class SessionModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<SessionService>();
        services.AddScoped<LandingService>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        routes.Web.MapGet("/bootstrap", GetBootstrapAsync).WithMetadata(new AllowWhileRestrictedAttribute(RestrictionCodes.DeletionPending));
        routes.Web.MapPost("/session", SignInAsync)
            .WithMetadata(new AllowWithoutForgeryTokenAttribute(), new AllowWhileRestrictedAttribute(RestrictionCodes.DeletionPending),
                new ExemptFromWriteChecksAttribute());
        routes.Web.MapPost("/session/second-factor", CompleteSecondFactorAsync)
            .WithMetadata(new AllowWithoutForgeryTokenAttribute(), new AllowWhileRestrictedAttribute(RestrictionCodes.DeletionPending),
                new ExemptFromWriteChecksAttribute());
        routes.Web.MapDelete("/session", SignOutAsync)
            .WithMetadata(new AllowWhileRestrictedAttribute(RestrictionCodes.DeletionPending), new ExemptFromWriteChecksAttribute(),
                new ExemptFromActionThrottleAttribute());
    }

    private static async Task<BootstrapView> GetBootstrapAsync(
        RequestActor current, ShareSettingsStore settings, SetupService setup, LandingService landing, ShareLogoService logo,
        ObjectStorageConfiguration storage, CancellationToken cancellationToken)
    {
        var snapshot = await settings.GetAsync(cancellationToken);
        var status = await setup.GetStatusAsync(cancellationToken);
        var share = new ShareView(
            snapshot.Get(ShareSettings.ShareName),
            HasLogo: await logo.ExistsAsync(cancellationToken),
            Wire(snapshot.Get(ShareSettings.Registration)),
            Wire(snapshot.Get(ShareSettings.EmailPolicy)),
            snapshot.Get(ShareSettings.ArtworkEnabled),
            ShareSettings.EmailRecoveryAvailable(snapshot),
            storage.IsConfigured && snapshot.Get(ShareSettings.ProfilePicturesEnabled),
            snapshot.Get(ShareSettings.CommunityProfilesEnabled));
        SessionView? session = null;
        if (current is { Actor: { } actor, Session: { } webSession })
        {
            session = new SessionView(
                new SessionMemberView(actor.MemberId, actor.Username, actor.DisplayName, Core.Members.Roles.ToWire(actor.Role)),
                webSession.CsrfToken);
        }
        var access = session is null ? null : await landing.GetAccessAsync(current, cancellationToken);
        SignInStepView? signIn = current.PendingSignIn is { } pending ? new SignInStepView(SessionService.TwoFactorCodeStep, pending.ExpiresAt) : null;
        return new BootstrapView(
            share,
            status == SetupStatus.Complete ? "complete" : "pending",
            session,
            await landing.GetLandingAsync(snapshot, cancellationToken),
            access,
            signIn is not null ? signIn.Step : LandingService.NextStepFor(current.Restriction),
            signIn);
    }

    /// <summary>
    /// Checks the password. Without 2FA the session starts at once (200 with the session). With 2FA the response is
    /// 202 with <c>{ step: "two_factor_code", expiresAt }</c> and a cookie that only reaches the second-factor step.
    /// </summary>
    private static async Task<IResult> SignInAsync(
        SignInRequest request, HttpContext http, SessionService sessions, MetashareOptions options, CancellationToken cancellationToken)
    {
        var address = http.Connection.RemoteIpAddress;
        var started = await sessions.SignInAsync(request.Username, request.Password, AttemptThrottle.AddressKey(address), address, cancellationToken);
        SessionCookies.Write(http, options, started.Token, started.ExpiresAt);
        return started.SecondFactorPending
            ? Results.Json(new SignInStepView(SessionService.TwoFactorCodeStep, started.ExpiresAt), statusCode: StatusCodes.Status202Accepted)
            : Results.Json(started.View);
    }

    private static async Task<SessionView> CompleteSecondFactorAsync(
        SecondFactorRequest request, HttpContext http, RequestActor current, SessionService sessions, MetashareOptions options,
        CancellationToken cancellationToken)
    {
        var address = http.Connection.RemoteIpAddress;
        var started = await sessions.CompleteSecondFactorAsync(
            current.PendingSignIn, request.Code, request.BackupCode, AttemptThrottle.AddressKey(address), address, cancellationToken);
        SessionCookies.Write(http, options, started.Token, started.ExpiresAt);
        return started.View;
    }

    private static async Task<IResult> SignOutAsync(HttpContext http, SessionService sessions, MetashareOptions options, CancellationToken cancellationToken)
    {
        if (SessionCookies.Read(http, options) is { } token)
        {
            await sessions.SignOutAsync(token, cancellationToken);
        }
        SessionCookies.Delete(http, options);
        return Results.NoContent();
    }

    private static string Wire<T>(T value)
        where T : struct, Enum => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}
