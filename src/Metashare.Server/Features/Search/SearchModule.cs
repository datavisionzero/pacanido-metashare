using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Members;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Search;

/// <summary>Suggestions of one record type: the best matches and how many records match in total.</summary>
public sealed record SuggestionGroup(string Collection, int Total, IReadOnlyList<object> Items);

public sealed record SuggestionList(IReadOnlyList<SuggestionGroup> Groups);

/// <summary>
/// Suggestions for the global search box: the best matches per record type, ranked like the lists, each record once
/// under its primary name with the alternative that matched. Nothing about the query is stored.
/// </summary>
public sealed class SuggestionService(CatalogSearch search, CatalogQueries queries, CatalogReadService catalog)
{
    public const int DefaultLimit = 5;
    public const int MaxLimit = 10;

    public async Task<SuggestionList> SuggestAsync(Actor actor, string? q, int? limit, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var size = limit ?? DefaultLimit;
        if (size is < 1 or > MaxLimit)
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_limit", $"Choose a limit from 1 to {MaxLimit}.");
        }
        var text = q?.Trim() ?? "";
        // A complete OSHash is a lookup, which belongs to Identify a video; it is neither searched nor suggested.
        if (text.Length == 0 || text.Length > CatalogFilter.MaxTextLength || CatalogFilter.ContainsLookupHash(text))
        {
            return new SuggestionList([]);
        }
        var filter = CatalogFilter.TextOnly(RecordType.Video, text);
        var groups = new List<SuggestionGroup>();
        foreach (var type in RecordTypes.All)
        {
            var result = await search.RunAsync(type, filter, "relevance", 0, size, cancellationToken);
            if (result.Total == 0)
            {
                continue;
            }
            var rows = await queries.LoadAsync([.. result.Hits.Select(h => h.Id)], cancellationToken);
            var matched = result.Hits.ToDictionary(h => h.Id, h => h.MatchedName, StringComparer.Ordinal);
            groups.Add(new SuggestionGroup(type.ToCollection(), result.Total, await catalog.SummariesAsync(type, rows, matched, cancellationToken)));
        }
        return new SuggestionList(groups);
    }
}

/// <summary>Removes a deleted member's saved searches and list preferences (decision record 0025).</summary>
public sealed class SearchLifecycleHandler(MetashareDbContext db) : IMemberLifecycleHandler
{
    public Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await db.Set<SavedSearchEntity>().Where(s => s.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await db.Set<ListPreferencesEntity>().Where(p => p.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>Web endpoints of catalog search: suggestions, personal saved searches, and list preferences.</summary>
public sealed class SearchModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<CatalogSearch>();
        services.AddScoped<SuggestionService>();
        services.AddScoped<SavedSearchService>();
        services.AddScoped<ListPreferencesService>();
        services.AddScoped<IMemberLifecycleHandler, SearchLifecycleHandler>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        routes.Web.MapGet("/search/suggestions", (string? q, int? limit, RequestActor current, SuggestionService service, CancellationToken ct) =>
            service.SuggestAsync(current.Require(), q, limit, ct));

        var saved = routes.Web.MapGroup("/saved-searches");
        saved.MapGet("", (RequestActor current, SavedSearchService service, CancellationToken ct) => service.ListAsync(current.Require(), ct));
        saved.MapPost("", async (SavedSearchRequest request, RequestActor current, SavedSearchService service, CancellationToken ct) =>
            Results.Json(await service.CreateAsync(current.Require(), request, ct), statusCode: StatusCodes.Status201Created));
        saved.MapGet("/{id:guid}", (Guid id, RequestActor current, SavedSearchService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), id, ct));
        saved.MapPut("/{id:guid}", (Guid id, SavedSearchRequest request, RequestActor current, SavedSearchService service, CancellationToken ct) =>
            service.UpdateAsync(current.Require(), id, request, ct));
        saved.MapDelete("/{id:guid}", async (Guid id, RequestActor current, SavedSearchService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(current.Require(), id, ct);
            return Results.NoContent();
        });

        routes.Web.MapGet("/list-preferences", (RequestActor current, ListPreferencesService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), ct));
        routes.Web.MapPut("/list-preferences", (ListPreferencesRequest request, RequestActor current, ListPreferencesService service, CancellationToken ct) =>
            service.SaveAsync(current.Require(), request, ct));
    }
}
