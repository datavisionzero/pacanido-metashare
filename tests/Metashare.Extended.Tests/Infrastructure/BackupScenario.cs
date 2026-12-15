using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Server.Cli;
using Metashare.Server.Features.Backup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>The result of an operator command run without a server, with any binary data written to standard output.</summary>
public sealed record OperatorRun(int ExitCode, string Out, string Error, byte[] Data)
{
    public JsonObject Json => JsonNode.Parse(Out)!.AsObject();

    public string? ErrorCode => JsonNode.Parse(Out)?["error"]?["code"]?.GetValue<string>();
}

/// <summary>
/// Runs a CLI command against a database while no server runs on it, like <c>docker compose run --rm app ...</c> after
/// <c>docker compose stop app</c>. Use it for restores into a fresh or stopped environment.
/// </summary>
public static class OperatorCli
{
    public static async Task<OperatorRun> RunAsync(TestDatabase database, string[] args, TimeProvider? clock = null, string standardInput = "")
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var data = new MemoryStream();
        var environment = new CliEnvironment
        {
            Out = output,
            Error = error,
            In = new StringReader(standardInput),
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(TestShare.ConfigurationFor(database)).Build(),
            ConfigureServices = clock is null ? null : services => services.Replace(ServiceDescriptor.Singleton(clock)),
            StandardOutput = () => new NonClosingStream(data),
        };
        var code = await CliApp.RunAsync(args, environment);
        return new OperatorRun(code, output.ToString(), error.ToString(), data.ToArray());
    }

    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}

/// <summary>A temporary directory for backup files of one test, deleted with everything in it at the end.</summary>
public sealed class BackupDirectory : IDisposable
{
    public BackupDirectory()
    {
        Path = Directory.CreateTempSubdirectory("metashare-backup-test-").FullName;
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

/// <summary>
/// Backup and restore steps for scenario tests, and a table-by-table comparison of two databases. Later milestones reuse
/// these helpers as the schema grows: the comparison covers every table the backup includes, so a new table is compared
/// as soon as it is classified in <see cref="BackupTables"/>.
/// </summary>
public static class BackupScenario
{
    /// <summary>Runs <c>backup create</c> with the share's own CLI while the share keeps running.</summary>
    public static async Task<(string Path, JsonObject Result)> CreateBackupAsync(this TestShare share, BackupDirectory directory)
    {
        var run = await share.RunCliAsync(["backup", "create", "--output-dir", directory.Path, "--json"]);
        Assert.True(run.ExitCode == 0, $"backup create exited {run.ExitCode}: {run.Out} {run.Error}");
        var result = JsonNode.Parse(run.Out)!.AsObject();
        return (result["file"]!.GetValue<string>(), result);
    }

    /// <summary>Restores a backup into a database without a server and asserts success.</summary>
    public static async Task<JsonObject> RestoreAsync(TestDatabase target, string path, TimeProvider? clock = null, params string[] options)
    {
        var run = await OperatorCli.RunAsync(target, ["backup", "restore", path, "--json", .. options], clock);
        Assert.True(run.ExitCode == 0, $"backup restore exited {run.ExitCode}: {run.Out} {run.Error}");
        return run.Json;
    }

    /// <summary>
    /// Columns that a restore changes on purpose, left out of the comparison: the review state on the setup row, the
    /// revocation of keys, the restore's own audit entry, and the image check it schedules.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Projections = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["setup_state"] = "SELECT row(id, code_hash, code_protected, code_source, completed_at, completed_by)::text AS x FROM setup_state",
        ["api_keys"] = "SELECT row(id, member_id, name, secret_hash, permissions, created_at, expires_at, last_used_at)::text AS x FROM api_keys",
        ["audit_log"] = "SELECT t::text AS x FROM audit_log t WHERE action NOT IN ('share.restored', 'share.reopened_after_restore')",
        ["scheduled_actions"] = "SELECT t::text AS x FROM scheduled_actions t WHERE kind <> 'image_restore_check'",
    };

    /// <summary>The row count and an order-independent digest of every included table, plus the applied migrations.</summary>
    public static async Task<SortedDictionary<string, string>> DigestAsync(TestDatabase database)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using (var settings = new NpgsqlCommand("SET TimeZone = 'UTC'; SET extra_float_digits = 3", connection))
        {
            await settings.ExecuteNonQueryAsync();
        }
        var tables = await SchemaCatalog.ListTablesAsync(connection, null, CancellationToken.None);
        var digests = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var table in tables.Where(BackupTables.Included.Contains).Append("schema_migrations"))
        {
            var source = Projections.TryGetValue(table, out var projection) ? projection : $"SELECT t::text AS x FROM public.\"{table}\" t";
            await using var command = new NpgsqlCommand(
                $"SELECT count(*) || ':' || coalesce(md5(string_agg(x, E'\\n' ORDER BY x)), '-') FROM ({source}) s", connection);
            digests[table] = (string)(await command.ExecuteScalarAsync())!;
        }
        return digests;
    }

    /// <summary>Row counts of every included table, to compare with a manifest.</summary>
    public static async Task<Dictionary<string, long>> CountsAsync(TestDatabase database, IEnumerable<string> tables)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            counts[table] = (await DatabaseSnapshot.ScalarAsync<long>(database, $"SELECT count(*) FROM public.\"{table}\""))!;
        }
        return counts;
    }

    /// <summary>Reads the manifest of a backup file.</summary>
    public static BackupManifest ReadManifest(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        using var stream = archive.GetEntry(BackupFormat.ManifestPath)!.Open();
        return JsonSerializer.Deserialize<BackupManifest>(stream, BackupFormat.Json)!;
    }

    /// <summary>
    /// Writes a copy of a backup with a changed header and manifest, keeping every table entry. The table checksums stay
    /// valid, so only the version checks can reject the copy.
    /// </summary>
    public static string Rewrite(string path, string newPath, Func<BackupManifest, BackupManifest> change)
    {
        var manifest = change(ReadManifest(path));
        var header = new BackupHeader(manifest.Format, manifest.FormatVersion, manifest.MetashareVersion, manifest.CreatedAt, manifest.Schema.Version);
        using (var source = ZipFile.OpenRead(path))
        using (var target = ZipFile.Open(newPath, ZipArchiveMode.Create))
        {
            WriteJson(target, BackupFormat.HeaderPath, header);
            foreach (var entry in source.Entries.Where(e => e.FullName.StartsWith(BackupFormat.TablePrefix, StringComparison.Ordinal)))
            {
                using var from = entry.Open();
                using var to = target.CreateEntry(entry.FullName).Open();
                from.CopyTo(to);
            }
            WriteJson(target, BackupFormat.ManifestPath, manifest);
        }
        return newPath;
    }

    private static void WriteJson<T>(ZipArchive archive, string name, T value)
    {
        using var stream = archive.CreateEntry(name).Open();
        JsonSerializer.Serialize(stream, value, BackupFormat.Json);
    }

    /// <summary>Copies the browser's cookies into a client of another share, like a browser that kept an old session.</summary>
    public static MemberClient WithCookiesOf(this TestShare share, MemberClient old)
    {
        var client = share.NewMember();
        foreach (Cookie cookie in old.Cookies.GetAllCookies())
        {
            client.Cookies.Add(cookie);
        }
        return client;
    }

    /// <summary>The HTTP status and error code of a sign-in attempt with the password only.</summary>
    public static async Task<(HttpStatusCode Status, string? Code)> TrySignInAsync(this TestShare share, string username)
    {
        using var client = share.NewMember();
        using var response = await client.SendAsync(HttpMethod.Post, "/api/web/session", new { username, password = TestShare.PasswordFor(username) });
        var body = await response.Content.ReadAsStringAsync();
        var code = body.Length > 0 && body.TrimStart().StartsWith('{') ? JsonNode.Parse(body)?["code"]?.GetValue<string>() : null;
        return (response.StatusCode, code);
    }
}
