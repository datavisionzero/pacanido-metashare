using System.Net;
using System.Text.Json.Nodes;
using Metashare.Core.ApiKeys;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.ContributionApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M4-01, runtime discovery: a client learns the contract version, the member's role and effective key permissions,
/// what each action needs and why it is blocked, the active profile with field rules, the review policy for this
/// member, upload rules, capacities, and today's allowance from one request, and the running server implements exactly
/// the operations of the contract with the permissions and write flags it documents.
/// </summary>
public sealed class M4ContributionDiscoveryTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M4-01")]
    public async Task Capabilities_describe_the_contract_role_permissions_profile_policy_and_capacity_for_the_calling_key()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.PublishProfileAsync(ProfileScenario.FilmDefinition());
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var trusted = await share.AddMemberAsync(admin, "trusted_contributor", "tess");

        using var full = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "confirm", "contribute", "manage_submissions")).Secret);
        var capabilities = (await full.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("1", capabilities.Str("apiVersion"));
        Assert.Equal("1.0.0-draft.2", capabilities.Str("contractVersion"));
        Assert.Equal("carla", capabilities["member"]!.Str("username"));
        Assert.Equal("contributor", capabilities["member"]!.Str("role"));
        Assert.Equal(["read", "confirm", "contribute", "manage_submissions"], Strings(capabilities["rights"]!["effectivePermissions"]));
        Assert.Empty(capabilities["restrictions"]!.AsArray());
        // Everything is allowed except image uploads, which wait for the Administrator to switch artwork on.
        var carlaActions = capabilities["rights"]!["actions"]!.AsArray().ToDictionary(a => a!.Str("action"), a => a!.AsObject());
        Assert.All(carlaActions.Where(a => a.Key != "upload_images"), a => Assert.True(a.Value["allowed"]!.GetValue<bool>(), a.Value.ToJsonString()));
        Assert.False(carlaActions["upload_images"]["allowed"]!.GetValue<bool>());
        Assert.Equal("artwork_disabled", carlaActions["upload_images"].Str("blockedBy"));
        Assert.False(capabilities["uploads"]!["artworkEnabled"]!.GetValue<bool>());
        Assert.False(capabilities["review"]!["directPublication"]!.GetValue<bool>());
        Assert.Equal(["oshash"], Strings(capabilities["hashAlgorithms"]));
        var profile = capabilities["profile"]!;
        Assert.False(profile["standard"]!.GetValue<bool>());
        var person = capabilities["recordTypes"]!.AsArray().Single(t => t!.Str("type") == "person")!;
        Assert.Contains(person["fields"]!.AsArray(), f => f!.Str("name") == "externalId1" && f!["system"] is not null);
        Assert.Equal(10_000, capabilities["dailyRequests"]!["limit"]!.GetValue<int>());
        Assert.Equal(9_999, capabilities["dailyRequests"]!["remaining"]!.GetValue<int>());

        // A Reader's key that selected every permission works only within the Reader role.
        using var reader = new ContributionClient(share, (await rhea.CreateApiKeyAsync("Everything", "read", "confirm")).Secret);
        var readerView = (await reader.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("reader", readerView["member"]!.Str("role"));
        var actions = readerView["rights"]!["actions"]!.AsArray().ToDictionary(a => a!.Str("action"), a => a!.AsObject());
        Assert.True(actions["read_records"]["allowed"]!.GetValue<bool>());
        Assert.False(actions["submit_proposal"]["allowed"]!.GetValue<bool>());
        Assert.Equal(["contribute"], Strings(actions["submit_proposal"]["missingPermissions"]));
        Assert.Equal("contributor", actions["submit_proposal"].Str("minimumRole"));

        // A Trusted Contributor learns that their edits publish directly.
        using var direct = new ContributionClient(share, (await trusted.CreateApiKeyAsync("Direct", "read", "contribute")).Secret);
        var trustedView = (await direct.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        Assert.True(trustedView["review"]!["directPublication"]!.GetValue<bool>());
        Assert.Equal(["read", "contribute"], Strings(trustedView["rights"]!["keyPermissions"]));
    }

    [Fact]
    [Trait("Case", "M4-01")]
    public async Task The_server_implements_exactly_the_documented_operations_with_their_permissions_and_write_flags()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var implemented = share.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Pattern: PatternOf(e.RoutePattern), Endpoint: e))
            .Where(e => e.Pattern.StartsWith(ContributionContract.BasePath + "/", StringComparison.Ordinal))
            .ToList();
        var documented = ContributionContract.Operations().ToList();

        foreach (var (pattern, endpoint) in implemented)
        {
            var relative = pattern[ContributionContract.BasePath.Length..];
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
            foreach (var method in methods.Where(m => m != "HEAD"))
            {
                Assert.True(documented.Any(o => o.Path == relative && o.Method == method.ToLowerInvariant()),
                    $"{method} {pattern} is not in the contract.");
            }
        }
        foreach (var (path, method, operation) in documented)
        {
            var id = operation.Str("operationId");
            var endpoint = implemented.SingleOrDefault(e => e.Pattern == ContributionContract.BasePath + path
                && (e.Endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Contains(method.ToUpperInvariant())).Endpoint;
            Assert.True(endpoint is not null, $"{id} ({method.ToUpperInvariant()} {path}) has no route.");
            var declared = endpoint!.Metadata.GetMetadata<ContributionOperation>();
            Assert.True(declared is not null, $"{id} declares no operation metadata.");
            Assert.Equal(id, declared!.Id);
            var (kind, list) = operation["x-metashare-permissions"]!.AsObject().Single();
            Assert.Equal(kind == "any", declared.AnyOf);
            Assert.Equal(Strings(list).Order(StringComparer.Ordinal), ApiPermissions.Names(declared.Required).Order(StringComparer.Ordinal));
            Assert.Equal(operation["x-metashare-write"]!.GetValue<bool>(), declared.Write);
        }
        Assert.Equal(38, documented.Count);
        Assert.Equal(ApiKeyScope.Read | ApiKeyScope.Confirm | ApiKeyScope.Contribute | ApiKeyScope.ManageSubmissions, ApiPermissions.Every);
    }

    internal static List<string> Strings(JsonNode? array) => [.. array!.AsArray().Select(n => n!.GetValue<string>())];

    internal static string PatternOf(RoutePattern pattern) =>
        "/" + string.Join("/", pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart parameter => "{" + parameter.Name + "}",
            RoutePatternSeparatorPart separator => separator.Content,
            _ => "",
        }))));
}
