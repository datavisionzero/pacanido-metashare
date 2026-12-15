using System.Security.Cryptography;

namespace Metashare.Server.Features.Backup;

/// <summary>
/// A forward-only pass-through stream that computes the SHA-256, the byte count, and the number of line feeds of
/// everything written to or read from it. It never seeks, so a ZIP archive written through it streams with data
/// descriptors, and the hash of the whole file can be computed while writing to standard output.
/// </summary>
internal sealed class MeasuringStream(Stream inner, bool leaveOpen = false, long? readLimit = null) : Stream
{
    private readonly IncrementalHash _hash = BackupFormat.NewHash();
    private byte[]? _result;

    public long Bytes { get; private set; }

    public long LineFeeds { get; private set; }

    public override bool CanRead => inner.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => inner.CanWrite;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => Bytes;
        set => throw new NotSupportedException();
    }

    /// <summary>The lowercase hex SHA-256 of all bytes so far. Ends the measurement.</summary>
    public string FinishHash()
    {
        _result ??= _hash.GetHashAndReset();
        return BackupFormat.Sha256Hex(_result);
    }

    public override void Flush() => inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var read = inner.Read(Limit(buffer));
        Observe(buffer[..read]);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(LimitMemory(buffer), cancellationToken);
        Observe(buffer.Span[..read]);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        inner.Write(buffer);
        Observe(buffer);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await inner.WriteAsync(buffer, cancellationToken);
        Observe(buffer.Span);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hash.Dispose();
            if (!leaveOpen)
            {
                inner.Dispose();
            }
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        _hash.Dispose();
        if (!leaveOpen)
        {
            await inner.DisposeAsync();
        }
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    // Reading stops one byte past the declared size, so an entry larger than the manifest says is detected without
    // decompressing an unbounded amount of data.
    private Span<byte> Limit(Span<byte> buffer) =>
        readLimit is { } limit && Bytes + buffer.Length > limit + 1 ? buffer[..(int)Math.Max(0, limit + 1 - Bytes)] : buffer;

    private Memory<byte> LimitMemory(Memory<byte> buffer) =>
        readLimit is { } limit && Bytes + buffer.Length > limit + 1 ? buffer[..(int)Math.Max(0, limit + 1 - Bytes)] : buffer;

    private void Observe(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }
        _hash.AppendData(data);
        Bytes += data.Length;
        LineFeeds += data.Count((byte)'\n');
    }
}
