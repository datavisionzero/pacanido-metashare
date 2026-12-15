using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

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

/// <summary>One slot of a day's share-wide API usage. Written by SQL only; mapped so the schema checks cover it.</summary>
public sealed class ApiUsageTotalsDailyEntity
{
    public DateOnly Day { get; set; }

    public short Slot { get; set; }

    public long SourceRequests { get; set; }

    public long ContributionRequests { get; set; }

    public long HashChecks { get; set; }

    public long Matches { get; set; }

    public long Misses { get; set; }
}

/// <summary>One day of community statistics. Written by SQL only; mapped so the schema checks cover it.</summary>
public sealed class CommunityStatisticsDailyEntity
{
    public DateOnly Day { get; set; }

    public int? Videos { get; set; }

    public int? Versions { get; set; }

    public int? Hashes { get; set; }

    public int? People { get; set; }

    public int? Studios { get; set; }

    public int? Categories { get; set; }

    public int? Genres { get; set; }

    public int? Tags { get; set; }

    public int? Sources { get; set; }

    public int? Members { get; set; }

    public DateTimeOffset? SnapshotAt { get; set; }

    public int ActiveMembers { get; set; }
}

internal sealed class ApiUsageTotalsDailyEntityConfiguration : IEntityTypeConfiguration<ApiUsageTotalsDailyEntity>
{
    public void Configure(EntityTypeBuilder<ApiUsageTotalsDailyEntity> builder)
    {
        builder.ToTable("api_usage_totals_daily");
        builder.HasKey(u => new { u.Day, u.Slot });
    }
}

internal sealed class CommunityStatisticsDailyEntityConfiguration : IEntityTypeConfiguration<CommunityStatisticsDailyEntity>
{
    public void Configure(EntityTypeBuilder<CommunityStatisticsDailyEntity> builder)
    {
        builder.ToTable("community_statistics_daily");
        builder.HasKey(s => s.Day);
    }
}
