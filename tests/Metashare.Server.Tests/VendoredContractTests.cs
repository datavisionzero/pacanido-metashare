using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Metashare.Server.Tests;

/// <summary>
/// The pinned pacanido contracts published with each release under <c>docs/api/vendor/</c> stay byte-for-byte equal
/// to the pinned upstream files. The checksums come from <c>scripts/fetch-pacanido-refs.sh</c>, which the conformance
/// suite uses, so the published contract and the tested contract cannot drift apart.
/// </summary>
public sealed partial class VendoredContractTests
{
    /// <summary>The upstream MIT licence at the pinned commit; the fetch script does not download it.</summary>
    private const string LicenseSha256 = "f3e4f7fffe57a45212e052d7331c11418c3bbcd057a9d7c28dc4a630e55d5e4e";

    private static readonly string[] Vendored =
    [
        "contracts/metadata-source-v1.md",
        "contracts/metadata-source-v1.json",
        "contracts/sidecar-v1.schema.json",
        "examples/metadata-source/fixture.json",
    ];

    [Fact]
    public void Vendored_contracts_match_the_pinned_upstream_files_unmodified()
    {
        var root = RepositoryRoot();
        var script = File.ReadAllText(Path.Combine(root, "scripts", "fetch-pacanido-refs.sh"));
        var commit = CommitPattern().Match(script).Groups[1].Value;
        Assert.Matches("^[0-9a-f]{40}$", commit);
        var pinned = FilePattern().Matches(script).ToDictionary(m => m.Groups[2].Value, m => m.Groups[1].Value, StringComparer.Ordinal);
        var directory = Path.Combine(root, "docs", "api", "vendor", $"pacanido-{commit}");

        foreach (var path in Vendored)
        {
            Assert.True(pinned.ContainsKey(path), $"{path} is not pinned by the fetch script.");
            Assert.Equal(pinned[path], Sha256(Path.Combine(directory, path)));
        }
        Assert.Equal(LicenseSha256, Sha256(Path.Combine(directory, "LICENSE")));

        // Nothing else lives in the vendored directory, and no other pinned revision is published beside it.
        var present = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(directory, f).Replace('\\', '/')).Order(StringComparer.Ordinal);
        Assert.Equal(Vendored.Append("LICENSE").Order(StringComparer.Ordinal), present);
        Assert.Equal([$"pacanido-{commit}"], Directory.EnumerateDirectories(Path.Combine(root, "docs", "api", "vendor")).Select(Path.GetFileName));
    }

    private static string Sha256(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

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

    [GeneratedRegex("^COMMIT=\"([0-9a-f]+)\"", RegexOptions.Multiline)]
    private static partial Regex CommitPattern();

    [GeneratedRegex("^  \"([0-9a-f]{64}) ([^\"]+)\"", RegexOptions.Multiline)]
    private static partial Regex FilePattern();
}
