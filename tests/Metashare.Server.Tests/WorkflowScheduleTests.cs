using System.Text.RegularExpressions;

namespace Metashare.Server.Tests;

/// <summary>
/// The release and testing policy of the vision: every extended suite that <c>scripts/extended-tests.sh</c> offers runs in
/// the single nightly workflow, which starts only on its schedule or by a manual start, and no other workflow invokes an
/// extended suite. Fast checks run on pushes, pull requests, merges, and release tags, and a release tag publishes only
/// after them (M6-06 records the review of the same workflows; decision record 0029).
/// </summary>
public sealed partial class WorkflowScheduleTests
{
    private static readonly string Root = RepositoryRoot();

    [Fact]
    public void The_nightly_matrix_runs_every_available_and_opt_in_suite_of_the_script()
    {
        var script = File.ReadAllText(Path.Combine(Root, "scripts", "extended-tests.sh"));
        var suites = SuiteList(script, "AVAILABLE_SUITES").Concat(SuiteList(script, "OPT_IN_SUITES")).Order(StringComparer.Ordinal).ToList();
        Assert.Contains("e2e", suites);
        Assert.Contains("client", suites);
        Assert.Contains("reference-provider", suites);

        var nightly = File.ReadAllText(Path.Combine(Root, ".github", "workflows", "nightly.yml"));
        var matrix = MatrixLine().Match(nightly);
        Assert.True(matrix.Success, "The nightly workflow has no suite matrix.");
        var scheduled = matrix.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Order(StringComparer.Ordinal).ToList();
        Assert.Equal(suites, scheduled);
        Assert.Contains("scripts/extended-tests.sh \"${{ matrix.suite }}\"", nightly, StringComparison.Ordinal);
    }

    [Fact]
    public void The_nightly_workflow_starts_only_on_its_schedule_or_by_hand()
    {
        var nightly = File.ReadAllText(Path.Combine(Root, ".github", "workflows", "nightly.yml"));
        Assert.Equal(["schedule", "workflow_dispatch"], Triggers(nightly));
    }

    [Fact]
    public void No_other_workflow_runs_an_extended_suite()
    {
        string[] markers =
        [
            "extended-tests.sh", "tests/e2e", "tests/ops", "tests/conformance", "Metashare.Extended.Tests", "playwright",
            "Suite=", "Case=", "build-pacanido-client", "fetch-pacanido-refs", "testcontainers", "metadata-source-contract",
        ];
        foreach (var file in WorkflowFiles())
        {
            if (Path.GetFileName(file) == "nightly.yml")
            {
                continue;
            }
            var lines = File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith('#')).ToList();
            foreach (var marker in markers)
            {
                Assert.False(lines.Any(l => l.Contains(marker, StringComparison.OrdinalIgnoreCase)),
                    $"{Path.GetFileName(file)} invokes an extended suite ({marker}).");
            }
            Assert.DoesNotContain("schedule", Triggers(File.ReadAllText(file)));
            Assert.DoesNotContain("workflow_dispatch", Triggers(File.ReadAllText(file)));
        }
    }

    [Fact]
    public void The_repository_has_exactly_the_three_reviewed_workflows()
    {
        // A new workflow must be reviewed against the release and testing policy and added here (M6-06).
        Assert.Equal(["ci.yml", "nightly.yml", "release.yml"], WorkflowFiles().Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Fast_checks_run_on_pushes_pull_requests_merges_and_release_tags()
    {
        var ci = Workflow("ci.yml");
        Assert.Equal(["push", "pull_request", "merge_group", "workflow_call"], Triggers(ci));
        // Every branch push, which includes merges into the default branch. Release tags call ci.yml from release.yml.
        Assert.Equal(["branches: [\"**\"]"], TriggerBody(ci, "push"));
        Assert.Contains("run: scripts/check.sh", ci, StringComparison.Ordinal);
        Assert.Equal(["contents: read"], Block(ci, "permissions:", 0));

        var release = Workflow("release.yml");
        var fastChecks = Job(release, "fast-checks");
        Assert.Contains("uses: ./.github/workflows/ci.yml", fastChecks);
        Assert.Contains("contents: read", fastChecks);
    }

    [Theory]
    [InlineData("v0.1.0", true)]
    [InlineData("v0.1.0-rc.1", true)]
    [InlineData("v10.20.30-rc.12", true)]
    [InlineData("v0.1.0-beta.1", false)]
    [InlineData("v0.1.0-rc", false)]
    [InlineData("v0.1", false)]
    [InlineData("0.1.0", false)]
    [InlineData("v0.1.0-rc.1-hotfix", false)]
    [InlineData("latest", false)]
    public void The_release_workflow_starts_only_on_stable_and_numbered_release_candidate_tags(string tag, bool starts)
    {
        var release = Workflow("release.yml");
        Assert.Equal(["push"], Triggers(release));
        var push = TriggerBody(release, "push");
        Assert.Equal("tags:", push[0]);
        Assert.DoesNotContain(push, l => l.StartsWith("branches", StringComparison.Ordinal));
        var patterns = push.Skip(1).Select(l => l.TrimStart('-', ' ').Trim('"')).ToList();
        Assert.Equal(["v[0-9]+.[0-9]+.[0-9]+", "v[0-9]+.[0-9]+.[0-9]+-rc.[0-9]+"], patterns);
        Assert.Equal(starts, patterns.Any(p => GitHubFilter(p).IsMatch(tag)));
    }

    [Fact]
    public void A_release_publishes_the_amd64_image_the_pinned_compose_file_and_the_github_release_after_the_fast_checks()
    {
        var release = Workflow("release.yml");
        Assert.Equal("{}", Line(release, "permissions:"));

        var plan = string.Join('\n', Job(release, "plan"));
        Assert.Contains("node scripts/ci/release-tags.mjs --tag \"$GITHUB_REF_NAME\"", plan, StringComparison.Ordinal);
        Assert.Contains("node scripts/ci/pin-compose.mjs --check", plan, StringComparison.Ordinal);
        Assert.Contains("fetch-depth: 0", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("write", plan, StringComparison.Ordinal);

        var publish = Job(release, "publish");
        var text = string.Join('\n', publish);
        Assert.Contains("needs: [plan, fast-checks]", publish);
        Assert.DoesNotContain(publish, l => l.Contains("if:", StringComparison.Ordinal) && !l.Contains("always()", StringComparison.Ordinal));
        Assert.Contains("contents: write # create the GitHub release and attach the Compose configuration", publish);
        Assert.Contains("packages: write # push the image to GHCR", publish);
        Assert.Contains("scripts/ci/package-deploy.sh \"$VERSION\" \"$IMAGE\" dist", text, StringComparison.Ordinal);
        Assert.Contains("docker buildx build --platform linux/amd64 --target release", text, StringComparison.Ordinal);
        Assert.DoesNotContain("arm64", text, StringComparison.Ordinal);
        Assert.Contains("docker push \"$ref\"", text, StringComparison.Ordinal);
        Assert.Contains("--password-stdin", text, StringComparison.Ordinal);
        Assert.Contains("gh release create \"$GITHUB_REF_NAME\"", text, StringComparison.Ordinal);
        Assert.Contains("--generate-notes", text, StringComparison.Ordinal);
        Assert.Contains("dist/compose.yaml", text, StringComparison.Ordinal);
        Assert.Matches(@"if \[\[ ""\$PRERELEASE"" == ""true"" \]\]; then\s+flags\+=\(--prerelease --latest=false\)", text);
        Assert.Contains("PRERELEASE: ${{ needs.plan.outputs.prerelease }}", publish);
        // Secrets reach commands through the environment only, never through ${{ }} inside a script.
        Assert.DoesNotContain(publish, l => l.Contains("run:", StringComparison.Ordinal) && l.Contains("${{", StringComparison.Ordinal));
        Assert.DoesNotContain("secrets.", release, StringComparison.Ordinal);

        // Only the publish job may write, and nothing in this workflow uses a third-party action.
        Assert.Equal(2, CountOf(release, ": write"));
        Assert.All(UsesLines(release), l => Assert.Matches(@"uses: (actions/(checkout|setup-node)@v\d+|\./\.github/workflows/ci\.yml)$", l));
    }

    [Fact]
    public void Only_scheduled_nightly_runs_may_change_the_failure_issue()
    {
        var nightly = Workflow("nightly.yml");
        Assert.Equal(["contents: read"], Block(nightly, "permissions:", 0));
        var job = Job(nightly, "failure-issue");
        Assert.Contains("needs: extended", job);
        Assert.Contains("if: always() && github.event_name == 'schedule'", job);
        Assert.Contains("issues: write # open, comment on, and close the tracking issue", job);
        Assert.Contains("--event \"$GITHUB_EVENT_NAME\" --attempt \"$GITHUB_RUN_ATTEMPT\"", string.Join('\n', job), StringComparison.Ordinal);
        Assert.Equal(1, CountOf(nightly, "issues: write"));
        // The extended suites themselves get no write permission.
        Assert.DoesNotContain(Job(nightly, "extended"), l => l.Contains(": write", StringComparison.Ordinal));
        Assert.DoesNotContain(job, l => l.Contains("extended-tests.sh", StringComparison.Ordinal));
    }

    private static string[] WorkflowFiles()
    {
        var directory = Path.Combine(Root, ".github", "workflows");
        return [.. Directory.GetFiles(directory, "*.yml").Concat(Directory.GetFiles(directory, "*.yaml"))];
    }

    private static string Workflow(string name) => File.ReadAllText(Path.Combine(Root, ".github", "workflows", name));

    /// <summary>The trimmed, non-comment lines indented below a <c>key:</c> line at <paramref name="indent"/>.</summary>
    private static List<string> Block(string workflow, string key, int indent)
    {
        var lines = workflow.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var prefix = new string(' ', indent);
        var start = Array.FindIndex(lines, l => l == prefix + key || l.StartsWith(prefix + key + " #", StringComparison.Ordinal));
        Assert.True(start >= 0, $"'{key}' at indentation {indent} is missing.");
        var block = new List<string>();
        for (var i = start + 1; i < lines.Length; i++)
        {
            if (lines[i].Trim().Length == 0 || lines[i].TrimStart().StartsWith('#'))
            {
                continue;
            }
            if (lines[i].Length - lines[i].TrimStart().Length <= indent)
            {
                break;
            }
            block.Add(lines[i].Trim());
        }
        return block;
    }

    private static List<string> Job(string workflow, string id) => Block(workflow, id + ":", 2);

    private static List<string> TriggerBody(string workflow, string trigger) => Block(workflow, trigger + ":", 2);

    /// <summary>The value of a top-level <c>key: value</c> line.</summary>
    private static string Line(string workflow, string key) =>
        workflow.Split('\n').Single(l => l.StartsWith(key + " ", StringComparison.Ordinal))[(key.Length + 1)..].Trim();

    private static int CountOf(string workflow, string text) =>
        workflow.Split('\n').Count(l => !l.TrimStart().StartsWith('#') && l.Contains(text, StringComparison.Ordinal));

    private static IEnumerable<string> UsesLines(string workflow) =>
        workflow.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("uses:", StringComparison.Ordinal) || l.StartsWith("- uses:", StringComparison.Ordinal))
            .Select(l => l.TrimStart('-', ' '));

    /// <summary>A GitHub Actions tag filter as a regular expression: <c>[...]</c>, <c>+</c>, and literal characters.</summary>
    private static Regex GitHubFilter(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace(@"\[", "[", StringComparison.Ordinal).Replace(@"\+", "+", StringComparison.Ordinal) + "$",
            RegexOptions.CultureInvariant);

    /// <summary>The top-level keys under <c>on:</c>.</summary>
    private static List<string> Triggers(string workflow)
    {
        var lines = workflow.Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimEnd() == "on:");
        Assert.True(start >= 0, "The workflow has no 'on:' block.");
        var triggers = new List<string>();
        for (var i = start + 1; i < lines.Length && (lines[i].StartsWith(' ') || lines[i].Trim().Length == 0); i++)
        {
            var match = TriggerLine().Match(lines[i]);
            if (match.Success)
            {
                triggers.Add(match.Groups[1].Value);
            }
        }
        return triggers;
    }

    private static IEnumerable<string> SuiteList(string script, string name)
    {
        var match = new Regex("^" + name + @"=\(([^)]*)\)", RegexOptions.Multiline | RegexOptions.CultureInvariant).Match(script);
        Assert.True(match.Success, $"{name} is missing from scripts/extended-tests.sh.");
        return match.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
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

    [GeneratedRegex(@"^\s+suite:\s*\[([^\]]*)\]", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex MatrixLine();

    [GeneratedRegex(@"^  ([a-z_]+):", RegexOptions.CultureInvariant)]
    private static partial Regex TriggerLine();
}
