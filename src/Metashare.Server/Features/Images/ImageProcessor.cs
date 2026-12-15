using System.Security.Cryptography;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using SkiaSharp;

namespace Metashare.Server.Features.Images;

/// <summary>
/// An optimized image: static WebP at quality 85 inside its bounding box, and optionally its thumbnail. The digest
/// is the SHA-256 of the optimized bytes, which identifies the stored file.
/// </summary>
public sealed record ProcessedImage(byte[] Optimized, int Width, int Height, byte[]? Thumbnail, int ThumbnailWidth, int ThumbnailHeight, string Sha256)
{
    public long TotalBytes => Optimized.LongLength + (Thumbnail?.LongLength ?? 0);
}

/// <summary>
/// Turns an upload into the optimized image entirely in memory (decision record 0017). It accepts JPEG, PNG, WebP,
/// and GIF, decodes only the first frame, applies the EXIF orientation, converts to sRGB, fits the image into its
/// bounding box without cropping or upscaling, and encodes static lossy WebP at quality 85 without EXIF, XMP, or ICC
/// chunks. The thumbnail is derived from the optimized image, so a byte-identical optimized file always has the same
/// thumbnail. Nothing touches the file system. A semaphore bounds concurrent decodes, because a large upload can
/// need a few hundred megabytes of pixels.
/// </summary>
public sealed class ImageProcessor
{
    /// <summary>Formats with a scaled decoder read at most this many pixels; the others at most <see cref="MaxDecodedPixels"/>.</summary>
    public const long MaxJpegPixels = 200_000_000;

    public const long MaxDecodedPixels = 60_000_000;

    public const int MaxDimension = 30_000;

    private static readonly SemaphoreSlim Gate = new(Math.Max(1, Environment.ProcessorCount / 2));

    public async Task<ProcessedImage> ProcessAsync(byte[] input, ImageBounds bounds, ImageBounds? thumbnail, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return Process(input, bounds, thumbnail);
        }
        finally
        {
            Gate.Release();
        }
    }

    internal static ProcessedImage Process(byte[] input, ImageBounds bounds, ImageBounds? thumbnailBounds)
    {
        using var image = Render(input, bounds);
        var optimized = Encode(image);
        byte[]? thumbnail = null;
        var (tw, th) = (0, 0);
        if (thumbnailBounds is { } tb)
        {
            (tw, th) = tb.Fit(image.Width, image.Height);
            using var small = Resize(image, tw, th);
            thumbnail = Encode(small);
        }
        return new ProcessedImage(optimized, image.Width, image.Height, thumbnail, tw, th, Convert.ToHexStringLower(SHA256.HashData(optimized)));
    }

    /// <summary>Decodes, orients, converts, and resizes an upload into the pixels of the optimized image.</summary>
    internal static SKBitmap Render(byte[] input, ImageBounds bounds)
    {
        using var data = SKData.CreateCopy(input);
        using var codec = SKCodec.Create(data) ?? throw Rejected("unsupported_image_type",
            "This file is not a supported image. Upload a JPEG, PNG, WebP, or GIF image.");
        var format = codec.EncodedFormat;
        if (format is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp or SKEncodedImageFormat.Gif))
        {
            throw Rejected("unsupported_image_type", "This image format is not supported. Upload a JPEG, PNG, WebP, or GIF image.");
        }
        var (rawWidth, rawHeight) = (codec.Info.Width, codec.Info.Height);
        var maxPixels = format == SKEncodedImageFormat.Jpeg ? MaxJpegPixels : MaxDecodedPixels;
        if (rawWidth < 1 || rawHeight < 1 || rawWidth > MaxDimension || rawHeight > MaxDimension || (long)rawWidth * rawHeight > maxPixels)
        {
            throw Rejected("image_dimensions",
                $"This image is too large to process. Use at most {maxPixels / 1_000_000} megapixels and {MaxDimension} pixels per side.");
        }

        var origin = codec.EncodedOrigin;
        var transposed = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (orientedWidth, orientedHeight) = transposed ? (rawHeight, rawWidth) : (rawWidth, rawHeight);
        var (targetWidth, targetHeight) = bounds.Fit(orientedWidth, orientedHeight);
        var (rawTargetWidth, rawTargetHeight) = transposed ? (targetHeight, targetWidth) : (targetWidth, targetHeight);

        // A JPEG decodes at 1/2, 1/4, or 1/8 scale while it stays at least twice the target, which saves memory and time.
        var decode = new SKSizeI(rawWidth, rawHeight);
        if (format == SKEncodedImageFormat.Jpeg)
        {
            foreach (var scale in new[] { 0.125f, 0.25f, 0.5f })
            {
                var scaled = codec.GetScaledDimensions(scale);
                if (scaled.Width >= rawTargetWidth * 2 && scaled.Height >= rawTargetHeight * 2)
                {
                    decode = scaled;
                    break;
                }
            }
        }

        var alpha = codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        using var srgb = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(decode.Width, decode.Height, SKColorType.Rgba8888, alpha, srgb);
        using var decoded = new SKBitmap(info);
        var result = codec.GetPixels(info, decoded.GetPixels(), new SKCodecOptions(0));
        if (result != SKCodecResult.Success)
        {
            throw Rejected("invalid_image", "This image could not be read. It may be damaged or incomplete.");
        }

        using var resized = Resize(decoded, rawTargetWidth, rawTargetHeight);
        return Orient(resized, origin, targetWidth, targetHeight);
    }

    /// <summary>Encodes static lossy WebP at quality 85. The pixmap carries no color space, so no ICC chunk is written.</summary>
    internal static byte[] Encode(SKBitmap bitmap)
    {
        using var pixmap = new SKPixmap(bitmap.Info.WithColorSpace(null), bitmap.GetPixels(), bitmap.RowBytes);
        using var encoded = pixmap.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, ImageRules.WebpQuality))
            ?? throw Rejected("invalid_image", "This image could not be converted.");
        return encoded.ToArray();
    }

    private static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        var target = new SKBitmap(source.Info.WithSize(width, height));
        if (width == source.Width && height == source.Height)
        {
            source.CopyTo(target);
            return target;
        }
        if (!source.ScalePixels(target, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
        {
            target.Dispose();
            throw Rejected("invalid_image", "This image could not be resized.");
        }
        return target;
    }

    /// <summary>Applies the EXIF orientation as an exact pixel permutation into a bitmap of the oriented size.</summary>
    private static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin, int width, int height)
    {
        var target = new SKBitmap(source.Info.WithSize(width, height));
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
        {
            source.CopyTo(target);
            return target;
        }
        float w = width, h = height;
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, w, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, w, -1, 0, h, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, h, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(matrix);
        using var image = SKImage.FromBitmap(source);
        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest), paint);
        canvas.Flush();
        return target;
    }

    private static MetashareException Rejected(string code, string message) => new(ErrorKind.Validation, code, message);
}
