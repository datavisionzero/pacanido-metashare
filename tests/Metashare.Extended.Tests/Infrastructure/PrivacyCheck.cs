using System.Text;
using System.Text.RegularExpressions;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Asserts that private values (unknown lookup hashes, credentials, file paths) appear on none of the observed surfaces,
/// and explains a failure without repeating the value. A failure names the kind of value, the surface, and for the
/// server log the level, category, event, and message template of each matching entry, with an excerpt in which every
/// registered value and anything that looks like a hash, token, or home directory path is replaced by a placeholder.
/// </summary>
/// <remarks>
/// Values shorter than <see cref="MinimumLength"/> are refused when they are registered: a short value can occur by chance
/// in unrelated text, and an empty one occurs everywhere, so it would raise a false alarm. Register whole values (a parsed
/// key secret, not a fragment split at a character the value itself may contain).
/// </remarks>
public sealed partial class PrivacyCheck
{
    public const int MinimumLength = 12;
    private const int MaxReportedFindings = 12;
    private const int ExcerptRadius = 160;

    private readonly List<PrivateValue> _values = [];
    private readonly List<(string Name, string Text, LogCapture? Log)> _surfaces = [];

    /// <summary>Registers a value that must not appear. <paramref name="kind"/> names it in failure messages.</summary>
    public PrivacyCheck Value(string kind, string value, string headline = "A credential or private path", bool ignoreCase = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        if (value.Length < MinimumLength)
        {
            // The value itself is never part of the message.
            throw new ArgumentException(
                $"The private value \"{kind}\" has {value.Length} characters; at least {MinimumLength} are needed so that a match cannot be a coincidence.",
                nameof(value));
        }
        _values.Add(new PrivateValue(kind, value, headline, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        return this;
    }

    /// <summary>Registers unknown lookup hashes, matched without regard to case.</summary>
    public PrivacyCheck UnknownHashes(IEnumerable<string> hashes)
    {
        var number = 0;
        foreach (var hash in hashes)
        {
            Value($"unknown hash #{++number}", hash, "An unknown lookup hash", ignoreCase: true);
        }
        return this;
    }

    public PrivacyCheck Surface(string name, string text)
    {
        _surfaces.Add((name, text, null));
        return this;
    }

    /// <summary>The captured server log. A match is reported per entry.</summary>
    public PrivacyCheck Log(string name, LogCapture logs)
    {
        _surfaces.Add((name, logs.Text, logs));
        return this;
    }

    public PrivacyCheck Surfaces(IEnumerable<KeyValuePair<string, string>> surfaces)
    {
        foreach (var (name, text) in surfaces)
        {
            Surface(name, text);
        }
        return this;
    }

    /// <summary>Fails with a diagnosable, redacted message when any registered value appears on any surface.</summary>
    public void AssertAbsent()
    {
        var findings = new List<string>();
        string? headline = null;
        foreach (var (surface, text, log) in _surfaces)
        {
            foreach (var value in _values)
            {
                if (!text.Contains(value.Value, value.Comparison))
                {
                    continue;
                }
                headline ??= $"{value.Headline} appeared in the {surface}.";
                if (log is null)
                {
                    findings.Add($"The {value.Kind} appeared in the {surface}, near: {Excerpt(text, value)}");
                    continue;
                }
                var entries = log.Entries.Where(e => e.Text.Contains(value.Value, value.Comparison)).ToList();
                if (entries.Count == 0)
                {
                    // Only the joined text matched, across two entries; report the joined text.
                    findings.Add($"The {value.Kind} appeared in the {surface} across entries, near: {Excerpt(text, value)}");
                }
                foreach (var entry in entries)
                {
                    findings.Add(
                        $"The {value.Kind} appeared in the {surface}: {entry.Level} entry of {entry.Category}, event " +
                        $"{entry.EventId.Id}{(entry.EventId.Name is { } name ? $" ({name})" : "")}, template " +
                        $"\"{(entry.Template is null ? "(none)" : Redact(entry.Template))}\", near: {Excerpt(entry.Text, value)}");
                }
            }
        }
        if (headline is null)
        {
            return;
        }
        // Identical findings, such as one log statement on every request, are reported once with their count.
        var distinct = findings.GroupBy(f => f, StringComparer.Ordinal).ToList();
        var message = new StringBuilder(headline);
        foreach (var group in distinct.Take(MaxReportedFindings))
        {
            message.AppendLine().Append("- ").Append(group.Count() > 1 ? $"({group.Count()} times) " : "").Append(group.Key);
        }
        if (distinct.Count > MaxReportedFindings)
        {
            message.AppendLine().Append($"- and {distinct.Count - MaxReportedFindings} more distinct findings.");
        }
        Assert.Fail(message.ToString());
    }

    /// <summary>
    /// The text with every registered value replaced by <c>[kind]</c>, and every remaining hex run, long token, and
    /// home directory path replaced too, so that a partial or unregistered value cannot reach the test output.
    /// </summary>
    public string Redact(string text)
    {
        foreach (var value in _values.OrderByDescending(v => v.Value.Length))
        {
            text = text.Replace(value.Value, $"[{value.Kind}]", value.Comparison);
        }
        text = HomePath().Replace(text, "[path]");
        text = HexRun().Replace(text, "[hex]");
        return TokenRun().Replace(text, m => m.Value.Any(char.IsDigit) ? "[token]" : m.Value);
    }

    private string Excerpt(string text, PrivateValue value)
    {
        var redacted = Redact(text);
        var placeholder = $"[{value.Kind}]";
        var at = redacted.IndexOf(placeholder, StringComparison.Ordinal);
        if (at < 0)
        {
            return "(inside another redacted value, see the other findings)";
        }
        var start = Math.Max(0, at - ExcerptRadius);
        var end = Math.Min(redacted.Length, at + placeholder.Length + ExcerptRadius);
        var excerpt = redacted[start..end].Replace("\r", "", StringComparison.Ordinal).Replace("\n", " ⏎ ", StringComparison.Ordinal);
        return $"\"{(start > 0 ? "…" : "")}{excerpt}{(end < redacted.Length ? "…" : "")}\"";
    }

    [GeneratedRegex(@"(?:/home|/Users|/root|[A-Za-z]:\\Users)[/\\][^\s""'<>|,;]*")]
    private static partial Regex HomePath();

    [GeneratedRegex("[0-9A-Fa-f]{16,}")]
    private static partial Regex HexRun();

    [GeneratedRegex("[A-Za-z0-9_-]{24,}")]
    private static partial Regex TokenRun();

    private sealed record PrivateValue(string Kind, string Value, string Headline, StringComparison Comparison);
}
