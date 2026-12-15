using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Metashare.Server.Features.Backup;

/// <summary>
/// The seal that makes every byte of a backup file part of its integrity check (decision record 0018). The ZIP archive's
/// own comment, which the end-of-central-directory record carries as the very last bytes of the file, reads
/// <see cref="Prefix"/> followed by the SHA-256 of all bytes before the 64 hexadecimal digits, in lowercase. The ZIP
/// structures outside the entries (local headers, data descriptors, the central directory) and the compressed data of
/// every entry are thereby covered as well; ZIP's own CRC-32 is not checked by .NET and not enough. Anyone can check the
/// seal with standard tools: <c>head -c -64 FILE | sha256sum</c> prints the last 64 bytes of the file.
/// </summary>
public static class BackupSeal
{
    /// <summary>The fixed text before the checksum. It is ASCII, so the comment is the same in every ZIP tool.</summary>
    public const string Prefix = "Metashare backup. SHA-256 of all preceding bytes: ";

    /// <summary>The length of the hexadecimal SHA-256 at the end of the file.</summary>
    public const int DigestLength = 64;

    /// <summary>The length of the archive comment: the prefix and the checksum.</summary>
    public static int CommentLength => Prefix.Length + DigestLength;

    /// <summary>The fixed part of the end-of-central-directory record, without the comment.</summary>
    public const int EndRecordLength = 22;

    /// <summary>The bytes the seal occupies at the end of the file: the end record and the comment.</summary>
    public static int TrailerLength => EndRecordLength + CommentLength;

    /// <summary>The comment the writer gives the archive; the sealing stream replaces the zeros with the checksum.</summary>
    public static string Placeholder => Prefix + new string('0', DigestLength);

    private const uint EndRecordSignature = 0x06054b50;

    /// <summary>
    /// Reads the checksum from <paramref name="trailer"/>, the last <see cref="TrailerLength"/> bytes of a file. Returns
    /// null unless they are an end-of-central-directory record whose comment is exactly the seal and closes the file.
    /// </summary>
    public static string? ReadDigest(ReadOnlySpan<byte> trailer)
    {
        if (trailer.Length != TrailerLength
            || BinaryPrimitives.ReadUInt32LittleEndian(trailer) != EndRecordSignature
            || BinaryPrimitives.ReadUInt16LittleEndian(trailer[20..]) != CommentLength)
        {
            return null;
        }
        var comment = trailer[EndRecordLength..];
        var digest = comment[Prefix.Length..];
        return comment[..Prefix.Length].SequenceEqual(Encoding.ASCII.GetBytes(Prefix)) && digest.IndexOfAnyExcept("0123456789abcdef"u8) < 0
            ? Encoding.ASCII.GetString(digest)
            : null;
    }
}

/// <summary>
/// A forward-only stream between a <see cref="System.IO.Compression.ZipArchive"/> and the output that writes the
/// <see cref="BackupSeal"/>. It passes everything through except the last <see cref="BackupSeal.DigestLength"/> bytes,
/// which must be the placeholder of the archive comment, and hashes what it passes. <see cref="SealAsync"/>, called after
/// the archive is disposed, writes the checksum in place of the placeholder.
/// </summary>
internal sealed class BackupSealingStream(Stream inner) : Stream
{
    private readonly IncrementalHash _hash = BackupFormat.NewHash();
    private readonly byte[] _held = new byte[BackupSeal.DigestLength];
    private int _heldCount;
    private long _position;
    private bool _sealed;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => !_sealed;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    /// <summary>Writes the checksum of everything before it in place of the comment's placeholder.</summary>
    public async Task SealAsync(CancellationToken cancellationToken)
    {
        if (_sealed || _heldCount != _held.Length || _held.Any(b => b != (byte)'0'))
        {
            throw new InvalidOperationException("The archive did not end with the seal's placeholder.");
        }
        _sealed = true;
        var digest = Encoding.ASCII.GetBytes(BackupFormat.Sha256Hex(_hash.GetHashAndReset()));
        await inner.WriteAsync(digest, cancellationToken);
        await inner.FlushAsync(cancellationToken);
    }

    public override void Flush() => inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        var (fromHeld, fromBuffer) = Split(buffer.Length);
        inner.Write(_held.AsSpan(0, fromHeld));
        inner.Write(buffer[..fromBuffer]);
        Pass(_held.AsSpan(0, fromHeld), buffer[..fromBuffer]);
        Hold(fromHeld, buffer[fromBuffer..]);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var (fromHeld, fromBuffer) = Split(buffer.Length);
        if (fromHeld > 0)
        {
            await inner.WriteAsync(_held.AsMemory(0, fromHeld), cancellationToken);
        }
        await inner.WriteAsync(buffer[..fromBuffer], cancellationToken);
        Pass(_held.AsSpan(0, fromHeld), buffer.Span[..fromBuffer]);
        Hold(fromHeld, buffer.Span[fromBuffer..]);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hash.Dispose();
        }
        base.Dispose(disposing);
    }

    // How many held bytes and how many bytes of the new data are certainly not among the last DigestLength bytes and
    // can be passed on now.
    private (int FromHeld, int FromBuffer) Split(int length)
    {
        if (_sealed)
        {
            throw new InvalidOperationException("The backup file is already sealed.");
        }
        _position += length;
        var release = Math.Max(0, _heldCount + length - _held.Length);
        var fromHeld = Math.Min(_heldCount, release);
        return (fromHeld, release - fromHeld);
    }

    private void Pass(ReadOnlySpan<byte> held, ReadOnlySpan<byte> buffer)
    {
        _hash.AppendData(held);
        _hash.AppendData(buffer);
    }

    // Keeps the held bytes after the released ones, followed by the rest of the new data.
    private void Hold(int released, ReadOnlySpan<byte> rest)
    {
        var kept = _heldCount - released;
        _held.AsSpan(released, kept).CopyTo(_held);
        rest.CopyTo(_held.AsSpan(kept));
        _heldCount = kept + rest.Length;
    }
}
