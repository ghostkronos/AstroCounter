namespace AstroCounter.Core.Library;

using SkiaSharp;

/// <summary>Recognises files that are probably many frames of one shooting session, to offer combining them.</summary>
public static class FrameSeries
{
    public const int MinFrames = 5;
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(10);

    /// <summary>
    /// True when all files are of one type, equally large and written shortly after each other. Only a reason to
    /// ask: the panels of a mosaic look the same from outside.
    /// </summary>
    public static bool LooksLikeOne(IReadOnlyList<string> paths)
    {
        if (paths.Count < MinFrames) return false;
        try
        {
            if (paths.Select(p => Path.GetExtension(p).ToLowerInvariant()).Distinct().Count() != 1) return false;

            var times = paths.Select(File.GetLastWriteTimeUtc).Order().ToList();
            if (times.Zip(times.Skip(1), (a, b) => b - a).Any(pause => pause > LongestPause)) return false;

            // Formats whose header cannot be read here (FITS, DNG, TIFF) count as equal.
            return paths.Select(PictureSize).OfType<SKSizeI>().Distinct().Take(2).Count() <= 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static SKSizeI? PictureSize(string path)
    {
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec == null) return null;
        var size = codec.Info.Size;
        return Processing.PictureOrientation.SwapsSides(codec.EncodedOrigin) ? new SKSizeI(size.Height, size.Width) : size;
    }
}
