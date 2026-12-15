using System.IO.Compression;
using System.Text.Json;
using Metashare.Server.Data.Migrations;

namespace Metashare.Server.Features.Backup;

/// <summary>Whether this build can restore an intact backup.</summary>
public enum BackupCompatibility
{
    /// <summary>Same schema, or an older one that the restore migrates forward.</summary>
    Restorable,

    /// <summary>The backup comes from a newer version or names migrations this version does not know.</summary>
    NewerVersion,

    /// <summary>A migration of the backup has a different checksum: another build of Metashare wrote it.</summary>
    DifferentBuild,

    /// <summary>The file uses a newer backup format.</summary>
    NewerFormat,
}

/// <summary>The result of a successful integrity check.</summary>
public sealed record BackupVerification(
    BackupManifest? Manifest,
    BackupHeader Header,
    long FileBytes,
    string FileSha256,
    BackupCompatibility Compatibility,
    string? CompatibilityMessage,
    IReadOnlyList<string> PendingMigrations);

/// <summary>
/// Verifies a backup file without a database: first the seal over every byte of the file (<see cref="BackupSeal"/>), then
/// the archive structure, the header and manifest, every table entry's SHA-256, size, and row count, and whether this
/// build can restore it. It reads the file only.
/// </summary>
public static class BackupReader
{
    /// <summary>
    /// Checks the file completely. Throws <see cref="BackupException"/> with <see cref="BackupProblem.Damaged"/> when the
    /// file is unreadable or inconsistent. An intact file from a newer version returns a non-restorable compatibility.
    /// </summary>
    public static async Task<BackupVerification> VerifyAsync(string path, string? expectedSha256, CancellationToken cancellationToken)
    {
        var (fileBytes, fileSha, sealedSha, seal) = await MeasureFileAsync(path, cancellationToken);
        if (expectedSha256 is not null && !string.Equals(expectedSha256.Trim(), fileSha, StringComparison.OrdinalIgnoreCase))
        {
            throw BackupException.Damaged("The file's SHA-256 checksum differs from the expected value. The file was changed or is incomplete.");
        }
        if (seal is null)
        {
            throw BackupException.Damaged("The file does not end with the seal of a Metashare backup. It is incomplete, was rewritten by another tool, "
                + "or is not a Metashare backup.");
        }
        if (seal != sealedSha)
        {
            throw BackupException.Damaged("The file's content does not match its seal. The file was changed or damaged after it was written.");
        }

        await using var stream = OpenRead(path);
        ZipArchive archive;
        try
        {
            archive = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            throw BackupException.Damaged("The file is not a readable Metashare backup: the archive structure is damaged or incomplete.", ex);
        }
        try
        {
            return await CheckArchiveAsync(archive, fileBytes, fileSha, cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            throw BackupException.Damaged("The file is not a readable Metashare backup: the archive structure is damaged.", ex);
        }
        finally
        {
            await archive.DisposeAsync();
        }
    }

    private static async Task<BackupVerification> CheckArchiveAsync(ZipArchive archive, long fileBytes, string fileSha, CancellationToken cancellationToken)
    {
        var header = await ReadJsonAsync<BackupHeader>(archive, BackupFormat.HeaderPath, cancellationToken);
        if (header.Format != BackupFormat.FormatName)
        {
            throw BackupException.Damaged("The file is not a Metashare backup.");
        }
        if (header.FormatVersion > BackupFormat.CurrentFormatVersion)
        {
            return new BackupVerification(null, header, fileBytes, fileSha, BackupCompatibility.NewerFormat,
                $"The backup uses format {header.FormatVersion}, written by Metashare {header.MetashareVersion}. This version reads format "
                + $"{BackupFormat.CurrentFormatVersion} and older. Restore it with Metashare {header.MetashareVersion} or later.", []);
        }
        if (header.FormatVersion < 1)
        {
            throw BackupException.Damaged("The backup header names an unknown format version.");
        }

        var manifest = await ReadJsonAsync<BackupManifest>(archive, BackupFormat.ManifestPath, cancellationToken);
        CheckManifest(header, manifest);
        CheckEntries(archive, manifest);
        foreach (var part in manifest.Tables)
        {
            await CheckPartAsync(archive, part, cancellationToken);
        }
        var (compatibility, message, pending) = CheckCompatibility(manifest, MigrationPlanner.LoadEmbedded(), Health.MetashareVersion.Current);
        return new BackupVerification(manifest, header, fileBytes, fileSha, compatibility, message, pending);
    }

    /// <summary>Opens a table entry of a verified backup for reading its <c>COPY</c> data.</summary>
    public static async Task<Stream> OpenPartAsync(ZipArchive archive, BackupTablePart part, CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(part.Path) ?? throw BackupException.Damaged($"The backup has no entry {part.Path}.");
        return await entry.OpenAsync(cancellationToken);
    }

    public static FileStream OpenRead(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BackupFileException($"The backup file cannot be read: {ex.Message}", ex);
        }
    }

    /// <summary>Whether this build can restore the manifest, and which migrations a restore would apply afterward.</summary>
    public static (BackupCompatibility Compatibility, string? Message, IReadOnlyList<string> Pending) CheckCompatibility(
        BackupManifest manifest, IReadOnlyList<MigrationScript> available, string currentVersion)
    {
        var known = available.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var unknown = manifest.Schema.Migrations.Where(m => !known.ContainsKey(m.Name)).Select(m => m.Name).ToList();
        if (unknown.Count > 0 || SemanticVersion.Compare(manifest.MetashareVersion, currentVersion) > 0)
        {
            return (BackupCompatibility.NewerVersion,
                $"The backup was created by Metashare {manifest.MetashareVersion}, which is newer than this version ({currentVersion})"
                + (unknown.Count > 0 ? $" and has database migrations this version does not know ({string.Join(", ", unknown)})" : "")
                + $". Restore it with Metashare {manifest.MetashareVersion} or later.", []);
        }
        var changed = manifest.Schema.Migrations.Where(m => known[m.Name].Checksum != m.Checksum).Select(m => m.Name).ToList();
        if (changed.Count > 0)
        {
            return (BackupCompatibility.DifferentBuild,
                $"The backup's migrations {string.Join(", ", changed)} differ from this version's files with the same names. "
                + "It was created by a different build of Metashare and cannot be restored with this one.", []);
        }
        var applied = manifest.Schema.Migrations.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        return (BackupCompatibility.Restorable, null, [.. available.Where(m => !applied.Contains(m.Name)).Select(m => m.Name)]);
    }

    private static void CheckManifest(BackupHeader header, BackupManifest manifest)
    {
        // JSON may leave any property null, whatever the record declares.
        if (manifest.Schema?.Migrations is null || manifest.Tables is null || manifest.Sequences is null || manifest.CopySettings is null
            || manifest.ExcludedTables is null || manifest.MetashareVersion is null || manifest.PostgresVersion is null
            || manifest.Tables.Any(t => t is null) || manifest.Sequences.Any(s => s is null)
            || manifest.Schema.Migrations.Any(m => m?.Name is null || m.Checksum is null)
            || manifest.ExcludedTables.Any(e => e?.Table is null || e.Reason is null)
            || manifest.CopySettings.Values.Any(v => v is null))
        {
            throw BackupException.Damaged("The backup manifest is incomplete.");
        }
        if (manifest.Format != header.Format || manifest.FormatVersion != header.FormatVersion
            || manifest.MetashareVersion != header.MetashareVersion || manifest.CreatedAt != header.CreatedAt
            || manifest.Schema.Version != header.SchemaVersion)
        {
            throw BackupException.Damaged("The backup's header and manifest disagree.");
        }
        var names = manifest.Schema.Migrations.Select(m => m.Name).ToList();
        if (names.Any(n => !MigrationPlanner.IsValidName(n)) || !names.SequenceEqual(names.Order(StringComparer.Ordinal).Distinct(StringComparer.Ordinal))
            || (names.Count > 0 ? names[^1] : null) != manifest.Schema.Version)
        {
            throw BackupException.Damaged("The backup manifest lists its migrations inconsistently.");
        }
        if (manifest.Tables.Count == 0
            || manifest.Tables.Select(t => t.Table).Distinct(StringComparer.Ordinal).Count() != manifest.Tables.Count
            || manifest.Tables.Any(t => !BackupFormat.IsSafeIdentifier(t.Table) || t.Path != BackupFormat.TablePath(t.Table)
                || t.Columns is not { Count: > 0 } || t.Columns.Any(c => !BackupFormat.IsSafeIdentifier(c))
                || t.Columns.Distinct(StringComparer.Ordinal).Count() != t.Columns.Count
                || t.Rows < 0 || t.Bytes < 0 || t.Sha256 is not { Length: 64 }))
        {
            throw BackupException.Damaged("The backup manifest describes its tables inconsistently.");
        }
        var tables = manifest.Tables.Select(t => t.Table).ToHashSet(StringComparer.Ordinal);
        if (manifest.Sequences.Any(s => !BackupFormat.IsSafeIdentifier(s.Name)
            || (s.Table is not null && (!tables.Contains(s.Table) || !BackupFormat.IsSafeIdentifier(s.Column)))))
        {
            throw BackupException.Damaged("The backup manifest describes its sequences inconsistently.");
        }
        var expectedSettings = BackupFormat.CopySettings.ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        if (manifest.CopySettings.Count != expectedSettings.Count
            || manifest.CopySettings.Any(s => !expectedSettings.TryGetValue(s.Key, out var v) || v != s.Value))
        {
            throw BackupException.Damaged("The backup manifest names data format settings this version does not use.");
        }
    }

    private static void CheckEntries(ZipArchive archive, BackupManifest manifest)
    {
        var expected = manifest.Tables.Select(t => t.Path).Append(BackupFormat.HeaderPath).Append(BackupFormat.ManifestPath).ToList();
        var actual = archive.Entries.Select(e => e.FullName).ToList();
        if (actual.Count != actual.Distinct(StringComparer.Ordinal).Count())
        {
            throw BackupException.Damaged("The backup archive contains an entry twice.");
        }
        var missing = expected.Except(actual, StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            throw BackupException.Damaged($"The backup archive is missing {string.Join(", ", missing)}.");
        }
        var extra = actual.Except(expected, StringComparer.Ordinal).ToList();
        if (extra.Count > 0)
        {
            throw BackupException.Damaged($"The backup archive contains entries the manifest does not list: {string.Join(", ", extra)}.");
        }
    }

    private static async Task CheckPartAsync(ZipArchive archive, BackupTablePart part, CancellationToken cancellationToken)
    {
        try
        {
            await using var entry = await OpenPartAsync(archive, part, cancellationToken);
            await using var measured = new MeasuringStream(entry, readLimit: part.Bytes);
            await measured.CopyToAsync(Stream.Null, cancellationToken);
            if (measured.Bytes != part.Bytes || measured.FinishHash() != part.Sha256)
            {
                throw BackupException.Damaged($"The data of table {part.Table} does not match its checksum.");
            }
            if (measured.LineFeeds != part.Rows)
            {
                throw BackupException.Damaged($"Table {part.Table} has a different number of rows than the manifest says.");
            }
        }
        catch (InvalidDataException ex)
        {
            throw BackupException.Damaged($"The data of table {part.Table} cannot be decompressed.", ex);
        }
    }

    private static async Task<T> ReadJsonAsync<T>(ZipArchive archive, string path, CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(path) ?? throw BackupException.Damaged($"The backup archive has no {path}.");
        try
        {
            await using var stream = await entry.OpenAsync(cancellationToken);
            return await JsonSerializer.DeserializeAsync<T>(stream, BackupFormat.Json, cancellationToken)
                ?? throw BackupException.Damaged($"The backup's {path} is empty.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
        {
            throw BackupException.Damaged($"The backup's {path} cannot be read.", ex);
        }
    }

    /// <summary>
    /// Reads the file once: its size and SHA-256, the SHA-256 of every byte except the last
    /// <see cref="BackupSeal.DigestLength"/>, and the checksum of the seal at its end (null when the file has none).
    /// </summary>
    internal static async Task<(long Bytes, string Sha256, string SealedSha256, string? Seal)> MeasureFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = OpenRead(path);
        return await MeasureAsync(file, file.Length, cancellationToken);
    }

    /// <summary>Like <see cref="MeasureFileAsync"/> for a stream of the given length.</summary>
    internal static async Task<(long Bytes, string Sha256, string SealedSha256, string? Seal)> MeasureAsync(Stream stream, long length, CancellationToken cancellationToken)
    {
        using var whole = BackupFormat.NewHash();
        using var sealedPart = BackupFormat.NewHash();
        var sealedLength = length - BackupSeal.DigestLength;
        var trailerStart = length - BackupSeal.TrailerLength;
        var trailer = new byte[BackupSeal.TrailerLength];
        var buffer = new byte[1 << 16];
        long position = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            var chunk = buffer.AsSpan(0, read);
            whole.AppendData(chunk);
            if (position < sealedLength)
            {
                sealedPart.AppendData(chunk[..(int)Math.Min(read, sealedLength - position)]);
            }
            // The part of the chunk that falls into the trailer.
            var from = Math.Max(position, trailerStart);
            var to = Math.Min(position + read, length);
            if (trailerStart >= 0 && from < to)
            {
                chunk[(int)(from - position)..(int)(to - position)].CopyTo(trailer.AsSpan((int)(from - trailerStart)));
            }
            position += read;
        }
        if (position != length)
        {
            throw BackupException.Damaged("The file changed while it was being read.");
        }
        var seal = trailerStart >= 0 ? BackupSeal.ReadDigest(trailer) : null;
        return (position, BackupFormat.Sha256Hex(whole.GetHashAndReset()), BackupFormat.Sha256Hex(sealedPart.GetHashAndReset()), seal);
    }
}

/// <summary>The backup file cannot be opened at all, for example because the path is wrong.</summary>
public sealed class BackupFileException(string message, Exception? inner = null) : Exception(message, inner)
{
    public BackupFileException()
        : this("The backup file cannot be read.")
    {
    }

    public BackupFileException(string message)
        : this(message, null)
    {
    }
}
