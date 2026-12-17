using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Notifications;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Community;

/// <summary>
/// Final deletion (vision "Account deletion"): both copies of private administrative messages involving the account go
/// (the member's conversations, and the messages an Administrator wrote), with the notices that point to them. The
/// onboarding progress goes with the profile. Announcements stay with the tombstone as author (Deleted User).
/// </summary>
public sealed class CommunityLifecycleHandler(MetashareDbContext db) : IMemberLifecycleHandler
{
    public Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await db.Set<OnboardingProgressEntity>().Where(p => p.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await db.Set<AdminMessageEntity>().Where(m => m.AuthorId == memberId && !m.FromMember).ExecuteDeleteAsync(cancellationToken);
        await db.Set<AdminConversationEntity>().Where(c => c.StartedBy == memberId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.StartedBy, (Guid?)null), cancellationToken);
        var gone = await db.Set<AdminConversationEntity>()
            .Where(c => c.MemberId == memberId || !db.Set<AdminMessageEntity>().Any(m => m.ConversationId == c.Id))
            .Select(c => c.Id).ToListAsync(cancellationToken);
        if (gone.Count > 0)
        {
            var subjects = gone.Select(id => id.ToString()).ToList();
            await db.Set<NotificationEntity>()
                .Where(n => (n.SubjectType == NotificationSubjects.Message || n.SubjectType == NotificationSubjects.AdminConversation)
                    && subjects.Contains(n.SubjectId!))
                .ExecuteDeleteAsync(cancellationToken);
            await db.Set<AdminConversationEntity>().Where(c => gone.Contains(c.Id)).ExecuteDeleteAsync(cancellationToken);
        }
    }
}

/// <summary>Member profiles, announcements, private administrative messages, and the onboarding checklist (decision record 0028).</summary>
public sealed class CommunityModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<MemberProfileService>();
        services.AddScoped<AnnouncementService>();
        services.AddScoped<AdminMessageService>();
        services.AddScoped<OnboardingService>();
        services.AddScoped<IMemberLifecycleHandler, CommunityLifecycleHandler>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var web = routes.Web;
        web.MapGet("/members/{username}/profile", (string username, RequestActor current, MemberProfileService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), username, ct));
        web.MapGet("/account/profile", (RequestActor current, MemberProfileService service, CancellationToken ct) =>
            service.GetOwnAsync(current.Require(), ct));
        web.MapPut("/account/profile", (UpdateBioRequest request, RequestActor current, MemberProfileService service, CancellationToken ct) =>
            service.UpdateBioAsync(current.Require(), request, ct));

        var announcements = web.MapGroup("/announcements");
        announcements.MapGet("", (int? limit, int? page, RequestActor current, AnnouncementService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), limit, ct, page ?? 1));
        announcements.MapGet("/{id:guid}", (Guid id, RequestActor current, AnnouncementService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), id, ct));
        var adminAnnouncements = web.MapGroup("/admin/announcements");
        adminAnnouncements.MapPost("", async (AnnouncementRequest request, RequestActor current, AnnouncementService service, CancellationToken ct) =>
            Results.Json(await service.PublishAsync(current.Require(), request, ct), statusCode: StatusCodes.Status201Created));
        adminAnnouncements.MapPut("/{id:guid}", (Guid id, AnnouncementRequest request, RequestActor current, AnnouncementService service, CancellationToken ct) =>
            service.UpdateAsync(current.Require(), id, request, ct));
        adminAnnouncements.MapDelete("/{id:guid}", async (Guid id, RequestActor current, AnnouncementService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(current.Require(), id, ct);
            return Results.NoContent();
        });

        var messages = web.MapGroup("/messages");
        messages.MapGet("", (int? page, RequestActor current, AdminMessageService service, CancellationToken ct) => service.ListOwnAsync(current.Require(), ct, page ?? 1));
        messages.MapGet("/{id:guid}", (Guid id, RequestActor current, AdminMessageService service, CancellationToken ct) =>
            service.GetOwnAsync(current.Require(), id, ct));
        messages.MapPost("/{id:guid}/messages", (Guid id, AdminMessageRequest request, RequestActor current, AdminMessageService service, CancellationToken ct) =>
            service.ReplyOwnAsync(current.Require(), id, request, ct));
        var adminMessages = web.MapGroup("/admin/messages");
        adminMessages.MapGet("", (string? username, int? page, RequestActor current, AdminMessageService service, CancellationToken ct) =>
            service.AdminListAsync(current.Require(), username, ct, page ?? 1));
        adminMessages.MapPost("", async (StartConversationRequest request, RequestActor current, AdminMessageService service, CancellationToken ct) =>
            Results.Json(await service.StartAsync(current.Require(), request, ct), statusCode: StatusCodes.Status201Created));
        adminMessages.MapGet("/{id:guid}", (Guid id, RequestActor current, AdminMessageService service, CancellationToken ct) =>
            service.AdminGetAsync(current.Require(), id, ct));
        adminMessages.MapPost("/{id:guid}/messages", (Guid id, AdminMessageRequest request, RequestActor current, AdminMessageService service, CancellationToken ct) =>
            service.AdminReplyAsync(current.Require(), id, request, ct));

        // The checklist is personal progress and changes nothing in the share, so a write restriction does not block it.
        var onboarding = web.MapGroup("/onboarding");
        onboarding.MapGet("", (RequestActor current, OnboardingService service, CancellationToken ct) => service.GetAsync(current.Require(), ct));
        onboarding.MapPost("/dismiss", (RequestActor current, OnboardingService service, CancellationToken ct) =>
            service.DismissAsync(current.Require(), ct)).WithMetadata(new ExemptFromWriteChecksAttribute());
        onboarding.MapPost("/steps/{step}", (string step, OnboardingStepRequest request, RequestActor current, OnboardingService service, CancellationToken ct) =>
            service.MarkAsync(current.Require(), step, request, ct)).WithMetadata(new ExemptFromWriteChecksAttribute());
    }
}
