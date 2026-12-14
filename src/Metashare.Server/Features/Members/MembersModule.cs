using Metashare.Server.Features.Scheduling;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Members;

/// <summary>Member management for Administrators and the shared account lifecycle services.</summary>
public sealed class MembersModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<MemberLifecycle>();
        services.AddScoped<AdministratorGuard>();
        services.AddScoped<MemberErasure>();
        services.AddScoped<MemberAdminService>();
        services.AddScoped<AdministratorRecovery>();
        services.AddScoped<IScheduledActionHandler, SuspensionEndHandler>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var members = routes.Web.MapGroup("/admin/members");
        members.MapGet("", (string? query, string? role, string? status, int? page, int? pageSize,
            Access.RequestActor current, MemberAdminService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), query, role, status, page, pageSize, ct));
        members.MapGet("/{id:guid}", (Guid id, Access.RequestActor current, MemberAdminService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), id, ct));
        members.MapPut("/{id:guid}/role", (Guid id, ChangeRoleRequest request, Access.RequestActor current, MemberAdminService service, CancellationToken ct) =>
            service.ChangeRoleAsync(current.Require(), id, request, ct));
        members.MapPost("/{id:guid}/suspension", (Guid id, SuspendMemberRequest request, Access.RequestActor current, MemberAdminService service, CancellationToken ct) =>
            service.SuspendAsync(current.Require(), id, request, ct));
        members.MapDelete("/{id:guid}/suspension", (Guid id, Access.RequestActor current, MemberAdminService service, CancellationToken ct) =>
            service.LiftSuspensionAsync(current.Require(), id, ct));
        members.MapPost("/{id:guid}/recovery-code", async (Guid id, IdentityVerifiedRequest request, Access.RequestActor current, HttpContext http,
            MemberAdminService service, CancellationToken ct) =>
            Results.Json(await service.IssueRecoveryCodeAsync(current.Require(), id, request, http.Connection.RemoteIpAddress, ct),
                statusCode: StatusCodes.Status201Created));
        members.MapPost("/{id:guid}/two-factor/reset", (Guid id, IdentityVerifiedRequest request, Access.RequestActor current, HttpContext http,
            MemberAdminService service, CancellationToken ct) =>
            service.ResetTwoFactorAsync(current.Require(), id, request, http.Connection.RemoteIpAddress, ct));
    }
}
