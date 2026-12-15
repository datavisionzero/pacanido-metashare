using System.Text.RegularExpressions;

namespace Metashare.Server.Tests;

/// <summary>
/// The release and testing policy of the vision: every extended suite that <c>scripts/extended-tests.sh</c> offers runs in
/// the single nightly workflow, which starts only on its schedule or by a manual start, and no other workflow invokes an
/// extended suite (M6-06 inspects the same by review).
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
        foreach (var file in Directory.GetFiles(Path.Combine(Root, ".github", "workflows"), "*.yml"))
        {
            if (Path.GetFileName(file) == "nightly.yml")
            {
                continue;
            }
            var lines = File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith('#')).ToList();
            foreach (var marker in new[] { "extended-tests.sh", "tests/e2e", "tests/ops", "Metashare.Extended.Tests", "playwright" })
            {
                Assert.False(lines.Any(l => l.Contains(marker, StringComparison.OrdinalIgnoreCase)),
                    $"{Path.GetFileName(file)} invokes an extended suite ({marker}).");
            }
        }
    }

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
