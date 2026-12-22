namespace AstroCounter.Core.Processing;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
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

            // Brightened while there are still 65536 steps: with the 256 of a finished picture the faint stars are gone.
            double power = DarkPhoto.Power(MiddleGreen(image));
            if (power < 1.0) image.Evaluate(Channels.RGB, EvaluateOperator.Pow, power);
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

    private static double MiddleGreen(MagickImage image)
    {
        const int rows = 48;
        using var pixels = image.GetPixelsUnsafe();
        var values = new List<ushort>();
        for (int i = 0; i < rows; i++)
        {
            var row = pixels.ToShortArray(0, (int)((i + 0.5) * image.Height / rows), image.Width, 1, PixelMapping.RGB);
            for (int k = 1; row != null && k < row.Length; k += 21) values.Add(row[k]);
        }

        values.Sort();
        return values.Count == 0 ? 1.0 : values[values.Count / 2] / 65535.0;
    }

    /// <summary>A DNG is a TIFF file that names its DNG version in the first directory.</summary>
    internal static bool IsDng(string filePath)
    {
        const int dngVersion = 50706;
        try
        {
            using var file = File.OpenRead(filePath);
            var head = new byte[8];
            if (file.ReadAtLeast(head, 8, throwOnEndOfStream: false) < 8 || head[0] != head[1] || head[0] is not ((byte)'I' or (byte)'M')) return false;
            bool little = head[0] == 'I';
            int Short(ReadOnlySpan<byte> b) => little ? BinaryPrimitives.ReadUInt16LittleEndian(b) : BinaryPrimitives.ReadUInt16BigEndian(b);
            if (Short(head.AsSpan(2)) != 42) return false;

            file.Position = little ? BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)) : BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(4));
            var entry = new byte[12];
            if (file.ReadAtLeast(entry.AsSpan(0, 2), 2, throwOnEndOfStream: false) < 2) return false;
            for (int left = Short(entry); left > 0; left--)
            {
                if (file.ReadAtLeast(entry, 12, throwOnEndOfStream: false) < 12) return false;
                if (Short(entry) == dngVersion) return true;
            }

            return false;
        }
        catch (IOException)
        {
            return false;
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
