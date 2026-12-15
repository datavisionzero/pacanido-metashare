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
    /// Writes a copy of a backup with a changed header and manifest, keeping every table entry, through the backup
    /// writer's own sealing. The table checksums and the seal stay valid, so only the version checks can reject the copy.
    /// </summary>
    public static async Task<string> RewriteAsync(string path, string newPath, Func<BackupManifest, BackupManifest> change)
    {
        var manifest = change(ReadManifest(path));
        var header = new BackupHeader(manifest.Format, manifest.FormatVersion, manifest.MetashareVersion, manifest.CreatedAt, manifest.Schema.Version);
        using var source = ZipFile.OpenRead(path);
        await using var target = File.Create(newPath);
        await BackupWriter.WriteArchiveAsync(target, async archive =>
        {
            await WriteJsonAsync(archive, BackupFormat.HeaderPath, header);
            foreach (var entry in source.Entries.Where(e => e.FullName.StartsWith(BackupFormat.TablePrefix, StringComparison.Ordinal)))
            {
                await using var from = await entry.OpenAsync();
                await using var to = await archive.CreateEntry(entry.FullName).OpenAsync();
                await from.CopyToAsync(to);
            }
            await WriteJsonAsync(archive, BackupFormat.ManifestPath, manifest);
        }, CancellationToken.None);
        return newPath;
    }

    private static async Task WriteJsonAsync<T>(ZipArchive archive, string name, T value)
    {
        await using var stream = await archive.CreateEntry(name).OpenAsync();
        await JsonSerializer.SerializeAsync(stream, value, BackupFormat.Json);
    }

    /// <summary>
    /// Byte positions of a backup file to damage, named by the structure they belong to: the first and last byte, a
    /// local header, compressed table data, a data descriptor, the manifest, the central directory, the end record, the
    /// seal, and the middle of the file, followed by <paramref name="sample"/> positions spread evenly over the whole file.
    /// The structures are found by reading the file, so the positions follow the format as tables are added.
    /// </summary>
    public static IReadOnlyList<(string Structure, int Position)> DamagePositions(byte[] file, int sample)
    {
        static ushort U16(byte[] b, int at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at));
        static int U32(byte[] b, int at) => checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at)));
        var end = file.Length - BackupSeal.TrailerLength;
        Assert.Equal(0x06054b50, U32(file, end));
        var entries = new List<(string Name, int Central, int Local, int Data, int Compressed, bool Descriptor)>();
        for (int i = 0, at = U32(file, end + 16); i < U16(file, end + 10); i++)
        {
            var nameLength = U16(file, at + 28);
            var name = System.Text.Encoding.UTF8.GetString(file, at + 46, nameLength);
            var local = U32(file, at + 42);
            var data = local + 30 + U16(file, local + 26) + U16(file, local + 28);
            entries.Add((name, at, local, data, U32(file, at + 20), (U16(file, at + 8) & 8) != 0));
            at += 46 + nameLength + U16(file, at + 30) + U16(file, at + 32);
        }
        var largest = entries.Where(e => e.Name.StartsWith(BackupFormat.TablePrefix, StringComparison.Ordinal)).MaxBy(e => e.Compressed);
        var manifest = entries.Single(e => e.Name == BackupFormat.ManifestPath);
        var described = entries.First(e => e.Descriptor && e.Compressed > 0);
        var descriptor = described.Data + described.Compressed + (U32(file, described.Data + described.Compressed) == 0x08074b50 ? 4 : 0);
        var positions = new List<(string, int)>
        {
            ("first byte", 0),
            ("last byte", file.Length - 1),
            ("local header of header.json: modification time", 10),
            ($"local header of {largest.Name}: file name", largest.Local + 30 + 3),
            ($"local header of {largest.Name}: compressed size", largest.Local + 18),
            ($"compressed data of {largest.Name}", largest.Data + largest.Compressed / 2),
            ($"data descriptor of {described.Name}: CRC-32", descriptor),
            ("compressed data of manifest.json, start", manifest.Data + 1),
            ("compressed data of manifest.json, middle", manifest.Data + manifest.Compressed / 2),
            ($"central directory entry of {largest.Name}: CRC-32", largest.Central + 16),
            ($"central directory entry of {largest.Name}: external attributes", largest.Central + 40),
            ("central directory entry of manifest.json: modification time", manifest.Central + 12),
            ("end record: central directory size", end + 12),
            ("seal: comment text", end + BackupSeal.EndRecordLength + 5),
            ("seal: checksum", file.Length - BackupSeal.DigestLength + 7),
            ("middle of the file", file.Length / 2),
        };
        for (var i = 0; i < sample; i++)
        {
            // An odd step keeps the sample off any fixed alignment of the ZIP structures.
            positions.Add(($"sample {i + 1} of {sample}", (int)((long)file.Length * i / sample + i * 7 % 13) % file.Length));
        }
        return positions;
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
