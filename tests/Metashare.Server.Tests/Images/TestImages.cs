using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace Metashare.Testing;

/// <summary>
/// Generated test images in memory. Each has a red left half, a blue right half, and a green square in the top-left
/// corner, so orientation and scaling can be checked from pixels. JPEGs can carry an EXIF block with an orientation,
/// a camera make, and a GPS reference, to prove that orientation is applied and all metadata removed.
/// </summary>
public static class TestImages
{
    /// <summary>The camera make written into EXIF blocks; it must never appear in an optimized image.</summary>
    public const string CameraMake = "MetashareTestCam";

    public static SKBitmap Pattern(int width, int height)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        using var red = new SKPaint { Color = new SKColor(220, 20, 20) };
        using var blue = new SKPaint { Color = new SKColor(20, 20, 220) };
        using var green = new SKPaint { Color = new SKColor(20, 200, 20) };
        canvas.DrawRect(0, 0, width / 2f, height, red);
        canvas.DrawRect(width / 2f, 0, width - width / 2f, height, blue);
        var marker = Math.Max(1, Math.Min(width, height) / 5);
        canvas.DrawRect(0, 0, marker, marker, green);
        canvas.Flush();
        return bitmap;
    }

    public static byte[] Png(int width, int height) => Encode(width, height, SKEncodedImageFormat.Png, 100);

    public static byte[] Webp(int width, int height) => Encode(width, height, SKEncodedImageFormat.Webp, 90);

    /// <summary>A JPEG, with an EXIF block when <paramref name="orientation"/> is given.</summary>
    public static byte[] Jpeg(int width, int height, int? orientation = null, int quality = 90)
    {
        var jpeg = Encode(width, height, SKEncodedImageFormat.Jpeg, quality);
        return orientation is { } value ? WithExif(jpeg, value) : jpeg;
    }

    /// <summary>
    /// A JPEG of noise, which does not compress, whose encoded size lies between <paramref name="minimumBytes"/> and
    /// <paramref name="maximumBytes"/>.
    /// </summary>
    public static byte[] LargeJpeg(long minimumBytes, long maximumBytes = long.MaxValue)
    {
        // Noise at quality 100 takes roughly three bytes per pixel.
        var side = (int)Math.Sqrt(minimumBytes / 3.5);
        while (true)
        {
            var bytes = Noise(side);
            if (bytes.LongLength > maximumBytes)
            {
                throw new InvalidOperationException("No noise image fits the requested size range.");
            }
            if (bytes.LongLength > minimumBytes)
            {
                return bytes;
            }
            side += 64;
        }

        static byte[] Noise(int side)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Opaque));
            var pixels = new byte[side * side * 4];
            new Random(side).NextBytes(pixels);
            for (var i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 100);
            return data.ToArray();
        }
    }

    private static byte[] Encode(int width, int height, SKEncodedImageFormat format, int quality)
    {
        using var bitmap = Pattern(width, height);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }

    /// <summary>Inserts an APP1 EXIF block right after the JPEG start marker.</summary>
    public static byte[] WithExif(byte[] jpeg, int orientation)
    {
        var tiff = new byte[86];
        Encoding.ASCII.GetBytes("MM").CopyTo(tiff, 0);
        BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(4), 8);
        // IFD0 at 8: Make, Orientation, GPS pointer.
        BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(8), 3);
        Entry(tiff, 10, 0x010F, 2, (uint)(CameraMake.Length + 1), 50);
        Entry(tiff, 22, 0x0112, 3, 1, (uint)orientation << 16);
        Entry(tiff, 34, 0x8825, 4, 1, 68);
        BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(46), 0);
        Encoding.ASCII.GetBytes(CameraMake).CopyTo(tiff, 50);
        // GPS IFD at 68: latitude reference "N".
        BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(68), 1);
        Entry(tiff, 70, 0x0001, 2, 2, (uint)'N' << 24);
        BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(82), 0);

        var header = Encoding.ASCII.GetBytes("Exif\0\0");
        var length = 2 + header.Length + tiff.Length;
        var segment = new byte[2 + length];
        segment[0] = 0xFF;
        segment[1] = 0xE1;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)length);
        header.CopyTo(segment, 4);
        tiff.CopyTo(segment, 4 + header.Length);
        return [.. jpeg[..2], .. segment, .. jpeg[2..]];
    }

    private static void Entry(byte[] tiff, int at, ushort tag, ushort type, uint count, uint value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(at), tag);
        BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(at + 2), type);
        BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(at + 4), count);
        BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(at + 8), value);
    }

    /// <summary>The four-character chunk names of a RIFF WebP file, in order.</summary>
    public static IReadOnlyList<string> WebpChunks(byte[] webp)
    {
        if (webp.Length < 12 || Encoding.ASCII.GetString(webp, 0, 4) != "RIFF" || Encoding.ASCII.GetString(webp, 8, 4) != "WEBP")
        {
            throw new InvalidDataException("Not a WebP file.");
        }
        var chunks = new List<string>();
        var offset = 12;
        while (offset + 8 <= webp.Length)
        {
            chunks.Add(Encoding.ASCII.GetString(webp, offset, 4));
            var size = BinaryPrimitives.ReadInt32LittleEndian(webp.AsSpan(offset + 4));
            offset += 8 + size + (size & 1);
        }
        return chunks;
    }

    /// <summary>The color at a point of an encoded image, decoded with Skia.</summary>
    public static SKColor PixelAt(byte[] encoded, int x, int y)
    {
        using var bitmap = SKBitmap.Decode(encoded);
        return bitmap.GetPixel(x, y);
    }

    public static (int Width, int Height) SizeOf(byte[] encoded)
    {
        using var codec = SKCodec.Create(new MemoryStream(encoded));
        return (codec.Info.Width, codec.Info.Height);
    }

    public static bool IsRed(SKColor c) => c.Red > 150 && c.Green < 90 && c.Blue < 90;

    public static bool IsBlue(SKColor c) => c.Blue > 150 && c.Red < 90 && c.Green < 90;

    public static bool IsGreen(SKColor c) => c.Green > 140 && c.Red < 90 && c.Blue < 90;
}
