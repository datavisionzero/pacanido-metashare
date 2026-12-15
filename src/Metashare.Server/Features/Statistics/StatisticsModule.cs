using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Statistics;

/// <summary>
/// Community statistics for every member, the Administrator-only dashboard, the daily aggregate counters, and the daily
/// snapshot of the community totals (decision record 0027).
/// </summary>
public sealed class StatisticsModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<CommunityStatisticsService>();
        services.AddScoped<AdminDashboardService>();
        services.AddSingleton<ApiUsageTotals>();
        services.AddSingleton<MemberActivity>();
        services.AddScoped<IMemberLifecycleHandler, StatisticsLifecycleHandler>();
        services.AddScoped<IScheduledActionHandler, StatisticsSnapshotHandler>();
        services.AddScoped<IStartupTask, StatisticsSnapshotStartupTask>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        routes.Web.AddEndpointFilter<MemberActivityFilter>();
        routes.SourceApi.AddEndpointFilter<MemberActivityFilter>();
        routes.ContributionApi.AddEndpointFilter<MemberActivityFilter>();
        routes.ContributionApi.AddEndpointFilter<ContributionUsageFilter>();

        routes.Web.MapGet("/statistics/community", (RequestActor current, CommunityStatisticsService statistics, CancellationToken ct) =>
            statistics.GetAsync(current.Require(), ct));
        routes.Web.MapGet("/admin/dashboard", (int? range, RequestActor current, AdminDashboardService dashboard, CancellationToken ct) =>
            dashboard.GetAsync(current.Require(), range, ct));
    }
}
