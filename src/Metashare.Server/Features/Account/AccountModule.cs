using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Account;

/// <summary>The member's own account: email address and verification.</summary>
public sealed class AccountModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<EmailVerificationService>();
        services.AddScoped<IMemberAccessCheck, EmailVerificationCheck>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var account = routes.Web.MapGroup("/account");
        account.MapGet("", (RequestActor current, EmailVerificationService service, CancellationToken ct) =>
            service.GetAccountAsync(current.Require(), ct))
            .WithMetadata(new AllowWhileRestrictedAttribute());
        account.MapPut("/email", (ChangeEmailRequest request, RequestActor current, EmailVerificationService service, CancellationToken ct) =>
            service.ChangeEmailAsync(current.Require(), request, ct))
            .WithMetadata(new AllowWhileRestrictedAttribute(), new ExemptFromWriteChecksAttribute());
        account.MapPost("/email/verification", (RequestActor current, EmailVerificationService service, CancellationToken ct) =>
            service.ResendAsync(current.Require(), ct))
            .WithMetadata(new AllowWhileRestrictedAttribute(), new ExemptFromWriteChecksAttribute());
        account.MapPost("/email/verify", (VerifyEmailRequest request, HttpContext http, EmailVerificationService service, CancellationToken ct) =>
            service.VerifyAsync(request.Token, AttemptThrottle.AddressKey(http.Connection.RemoteIpAddress), ct))
            .WithMetadata(new AllowWithoutForgeryTokenAttribute(), new AllowWhileRestrictedAttribute(), new ExemptFromWriteChecksAttribute());
    }
}
