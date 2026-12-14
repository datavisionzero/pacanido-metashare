using Metashare.Server.Features.Access;
using Metashare.Server.Features.Sessions;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Invitations;

public sealed record CreateInvitationRequest(string? Role, int? ValidDays);

public sealed record InspectInvitationRequest(string? Token);

public sealed class InvitationModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<InvitationService>();
        services.AddScoped<RegistrationService>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        routes.Web.MapPost("/invitations/inspect", (InspectInvitationRequest request, InvitationService invitations, CancellationToken ct) =>
            invitations.InspectAsync(request.Token, ct))
            .WithMetadata(new AllowWithoutForgeryTokenAttribute());

        routes.Web.MapPost("/registration", RegisterAsync).WithMetadata(new AllowWithoutForgeryTokenAttribute());

        var admin = routes.Web.MapGroup("/admin/invitations");
        admin.MapGet("", (RequestActor current, InvitationService invitations, CancellationToken ct) =>
            invitations.ListAsync(current.Require(), ct));
        admin.MapPost("", async (CreateInvitationRequest request, RequestActor current, InvitationService invitations, CancellationToken ct) =>
            Results.Json(await invitations.CreateAsync(current.Require(), request.Role, request.ValidDays, ct), statusCode: StatusCodes.Status201Created));
        admin.MapPost("/{id:guid}/revoke", async (Guid id, RequestActor current, InvitationService invitations, CancellationToken ct) =>
        {
            await invitations.RevokeAsync(current.Require(), id, ct);
            return Results.NoContent();
        });
    }

    private static async Task<IResult> RegisterAsync(
        RegistrationRequest request, HttpContext http, RegistrationService registration, MetashareOptions options, CancellationToken cancellationToken)
    {
        var started = await registration.RegisterAsync(request, AttemptThrottle.AddressKey(http.Connection.RemoteIpAddress), cancellationToken);
        SessionCookies.Write(http, options, started.Token, started.ExpiresAt);
        return Results.Json(started.View, statusCode: StatusCodes.Status201Created);
    }
}
