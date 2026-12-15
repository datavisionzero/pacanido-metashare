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

    /// <summary>A GIF frame: its rectangle on the canvas and the palette index that fills it (1 red, 2 blue, 3 green).</summary>
    public readonly record struct GifFrame(int Left, int Top, int Width, int Height, byte ColorIndex);

    /// <summary>
    /// An animated GIF89a that loops forever. Palette entry 0 is black, 1 red, 2 blue, and 3 green. Each frame fills
    /// its rectangle with one colour. The LZW data sends a clear code every two pixels, so the code width stays 3 bits
    /// and no dictionary entry is ever used: a valid stream without a real compressor.
    /// </summary>
    public static byte[] AnimatedGif(int width, int height, params GifFrame[] frames)
    {
        var output = new List<byte>();
        output.AddRange(Encoding.ASCII.GetBytes("GIF89a"));
        AddUInt16(output, width);
        AddUInt16(output, height);
        output.AddRange([0x81, 0x00, 0x00]); // global colour table of 4 entries, background 0
        output.AddRange([0, 0, 0, 220, 20, 20, 20, 20, 220, 20, 200, 20]);
        output.AddRange([0x21, 0xFF, 0x0B]);
        output.AddRange(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        output.AddRange([0x03, 0x01, 0x00, 0x00, 0x00]);
        foreach (var frame in frames)
        {
            output.AddRange([0x21, 0xF9, 0x04, 0x04, 0x0A, 0x00, 0x00, 0x00]); // keep the frame, 100 ms
            output.Add(0x2C);
            AddUInt16(output, frame.Left);
            AddUInt16(output, frame.Top);
            AddUInt16(output, frame.Width);
            AddUInt16(output, frame.Height);
            output.Add(0x00);
            output.Add(0x02); // LZW minimum code size
            var codes = new List<int>();
            var pixels = frame.Width * frame.Height;
            for (var i = 0; i < pixels; i++)
            {
                if (i % 2 == 0)
                {
                    codes.Add(4);
                }
                codes.Add(frame.ColorIndex);
            }
            codes.Add(5);
            var packed = new List<byte>();
            var (buffer, bits) = (0, 0);
            foreach (var code in codes)
            {
                buffer |= code << bits;
                bits += 3;
                while (bits >= 8)
                {
                    packed.Add((byte)(buffer & 0xFF));
                    buffer >>= 8;
                    bits -= 8;
                }
            }
            if (bits > 0)
            {
                packed.Add((byte)buffer);
            }
            foreach (var block in packed.Chunk(255))
            {
                output.Add((byte)block.Length);
                output.AddRange(block);
            }
            output.Add(0x00);
        }
        output.Add(0x3B);
        return [.. output];

        static void AddUInt16(List<byte> target, int value)
        {
            target.Add((byte)(value & 0xFF));
            target.Add((byte)(value >> 8));
        }
    }

    /// <summary>
    /// An animated WebP that loops forever: a VP8X header with the animation flag, an ANIM chunk, and one ANMF chunk
    /// per frame holding a lossy VP8 bitstream of a solid colour. Offsets must be even, as the format requires.
    /// </summary>
    public static byte[] AnimatedWebp(int width, int height, params (int Left, int Top, int Width, int Height, SKColor Color)[] frames)
    {
        var chunks = new List<byte>();
        var vp8x = new byte[10];
        vp8x[0] = 0x02;
        WriteUInt24(vp8x, 4, width - 1);
        WriteUInt24(vp8x, 7, height - 1);
        AddChunk(chunks, "VP8X", vp8x);
        AddChunk(chunks, "ANIM", [0, 0, 0, 0, 0, 0]);
        foreach (var (left, top, frameWidth, frameHeight, color) in frames)
        {
            var header = new byte[16];
            WriteUInt24(header, 0, left / 2);
            WriteUInt24(header, 3, top / 2);
            WriteUInt24(header, 6, frameWidth - 1);
            WriteUInt24(header, 9, frameHeight - 1);
            WriteUInt24(header, 12, 100);
            header[15] = 0x02; // do not blend
            AddChunk(chunks, "ANMF", [.. header, .. Vp8Chunk(frameWidth, frameHeight, color)]);
        }
        var file = new List<byte>();
        file.AddRange(Encoding.ASCII.GetBytes("RIFF"));
        file.AddRange(BitConverter.GetBytes(4 + chunks.Count));
        file.AddRange(Encoding.ASCII.GetBytes("WEBP"));
        file.AddRange(chunks);
        return [.. file];

        static byte[] Vp8Chunk(int frameWidth, int frameHeight, SKColor color)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(frameWidth, frameHeight, SKColorType.Rgba8888, SKAlphaType.Opaque));
            bitmap.Erase(color);
            using var pixmap = bitmap.PeekPixels();
            using var encoded = pixmap.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, 90)) ?? throw new InvalidDataException("Encoding failed.");
            var bytes = encoded.ToArray();
            // A simple lossy WebP is RIFF, WEBP, and one "VP8 " chunk: return that chunk with its header.
            if (Encoding.ASCII.GetString(bytes, 12, 4) != "VP8 ")
            {
                throw new InvalidDataException("Expected a simple lossy WebP.");
            }
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16));
            return bytes[12..(20 + size + (size & 1))];
        }

        static void AddChunk(List<byte> target, string name, byte[] payload)
        {
            target.AddRange(Encoding.ASCII.GetBytes(name));
            target.AddRange(BitConverter.GetBytes(payload.Length));
            target.AddRange(payload);
            if ((payload.Length & 1) == 1)
            {
                target.Add(0);
            }
        }

        static void WriteUInt24(byte[] target, int at, int value)
        {
            target[at] = (byte)(value & 0xFF);
            target[at + 1] = (byte)((value >> 8) & 0xFF);
            target[at + 2] = (byte)((value >> 16) & 0xFF);
        }
    }

    /// <summary>The number of frames Skia finds in an encoded image.</summary>
    public static int FrameCount(byte[] encoded)
    {
        using var codec = SKCodec.Create(new MemoryStream(encoded)) ?? throw new InvalidDataException("Not an image.");
        return codec.FrameCount;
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
