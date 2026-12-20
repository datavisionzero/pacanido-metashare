using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Metashare.Server.Features.Backup;

/// <summary>
/// The backup file (decision record 0018): one ZIP archive with <c>header.json</c> first, one entry per table in
/// PostgreSQL's <c>COPY</c> text format under <c>tables/</c>, and <c>manifest.json</c> last. The manifest names the
/// Metashare version, the applied migrations with their checksums, the row count and SHA-256 of every table, and the
/// sequence positions. The archive comment at the very end of the file is the <see cref="BackupSeal"/>, a SHA-256 over
/// every byte before it. The file holds the Data Protection key ring, password hashes, encrypted 2FA secrets, and email
/// addresses, so the operator must treat it as a secret.
/// </summary>
public static partial class BackupFormat
{
    public const string FormatName = "metashare-backup";

    /// <summary>The newest format this build writes and reads. A later format is rejected as incompatible.</summary>
    public const int CurrentFormatVersion = 1;

    public const string HeaderPath = "header.json";
    public const string ManifestPath = "manifest.json";
    public const string TablePrefix = "tables/";
    public const string TableSuffix = ".copy";

    /// <summary>The default directory of <c>backup create</c>, mounted from the host by the Compose files.</summary>
    public const string DefaultDirectory = "/data/backups";

    /// <summary>
    /// Session settings for both <c>COPY TO</c> and <c>COPY FROM</c>, so the text format does not depend on the server's
    /// configuration. Every value of the text format is then unambiguous across PostgreSQL major versions.
    /// </summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string>> CopySettings =
    [
        new("client_encoding", "UTF8"),
        new("DateStyle", "ISO, YMD"),
        new("IntervalStyle", "postgres"),
        new("TimeZone", "UTC"),
        new("extra_float_digits", "3"),
        new("bytea_output", "hex"),
        new("standard_conforming_strings", "on"),
    ];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierPattern();

    /// <summary>Whether a table, column, or sequence name may appear in the generated SQL. Names are quoted as well.</summary>
    public static bool IsSafeIdentifier(string? name) => name is not null && IdentifierPattern().IsMatch(name);

    public static string Quote(string identifier) =>
        IsSafeIdentifier(identifier) ? $"\"{identifier}\"" : throw new ArgumentException("Unsafe SQL identifier.", nameof(identifier));

    public static string TablePath(string table) => TablePrefix + table + TableSuffix;

    /// <summary>The file name <c>backup create</c> chooses in its output directory.</summary>
    public static string FileName(DateTimeOffset createdAt) =>
        "metashare-backup-" + createdAt.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + ".zip";

    public static string Sha256Hex(byte[] hash) => Convert.ToHexStringLower(hash);

    /// <summary>UTF-8 without a byte order mark; invalid bytes fail instead of being replaced.</summary>
    public static readonly System.Text.UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static IncrementalHash NewHash() => IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
}

/// <summary>
/// Which tables a backup contains. Every table of the schema must appear in exactly one list: <see cref="Included"/>
/// or <see cref="Excluded"/> with a reason. <c>backup create</c> refuses to run when a table is in neither, and an
/// extended test fails as soon as a migration adds such a table, so no new data is silently left out.
/// </summary>
public static class BackupTables
{
    public static readonly IReadOnlySet<string> Included = new SortedSet<string>(StringComparer.Ordinal)
    {
        "account_codes",
        "admin_conversations",
        "admin_messages",
        "announcements",
        "api_keys",
        "api_request_allowance",
        "api_usage_daily",
        "api_usage_totals_daily",
        "audit_log",
        "community_document_revisions",
        "community_documents",
        "community_statistics_daily",
        "content_decisions",
        "content_reports",
        "content_restrictions",
        "data_protection_keys",
        "document_acknowledgments",
        "draft_records",
        "drafts",
        "email_verifications",
        "hash_associations",
        "hash_blocks",
        "hash_confirmations",
        "hash_reports",
        "image_files",
        "image_references",
        "image_uses",
        "invitations",
        "list_preferences",
        "members",
        "notification_digests",
        "notification_preferences",
        "notifications",
        "onboarding_progress",
        "profile_drafts",
        "profile_revisions",
        "profiles",
        "record_archivals",
        "record_external_ids",
        "record_links",
        "record_locks",
        "record_merges",
        "record_names",
        "record_revisions",
        "records",
        "request_claims",
        "review_queue_preferences",
        "saved_searches",
        "scheduled_actions",
        "setup_state",
        "share_logo",
        "share_settings",
        "submission_comments",
        "submission_names",
        "submission_revisions",
        "submissions",
        "video_versions",
    };

    public static readonly IReadOnlyDictionary<string, string> Excluded = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["api_operation_receipts"] = "Contribution API retry receipts that expire after 24 hours and hold only identifiers; a restored share starts without them, so a retry after the restore checks the current state.",
        ["hash_index_items"] = "The hash index journal, derived from the catalog. A restore rebuilds it under a new generation, so every cursor and checkpoint issued before expires.",
        ["hash_index_pending"] = "The videos an open transaction touched. A row never outlives its transaction.",
        ["hash_index_state"] = "The generation and sequence of the hash index journal. A restored share starts a new generation.",
        ["submission_events"] = "The journal behind Contribution API status checkpoints. A restore invalidates every checkpoint, so clients list their submissions again and need no restored journal.",
        ["schema_migrations"] = "The manifest lists the applied migrations with their checksums; a restore rebuilds the table by applying them.",
        ["sessions"] = "Every restored session must end, so no session verifier leaves the server.",
        ["review_presence"] = "Short-lived markers of who is viewing a review, which count as gone after a few minutes.",
        ["object_storage_state"] = "A digest derived from the object storage connection, including its keys. A restored share verifies its own connection again.",
        ["image_storage_orphans"] = "Transient sweep state about objects in the bucket; the sweep after a restore finds unknown objects again and waits the full delay.",
    };
}

/// <summary>The first entry, readable without the rest of the file.</summary>
public sealed record BackupHeader(string Format, int FormatVersion, string MetashareVersion, DateTimeOffset CreatedAt, string? SchemaVersion);

/// <summary>The last entry: everything a verification or restore needs to know about the file.</summary>
public sealed record BackupManifest(
    string Format,
    int FormatVersion,
    string MetashareVersion,
    DateTimeOffset CreatedAt,
    string PostgresVersion,
    BackupSchema Schema,
    IReadOnlyList<BackupTablePart> Tables,
    IReadOnlyList<BackupSequenceState> Sequences,
    IReadOnlyList<BackupExclusion> ExcludedTables,
    IReadOnlyDictionary<string, string> CopySettings)
{
    public long TotalRows => Tables.Sum(t => t.Rows);
}

/// <summary>The applied migrations at backup time, in name order. <paramref name="Version"/> is the newest one.</summary>
public sealed record BackupSchema(string? Version, IReadOnlyList<BackupMigration> Migrations);

public sealed record BackupMigration(string Name, string Checksum, DateTimeOffset AppliedAt);

/// <summary>One table: its entry, the copied columns in order, and the row count, size, and SHA-256 of the entry's content.</summary>
public sealed record BackupTablePart(string Table, string Path, IReadOnlyList<string> Columns, long Rows, long Bytes, string Sha256);

/// <summary>A sequence position. Identity sequences name their table and column, so a restore finds them by owner.</summary>
public sealed record BackupSequenceState(string Name, string? Table, string? Column, long LastValue, bool IsCalled);

/// <summary>
/// A table left out on purpose, with the number of rows it had in the snapshot, so a restore can report for example
/// how many sessions of the backed-up share ended.
/// </summary>
public sealed record BackupExclusion(string Table, string Reason, long Rows);

/// <summary>Why a backup cannot be used. The CLI maps the kind to an exit code.</summary>
public enum BackupProblem
{
    /// <summary>The file is unreadable, truncated, altered, or inconsistent.</summary>
    Damaged,

    /// <summary>The file is intact but comes from a newer version or an unknown format or build.</summary>
    Incompatible,

    /// <summary>The target share is not empty and replacing it was not confirmed.</summary>
    ConfirmationRequired,

    /// <summary>The server or another backup, restore, or startup is using the database.</summary>
    InUse,

    /// <summary>The database cannot be backed up as it is, for example because a table is not classified.</summary>
    Unsupported,

    /// <summary>The database cannot be reached.</summary>
    Unavailable,
}

public sealed class BackupException(BackupProblem problem, string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public BackupException()
        : this(BackupProblem.Damaged, "backup_damaged", "The backup file is damaged.")
    {
    }

    public BackupException(string message)
        : this(BackupProblem.Damaged, "backup_damaged", message)
    {
    }

    public BackupException(string message, Exception innerException)
        : this(BackupProblem.Damaged, "backup_damaged", message, innerException)
    {
    }

    public BackupProblem Problem { get; } = problem;

    public string Code { get; } = code;

    public static BackupException Damaged(string message, Exception? inner = null) => new(BackupProblem.Damaged, "backup_damaged", message, inner);

    public static BackupException Incompatible(string code, string message) => new(BackupProblem.Incompatible, code, message);
}

/// <summary>
/// Semantic version precedence (SemVer 2.0.0, build metadata ignored), used to reject a backup from a newer version.
/// </summary>
public static class SemanticVersion
{
    /// <summary>Compares two versions. Returns null when either is not a semantic version.</summary>
    public static int? Compare(string left, string right)
    {
        if (Parse(left) is not { } a || Parse(right) is not { } b)
        {
            return null;
        }
        for (var i = 0; i < 3; i++)
        {
            var c = a.Core[i].CompareTo(b.Core[i]);
            if (c != 0)
            {
                return c;
            }
        }
        // A release has higher precedence than any of its pre-releases.
        if (a.Pre.Length == 0 || b.Pre.Length == 0)
        {
            return (a.Pre.Length == 0 ? 1 : 0) - (b.Pre.Length == 0 ? 1 : 0);
        }
        for (var i = 0; i < Math.Min(a.Pre.Length, b.Pre.Length); i++)
        {
            var x = a.Pre[i];
            var y = b.Pre[i];
            var xNumeric = ulong.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var xn);
            var yNumeric = ulong.TryParse(y, NumberStyles.None, CultureInfo.InvariantCulture, out var yn);
            var c = (xNumeric, yNumeric) switch
            {
                (true, true) => xn.CompareTo(yn),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(x, y),
            };
            if (c != 0)
            {
                return Math.Sign(c);
            }
        }
        return a.Pre.Length.CompareTo(b.Pre.Length);
    }

    private static (ulong[] Core, string[] Pre)? Parse(string version)
    {
        var text = version.Split('+', 2)[0];
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var core = (dash >= 0 ? text[..dash] : text).Split('.');
        var pre = dash >= 0 ? text[(dash + 1)..].Split('.') : [];
        if (core.Length != 3 || pre.Any(p => p.Length == 0))
        {
            return null;
        }
        var numbers = new ulong[3];
        for (var i = 0; i < 3; i++)
        {
            if (!ulong.TryParse(core[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }
        return (numbers, pre);
    }
}
