using System.Text.Json;
using System.Text.Json.Serialization;
using Metashare.Core.Settings;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Settings;
using Metashare.Server.Features.Setup;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Sessions;

public sealed record ShareView(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Name,
    bool HasLogo,
    string Registration,
    string EmailPolicy,
    bool ArtworkEnabled);

/// <summary>
/// The web app's starting point. <paramref name="Landing"/> holds what signed-out visitors may see;
/// <paramref name="Access"/> tells a signed-in member what is pending, such as email verification or acknowledgments.
/// </summary>
public sealed record BootstrapView(
    ShareView Share,
    string Setup,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] SessionView? Session,
    LandingView Landing,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] AccessStateView? Access);

public sealed record SignInRequest(string? Username, string? Password);

public sealed class SessionModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<SessionService>();
        services.AddScoped<LandingService>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        routes.Web.MapGet("/bootstrap", GetBootstrapAsync).WithMetadata(new AllowWhileRestrictedAttribute());
        routes.Web.MapPost("/session", SignInAsync)
            .WithMetadata(new AllowWithoutForgeryTokenAttribute(), new AllowWhileRestrictedAttribute(), new ExemptFromWriteChecksAttribute());
        routes.Web.MapDelete("/session", SignOutAsync).WithMetadata(new AllowWhileRestrictedAttribute(), new ExemptFromWriteChecksAttribute());
    }

    private static async Task<BootstrapView> GetBootstrapAsync(
        RequestActor current, ShareSettingsStore settings, SetupService setup, LandingService landing, CancellationToken cancellationToken)
    {
        var snapshot = await settings.GetAsync(cancellationToken);
        var status = await setup.GetStatusAsync(cancellationToken);
        var share = new ShareView(
            snapshot.Get(ShareSettings.ShareName),
            HasLogo: false,
            Wire(snapshot.Get(ShareSettings.Registration)),
            Wire(snapshot.Get(ShareSettings.EmailPolicy)),
            snapshot.Get(ShareSettings.ArtworkEnabled));
        SessionView? session = null;
        if (current is { Actor: { } actor, Session: { } webSession })
        {
            session = new SessionView(
                new SessionMemberView(actor.MemberId, actor.Username, actor.DisplayName, Core.Members.Roles.ToWire(actor.Role)),
                webSession.CsrfToken);
        }
        return new BootstrapView(
            share,
            status == SetupStatus.Complete ? "complete" : "pending",
            session,
            await landing.GetLandingAsync(snapshot, cancellationToken),
            session is null ? null : await landing.GetAccessAsync(current, cancellationToken));
    }

    private static async Task<SessionView> SignInAsync(
        SignInRequest request, HttpContext http, SessionService sessions, MetashareOptions options, CancellationToken cancellationToken)
    {
        var address = http.Connection.RemoteIpAddress;
        var started = await sessions.SignInAsync(request.Username, request.Password, AttemptThrottle.AddressKey(address), address, cancellationToken);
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
