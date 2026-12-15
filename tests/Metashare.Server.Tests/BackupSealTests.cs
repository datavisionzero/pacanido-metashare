using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Metashare.Server.Features.Backup;

namespace Metashare.Server.Tests;

/// <summary>
/// The seal of a backup file (decision record 0018): the archive comment ends with the SHA-256 of every byte before the
/// checksum, so a change to any byte of the file is detected without the checksum that <c>backup create</c> reported.
/// </summary>
public sealed class BackupSealTests
{
    private static async Task<byte[]> WriteSampleAsync()
    {
        using var buffer = new MemoryStream();
        var (bytes, sha256) = await BackupWriter.WriteArchiveAsync(buffer, async archive =>
        {
            foreach (var (name, text) in new[] { ("header.json", "{\"format\":\"metashare-backup\"}"), ("tables/a.copy", "1\tone\n2\ttwo\n"), ("tables/empty.copy", "") })
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
                await using var stream = await entry.OpenAsync();
                await stream.WriteAsync(Encoding.UTF8.GetBytes(text));
            }
        }, CancellationToken.None);
        var file = buffer.ToArray();
        Assert.Equal((file.LongLength, Convert.ToHexStringLower(SHA256.HashData(file))), (bytes, sha256));
        return file;
    }

    private static async Task<(string Sealed, string? Seal)> MeasureAsync(byte[] file)
    {
        using var stream = new MemoryStream(file);
        var (_, _, sealedSha, seal) = await BackupReader.MeasureAsync(stream, file.Length, CancellationToken.None);
        return (sealedSha, seal);
    }

    [Fact]
    public async Task The_archive_comment_holds_the_checksum_of_all_preceding_bytes_and_standard_readers_open_the_file()
    {
        var file = await WriteSampleAsync();
        var digest = Convert.ToHexStringLower(SHA256.HashData(file.AsSpan(0, file.Length - BackupSeal.DigestLength)));
        Assert.Equal(digest, Encoding.ASCII.GetString(file.AsSpan(file.Length - BackupSeal.DigestLength)));
        var (sealedSha, seal) = await MeasureAsync(file);
        Assert.Equal((digest, digest), (sealedSha, seal));

        await using var archive = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
        Assert.Equal(BackupSeal.Prefix + digest, archive.Comment);
        Assert.Equal(["header.json", "tables/a.copy", "tables/empty.copy"], archive.Entries.Select(e => e.FullName));
        using var reader = new StreamReader(await archive.GetEntry("tables/a.copy")!.OpenAsync());
        Assert.Equal("1\tone\n2\ttwo\n", await reader.ReadToEndAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(4096)]
    public async Task The_sealing_stream_replaces_the_placeholder_whatever_the_write_sizes(int chunk)
    {
        var body = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 60).Select(i => $"line {i}\n")) + BackupSeal.Prefix);
        byte[] content = [.. body, .. Encoding.ASCII.GetBytes(new string('0', BackupSeal.DigestLength))];
        using var output = new MemoryStream();
        await using (var seal = new BackupSealingStream(output))
        {
            for (var i = 0; i < content.Length; i += chunk)
            {
                var piece = content.AsMemory(i, Math.Min(chunk, content.Length - i));
                if (i / chunk % 2 == 0)
                {
                    seal.Write(piece.Span);
                }
                else
                {
                    await seal.WriteAsync(piece);
                }
                Assert.Equal(i + piece.Length, seal.Position);
            }
            await seal.SealAsync(CancellationToken.None);
        }
        Assert.Equal([.. body, .. Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(body)))], output.ToArray());
    }

    [Fact]
    public async Task The_sealing_stream_refuses_an_archive_that_does_not_end_with_the_placeholder()
    {
        await using var seal = new BackupSealingStream(new MemoryStream());
        await seal.WriteAsync(Encoding.ASCII.GetBytes(BackupSeal.Prefix + new string('1', BackupSeal.DigestLength)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => seal.SealAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_change_to_any_byte_breaks_the_seal()
    {
        var file = await WriteSampleAsync();
        foreach (var mask in new byte[] { 0x01, 0x5A, 0x80 })
        {
            for (var position = 0; position < file.Length; position++)
            {
                var changed = (byte[])file.Clone();
                changed[position] ^= mask;
                var (sealedSha, seal) = await MeasureAsync(changed);
                Assert.True(seal is null || seal != sealedSha, $"A change of byte {position} of {file.Length} with mask {mask:x2} kept the seal.");
            }
        }
    }

    [Fact]
    public async Task A_shortened_extended_or_unsealed_file_has_no_valid_seal()
    {
        var file = await WriteSampleAsync();
        foreach (var length in new[] { 0, 1, BackupSeal.TrailerLength - 1, BackupSeal.TrailerLength, file.Length / 2, file.Length - 1 })
        {
            var (sealedSha, seal) = await MeasureAsync(file[..length]);
            Assert.True(seal is null || seal != sealedSha, $"A file cut to {length} bytes kept a valid seal.");
        }
        Assert.Null((await MeasureAsync([.. file, (byte)'\n'])).Seal);

        // The same entries written by a standard ZIP writer without the seal.
        using var plain = new MemoryStream();
        await using (var archive = new ZipArchive(plain, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using var stream = await archive.CreateEntry("header.json").OpenAsync();
            await stream.WriteAsync("{}"u8.ToArray());
        }
        Assert.Null((await MeasureAsync(plain.ToArray())).Seal);
    }
}
