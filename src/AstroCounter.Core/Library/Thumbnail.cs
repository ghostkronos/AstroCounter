namespace AstroCounter.Core.Library;

using SkiaSharp;

/// <summary>Small pictures for the photo list, so that it does not need the big files again.</summary>
public static class Thumbnail
{
    public const int LongestSide = 480;

    public static byte[] Make(SKBitmap picture)
    {
        double scale = Math.Min(1.0, LongestSide / (double)Math.Max(picture.Width, picture.Height));
        // Averages over the pixels left out; single stars would vanish otherwise.
        using var small = picture.Resize(
            new SKImageInfo(Math.Max(1, (int)Math.Round(picture.Width * scale)), Math.Max(1, (int)Math.Round(picture.Height * scale))),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var image = SKImage.FromBitmap(small ?? picture);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }
}
