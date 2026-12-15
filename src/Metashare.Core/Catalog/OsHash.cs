using System.Buffers.Binary;
using System.Globalization;
using Metashare.Core.Members;

namespace Metashare.Core.Catalog;

/// <summary>The OpenSubtitles hash, the only supported video file hash.</summary>
public static class OsHash
{
    public const string Algorithm = "oshash";
    public const int Length = 16;

    /// <summary>The size of each sampled block: the first and the last 64 KiB of the file.</summary>
    public const int BlockSize = 65_536;

    /// <summary>The smallest file the algorithm accepts: both blocks must fit without overlapping.</summary>
    public const long MinimumFileSize = 2L * BlockSize;

    /// <summary>
    /// The reference computation that browsers and clients perform locally: the file size plus the little-endian
    /// 64-bit words of the first and the last 64 KiB, modulo 2^64, written as 16 lowercase hexadecimal digits with
    /// leading zeros kept. Returns null for a file below <see cref="MinimumFileSize"/>. Metashare itself never reads a
    /// member's file; this implementation documents and tests the format.
    /// </summary>
    public static async Task<string?> ComputeAsync(Stream file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        var size = file.Length;
        if (size < MinimumFileSize)
        {
            return null;
        }
        var buffer = new byte[BlockSize];
        var sum = unchecked((ulong)size);
        foreach (var offset in new[] { 0L, size - BlockSize })
        {
            file.Seek(offset, SeekOrigin.Begin);
            await file.ReadExactlyAsync(buffer, cancellationToken);
            for (var i = 0; i < BlockSize; i += 8)
            {
                sum = unchecked(sum + BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(i, 8)));
            }
        }
        return Format(sum);
    }

    /// <summary>A hash value as 16 lowercase hexadecimal digits, keeping leading zeros.</summary>
    public static string Format(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>Exactly 16 lowercase hexadecimal digits. Uppercase input is invalid, never silently converted.</summary>
    public static bool IsValid(string? value)
    {
        if (value is null || value.Length != Length)
        {
            return false;
        }
        foreach (var c in value)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>The confidence of a published OSHash match in the Metadata Source API.</summary>
public enum MatchConfidence
{
    Exact,
    Probable,
}

public static class MatchConfidenceRules
{
    /// <summary>
    /// A match is exact when its independent confirmations meet the share's threshold (default 0), or when its supplier
    /// was a Trusted Contributor, Moderator, or Administrator at submission. Otherwise it is probable.
    /// </summary>
    public static MatchConfidence For(Role supplierRoleAtSubmission, int confirmations, int minimumConfirmations) =>
        supplierRoleAtSubmission >= Role.TrustedContributor || confirmations >= minimumConfirmations
            ? MatchConfidence.Exact
            : MatchConfidence.Probable;

    public static string ToWire(this MatchConfidence confidence) =>
        confidence == MatchConfidence.Exact ? "exact" : "probable";
}
