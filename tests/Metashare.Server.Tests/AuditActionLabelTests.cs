using System.Text.RegularExpressions;
using Metashare.Server.Features.Audit;

namespace Metashare.Server.Tests;

/// <summary>
/// M5-10: the audit log shows readable event names. Every action the server can record has a label in the web app,
/// and the server cannot record an action outside its registry, so a new action without a label fails here.
/// </summary>
public sealed partial class AuditActionLabelTests
{
    [Fact]
    public void Every_registered_audit_action_has_a_label_in_the_web_app()
    {
        var labels = Labels();
        var missing = AuditActions.All.Where(a => !labels.Contains(a)).Order(StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, "Add a label to ACTION_LABELS in web/src/screens/admin/audit/auditFormat.ts for: " + string.Join(", ", missing));
        var unknown = labels.Where(l => !AuditActions.All.Contains(l)).Order(StringComparer.Ordinal).ToList();
        Assert.True(unknown.Count == 0, "Labels without a server action: " + string.Join(", ", unknown));
    }

    [Fact]
    public void The_audit_log_refuses_an_action_outside_the_registry()
    {
        Assert.Contains(AuditActions.SignInFailed, AuditActions.All);
        Assert.Contains(AuditActions.AdministratorRecovered, AuditActions.All);
        Assert.Contains(AuditActions.SettingChanged, AuditActions.All);
        Assert.All(AuditActions.All, a => Assert.Matches("^[a-z][a-z0-9_.]{0,99}$", a));
        var log = new AuditLog(null!, TimeProvider.System);
        var refused = Assert.Throws<InvalidOperationException>(() => log.Administration("made.up_action", AuditActor.System, null, null));
        Assert.Contains("made.up_action", refused.Message, StringComparison.Ordinal);
    }

    private static HashSet<string> Labels()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "web", "src", "screens", "admin", "audit", "auditFormat.ts"));
        var start = text.IndexOf("const ACTION_LABELS", StringComparison.Ordinal);
        Assert.True(start >= 0, "ACTION_LABELS was not found.");
        var end = text.IndexOf("};", start, StringComparison.Ordinal);
        return LabelKey().Matches(text[start..end]).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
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

    [GeneratedRegex(@"^\s*'([a-z0-9_.]+)':", RegexOptions.Multiline)]
    private static partial Regex LabelKey();
}
