namespace AstroCounter.Core.Processing;

using System;
using System.IO;
using System.Runtime.InteropServices;
using ImageMagick;
using SkiaSharp;

/// <summary>
/// Develops camera and phone DNG raw files into an 8-bit BGRA bitmap using Magick.NET (LibRaw).
/// </summary>
public static class DngDecoder
{
    public static SKBitmap Decode(string filePath)
    {
        // Naming the format keeps ImageMagick from guessing it from the file's content.
        var settings = new MagickReadSettings { Format = MagickFormat.Dng };
        settings.SetDefine(MagickFormat.Dng, "use-camera-wb", "true");

        // Auto brightness stretches until 1% of pixels clip, which in a night sky turns the background
        // noise light grey and floods the star count with false detections.
        settings.SetDefine(MagickFormat.Dng, "no-auto-bright", "true");

        try
        {
            using var image = new MagickImage(new FileInfo(filePath), settings);

            // Portrait shots are stored sideways with an orientation tag.
            image.AutoOrient();
            using var pixels = image.GetPixelsUnsafe();
            byte[] bgra = pixels.ToByteArray(PixelMapping.BGRA)
                ?? throw new InvalidDataException($"DNG dosyasından piksel okunamadı: {filePath}");

            for (int i = 3; i < bgra.Length; i += 4)
            {
                bgra[i] = 255;
            }

            var bitmap = new SKBitmap((int)image.Width, (int)image.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            Marshal.Copy(bgra, 0, bitmap.GetPixels(), bgra.Length);
            return bitmap;
        }
        catch (MagickException ex)
        {
            throw new InvalidDataException($"DNG dosyası açılamadı: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Last-resort reader for anything ImageMagick understands, stretched to the full 8-bit range
    /// (float and 32-bit astro data are linear and would otherwise be nearly black). Null when it cannot read it.
    /// </summary>
    public static SKBitmap? TryDecodeAny(string filePath)
    {
        try
        {
            using var image = new MagickImage(new FileInfo(filePath));
            image.AutoOrient();
            image.AutoLevel();
            return ToBitmap(image);
        }
        catch (MagickException)
        {
            return null;
        }
    }

    private static SKBitmap ToBitmap(MagickImage image)
    {
        using var pixels = image.GetPixelsUnsafe();
        byte[] bgra = pixels.ToByteArray(PixelMapping.BGRA)
            ?? throw new InvalidDataException("Görselden piksel okunamadı.");
        for (int i = 3; i < bgra.Length; i += 4)
        {
            bgra[i] = 255;
        }

        var bitmap = new SKBitmap((int)image.Width, (int)image.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        Marshal.Copy(bgra, 0, bitmap.GetPixels(), bgra.Length);
        return bitmap;
    }
}
