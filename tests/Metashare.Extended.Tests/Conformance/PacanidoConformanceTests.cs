using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Catalog;
using Metashare.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.Extended.Tests.Conformance;

/// <summary>
/// M4-04: the unmodified pinned pacanido conformance suite against an isolated, authenticated share with the Signal
/// fixture. The suite runs in a disposable Python container on the host network and reaches the in-process share
/// through <see cref="LoopbackProxy"/>, so the host needs Docker alone. Run it with
/// <c>scripts/extended-tests.sh conformance</c>, which fetches the pinned files and sets the variables below; the
/// integration suite excludes it.
/// </summary>
[Trait("Suite", "conformance")]
public sealed class PacanidoConformanceTests(PostgresFixture postgres, ObjectStorageFixture storage, ITestOutputHelper output)
{
    /// <summary>The directory of the pinned pacanido files, as <c>scripts/fetch-pacanido-refs.sh</c> prints it.</summary>
    public const string ReferencesVariable = "METASHARE_TEST_PACANIDO_REFS";

    /// <summary>The loopback port of the proxy. Unset or 0 chooses a free port.</summary>
    public const string PortVariable = "METASHARE_TEST_CONFORMANCE_PORT";

    public const string PythonImage = "python:3.13-slim";

    private const string SuitePath = "tests/metadata-source-contract.py";

    [Fact]
    [Trait("Case", "M4-04")]
    [Trait("Case", "MF2-08")]
    public async Task The_pinned_conformance_suite_passes_against_an_authenticated_share_with_the_Signal_fixture()
    {
        var references = Environment.GetEnvironmentVariable(ReferencesVariable);
        Assert.False(string.IsNullOrEmpty(references), $"Set {ReferencesVariable}, or run scripts/extended-tests.sh conformance.");
        references = Path.GetFullPath(references);
        Assert.True(File.Exists(Path.Combine(references, SuitePath)), "The pinned conformance suite is missing.");
        AssertFixtureMatchesPinnedFile(references);

        var fixtureIds = new FixtureRecordIds();
        await using var images = await ImageShare.StartAsync(postgres, storage,
            services => services.Replace(ServiceDescriptor.Singleton<IRecordIdSource>(fixtureIds)));
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        await SignalFixture.LoadAsync(admin, fixtureIds, artwork: true);
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        var key = (await reader.CreateApiKeyAsync("Conformance library")).Secret;

        // Discovery as the suite will see it: bearer access, OSHash only, the Standard profile as "*", and the hash index.
        using (var api = share.NewApiClient(key))
        {
            var discovery = (await api.GetFromJsonAsync<JsonObject>("v1/capabilities"))!;
            Assert.Equal("bearer", discovery["authentication"]!.GetValue<string>());
            Assert.Equal(["hashLookup", "batchLookup", "catalog", "search", "artwork", "sync", "videoFetch"], Strings(discovery["capabilities"]));
            Assert.Equal(["oshash"], Strings(discovery["hashAlgorithms"]));
            Assert.Equal(["*"], Strings(discovery["profiles"]));
            Assert.Equal(["hashIndex"], Strings(discovery["syncCollections"]));
        }

        var port = int.TryParse(Environment.GetEnvironmentVariable(PortVariable), CultureInfo.InvariantCulture, out var chosen) ? chosen : 0;
        await using var proxy = await LoopbackProxy.StartAsync(share, port);
        var (exitCode, suiteOutput) = await RunSuiteAsync(references, new Uri(proxy.Address, "api/"), key);
        // The output names operations and statuses only. Scrub the key and the suite's all-zero probe anyway.
        var report = suiteOutput.Replace(key, "[key]", StringComparison.Ordinal).Replace(new string('0', 16), "[unknown hash]", StringComparison.Ordinal);
        output.WriteLine(report.Trim());
        Assert.True(exitCode == 0, $"The conformance suite failed with exit code {exitCode}:\n{report}");
        Assert.Contains("Metadata source v1 examples passed.", report, StringComparison.Ordinal);
        Assert.Contains("Source conformance passed for bearer", report, StringComparison.Ordinal);
        Assert.Contains("'artwork'", report, StringComparison.Ordinal);
        Assert.Contains("'sync'", report, StringComparison.Ordinal);
        Assert.Contains("'videoFetch'", report, StringComparison.Ordinal);
    }

    /// <summary>The fixture this share loads is the one the pinned suite compares with.</summary>
    private static void AssertFixtureMatchesPinnedFile(string references)
    {
        var pinned = JsonNode.Parse(File.ReadAllText(Path.Combine(references, "examples/metadata-source/fixture.json")))!;
        Assert.Equal(PacanidoFixture.KnownOsHash, pinned["hashes"]!["oshash"]!.GetValue<string>());
        Assert.Equal(SignalFixture.SignalId, pinned["video"]!["id"]!.GetValue<string>());
        Assert.Equal(SignalFixture.SignalTitle, pinned["video"]!["title"]!.GetValue<string>());
        Assert.Equal(SignalFixture.SignalPublishedOn, pinned["video"]!["publishedOn"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(SignalFixture.Relay, pinned["videoWithoutVersion"]), "The relay video differs from the pinned fixture.");
        Assert.Equal(SignalFixture.People, pinned["people"]!.AsArray().Select(p => (p!["id"]!.GetValue<string>(), p["name"]!.GetValue<string>())));
        Assert.Equal(SignalFixture.Studios, pinned["studios"]!.AsArray().Select(p => (p!["id"]!.GetValue<string>(), p["name"]!.GetValue<string>())));
    }

    /// <summary>
    /// Runs the unmodified suite with <c>--url</c> in a disposable container. The key reaches the container through the
    /// environment of the docker process, never its command line. The suite needs no other host tool.
    /// </summary>
    private static async Task<(int ExitCode, string Output)> RunSuiteAsync(string references, Uri baseUrl, string key)
    {
        var requirements = Path.GetFullPath(Path.Combine(RepositoryRoot(), "tests/conformance/requirements.txt"));
        var start = new ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[]
        {
            "run", "--rm", "--network", "host",
            "-e", "METADATA_SOURCE_KEY",
            "-v", $"{references}:/pacanido:ro",
            "-v", $"{requirements}:/conformance/requirements.txt:ro",
            PythonImage,
            "sh", "-c",
            "pip install --quiet --no-cache-dir --disable-pip-version-check --root-user-action=ignore --only-binary=:all: -r /conformance/requirements.txt"
                + $" && python -I /pacanido/{SuitePath} --url {baseUrl}",
        })
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["METADATA_SOURCE_KEY"] = key;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await stdout + "\n" + await stderr);
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Metashare.slnx")))
            {
                return directory.FullName;
            }
        }
        throw new InvalidOperationException("The repository root was not found above the test output.");
    }

    private static List<string> Strings(JsonNode? array) => [.. array!.AsArray().Select(n => n!.GetValue<string>())];
}
