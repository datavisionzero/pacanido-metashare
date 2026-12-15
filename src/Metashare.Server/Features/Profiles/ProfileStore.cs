using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Profiles;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Profiles;

/// <summary>The active profile as forms, validation, review, and both APIs use it.</summary>
public sealed record ActiveProfile(string Id, string Name, string? Description, long? PublisherRevision, ProfileDefinition Definition, DateTimeOffset? UpdatedAt)
{
    public bool IsStandard => Id == StandardProfile.Id;

    public static ActiveProfile Standard { get; } = new(StandardProfile.Id, StandardProfile.Name, StandardProfile.Description, null, ProfileDefinition.Standard, null);

    /// <summary>
    /// The pacanido profile file of this definition: <c>id</c>, <c>name</c>, <c>description</c>, the publisher
    /// revision of a custom profile, and the definition. Share requirements never appear in it.
    /// </summary>
    public JsonObject ToFile()
    {
        var file = new JsonObject { ["id"] = Id, ["name"] = Name };
        if (Description is not null)
        {
            file["description"] = Description;
        }
        if (PublisherRevision is { } revision)
        {
            file["publisherRevision"] = revision;
        }
        file["definition"] = IsStandard ? StandardProfile.Definition() : Definition.ToJson();
        return file;
    }
}

/// <summary>The rules a proposal is evaluated against: the active profile and the share's requirements for new records.</summary>
public sealed record CatalogRules(ActiveProfile Profile, CatalogRequirements Requirements, bool ArtworkEnabled = true);

/// <summary>Reads the active profile and the share's catalog requirements. Reads see the caller's transaction.</summary>
public sealed class ProfileStore(MetashareDbContext db, ShareSettingsStore settings)
{
    public async Task<ActiveProfile> GetActiveAsync(CancellationToken cancellationToken) =>
        await LoadAsync((await settings.GetAsync(cancellationToken)).Get(ShareSettings.ActiveProfileId), cancellationToken);

    public async Task<CatalogRules> GetRulesAsync(CancellationToken cancellationToken)
    {
        var snapshot = await settings.GetAsync(cancellationToken);
        var profile = await LoadAsync(snapshot.Get(ShareSettings.ActiveProfileId), cancellationToken);
        return new CatalogRules(profile, CatalogRequirements.FromJson(snapshot.Get(ShareSettings.CatalogRequirements)), snapshot.Get(ShareSettings.ArtworkEnabled));
    }

    /// <summary>A stored profile by ID, or Standard when the ID names the built-in profile or no row exists yet.</summary>
    public async Task<ActiveProfile> LoadAsync(string id, CancellationToken cancellationToken)
    {
        var row = await db.Set<ProfileEntity>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (row is null || id == StandardProfile.Id)
        {
            return ActiveProfile.Standard;
        }
        var definition = ProfileRules.Parse(JsonNode.Parse(row.Definition)).Definition ?? ProfileDefinition.Standard;
        return new ActiveProfile(row.Id, row.Name, row.Description, row.PublisherRevision, definition, row.UpdatedAt);
    }

    /// <summary>The definition of a profile at a publisher revision, for work written under an earlier revision.</summary>
    public async Task<ProfileDefinition?> DefinitionAtAsync(string id, long? revision, CancellationToken cancellationToken)
    {
        if (id == StandardProfile.Id)
        {
            return ProfileDefinition.Standard;
        }
        if (revision is null)
        {
            return (await LoadAsync(id, cancellationToken)).Definition;
        }
        var stored = await db.Set<ProfileRevisionEntity>().AsNoTracking()
            .Where(r => r.ProfileId == id && r.PublisherRevision == revision).Select(r => r.Definition).SingleOrDefaultAsync(cancellationToken);
        return stored is null ? null : ProfileRules.Parse(JsonNode.Parse(stored)).Definition;
    }
}
