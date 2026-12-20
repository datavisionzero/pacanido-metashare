using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Members;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

public sealed record HomeTotals(int Videos, int Versions, int People, int Studios, int Categories, int Genres, int Tags, int Sources, int Members);

public sealed record HomeTasks(int? PendingReview, int OwnPending, int OwnDrafts);

/// <summary>A published record whose current revision is newer than its first publication.</summary>
public sealed record RecentlyUpdatedRecord(string Id, string Type, string Name, DateTimeOffset UpdatedAt);

public sealed record HomeView(HomeTotals Totals, IReadOnlyList<VideoSummary> RecentlyAdded, IReadOnlyList<RecentlyUpdatedRecord> RecentlyUpdated, HomeTasks Tasks);

/// <summary>The community home: catalog totals, recently added videos, recently updated records, and the member's open tasks.</summary>
public sealed class HomeService(MetashareDbContext db, TimeProvider clock, CatalogReadService reads, ReviewService reviews, ContentReports.ContentRestrictions restrictions, Statistics.CommunityStatisticsService statistics)
{
    public const int RecentCount = 8;

    public async Task<HomeView> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        // Withheld records stay out of totals and activity lists like unpublished ones.
        var withheld = (await restrictions.CurrentAsync(cancellationToken)).WithheldIds;
        // The community totals have one definition (decision record 0027).
        var totals = await statistics.TotalsAsync(cancellationToken);

        var recent = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => r.Type == "video" && r.State == RecordStates.Published && !withheld.Contains(r.Id))
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id)
            .Take(RecentCount)
            .ToListAsync(cancellationToken);
        // The same member-facing summaries as Browse: hidden values, hidden links, and hidden artwork stay out.
        var recentlyAdded = (await reads.SummariesAsync(RecordType.Video, recent, null, cancellationToken)).Cast<VideoSummary>().ToList();

        // Records of every type whose content changed after their first publication (vision: dashboards).
        var updated = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => r.State == RecordStates.Published && r.UpdatedAt > r.CreatedAt && !withheld.Contains(r.Id))
            .OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id)
            .Take(RecentCount)
            .ToListAsync(cancellationToken);
        var recentlyUpdated = updated
            .Select(r => new RecentlyUpdatedRecord(r.Id, r.Type, RecordDocuments.Deserialize(RecordTypes.Parse(r.Type), r.Document).Label, r.UpdatedAt))
            .ToList();

        var now = clock.GetUtcNow();
        var contributor = actor.Can(Permission.ManageOwnSubmissions);
        // Submissions waiting for the author's corrections are listed first on Home, not counted as awaiting review.
        var ownPending = contributor
            ? await db.Set<SubmissionEntity>().CountAsync(s => s.AuthorId == actor.MemberId && s.Status == SubmissionStatuses.Pending
                && s.Phase != SubmissionPhases.AwaitingCorrections, cancellationToken)
            : 0;
        var ownDrafts = contributor
            ? await db.Set<DraftEntity>().CountAsync(d => d.AuthorId == actor.MemberId && d.ExpiresAt > now, cancellationToken)
            : 0;
        int? pendingReview = actor.Can(Permission.ReviewSubmissions) ? await reviews.CountDecidableAsync(actor, cancellationToken) : null;

        return new HomeView(
            new HomeTotals(totals.Videos, totals.Versions, totals.People, totals.Studios, totals.Categories,
                totals.Genres, totals.Tags, totals.Sources, totals.Members),
            recentlyAdded,
            recentlyUpdated,
            new HomeTasks(pendingReview, ownPending, ownDrafts));
    }
}

/// <summary>Web endpoints of the published catalog, standalone file versions, and the community home.</summary>
public sealed class CatalogModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<CatalogQueries>();
        services.AddScoped<VisibleVersions>();
        services.AddScoped<CatalogReadService>();
        services.AddSingleton<IRecordIdSource, RandomRecordIds>();
        services.AddScoped<PublicationService>();
        services.AddSingleton<PublishedRepresentationSchema>();
        services.AddScoped<PublishedRepresentationCheck>();
        services.AddScoped<VersionService>();
        services.AddScoped<HomeService>();
        services.AddScoped<MemberWriteGuard>();
        services.AddScoped<LinkSearchService>();
        services.AddScoped<SharedRecordReach>();
        services.AddScoped<IdentifyService>();
        services.AddScoped<IMemberLifecycleHandler, CatalogLifecycleHandler>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        routes.Web.MapGet("/home", (RequestActor current, HomeService home, CancellationToken ct) => home.GetAsync(current.Require(), ct));
        // Search text and filters arrive as further query parameters (decision record 0025).
        routes.Web.MapGet("/catalog/{collection}", (
            string collection, int? page, int? pageSize, string? sort, HttpRequest request,
            RequestActor current, CatalogReadService catalog, CancellationToken ct) =>
            catalog.ListAsync(current.Require(), collection,
                request.Query.Where(p => p.Key is not ("page" or "pageSize" or "sort")).ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal),
                page, pageSize, sort, ct));
        routes.Web.MapGet("/records/search", (string? type, string? q, int? limit, RequestActor current, LinkSearchService search, CancellationToken ct) =>
            search.SearchAsync(current.Require(), type, q, limit, ct));
        // Identify a video: the OSHash travels only in the body, read with the strict 64 KiB reader of Remote Lookup.
        routes.Web.MapPost("/identify", async (HttpRequest request, RequestActor current, IdentifyService identify, CancellationToken ct) =>
            await identify.IdentifyAsync(current.Require(), await SourceApi.SourceApiModule.ReadBodyAsync(request, ct), ct))
            .WithMetadata(new ThrottledActionAttribute(MemberActionKind.Lookup));
        routes.Web.MapGet("/records/{id}", (string id, RequestActor current, CatalogReadService catalog, CancellationToken ct) =>
            catalog.GetAsync(current.Require(), id, ct));
        // The full reach of a shared record, with the part members cannot see, for reviewers (vision: shared edits).
        routes.Web.MapGet("/review/records/{id}/reach", (string id, RequestActor current, SharedRecordReach reach, CancellationToken ct) =>
            reach.GetAsync(current.Require(), id, ct));
        routes.Web.MapPost("/records/{id}/versions", async (
            string id, AddVersionRequest request, RequestActor current, VersionService versions, CancellationToken ct) =>
        {
            var result = await versions.AddAsync(current.Require(), id, request, ct);
            return Results.Json(result, statusCode: result.Outcome == "added" ? StatusCodes.Status201Created : StatusCodes.Status200OK);
        });
    }
}
