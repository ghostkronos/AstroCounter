namespace AstroCounter.Core.Processing;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using AstroCounter.Core.Stacking;
using SkiaSharp;

/// <summary>
/// How a photo is shown and saved. The file and the star count never depend on it.
/// </summary>
/// <param name="Brightness">-100 to 100.</param>
/// <param name="Exposure">Midtones, 0.2 to 3.</param>
/// <param name="Contrast">0.5 to 2.5.</param>
/// <param name="Vignette">How much of the darkening towards the corners is taken away, 0 to 100.</param>
/// <param name="Denoise">How much of the grain is smoothed, 0 to 100.</param>
public readonly record struct PhotoLook(double Brightness = 0, double Exposure = 1, double Contrast = 1, double Vignette = 0, double Denoise = 0)
{
    public static PhotoLook Original => new(0, 1, 1);
    public bool HasTone => Math.Abs(Brightness) >= 0.5 || Math.Abs(Exposure - 1.0) >= 0.01 || Math.Abs(Contrast - 1.0) >= 0.01;
    public bool HasCleaning => Vignette >= 0.5 || Denoise >= 0.5;
    public bool IsOriginal => !HasTone && !HasCleaning;

    /// <summary>A new picture with everything applied: first the lens, then the grain, then the light.</summary>
    public SKBitmap Apply(SKBitmap source)
    {
        if (!HasCleaning) return ImagePreprocessor.ApplyDisplayToneAdjustment(source, Brightness, Exposure, Contrast);
        var cleaned = Clean(source);
        if (!HasTone) return cleaned;
        using (cleaned) return ImagePreprocessor.ApplyDisplayToneAdjustment(cleaned, Brightness, Exposure, Contrast);
    }

    /// <summary>Only the slow part: corners and grain. Always a new picture.</summary>
    public SKBitmap Clean(SKBitmap source)
    {
        var picture = source.Copy(SKColorType.Bgra8888) ?? throw new OutOfMemoryException();
        if (Vignette >= 0.5) LensShading.Correct(picture, Math.Min(1.0, Vignette / 100.0));
        if (Denoise >= 0.5) GrainFilter.Smooth(picture, Math.Min(1.0, Denoise / 100.0));
        return picture;
    }
}

/// <summary>Takes away the darkening towards the corners of a finished picture.</summary>
public static class LensShading
{
    private const int Cells = 24;
    private const double MaxGain = 3.5;

    // Used where the sky is too dark to show the shape: a plain wide-angle lens, a third less light in the corners.
    private static readonly double[] CommonLens = [-0.28, -0.12, 0.0];

    /// <summary>Brightens the corners in place. The middle of the picture stays as it is.</summary>
    /// <param name="picture">BGRA.</param>
    /// <param name="amount">0 to 1; 1 makes the sky even.</param>
    public static unsafe void Correct(SKBitmap picture, double amount)
    {
        int w = picture.Width, h = picture.Height, stride = picture.RowBytes;
        var shade = Measure(picture) ?? CommonLens;
        double half = Math.Sqrt(((double)w * w) + ((double)h * h)) / 2;
        // By the square of the distance from the middle, in 8.8 fixed point.
        var gain = new int[1025];
        for (int i = 0; i < gain.Length; i++) gain[i] = (int)Math.Round(256 * Gain(shade, i / 1024.0, amount));
        byte* start = (byte*)picture.GetPixels();
        Parallel.For(0, h, y =>
        {
            byte* p = start + ((long)y * stride);
            double v = (y + 0.5 - (h / 2.0)) / half, vv = v * v;
            for (int x = 0; x < w; x++, p += 4)
            {
                double u = (x + 0.5 - (w / 2.0)) / half;
                int g = gain[Math.Min(1024, (int)(1024 * ((u * u) + vv)))];
                int b = (p[0] * g) + 128 >> 8, gr = (p[1] * g) + 128 >> 8, r = (p[2] * g) + 128 >> 8;
                int max = Math.Max(b, Math.Max(gr, r));
                if (max > 255)
                {
                    // A bright star keeps its colour instead of turning white.
                    b = b * 255 / max;
                    gr = gr * 255 / max;
                    r = r * 255 / max;
                }

                (p[0], p[1], p[2]) = ((byte)b, (byte)gr, (byte)r);
            }
        });
    }

    private static double Gain(double[] shade, double r, double amount) =>
        Math.Clamp(Math.Exp(-amount * r * (shade[0] + (r * (shade[1] + (r * shade[2]))))), 0.8, MaxGain);

    /// <summary>The shape of the shading from the sky between the stars; null when there is none to see.</summary>
    internal static unsafe double[]? Measure(SKBitmap picture)
    {
        int w = picture.Width, h = picture.Height, stride = picture.RowBytes;
        int cw = w / Cells, ch = h / Cells;
        if (cw < 4 || ch < 4) return null;
        double half = Math.Sqrt(((double)w * w) + ((double)h * h)) / 2;
        int stepX = Math.Max(1, cw / 16), stepY = Math.Max(1, ch / 16);
        var points = new List<(double U, double V, double Z)>();
        var cell = new float[((cw / stepX) + 1) * ((ch / stepY) + 1)];
        byte* start = (byte*)picture.GetPixels();
        for (int cy = 0; cy < Cells; cy++)
        {
            for (int cx = 0; cx < Cells; cx++)
            {
                int n = 0;
                for (int y = cy * ch; y < (cy + 1) * ch; y += stepY)
                {
                    byte* row = start + ((long)y * stride);
                    for (int x = cx * cw; x < (cx + 1) * cw; x += stepX)
                    {
                        byte* p = row + (x * 4);
                        // The empty border of a combined picture says nothing about the lens.
                        if ((p[0] | p[1] | p[2]) != 0) cell[n++] = (0.25f * p[2]) + (0.5f * p[1]) + (0.25f * p[0]);
                    }
                }

                if (n < 8) continue;
                float level = Selection.Nth(cell.AsSpan(0, n), n * 2 / 5);
                points.Add((((cx + 0.5) * cw - (w / 2.0)) / half, ((cy + 0.5) * ch - (h / 2.0)) / half, level));
            }
        }

        if (points.Count < 200 || points.Count(p => p.Z < 3) > points.Count / 10) return null;
        var fit = AutoStretch.FitSurface(points.Where(p => p.Z >= 1).Select(p => (p.U, p.V, Math.Log(p.Z))).ToList(), AutoStretch.ShadingTerms);
        if (fit == null) return null;
        double[] shade = [fit[5], fit[6], fit[7]];
        // Corners brighter than the middle are light pollution, not the lens.
        return shade[0] + shade[1] + shade[2] < -0.02 ? shade : null;
    }
}

/// <summary>
/// Smooths the grain of a finished picture. The picture is taken apart into details of growing size; details no
/// stronger than the grain are faded out and everything clearly above it, stars above all, is left untouched.
/// </summary>
public static class GrainFilter
{
    private const int Scales = 4;

    // How far the filter looks: 2 * (1 + 2 + 4 + 8).
    private const int Reach = 30;
    private const int StripRows = 128;

    public static unsafe void Smooth(SKBitmap picture, double amount)
    {
        int w = picture.Width, h = picture.Height, stride = picture.RowBytes;
        if (w < 16 || h < 16 || amount <= 0) return;
        byte* start = (byte*)picture.GetPixels();
        var grain = MeasureGrain(start, w, h, stride);
        var limits = new float[3, Scales];
        for (int c = 0; c < 3; c++)
        {
            for (int s = 0; s < Scales; s++)
            {
                // The eye minds coloured specks more than it misses fine colour. Coarse brightness patches may be faint nebulae.
                double strength = c > 0 ? 5.5 : s < 2 ? 3.6 : 2.4;
                limits[c, s] = (float)(strength * amount * grain[c, s]);
            }
        }

        // Strips are worked out from the untouched picture and written back once their neighbours no longer need it.
        int strips = (h + StripRows - 1) / StripRows;
        var original = new byte[(long)h * w * 4];
        fixed (byte* copy = original)
        {
            byte* from = copy;
            Parallel.For(0, h, y => Buffer.MemoryCopy(start + ((long)y * stride), from + ((long)y * w * 4), w * 4, w * 4));
            Parallel.For(0, strips, () => new Workspace(w), (strip, _, work) =>
            {
                int y0 = strip * StripRows, y1 = Math.Min(h, y0 + StripRows);
                int top = Math.Max(0, y0 - Reach), bottom = Math.Min(h, y1 + Reach), rows = bottom - top;
                Split(from, w, top, rows, w * 4, work.Planes);
                for (int c = 0; c < 3; c++) work.Filter(c, rows, limits);
                Join(work.Planes, w, y0 - top, y1 - y0, start + ((long)y0 * stride), stride);
                return work;
            }, _ => { });
        }
    }

    private sealed class Workspace(int w)
    {
        public readonly float[][] Planes = [New(w), New(w), New(w)];
        private readonly float[] _smooth = New(w), _across = New(w), _sum = New(w);
        private static float[] New(int w) => new float[w * (StripRows + (2 * Reach))];

        public void Filter(int plane, int rows, float[,] limits)
        {
            int n = rows * w;
            var from = Planes[plane];
            var (smooth, sum) = (_smooth, _sum);
            Array.Clear(sum, 0, n);
            for (int s = 0; s < Scales; s++)
            {
                Blur(from, smooth, _across, w, rows, 1 << s);
                Keep(from, smooth, sum, n, limits[plane, s]);
                (from, smooth) = (smooth, from);
            }

            var result = Planes[plane];
            if (ReferenceEquals(from, result))
            {
                for (int i = 0; i < n; i++) result[i] += sum[i];
            }
            else
            {
                for (int i = 0; i < n; i++) result[i] = from[i] + sum[i];
            }
        }
    }

    /// <summary>Adds the details to keep. One at the limit stays whole, one of half its size keeps an eighth.</summary>
    private static void Keep(float[] fine, float[] smooth, float[] sum, int n, float limit)
    {
        int i = 0;
        if (limit <= 1e-6f)
        {
            for (; i < n; i++) sum[i] += fine[i] - smooth[i];
            return;
        }

        var one = Vector<float>.One;
        var per = new Vector<float>(1f / limit);
        for (; i <= n - Vector<float>.Count; i += Vector<float>.Count)
        {
            var d = new Vector<float>(fine, i) - new Vector<float>(smooth, i);
            var share = Vector.Min(one, Vector.Abs(d) * per);
            (new Vector<float>(sum, i) + (d * share * share * share)).CopyTo(sum, i);
        }

        for (; i < n; i++)
        {
            float d = fine[i] - smooth[i], share = Math.Min(1f, Math.Abs(d) / limit);
            sum[i] += d * share * share * share;
        }
    }

    /// <summary>B3 spline smoothing with gaps between the samples, mirrored at the edges.</summary>
    private static void Blur(float[] from, float[] to, float[] across, int w, int h, int gap)
    {
        var (a, b, c) = (new Vector<float>(6f / 16f), new Vector<float>(4f / 16f), new Vector<float>(1f / 16f));
        int step = Vector<float>.Count;
        for (int y = 0; y < h; y++)
        {
            int o = y * w, edge = 2 * gap;
            int x = 0;
            for (; x < Math.Min(edge, w); x++) across[o + x] = At(from, o, x, w, gap);
            for (; x <= w - edge - step; x += step)
            {
                int i = o + x;
                var v = (a * new Vector<float>(from, i))
                    + (b * (new Vector<float>(from, i - gap) + new Vector<float>(from, i + gap)))
                    + (c * (new Vector<float>(from, i - edge) + new Vector<float>(from, i + edge)));
                v.CopyTo(across, i);
            }

            for (; x < w; x++) across[o + x] = At(from, o, x, w, gap);
        }

        for (int y = 0; y < h; y++)
        {
            int o = y * w, m1 = Mirror(y - gap, h) * w, p1 = Mirror(y + gap, h) * w, m2 = Mirror(y - (2 * gap), h) * w, p2 = Mirror(y + (2 * gap), h) * w;
            int x = 0;
            for (; x <= w - step; x += step)
            {
                var v = (a * new Vector<float>(across, o + x))
                    + (b * (new Vector<float>(across, m1 + x) + new Vector<float>(across, p1 + x)))
                    + (c * (new Vector<float>(across, m2 + x) + new Vector<float>(across, p2 + x)));
                v.CopyTo(to, o + x);
            }

            for (; x < w; x++)
            {
                to[o + x] = (6f / 16f * across[o + x]) + (4f / 16f * (across[m1 + x] + across[p1 + x])) + (1f / 16f * (across[m2 + x] + across[p2 + x]));
            }
        }
    }

    private static float At(float[] from, int o, int x, int w, int gap) =>
        (6f / 16f * from[o + x])
        + (4f / 16f * (from[o + Mirror(x - gap, w)] + from[o + Mirror(x + gap, w)]))
        + (1f / 16f * (from[o + Mirror(x - (2 * gap), w)] + from[o + Mirror(x + (2 * gap), w)]));

    private static int Mirror(int i, int n) => i < 0 ? Math.Min(n - 1, -i) : i >= n ? Math.Max(0, (2 * n) - 2 - i) : i;

    /// <summary>Brightness and two colour differences.</summary>
    private static unsafe void Split(byte* from, int w, int top, int rows, int stride, float[][] planes)
    {
        var (l, u, v) = (planes[0], planes[1], planes[2]);
        for (int y = 0; y < rows; y++)
        {
            byte* p = from + ((long)(top + y) * stride);
            for (int x = 0, i = y * w; x < w; x++, i++, p += 4)
            {
                float lum = (0.25f * p[2]) + (0.5f * p[1]) + (0.25f * p[0]);
                l[i] = lum;
                u[i] = p[0] - lum;
                v[i] = p[2] - lum;
            }
        }
    }

    private static unsafe void Join(float[][] planes, int w, int skip, int rows, byte* to, int stride)
    {
        var (l, u, v) = (planes[0], planes[1], planes[2]);
        for (int y = 0; y < rows; y++)
        {
            byte* p = to + ((long)y * stride);
            for (int x = 0, i = (skip + y) * w; x < w; x++, i++, p += 4)
            {
                float b = l[i] + u[i], r = l[i] + v[i], g = (4f * l[i] - b - r) * 0.5f;
                p[0] = (byte)Math.Clamp(b + 0.5f, 0f, 255f);
                p[1] = (byte)Math.Clamp(g + 0.5f, 0f, 255f);
                p[2] = (byte)Math.Clamp(r + 0.5f, 0f, 255f);
            }
        }
    }

    /// <summary>How strong the grain is at each size, from small pieces of the picture; stars are too few in them to count.</summary>
    private static unsafe float[,] MeasureGrain(byte* start, int w, int h, int stride)
    {
        int side = Math.Min(96, Math.Min(w, h)), across = Math.Clamp(w / side, 1, 6), down = Math.Clamp(h / side, 1, 5);
        var found = new List<float>[3, Scales];
        for (int c = 0; c < 3; c++)
        {
            for (int s = 0; s < Scales; s++) found[c, s] = [];
        }

        float[][] planes = [new float[side * side], new float[side * side], new float[side * side]];
        float[] smooth = new float[side * side], between = new float[side * side], size = new float[side * side];
        for (int k = 0; k < across * down; k++)
        {
            int x0 = across == 1 ? (w - side) / 2 : (int)((long)(w - side) * (k % across) / (across - 1));
            int y0 = down == 1 ? (h - side) / 2 : (int)((long)(h - side) * (k / across) / (down - 1));
            Split(start + (x0 * 4), side, y0, side, stride, planes);
            for (int c = 0; c < 3; c++)
            {
                var from = planes[c];
                for (int s = 0; s < Scales; s++)
                {
                    Blur(from, smooth, between, side, side, 1 << s);
                    for (int i = 0; i < size.Length; i++) size[i] = Math.Abs(from[i] - smooth[i]);
                    found[c, s].Add(Selection.Nth(size, size.Length / 2) * 1.4826f);
                    (from, smooth) = (smooth, from);
                }

                // The planes may have changed places with the spare one; they are filled anew for the next piece.
                planes[c] = from;
            }
        }

        var grain = new float[3, Scales];
        for (int c = 0; c < 3; c++)
        {
            for (int s = 0; s < Scales; s++)
            {
                var values = found[c, s].Order().ToList();
                grain[c, s] = values[values.Count / 2];
            }
        }

        return grain;
    }
}
