namespace AstroCounter.Core.Library;

using System.Security.Cryptography;
using System.Text;
using AstroCounter.Core.Astrometry;

/// <summary>
/// Says what a result of the whole map was made from. As long as the key is the same, the kept result is exactly what
/// working it out again would give.
/// </summary>
public static class MapKey
{
    /// <summary>To be raised when the map is drawn or its tones are levelled in another way.</summary>
    public const int DrawingVersion = 4;

    /// <summary>For the stars of the visible photos, each counted once. Null while one of them has no count.</summary>
    public static string? ForCount(IReadOnlyList<MosaicPanel> panels, WcsMatrix? canvas, EquirectangularProjection? projection)
    {
        var visible = panels.Select((p, i) => (Panel: p, Layer: i)).Where(p => p.Panel.IsVisible).ToList();
        if (visible.Count == 0 || visible.Exists(p => p.Panel.CountedStars == null)) return null;
        var counts = visible.AsParallel().AsOrdered().Select(p => Hash(to => StarData.Write(to, p.Panel.CountedStars!))).ToList();
        return Key(to =>
        {
            to.Write("count");
            to.Write(MosaicStarCounter.MergingVersion);
            Write(to, canvas);
            Write(to, projection);
            to.Write(panels.Count);
            for (int i = 0; i < visible.Count; i++)
            {
                WritePlace(to, visible[i].Panel);
                to.Write(visible[i].Layer);
                to.Write(counts[i]);
            }
        });
    }

    /// <summary>For the picture of the map: every photo with its place, its light and its layer.</summary>
    /// <param name="photos">The drawn photos from bottom to top, with the state of the file each was read from.</param>
    /// <param name="projection">The canvas.</param>
    /// <param name="harmonize">Whether the tones are levelled.</param>
    /// <param name="softEdges">Whether the seams are blended.</param>
    public static string? ForPicture(
        IReadOnlyList<(MosaicPanel Panel, FileStamp? Stamp)> photos, EquirectangularProjection? projection, bool harmonize, bool softEdges)
    {
        if (projection == null || photos.Count == 0 || photos.Any(p => p.Stamp == null)) return null;
        return Key(to =>
        {
            to.Write("picture");
            to.Write(DrawingVersion);
            Write(to, projection);
            to.Write(harmonize);
            to.Write(softEdges);
            foreach (var (p, stamp) in photos)
            {
                WritePlace(to, p);
                to.Write(p.FilePath ?? "");
                to.Write(stamp!.Length);
                to.Write(stamp.ModifiedUtc.Ticks);
                foreach (double v in (double[])[p.Opacity, p.Brightness, p.Exposure, p.Contrast, p.Vignette, p.Denoise, p.FeatherFraction]) to.Write(v);
                to.Write(p.UseFeatheredBlending);
                to.Write((int)p.OverlappingEdges);
            }
        });
    }

    private static void WritePlace(BinaryWriter to, MosaicPanel p)
    {
        to.Write(p.Id);
        to.Write(p.Width);
        to.Write(p.Height);
        to.Write(p.IsSolved);
        Write(to, p.Wcs);
    }

    private static void Write(BinaryWriter to, WcsMatrix? w)
    {
        to.Write(w != null);
        if (w == null) return;
        foreach (double v in (double[])[w.CenterCoordinates.RaDegrees, w.CenterCoordinates.DecDegrees, w.ReferencePixelX, w.ReferencePixelY,
            w.PixelScaleArcsec, w.RotationDegrees, w.ImageWidth, w.ImageHeight, w.RadialDistortionK1, w.RadialDistortionK2, (int)w.Projection])
        {
            to.Write(v);
        }

        to.Write(w.IsFlippedHorizontally);
        foreach (double v in w.SplineWarp?.ToData() ?? []) to.Write(v);
    }

    private static void Write(BinaryWriter to, EquirectangularProjection? p)
    {
        to.Write(p != null);
        if (p == null) return;
        foreach (double v in (double[])[p.CenterRaDeg, p.RaSpanDeg, p.DecMinDeg, p.DecMaxDeg, p.CanvasWidth, p.CanvasHeight]) to.Write(v);
    }

    private static byte[] Hash(Action<BinaryWriter> write)
    {
        using var memory = new MemoryStream();
        using (var writer = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true)) write(writer);
        return SHA256.HashData(memory.GetBuffer().AsSpan(0, (int)memory.Length));
    }

    private static string Key(Action<BinaryWriter> write) => Convert.ToHexString(Hash(write));
}
