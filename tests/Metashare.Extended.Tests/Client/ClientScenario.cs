using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Client;

/// <summary>
/// The client tests run one at a time: each starts a share and one or two pacanido containers, and the large-batch test
/// alone moves several hundred megabytes of JSON through the loopback proxy.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ClientCollection
{
    public const string Name = "pacanido client";
}

/// <summary>
/// What the share answered to one API request from the client, as the loopback proxy saw it. It keeps the
/// operation, status, sizes, and the item statuses of a batch, and never a hash or a document.
/// </summary>
public sealed record SourceRequest(string Path, int Status, int ResponseBytes, int Items, IReadOnlyDictionary<string, int> Statuses, TimeSpan? RetryAfter)
{
    public bool IsLookup => Path.EndsWith("/v1/lookup", StringComparison.Ordinal) || IsBatch;

    public bool IsSync => Path == "/api/v1/sync";

    public bool IsBatch => Path.EndsWith("/v1/lookup/batch", StringComparison.Ordinal);

    public int Count(string status) => Statuses.GetValueOrDefault(status);
}

/// <summary>
/// A test share with an Administrator, exposed on a loopback port for a pacanido container on the host network, which
/// records each API request the client makes (<see cref="SourceRequest"/>).
/// </summary>
public sealed class ClientShare : IAsyncDisposable
{
    private readonly ConcurrentQueue<SourceRequest> _requests = new();

    private ClientShare(TestShare share, MemberClient admin)
    {
        Share = share;
        Admin = admin;
    }

    public TestShare Share { get; }

    public MemberClient Admin { get; }

    public LoopbackProxy Proxy { get; private set; } = null!;

    /// <summary>The share's API base URL as the client enters it.</summary>
    public string Endpoint => new Uri(Proxy.Address, "api/").ToString();

    /// <summary>The API requests the client made so far, in order.</summary>
    public IReadOnlyList<SourceRequest> Requests => [.. _requests];

    public static async Task<ClientShare> StartAsync(PostgresFixture postgres)
    {
        var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var client = new ClientShare(share, admin);
        client.Proxy = await LoopbackProxy.StartAsync(share, PacanidoInstance.NextPort(), client.Observe);
        return client;
    }

    /// <summary>A Reader with a personal key that has Read only, as the connection guide recommends for a library.</summary>
    public async Task<(MemberClient Reader, string Key)> ReaderKeyAsync(string username = "rhea")
    {
        var reader = await Share.AddMemberAsync(Admin, "reader", username);
        return (reader, (await reader.CreateApiKeyAsync("pacanido library")).Secret);
    }

    public async ValueTask DisposeAsync()
    {
        await Proxy.DisposeAsync();
        Admin.Dispose();
        await Share.DisposeAsync();
    }

    private void Observe(ProxyExchange exchange)
    {
        if (!exchange.Path.Contains("/v1/", StringComparison.Ordinal))
        {
            return;
        }
        var items = 0;
        var statuses = new Dictionary<string, int>(StringComparer.Ordinal);
        if (exchange.Path == "/api/contributions/v1/records/batch")
        {
            items = JsonNode.Parse(exchange.RequestBody)?["items"]?.AsArray().Count ?? 0;
        }
        else if (exchange.Path == "/api/v1/sync" && exchange.Status == 200)
        {
            var page = JsonNode.Parse(exchange.ResponseBody)!;
            items = page["items"]!.AsArray().Count + page["deleted"]!.AsArray().Count;
            statuses[page.Str("mode")] = 1;
        }
        else if (exchange.Path.EndsWith("/v1/lookup/batch", StringComparison.Ordinal))
        {
            items = JsonNode.Parse(exchange.RequestBody)?["items"]?.AsArray().Count ?? 0;
            if (exchange.Status == 200)
            {
                foreach (var result in JsonNode.Parse(exchange.ResponseBody)!["results"]!.AsArray())
                {
                    var status = result!["status"]!.GetValue<string>();
                    statuses[status] = statuses.GetValueOrDefault(status) + 1;
                }
            }
        }
        _requests.Enqueue(new SourceRequest(exchange.Path, exchange.Status, exchange.ResponseBody.Length, items, statuses, exchange.RetryAfter));
    }
}

/// <summary>The administrator and playback endpoints of the pinned clients.</summary>
public static class PacanidoAdmin
{
    /// <summary>Adds a library for the media subfolder <paramref name="folder"/>, optionally on a profile.</summary>
    public static async Task<string> AddLibraryAsync(this PacanidoInstance pacanido, string folder, string? profileId = null)
    {
        Directory.CreateDirectory(Path.Combine(pacanido.MediaDirectory, folder));
        var created = await pacanido.CallAsync(HttpMethod.Post, "admin/libraries", new { name = folder, folders = new[] { "/media/" + folder }, profileId });
        return created!["id"]!.GetValue<string>();
    }

    /// <summary>
    /// Metadata sources → Add source → Connect an API source: the base URL and the personal key, with a matching mode for
    /// the libraries. Returns pacanido's answer: the new source's <c>id</c>, or the error for an expected failure.
    /// </summary>
    public static async Task<JsonNode> AddSourceAsync(this PacanidoInstance pacanido, ClientShare share, string key, string[] libraries,
        HttpStatusCode? expect = null, string matchMode = "remote")
    {
        // An unauthenticated probe: the share answers 401 and counts nothing.
        await pacanido.WaitUntilReachableAsync(share.Endpoint + "v1/capabilities");
        var settings = System.Text.Json.JsonSerializer.SerializeToNode(
            new { endpoint = share.Endpoint, apiKey = key, name = "Metashare", libraries, matchMode })!.AsObject();
        if (pacanido.IsBaseline)
        {
            settings["autoApply"] = true;
        }
        return (await pacanido.CallAsync(HttpMethod.Post, "admin/metadata-sources", settings, expect))!;
    }

    public static async Task GrantPlaybackAsync(this PacanidoInstance server, string library)
    {
        var status = await server.CallAsync(HttpMethod.Get, "admin/status");
        var user = status!["users"]![0]!.Str("id");
        await server.CallAsync(HttpMethod.Put, $"admin/libraries/{library}/grants/user/{user}", new { enabled = true });
    }

    /// <summary>Imports a profile file as an administrator does under System → Profiles.</summary>
    public static async Task<JsonObject> ImportProfileAsync(this PacanidoInstance pacanido, JsonObject file, HttpStatusCode? expect = null) =>
        (await pacanido.CallAsync(HttpMethod.Post, "admin/profiles", file, expect))!.AsObject();

    /// <summary>The source as <c>GET /admin/plugins</c> describes it: stats, retryAt, status, recent errors.</summary>
    public static async Task<JsonObject> SourceAsync(this PacanidoInstance pacanido, string source) =>
        (await pacanido.CallAsync(HttpMethod.Get, "admin/plugins"))!["plugins"]!.AsArray()
            .Single(p => p!["id"]!.GetValue<string>() == source)!.AsObject();

    /// <summary>
    /// The source's match outcome per media file (relative path): state and error. pacanido has no HTTP view of a single
    /// file's <c>applied</c> or <c>none</c> state, so this reads its <c>pluginMatches</c> table.
    /// </summary>
    public static async Task<Dictionary<string, (string State, string? Error)>> MatchesAsync(this PacanidoInstance pacanido, string source)
    {
        var rows = await pacanido.SqlAsync(
            "SELECT f.rel, m.state, m.error FROM pluginMatches m JOIN files f ON f.id = m.file WHERE m.plugin = ?", source);
        return rows.ToDictionary(r => r![0]!.GetValue<string>(), r => (r![1]!.GetValue<string>(), r[2]?.GetValue<string>()));
    }

    /// <summary>Waits until the source has an outcome for <paramref name="files"/> files.</summary>
    public static async Task<Dictionary<string, (string State, string? Error)>> WaitForMatchesAsync(
        this PacanidoInstance pacanido, string source, int files, Func<Dictionary<string, (string State, string? Error)>, bool>? until = null, TimeSpan? timeout = null)
    {
        Dictionary<string, (string State, string? Error)> matches = [];
        await PacanidoInstance.WaitAsync(async () =>
        {
            matches = await pacanido.MatchesAsync(source);
            return matches.Count >= files && (until is null || until(matches));
        }, $"pacanido to record {files} match outcomes", timeout);
        return matches;
    }

    /// <summary>The library's files with their video, as the Library files page lists them.</summary>
    public static async Task<Dictionary<string, JsonObject>> FilesAsync(this PacanidoInstance pacanido, string library) =>
        (await pacanido.CallAsync(HttpMethod.Get, $"admin/libraries/{library}/files?limit=200"))!["items"]!.AsArray()
            .ToDictionary(f => f!["relativePath"]!.GetValue<string>(), f => f!.AsObject());

    /// <summary>The library video of a media file, named by its path relative to the library folder.</summary>
    public static async Task<JsonObject> VideoOfAsync(this PacanidoInstance pacanido, string library, string file)
    {
        var video = (await pacanido.FilesAsync(library))[file]["videoId"]?.GetValue<string>();
        Assert.True(video is not null, $"{file} has no video.");
        return await pacanido.VideoAsync(library, video);
    }

    public static async Task<JsonObject> VideoAsync(this PacanidoInstance pacanido, string library, string video) =>
        (await pacanido.CallAsync(HttpMethod.Get, $"admin/libraries/{library}/videos/{video}"))!.AsObject();

    /// <summary>A local record with its owner, parent, and credits, as the record page shows it.</summary>
    public static async Task<JsonObject> RecordAsync(this PacanidoInstance pacanido, string library, string kind, string id) =>
        (await pacanido.CallAsync(HttpMethod.Get, $"admin/libraries/{library}/records/{kind}/{id}"))!.AsObject();

    /// <summary>The library's local records of one kind.</summary>
    public static async Task<JsonArray> RecordsAsync(this PacanidoInstance pacanido, string library, string kind) =>
        (await pacanido.CallAsync(HttpMethod.Get, $"admin/libraries/{library}/records/{kind}?limit=200"))!["items"]!.AsArray();

    /// <summary>The names of a video's associations of one kind, with the role for credits.</summary>
    public static List<string> Linked(JsonObject video, string kind) =>
        [.. video["associations"]!.AsArray()
            .Where(a => a!["kind"]!.GetValue<string>() == kind)
            .Select(a => a!["role"]?.GetValue<string>() is { } role ? $"{a["name"]!.GetValue<string>()} ({role})" : a["name"]!.GetValue<string>())
            .Order(StringComparer.Ordinal)];

    public static string Title(JsonObject video) => video["fields"]!["title"]!.GetValue<string>();
}

/// <summary>Exercise the same consent and reporting workflow in remote and index modes.</summary>
internal static class ObservationScenario
{
    internal static string Route(string library, string source) => $"admin/libraries/{library}/references/{source}/match-observations";

    internal static async Task EnableAsync(PacanidoInstance sender, string route, string endpoint)
    {
        var settings = await sender.CallAsync(HttpMethod.Put, route, new { enabled = true, endpoint });
        Assert.Equal("allowed", settings.Str("permission"));
        Assert.True(settings!["enabled"]!.GetValue<bool>());
    }

    internal static async Task DisableAsync(PacanidoInstance sender, string route)
    {
        var settings = await sender.CallAsync(HttpMethod.Put, route, new { enabled = false });
        Assert.False(settings!["enabled"]!.GetValue<bool>());
        Assert.Equal(0, settings["pending"]!.GetValue<int>());
    }

    internal static async Task ExpectResultAsync(PacanidoInstance sender, string route, string expected)
    {
        await PacanidoInstance.WaitAsync(async () =>
        {
            var status = (await sender.CallAsync(HttpMethod.Get, route))!;
            Assert.Null(status["error"]);
            if (status["lastAt"] is null || status["pending"]!.GetValue<int>() != 0)
            {
                return false;
            }
            Assert.Equal(1, status["results"]![expected]?.GetValue<int>() ?? 0);
            return true;
        }, $"the sender to report {expected}", TimeSpan.FromSeconds(60));
    }
}
