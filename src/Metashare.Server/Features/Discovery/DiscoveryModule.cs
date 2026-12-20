using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Core.Profiles;
using Metashare.Core.Settings;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Profiles;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Discovery;

/// <summary>The discovery document of the pacanido Metadata Source API v1.</summary>
public sealed record CapabilitiesDocument(
    string ApiVersion,
    string Name,
    string Authentication,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Profiles,
    IReadOnlyList<string> HashAlgorithms,
    int? MaxBatchSize,
    IReadOnlyList<string>? Collections,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Filters,
    IReadOnlyDictionary<string, long>? ProfileRevisions = null,
    IReadOnlyList<string>? SyncCollections = null);

/// <summary>Collects what the working source capabilities contribute to discovery.</summary>
public sealed class CapabilitiesBuilder
{
    public List<string> Capabilities { get; } = [];

    public int? MaxBatchSize { get; set; }

    public SortedSet<string> Collections { get; } = new(StringComparer.Ordinal);

    public SortedSet<string> SyncCollections { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, List<string>> Filters { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// A working Metadata Source capability. Register one per capability (for example <c>hashLookup</c> with its lookup
/// endpoint) in the feature module that implements it; discovery advertises only registered capabilities.
/// </summary>
public interface ISourceCapability
{
    /// <summary>Lower values are listed first.</summary>
    int Order { get; }

    /// <summary>Adds the capability, and fields such as <c>maxBatchSize</c> or <c>collections</c>, when it is enabled.</summary>
    void Describe(CapabilitiesBuilder builder, ShareSettingsSnapshot settings);
}

/// <summary>Builds discovery from the share settings and the registered capabilities. Requires the Read permission.</summary>
public sealed class DiscoveryService(ShareSettingsStore settings, ProfileStore profiles, IEnumerable<ISourceCapability> capabilities)
{
    public const string FallbackName = "Metashare";

    public async Task<CapabilitiesDocument> GetCapabilitiesAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireScope(ApiKeyScope.Read);
        var snapshot = await settings.GetAsync(cancellationToken);
        var builder = new CapabilitiesBuilder();
        foreach (var capability in capabilities.OrderBy(c => c.Order))
        {
            capability.Describe(builder, snapshot);
        }
        var profile = await profiles.GetActiveAsync(cancellationToken);
        var profileId = profile.Id;
        return new CapabilitiesDocument(
            ApiVersion: "1",
            Name: snapshot.Get(ShareSettings.ShareName) ?? FallbackName,
            Authentication: "bearer",
            Capabilities: [.. builder.Capabilities.Distinct(StringComparer.Ordinal)],
            // While the Standard profile is active the share returns only standard fields, which suit every profile.
            Profiles: profileId == StandardProfile.Id ? ["*"] : [profileId],
            HashAlgorithms: ["oshash"],
            MaxBatchSize: builder.MaxBatchSize,
            Collections: builder.Collections.Count > 0 ? [.. builder.Collections] : null,
            Filters: builder.Filters.Count > 0
                ? builder.Filters.ToDictionary(f => f.Key, f => (IReadOnlyList<string>)f.Value, StringComparer.Ordinal)
                : null,
            // A custom profile requires its current publisher revision: documents may use codes or slots it added.
            ProfileRevisions: profile.PublisherRevision is { } revision
                ? new Dictionary<string, long>(StringComparer.Ordinal) { [profileId] = revision }
                : null,
            SyncCollections: builder.SyncCollections.Count > 0 ? [.. builder.SyncCollections] : null);
    }
}

public sealed class DiscoveryModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<DiscoveryService>();

    public void MapEndpoints(MetashareRoutes routes) =>
        routes.SourceApi.MapGet("/capabilities", (RequestActor current, DiscoveryService discovery, CancellationToken ct) =>
            discovery.GetCapabilitiesAsync(current.Require(), ct));
}
