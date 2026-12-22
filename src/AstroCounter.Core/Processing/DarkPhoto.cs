namespace AstroCounter.Core.Processing;

using System;
using System.Collections.Generic;
using SkiaSharp;

/// <summary>Finds photos that came out so dark that nothing can be seen in them, and by how much to brighten them.</summary>
public static class DarkPhoto
{
    // Of the full range: the sky of a dark photo, and what it is brought to.
    private const double DarkSky = 0.020, GoodSky = 0.085;

    /// <summary>The power that brings a sky this dark to a normal level; 1 when it is bright enough.</summary>
    internal static double Power(double sky) => sky >= DarkSky ? 1.0 : Math.Log(GoodSky) / Math.Log(Math.Max(sky, 0.0008));

    /// <summary>
    /// The exposure setting (<see cref="PhotoLook.Exposure"/>) that makes a very dark photo visible; 1 for a photo that
    /// needs none. Black borders of combined pictures do not count.
    /// </summary>
    public static unsafe double SuggestExposure(SKBitmap picture)
    {
        using var copy = picture.ColorType == SKColorType.Bgra8888 ? null : picture.Copy(SKColorType.Bgra8888);
        var bgra = copy ?? picture;
        int stepX = Math.Max(1, bgra.Width / 200), stepY = Math.Max(1, bgra.Height / 200);
        var levels = new List<float>();
        int black = 0;
        byte* start = (byte*)bgra.GetPixels();
        for (int y = 0; y < bgra.Height; y += stepY)
        {
            byte* row = start + ((long)y * bgra.RowBytes);
            for (int x = 0; x < bgra.Width; x += stepX)
            {
                byte* p = row + (x * 4);
                float level = (0.25f * p[2]) + (0.5f * p[1]) + (0.25f * p[0]);
                if (level == 0) black++;
                else levels.Add(level);
            }
        }

        // A sky that is itself black counts, a dark frame of a picture around a normal sky does not.
        double sky = levels.Count == 0 ? 0 : levels.Count > black ? Middle(levels) : Middle(levels) / 2;
        if (levels.Count < 20) return 1.0;
        return Math.Round(Math.Clamp(1.0 / Power(sky / 255.0), 1.0, 3.0), 2);
    }

    private static double Middle(List<float> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }
}
