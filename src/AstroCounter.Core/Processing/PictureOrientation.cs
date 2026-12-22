namespace AstroCounter.Core.Processing;

using System;
using System.IO;
using SkiaSharp;

/// <summary>
/// Phones and cameras store an upright shot lying on its side, with a note on how to turn it. Every other program
/// follows the note, so the app has to as well.
/// </summary>
public static class PictureOrientation
{
    /// <summary>How the picture in this file has to be turned; TopLeft when not at all or when it cannot be told.</summary>
    public static SKEncodedOrigin Of(string? path)
    {
        // Raw, FITS and TIFF files are turned by their own readers.
        if (string.IsNullOrEmpty(path) || Path.GetExtension(path).ToLowerInvariant() is ".dng" or ".tif" or ".tiff" or ".fits" or ".fit" or ".fts")
        {
            return SKEncodedOrigin.TopLeft;
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var codec = SKCodec.Create(stream);
            return codec?.EncodedOrigin is { } origin && Enum.IsDefined(origin) ? origin : SKEncodedOrigin.TopLeft;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return SKEncodedOrigin.TopLeft;
        }
    }

    public static bool SwapsSides(SKEncodedOrigin origin) => origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    /// <summary>The upright picture. Takes over <paramref name="picture"/>: it is given back unchanged or disposed.</summary>
    internal static SKBitmap StandUp(SKBitmap picture, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return picture;
        float w = picture.Width, h = picture.Height;
        var turn = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            _ => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        };
        bool swaps = SwapsSides(origin);
        using (picture)
        {
            var upright = new SKBitmap(new SKImageInfo(swaps ? picture.Height : picture.Width, swaps ? picture.Width : picture.Height, picture.ColorType, picture.AlphaType));
            using var canvas = new SKCanvas(upright);
            using var paint = new SKPaint { BlendMode = SKBlendMode.Src, IsAntialias = false };
            canvas.SetMatrix(turn);
            canvas.DrawBitmap(picture, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest), paint);
            canvas.Flush();
            return upright;
        }
    }
}
