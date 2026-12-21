using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Client;

/// <summary>
/// Run client tests serially. Each uses a share and one or more pacanido containers on the host network.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ClientCollection
{
    public const string Name = "pacanido client";
}

/// <summary>Count pages and batches without retaining request bodies, hashes, proofs or documents.</summary>
public sealed record SourceRequest(string Path, int Status, int Items, int Proofs, string? SyncMode, bool AllUnchanged)
{
    public bool IsLookup => Path is "/api/v1/lookup" or "/api/v1/lookup/batch";

    public bool IsSync => Path == "/api/v1/sync";
}

/// <summary>
/// A test share with an Administrator, exposed on a loopback port for a pacanido container on the host network, which
/// records each API request the client makes (<see cref="SourceRequest"/>).
/// </summary>
public sealed class ClientShare : IAsyncDisposable
{
    private readonly ConcurrentQueue<SourceRequest> _requests = new();
    private bool _disconnected;

    private ClientShare(TestShare share, MemberClient admin)
    {
        Share = share;
        Admin = admin;
    }

    public TestShare Share { get; }

    public MemberClient Admin { get; }

    private LoopbackProxy Proxy { get; set; } = null!;

    /// <summary>The share's API base URL as the client enters it.</summary>
    public string Endpoint => new Uri(Proxy.Address, "api/").ToString();

    /// <summary>The API requests the client made so far, in order.</summary>
    public IReadOnlyList<SourceRequest> Requests => [.. _requests];

    /// <summary>Interrupt the server's connection while members can still use the share from elsewhere.</summary>
    public bool Disconnected
    {
        get => Volatile.Read(ref _disconnected);
        set => Volatile.Write(ref _disconnected, value);
    }

    public static async Task<ClientShare> StartAsync(PostgresFixture postgres)
    {
        var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var client = new ClientShare(share, admin);
        client.Proxy = await LoopbackProxy.StartAsync(share, PacanidoInstance.NextPort(), client.Observe, () => client.Disconnected);
        return client;
    }

    /// <summary>A Reader with a personal key that has Read only, as the connection guide recommends for a library.</summary>
    public async Task<(MemberClient Reader, string Key)> ReaderKeyAsync()
    {
        var reader = await Share.AddMemberAsync(Admin, "reader", "rhea");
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
        var proofs = 0;
        var allUnchanged = false;
        string? mode = null;
        if (exchange.Path is "/api/contributions/v1/records/batch" or "/api/contributions/v1/records/changes")
        {
            var records = JsonNode.Parse(exchange.RequestBody)!["items"]!.AsArray();
            items = records.Count;
            proofs = records.OfType<JsonObject>().Count(record => record["readProof"] is not null);
            if (exchange.Path == "/api/contributions/v1/records/changes" && exchange.Status == 200)
            {
                var results = JsonNode.Parse(exchange.ResponseBody)!["items"]!.AsArray();
                allUnchanged = results.Count == items && results.All(row => row!.Str("status") == "unchanged");
            }
        }
        else if (exchange.Path == "/api/v1/sync" && exchange.Status == 200)
        {
            var page = JsonNode.Parse(exchange.ResponseBody)!;
            items = page["items"]!.AsArray().Count + page["deleted"]!.AsArray().Count;
            mode = page.Str("mode");
        }
        _requests.Enqueue(new SourceRequest(exchange.Path, exchange.Status, items, proofs, mode, allUnchanged));
    }
}

/// <summary>The administrator and playback endpoints of the pinned server.</summary>
public static class PacanidoAdmin
{
    public static async Task<string> AddLibraryAsync(this PacanidoInstance pacanido, string folder)
    {
        Directory.CreateDirectory(Path.Combine(pacanido.MediaDirectory, folder));
        var created = await pacanido.CallAsync(HttpMethod.Post, "admin/libraries", new { name = folder, folders = new[] { "/media/" + folder } });
        return created!.Str("id");
    }

    /// <summary>Connect an API source using a personal key and the matching mode for the selected libraries.</summary>
    public static async Task<JsonNode> AddSourceAsync(this PacanidoInstance pacanido, ClientShare share, string key, string[] libraries,
        string matchMode = "remote")
    {
        await pacanido.WaitUntilReachableAsync(share.Endpoint + "v1/capabilities");
        return (await pacanido.CallAsync(HttpMethod.Post, "admin/metadata-sources",
            new { endpoint = share.Endpoint, apiKey = key, name = "Metashare", libraries, matchMode }))!;
    }

    public static async Task GrantPlaybackAsync(this PacanidoInstance server, string library)
    {
        var status = await server.CallAsync(HttpMethod.Get, "admin/status");
        var user = status!["users"]![0]!.Str("id");
        await server.CallAsync(HttpMethod.Put, $"admin/libraries/{library}/grants/user/{user}", new { enabled = true });
    }

    /// <summary>
    /// pacanido exposes a file's applied or unmatched state only in the pluginMatches table.
    /// </summary>
    private static async Task<Dictionary<string, string>> MatchesAsync(this PacanidoInstance pacanido, string source)
    {
        var rows = await pacanido.SqlAsync(
            "SELECT f.rel, m.state FROM pluginMatches m JOIN files f ON f.id = m.file WHERE m.plugin = ?", source);
        return rows.ToDictionary(r => r![0]!.GetValue<string>(), r => r![1]!.GetValue<string>());
    }

    /// <summary>Waits until the source has an outcome for <paramref name="files"/> files.</summary>
    public static async Task<Dictionary<string, string>> WaitForMatchesAsync(
        this PacanidoInstance pacanido, string source, int files, Func<Dictionary<string, string>, bool>? until = null, TimeSpan? timeout = null)
    {
        Dictionary<string, string> matches = [];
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
}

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
