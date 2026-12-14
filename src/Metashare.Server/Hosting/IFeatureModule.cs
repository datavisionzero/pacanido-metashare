using System.Reflection;

namespace Metashare.Server.Hosting;

/// <summary>
/// A feature area such as setup, invitations, or API keys. The host discovers every non-abstract implementation by
/// scanning the server assembly (and any extra assemblies a test host adds), so a new feature edits no shared file.
/// </summary>
public interface IFeatureModule
{
    /// <summary>Registers the feature's services. Called for the web server and for CLI commands.</summary>
    void ConfigureServices(IServiceCollection services, IConfiguration configuration);

    /// <summary>Maps the feature's endpoints onto the route groups of the three HTTP surfaces.</summary>
    void MapEndpoints(MetashareRoutes routes);
}

/// <summary>The route groups that feature modules map onto.</summary>
/// <param name="Root">The application root, for endpoints outside the three API surfaces.</param>
/// <param name="Web">
/// <c>/api/web</c>: session cookie, forgery token on unsafe methods unless the endpoint carries <see cref="AllowWithoutForgeryTokenAttribute"/>.
/// </param>
/// <param name="SourceApi"><c>/api/v1</c>: Metadata Source API, personal bearer key required.</param>
/// <param name="ContributionApi"><c>/api/contributions/v1</c>: Contribution API, personal bearer key required.</param>
public sealed record MetashareRoutes(
    IEndpointRouteBuilder Root,
    RouteGroupBuilder Web,
    RouteGroupBuilder SourceApi,
    RouteGroupBuilder ContributionApi);

/// <summary>Marks a <c>/api/web</c> endpoint that accepts unsafe requests without the forgery token.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class AllowWithoutForgeryTokenAttribute : Attribute;

public static class FeatureModules
{
    public static IReadOnlyList<IFeatureModule> Discover(IEnumerable<Assembly> assemblies) =>
    [
        .. assemblies
            .Distinct()
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IFeatureModule).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => (IFeatureModule)Activator.CreateInstance(t)!),
    ];
}
