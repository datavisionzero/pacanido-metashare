using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Metashare.Server.Tests;

/// <summary>
/// No credential appears in the repository's documentation, examples, deployment files, scripts, or code (M6-03). The
/// scan covers every file Git tracks or would add, and looks for strings shaped like the share's own credentials (API
/// keys, grouped recovery and backup codes) and like common third-party secrets. Documented placeholders are listed
/// explicitly. When the Bunny Storage test credentials exist on this machine, none of their secret values may appear
/// either; the test never prints them.
/// </summary>
public sealed partial class CredentialScanTests
{
    private static readonly string Root = RepositoryRoot();

    // Placeholders that the documentation and tests use on purpose. Each one is visibly not a real credential.
    private static readonly HashSet<string> Placeholders = new(StringComparer.Ordinal)
    {
        "ABCDE-FGHJK-LMNPQ-RSTUV", // the example in Secrets.cs
        "ABCD-EFGH-JKMN-PQRS", // the example backup code in AccountSecurityRules.cs and the web unit tests
        "AKIAIOSFODNN7EXAMPLE", // the access key AWS documents as an example, in the signing tests
        "ghp_ExampleTokenValue0123456789abcdefABCD", // the redaction test of the nightly issue script
    };

    [Fact]
    public void No_file_of_the_repository_holds_a_credential_shaped_string()
    {
        var findings = new List<string>();
        var files = RepositoryFiles();
        Assert.True(files.Count > 500, $"The scan found only {files.Count} files; the file list is wrong.");
        foreach (var relative in files)
        {
            var text = ReadText(relative);
            if (text is null)
            {
                continue;
            }
            foreach (var (name, pattern) in Patterns)
            {
                foreach (Match match in pattern.Matches(text))
                {
                    if (!Placeholders.Contains(match.Value))
                    {
                        // The file and the kind are enough to find it; the value itself stays out of the test output.
                        findings.Add($"{relative}:{LineOf(text, match.Index)} {name}");
                    }
                }
            }
        }
        Assert.True(findings.Count == 0, "Credential-shaped strings:\n" + string.Join('\n', findings));
    }

    [Fact]
    public void The_example_environment_file_sets_no_secret_value()
    {
        // Secrets reach the containers as files; example.env may name the secrets directory but holds no secret itself.
        foreach (var line in File.ReadAllLines(Path.Combine(Root, "deploy", "example.env")))
        {
            var setting = SecretSetting().Match(line);
            Assert.False(setting.Success && setting.Groups["value"].Value.Length > 0 && setting.Groups["name"].Value != "METASHARE_SECRETS_DIR",
                $"deploy/example.env sets {setting.Groups["name"].Value}.");
        }
    }

    [Fact]
    public void No_tracked_file_contains_the_local_reference_provider_credentials()
    {
        var path = new[]
        {
            Path.Combine(Root, ".secrets", "bunny-test.env"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "pacanido-metashare", "bunny-test.env"),
        }.FirstOrDefault(File.Exists);
        if (path is null)
        {
            return; // Nothing to compare on this machine; the shape scan above still runs.
        }
        var values = File.ReadAllLines(path)
            .Select(line => EnvLine().Match(line))
            .Where(m => m.Success && m.Groups["name"].Value is "METASHARE_TEST_S3_ACCESS_KEY" or "METASHARE_TEST_S3_SECRET_KEY")
            .Select(m => m.Groups["value"].Value.Trim().Trim('"', '\''))
            .Where(v => v.Length >= 8)
            .ToList();
        var leaks = RepositoryFiles()
            .Where(relative => ReadText(relative) is { } text && values.Any(v => text.Contains(v, StringComparison.Ordinal)))
            .ToList();
        Assert.True(leaks.Count == 0, "Files that contain a reference provider credential: " + string.Join(", ", leaks));
    }

    private static readonly (string Name, Regex Pattern)[] Patterns =
    [
        ("Metashare API key", MetashareKey()),
        ("grouped one-time code", GroupedCode()),
        ("private key block", PrivateKey()),
        ("AWS access key", AwsKey()),
        ("GitHub token", GitHubToken()),
        ("Slack token", SlackToken()),
        ("bearer token", BearerToken()),
    ];

    // The issued format: mshr_, 16 lowercase alphanumerics, _, 43 URL-safe characters.
    [GeneratedRegex(@"mshr_[a-z0-9]{16}_[A-Za-z0-9_-]{43}")]
    private static partial Regex MetashareKey();

    // Recovery, backup, and assisted codes: groups from the unambiguous base-32 alphabet.
    [GeneratedRegex(@"\b[A-HJ-NP-Z2-9]{4,5}(?:-[A-HJ-NP-Z2-9]{4,5}){3,}\b")]
    private static partial Regex GroupedCode();

    [GeneratedRegex(@"-----BEGIN (?:[A-Z]+ )*PRIVATE KEY-----")]
    private static partial Regex PrivateKey();

    [GeneratedRegex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")]
    private static partial Regex AwsKey();

    [GeneratedRegex(@"\bgh[pousr]_[A-Za-z0-9]{30,}\b|\bgithub_pat_[A-Za-z0-9_]{40,}")]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"\bxox[abprs]-[A-Za-z0-9-]{10,}")]
    private static partial Regex SlackToken();

    // A literal bearer credential, not a variable or placeholder: at least 24 token characters after "Bearer ".
    [GeneratedRegex(@"Bearer (?!mshr_EXAMPLE)[A-Za-z0-9_\-\.=]{24,}")]
    private static partial Regex BearerToken();

    [GeneratedRegex(@"^(?<name>[A-Z_]*(?:PASSWORD|SECRET|TOKEN|ACCESS_KEY|SECRET_KEY|SETUP_CODE)[A-Z_]*)=(?<value>.*)$")]
    private static partial Regex SecretSetting();

    [GeneratedRegex(@"^\s*(?:export\s+)?(?<name>[A-Z0-9_]+)=(?<value>.*)$")]
    private static partial Regex EnvLine();

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".ico", ".avif", ".woff", ".woff2", ".ttf", ".otf", ".zip", ".pdf",
    };

    private static string? ReadText(string relative)
    {
        var full = Path.Combine(Root, relative);
        if (!File.Exists(full) || BinaryExtensions.Contains(Path.GetExtension(relative))
            || relative.EndsWith("package-lock.json", StringComparison.Ordinal))
        {
            return null; // Lock files hold integrity hashes, not credentials.
        }
        var text = File.ReadAllText(full);
        return text.Contains('\0') ? null : text;
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    private static List<string>? _files;

    /// <summary>Files Git tracks plus untracked files it would add; ignored output such as .secrets/ stays out.</summary>
    private static List<string> RepositoryFiles()
    {
        if (_files is not null)
        {
            return _files;
        }
        var start = new ProcessStartInfo("git", ["-C", Root, "ls-files", "-z", "--cached", "--others", "--exclude-standard"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var git = Process.Start(start) ?? throw new InvalidOperationException("git did not start.");
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, "git ls-files failed: " + git.StandardError.ReadToEnd());
        return _files = output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();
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
}
