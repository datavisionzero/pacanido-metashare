using System.Text.Json;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Search;

public sealed class SavedSearchEntity
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public string Name { get; set; } = "";

    public string NameKey { get; set; } = "";

    public string Collection { get; set; } = "";

    public string Parameters { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class SavedSearchConfiguration : IEntityTypeConfiguration<SavedSearchEntity>
{
    public void Configure(EntityTypeBuilder<SavedSearchEntity> builder)
    {
        builder.ToTable("saved_searches");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Parameters).HasColumnType("jsonb");
    }
}

/// <summary>The body of a create or update: a name, the collection, and the list parameters (search text, sort, and filters).</summary>
public sealed record SavedSearchRequest(string? Name, string? Collection, Dictionary<string, string>? Parameters);

public sealed record SavedSearchView(Guid Id, string Name, string Collection, IReadOnlyDictionary<string, string> Parameters, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record SavedSearchList(IReadOnlyList<SavedSearchView> Items);

/// <summary>
/// Personal saved searches (vision: catalog search and saved searches). Only an explicit request saves a search, and
/// only its owner can read, run, change, or delete it; another member gets 404 as if it did not exist. The stored
/// parameters are canonical and validated, and a complete OSHash in the text is refused: lookups never become saved
/// searches. Opening one runs the parameters against the current published catalog through the normal list.
/// </summary>
public sealed class SavedSearchService(MetashareDbContext db, TimeProvider clock, MemberWriteGuard guard, CatalogSearch search)
{
    public const int MaxPerMember = 100;
    public const int MaxNameLength = 100;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<SavedSearchList> ListAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var rows = await db.Set<SavedSearchEntity>().AsNoTracking()
            .Where(s => s.MemberId == actor.MemberId)
            .OrderBy(s => s.NameKey).ThenBy(s => s.Id)
            .ToListAsync(cancellationToken);
        return new SavedSearchList([.. rows.Select(View)]);
    }

    public async Task<SavedSearchView> GetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        return View(await OwnAsync(actor, id, tracking: false, cancellationToken));
    }

    public async Task<SavedSearchView> CreateAsync(Actor actor, SavedSearchRequest request, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var (name, collection, parameters) = await ValidateAsync(request, cancellationToken);
        return await WriteAsync(actor, async () =>
        {
            if (await db.Set<SavedSearchEntity>().CountAsync(s => s.MemberId == actor.MemberId, cancellationToken) >= MaxPerMember)
            {
                throw new MetashareException(ErrorKind.Conflict, "too_many_saved_searches",
                    $"You can keep up to {MaxPerMember} saved searches. Delete one you no longer use first.");
            }
            var now = clock.GetUtcNow();
            var entity = new SavedSearchEntity
            {
                Id = Guid.CreateVersion7(),
                MemberId = actor.MemberId,
                Name = name,
                NameKey = NameNormalizer.CaseKey(name),
                Collection = collection,
                Parameters = JsonSerializer.Serialize(parameters, Json),
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Add(entity);
            return entity;
        }, cancellationToken);
    }

    public async Task<SavedSearchView> UpdateAsync(Actor actor, Guid id, SavedSearchRequest request, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var existing = await OwnAsync(actor, id, tracking: false, cancellationToken);
        var (name, collection, parameters) = await ValidateAsync(request with
        {
            Name = request.Name ?? existing.Name,
            Collection = request.Collection ?? existing.Collection,
            Parameters = request.Parameters ?? JsonSerializer.Deserialize<Dictionary<string, string>>(existing.Parameters, Json),
        }, cancellationToken);
        return await WriteAsync(actor, async () =>
        {
            var entity = await OwnAsync(actor, id, tracking: true, cancellationToken);
            entity.Name = name;
            entity.NameKey = NameNormalizer.CaseKey(name);
            entity.Collection = collection;
            entity.Parameters = JsonSerializer.Serialize(parameters, Json);
            entity.UpdatedAt = clock.GetUtcNow();
            return entity;
        }, cancellationToken);
    }

    public async Task DeleteAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var deleted = await db.Set<SavedSearchEntity>().Where(s => s.Id == id && s.MemberId == actor.MemberId).ExecuteDeleteAsync(cancellationToken);
        if (deleted == 0)
        {
            throw NotFound();
        }
    }

    private async Task<SavedSearchView> WriteAsync(Actor actor, Func<Task<SavedSearchEntity>> change, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The member row lock serializes the member's own saves, so the limit holds; the unique index decides names.
        await guard.LockAsync(actor, [Permission.BrowseCatalog], cancellationToken);
        var entity = await change();
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "saved_searches_member_name_key"))
        {
            throw new MetashareException(ErrorKind.Conflict, "name_taken", "You already have a saved search with this name.",
                [new FieldError("name", "name_taken", "You already have a saved search with this name.")]);
        }
        await transaction.CommitAsync(cancellationToken);
        return View(entity);
    }

    private async Task<(string Name, string Collection, SortedDictionary<string, string> Parameters)> ValidateAsync(SavedSearchRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim() ?? "";
        // Count characters as members see them, like every other text limit: a name of 100 emoji fits.
        if (name.Length == 0 || Core.Accounts.AccountRules.CountCharacters(name) > MaxNameLength)
        {
            throw MetashareException.Validation([new FieldError("name", "invalid_name", $"Give the search a name of 1 to {MaxNameLength} characters.")]);
        }
        if (!RecordTypes.TryParseCollection(request.Collection, out var type))
        {
            throw MetashareException.Validation([new FieldError("collection", "invalid_collection", "Choose videos, people, studios, categories, genres, tags, or sources.")]);
        }
        var parameters = request.Parameters ?? [];
        if (CatalogFilter.ContainsLookupHash(parameters.GetValueOrDefault("q")) || CatalogFilter.ContainsLookupHash(name))
        {
            // Lookup input is never saved: an OSHash belongs in Identify a video.
            throw new MetashareException(ErrorKind.BadRequest, "lookup_not_saved",
                "Searches with an OSHash cannot be saved. Use Identify a video to check a file.",
                [new FieldError("parameters.q", "lookup_not_saved", "Searches with an OSHash cannot be saved.")]);
        }
        var filter = await search.ParseAsync(type, parameters, cancellationToken);
        if (filter.Sort is { } sort && sort is not ("name" or "recent" or "relevance") && !(sort == "releaseDate" && type == RecordType.Video))
        {
            throw CatalogFilter.Invalid("sort", "Choose a sort order of this list.");
        }
        return (name, type.ToCollection(), filter.ToParameters());
    }

    private async Task<SavedSearchEntity> OwnAsync(Actor actor, Guid id, bool tracking, CancellationToken cancellationToken)
    {
        var query = db.Set<SavedSearchEntity>().Where(s => s.Id == id && s.MemberId == actor.MemberId);
        return await (tracking ? query : query.AsNoTracking()).SingleOrDefaultAsync(cancellationToken) ?? throw NotFound();
    }

    private static SavedSearchView View(SavedSearchEntity entity) => new(
        entity.Id, entity.Name, entity.Collection,
        JsonSerializer.Deserialize<SortedDictionary<string, string>>(entity.Parameters, Json) ?? [],
        entity.CreatedAt, entity.UpdatedAt);

    private static MetashareException NotFound() => MetashareException.NotFound("saved_search_not_found", "This saved search does not exist.");
}
