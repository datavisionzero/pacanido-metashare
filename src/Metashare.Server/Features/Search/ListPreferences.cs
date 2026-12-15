using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Search;

public sealed class ListPreferencesEntity
{
    public Guid MemberId { get; set; }

    public short? PageSize { get; set; }

    public string? VideoView { get; set; }

    public string? PersonView { get; set; }

    public string? StudioView { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ListPreferencesConfiguration : IEntityTypeConfiguration<ListPreferencesEntity>
{
    public void Configure(EntityTypeBuilder<ListPreferencesEntity> builder)
    {
        builder.ToTable("list_preferences");
        builder.HasKey(p => p.MemberId);
    }
}

/// <summary>Grid or table per collection that has artwork.</summary>
public sealed record ListViews(string? Videos = null, string? People = null, string? Studios = null);

/// <summary>A partial change: only the values given change.</summary>
public sealed record ListPreferencesRequest(int? PageSize, ListViews? Views);

/// <summary>
/// The member's list preferences as the web app applies them. <c>views</c> is the view in effect: the member's choice
/// while artwork is on, otherwise the table. <c>chosen</c> holds the stored choices, null where the member kept the default.
/// </summary>
public sealed record ListPreferencesView(int PageSize, ListViews Views, string DefaultView, bool ArtworkEnabled, ListPreferencesChoices Chosen);

public sealed record ListPreferencesChoices(int? PageSize, ListViews Views);

/// <summary>
/// Each member's page size and grid or table choice for videos, people, and studios (vision: browsing and reading
/// records). With artwork enabled these three types start in an image grid, without artwork in a compact table.
/// Choices are stored per member on the server, so they follow the member across browsers.
/// </summary>
public sealed class ListPreferencesService(MetashareDbContext db, TimeProvider clock, ShareSettingsStore settings)
{
    public async Task<ListPreferencesView> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var stored = await db.Set<ListPreferencesEntity>().AsNoTracking().SingleOrDefaultAsync(p => p.MemberId == actor.MemberId, cancellationToken);
        return await ViewAsync(stored, cancellationToken);
    }

    public async Task<ListPreferencesView> SaveAsync(Actor actor, ListPreferencesRequest? request, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        request ??= new ListPreferencesRequest(null, null);
        if (request.PageSize is { } size && !CatalogReadService.PageSizes.Contains(size))
        {
            throw MetashareException.Validation([new FieldError("pageSize", "invalid_page_size", "Choose a page size of 25, 50, or 100.")]);
        }
        foreach (var (field, view) in new[] { ("views.videos", request.Views?.Videos), ("views.people", request.Views?.People), ("views.studios", request.Views?.Studios) })
        {
            if (view is not (null or "grid" or "table"))
            {
                throw MetashareException.Validation([new FieldError(field, "invalid_view", "Choose grid or table.")]);
            }
        }
        var now = clock.GetUtcNow();
        short? pageSize = request.PageSize is { } value ? (short)value : null;
        // One upsert keeps the values the request leaves out.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO list_preferences (member_id, page_size, video_view, person_view, studio_view, updated_at)
            VALUES ({actor.MemberId}, {pageSize}, {request.Views?.Videos}, {request.Views?.People}, {request.Views?.Studios}, {now})
            ON CONFLICT (member_id) DO UPDATE SET
                page_size = coalesce(excluded.page_size, list_preferences.page_size),
                video_view = coalesce(excluded.video_view, list_preferences.video_view),
                person_view = coalesce(excluded.person_view, list_preferences.person_view),
                studio_view = coalesce(excluded.studio_view, list_preferences.studio_view),
                updated_at = excluded.updated_at
            """, cancellationToken);
        return await GetAsync(actor, cancellationToken);
    }

    private async Task<ListPreferencesView> ViewAsync(ListPreferencesEntity? stored, CancellationToken cancellationToken)
    {
        var artwork = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled);
        var defaultView = artwork ? "grid" : "table";
        string Effective(string? chosen) => artwork ? chosen ?? defaultView : "table";
        return new ListPreferencesView(
            stored?.PageSize ?? CatalogReadService.DefaultPageSize,
            new ListViews(Effective(stored?.VideoView), Effective(stored?.PersonView), Effective(stored?.StudioView)),
            defaultView,
            artwork,
            new ListPreferencesChoices(stored?.PageSize, new ListViews(stored?.VideoView, stored?.PersonView, stored?.StudioView)));
    }
}
