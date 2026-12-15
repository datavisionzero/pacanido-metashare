using System.Text;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Features.Images;
using Metashare.Testing;
using SkiaSharp;

namespace Metashare.Server.Tests.Images;

public sealed class ImageProcessingTests
{
    [Fact]
    public void A_4k_cover_becomes_2560_by_1440_with_a_400_by_225_thumbnail()
    {
        var result = ImageProcessor.Process(TestImages.Jpeg(3840, 2160), ImageRules.BoundsFor(ImagePurposes.Video), ImageRules.Thumbnail);

        Assert.Equal((2560, 1440), (result.Width, result.Height));
        Assert.Equal((2560, 1440), TestImages.SizeOf(result.Optimized));
        Assert.Equal((400, 225), (result.ThumbnailWidth, result.ThumbnailHeight));
        Assert.Equal((400, 225), TestImages.SizeOf(result.Thumbnail!));
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(result.Optimized)), result.Sha256);
    }

    [Theory]
    [InlineData(ImagePurposes.Portrait, 2400, 3200, 1200, 1600)]
    [InlineData(ImagePurposes.Logo, 3000, 1500, 1024, 512)]
    [InlineData(ImagePurposes.Profile, 1000, 1000, 400, 400)]
    [InlineData(ImagePurposes.Video, 1200, 3000, 1024, 2560)]
    public void Each_purpose_fits_its_bounding_box(string purpose, int width, int height, int expectedWidth, int expectedHeight)
    {
        var result = ImageProcessor.Process(TestImages.Png(width, height), ImageRules.BoundsFor(purpose), null);

        Assert.Equal((expectedWidth, expectedHeight), (result.Width, result.Height));
        Assert.Null(result.Thumbnail);
    }

    [Fact]
    public void Small_images_are_never_upscaled()
    {
        var result = ImageProcessor.Process(TestImages.Png(300, 200), ImageRules.BoundsFor(ImagePurposes.Video), ImageRules.Thumbnail);

        Assert.Equal((300, 200), (result.Width, result.Height));
        Assert.Equal((300, 200), (result.ThumbnailWidth, result.ThumbnailHeight));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(3)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    public void The_exif_orientation_is_applied_before_the_metadata_is_removed(int orientation)
    {
        // The raw image is 800 x 400 with the red half on the left and the green marker top-left.
        var result = ImageProcessor.Process(TestImages.Jpeg(800, 400, orientation), ImageRules.BoundsFor(ImagePurposes.Video), ImageRules.Thumbnail);
        var image = result.Optimized;

        switch (orientation)
        {
            case 6:
                // Rotated 90 degrees clockwise for display: the left half is now on top, the marker top-right.
                Assert.Equal((400, 800), (result.Width, result.Height));
                Assert.True(TestImages.IsRed(TestImages.PixelAt(image, 200, 300)));
                Assert.True(TestImages.IsBlue(TestImages.PixelAt(image, 200, 600)));
                Assert.True(TestImages.IsGreen(TestImages.PixelAt(image, 390, 10)));
                break;
            case 8:
                // Rotated 90 degrees counterclockwise: the left half is now at the bottom, the marker bottom-left.
                Assert.Equal((400, 800), (result.Width, result.Height));
                Assert.True(TestImages.IsBlue(TestImages.PixelAt(image, 200, 200)));
                Assert.True(TestImages.IsRed(TestImages.PixelAt(image, 200, 500)));
                Assert.True(TestImages.IsGreen(TestImages.PixelAt(image, 10, 790)));
                break;
            case 3:
                // Rotated 180 degrees: red on the right, the marker bottom-right.
                Assert.Equal((800, 400), (result.Width, result.Height));
                Assert.True(TestImages.IsBlue(TestImages.PixelAt(image, 200, 200)));
                Assert.True(TestImages.IsRed(TestImages.PixelAt(image, 600, 200)));
                Assert.True(TestImages.IsGreen(TestImages.PixelAt(image, 790, 390)));
                break;
            case 2:
                // Mirrored horizontally: red on the right, the marker top-right.
                Assert.Equal((800, 400), (result.Width, result.Height));
                Assert.True(TestImages.IsBlue(TestImages.PixelAt(image, 200, 200)));
                Assert.True(TestImages.IsRed(TestImages.PixelAt(image, 600, 200)));
                Assert.True(TestImages.IsGreen(TestImages.PixelAt(image, 790, 10)));
                break;
            case 4:
                // Mirrored vertically: red stays on the left, the marker bottom-left.
                Assert.Equal((800, 400), (result.Width, result.Height));
                Assert.True(TestImages.IsRed(TestImages.PixelAt(image, 200, 200)));
                Assert.True(TestImages.IsBlue(TestImages.PixelAt(image, 600, 200)));
                Assert.True(TestImages.IsGreen(TestImages.PixelAt(image, 10, 390)));
                break;
            case 5:
                // Transposed: the left half is on top and the marker stays top-left.
                Assert.Equal((400, 800), (result.Width, result.Height));
                Assert.True(TestImages.IsRed(TestImages.PixelAt(image, 200, 300)));
                Assert.True(TestImages.IsBlue(TestImages.PixelAt(image, 200, 600)));
                Assert.True(TestImages.IsGreen(TestImages.PixelAt(image, 10, 10)));
                break;
            case 7:
                // Transversed: the left half is at the bottom and the marker bottom-right.
                Assert.Equal((400, 800), (result.Width, result.Height));
                Assert.True(TestImages.IsBlue(TestImages.PixelAt(image, 200, 200)));
                Assert.True(TestImages.IsRed(TestImages.PixelAt(image, 200, 500)));
                Assert.True(TestImages.IsGreen(TestImages.PixelAt(image, 390, 790)));
                break;
        }
        AssertCleanStaticWebp(result.Optimized);
        AssertCleanStaticWebp(result.Thumbnail!);
    }

    [Fact]
    public void Output_is_static_lossy_webp_at_quality_85()
    {
        var input = TestImages.Jpeg(1200, 800, orientation: 1);
        using var rendered = ImageProcessor.Render(input, ImageRules.BoundsFor(ImagePurposes.Video));
        var encoded = ImageProcessor.Encode(rendered);

        Assert.Equal(Reference(rendered, 85), encoded);
        Assert.NotEqual(Reference(rendered, 80), encoded);
        Assert.NotEqual(Reference(rendered, 90), encoded);
        Assert.Equal(ImageRules.WebpQuality, 85);
        AssertCleanStaticWebp(encoded);
        Assert.Contains("VP8 ", TestImages.WebpChunks(encoded));

        static byte[] Reference(SKBitmap bitmap, int quality)
        {
            using var pixmap = new SKPixmap(bitmap.Info.WithColorSpace(null), bitmap.GetPixels(), bitmap.RowBytes);
            using var data = pixmap.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, quality))!;
            return data.ToArray();
        }
    }

    [Fact]
    public void Png_and_webp_inputs_are_accepted()
    {
        var png = ImageProcessor.Process(TestImages.Png(640, 480), ImageRules.BoundsFor(ImagePurposes.Video), null);
        Assert.Equal((640, 480), (png.Width, png.Height));
        var webp = ImageProcessor.Process(TestImages.Webp(640, 480), ImageRules.BoundsFor(ImagePurposes.Video), null);
        Assert.Equal((640, 480), (webp.Width, webp.Height));
    }

    [Fact]
    public void Gif_inputs_become_static_webp()
    {
        // A 1 × 1 GIF89a whose only pixel uses palette entry 0, red.
        byte[] gif =
        [
            0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x21, 0xF9, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
            0x02, 0x02, 0x44, 0x01, 0x00, 0x3B,
        ];
        var result = ImageProcessor.Process(gif, ImageRules.BoundsFor(ImagePurposes.Video), ImageRules.Thumbnail);
        Assert.Equal((1, 1), (result.Width, result.Height));
        Assert.True(TestImages.IsRed(TestImages.PixelAt(result.Optimized, 0, 0)));
        Assert.DoesNotContain("ANIM", TestImages.WebpChunks(result.Optimized));
    }

    [Fact]
    public void An_animated_gif_keeps_its_first_frame_as_static_webp()
    {
        var gif = TestImages.AnimatedGif(64, 48, new(0, 0, 64, 48, 1), new(0, 0, 64, 48, 2));
        Assert.Equal(2, TestImages.FrameCount(gif));

        var result = ImageProcessor.Process(gif, ImageRules.BoundsFor(ImagePurposes.Video), ImageRules.Thumbnail);

        Assert.Equal((64, 48), (result.Width, result.Height));
        Assert.True(TestImages.IsRed(TestImages.PixelAt(result.Optimized, 32, 24)));
        Assert.True(TestImages.IsRed(TestImages.PixelAt(result.Thumbnail!, 32, 24)));
        Assert.True(TestImages.FrameCount(result.Optimized) < 2, "Skia reports no frames or one frame for a static image.");
        AssertCleanStaticWebp(result.Optimized);
        AssertCleanStaticWebp(result.Thumbnail!);
    }

    [Fact]
    public void An_animated_webp_keeps_its_first_frame_as_static_webp()
    {
        var webp = TestImages.AnimatedWebp(64, 48, (0, 0, 64, 48, new SKColor(220, 20, 20)), (0, 0, 64, 48, new SKColor(20, 20, 220)));
        Assert.Equal(2, TestImages.FrameCount(webp));
        Assert.Contains("ANMF", TestImages.WebpChunks(webp));

        var result = ImageProcessor.Process(webp, ImageRules.BoundsFor(ImagePurposes.Video), ImageRules.Thumbnail);

        Assert.Equal((64, 48), (result.Width, result.Height));
        Assert.True(TestImages.IsRed(TestImages.PixelAt(result.Optimized, 32, 24)));
        Assert.True(TestImages.FrameCount(result.Optimized) < 2, "Skia reports no frames or one frame for a static image.");
        AssertCleanStaticWebp(result.Optimized);
        AssertCleanStaticWebp(result.Thumbnail!);
    }

    [Fact]
    public void A_first_frame_smaller_than_the_canvas_gives_the_same_transparent_surroundings_every_time()
    {
        // The first frame covers only the centre; the second covers everything. Nothing outside the first frame may
        // depend on memory left over from earlier work, or identical uploads would differ and leak process memory.
        var gif = TestImages.AnimatedGif(64, 48, new(16, 12, 32, 24, 1), new(0, 0, 64, 48, 2));
        var webp = TestImages.AnimatedWebp(64, 48, (16, 12, 32, 24, new SKColor(220, 20, 20)), (0, 0, 64, 48, new SKColor(20, 20, 220)));
        foreach (var input in new[] { gif, webp })
        {
            var digests = new HashSet<string>(StringComparer.Ordinal);
            for (var attempt = 0; attempt < 5; attempt++)
            {
                // Leave noise in freed native memory between attempts.
                using (var noise = new SKBitmap(new SKImageInfo(64, 48, SKColorType.Rgba8888, SKAlphaType.Premul)))
                {
                    noise.Erase(new SKColor(10, 200, 30, 255));
                }
                digests.Add(ImageProcessor.Process(input, ImageRules.BoundsFor(ImagePurposes.Video), null).Sha256);
            }
            var result = ImageProcessor.Process(input, ImageRules.BoundsFor(ImagePurposes.Video), null);
            Assert.Single(digests);
            Assert.Equal((64, 48), (result.Width, result.Height));
            Assert.True(TestImages.IsRed(TestImages.PixelAt(result.Optimized, 32, 24)));
            Assert.Equal(0, TestImages.PixelAt(result.Optimized, 2, 2).Alpha);
            Assert.Equal(0, TestImages.PixelAt(result.Optimized, 61, 45).Alpha);
        }
    }

    [Theory]
    [InlineData(8000, 8000)]
    [InlineData(30_001, 1)]
    public void Images_over_the_pixel_or_side_limit_are_rejected_before_decoding(int width, int height)
    {
        // A small PNG whose header claims a larger size: the check needs only the header.
        var png = TestImages.Png(4, 4);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        var crc = Crc32(png.AsSpan(12, 17));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), crc);

        var error = Assert.Throws<MetashareException>(() => ImageProcessor.Process(png, ImageRules.BoundsFor(ImagePurposes.Video), null));
        Assert.Equal("image_dimensions", error.Code);
        Assert.Equal("This image is too large to process. Use at most 60 megapixels and 30000 pixels per side.", error.Message);
    }

    [Fact]
    public void Files_that_are_not_images_are_rejected()
    {
        var error = Assert.Throws<MetashareException>(() =>
            ImageProcessor.Process(Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"), ImageRules.BoundsFor(ImagePurposes.Video), null));
        Assert.Equal("unsupported_image_type", error.Code);
        Assert.Equal(ErrorKind.Validation, error.Kind);
    }

    [Fact]
    public void Truncated_images_are_rejected()
    {
        var jpeg = TestImages.Jpeg(800, 600);
        var error = Assert.Throws<MetashareException>(() =>
            ImageProcessor.Process(jpeg[..(jpeg.Length / 2)], ImageRules.BoundsFor(ImagePurposes.Video), null));
        Assert.Equal("invalid_image", error.Code);
    }

    [Fact]
    public void Bounds_keep_the_aspect_ratio_without_cropping()
    {
        Assert.Equal((2560, 1440), new ImageBounds(2560, 2560).Fit(3840, 2160));
        Assert.Equal((400, 225), new ImageBounds(400, 400).Fit(2560, 1440));
        Assert.Equal((1, 400), new ImageBounds(400, 400).Fit(10, 30000));
        Assert.Equal((100, 50), new ImageBounds(400, 400).Fit(100, 50));
    }

    [Fact]
    public void Object_keys_are_derived_from_the_digest_and_parsed_back()
    {
        var sha = new string('a', 62) + "0f";
        Assert.Equal($"images/aa/{sha}.webp", ImageKeys.Image(sha));
        Assert.Equal($"thumbnails/aa/{sha}.webp", ImageKeys.Thumbnail(sha));
        Assert.Equal(sha, ImageKeys.DigestOf(ImageKeys.Image(sha)));
        Assert.Equal(sha, ImageKeys.DigestOf(ImageKeys.Thumbnail(sha)));
        Assert.Null(ImageKeys.DigestOf($"images/bb/{sha}.webp"));
        Assert.Null(ImageKeys.DigestOf("images/aa/readme.txt"));
        Assert.Null(ImageKeys.DigestOf("metashare-verification/x.txt"));
    }

    /// <summary>The CRC-32 of a PNG chunk's type and data.</summary>
    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }
        return ~crc;
    }

    /// <summary>A plain RIFF WebP without animation, EXIF, XMP, or ICC chunks, and without the EXIF camera make anywhere.</summary>
    private static void AssertCleanStaticWebp(byte[] webp)
    {
        var chunks = TestImages.WebpChunks(webp);
        Assert.DoesNotContain("ANIM", chunks);
        Assert.DoesNotContain("ANMF", chunks);
        Assert.DoesNotContain("EXIF", chunks);
        Assert.DoesNotContain("XMP ", chunks);
        Assert.DoesNotContain("ICCP", chunks);
        Assert.Equal(-1, webp.AsSpan().IndexOf(Encoding.ASCII.GetBytes(TestImages.CameraMake)));
    }
}
