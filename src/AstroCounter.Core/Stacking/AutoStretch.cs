namespace AstroCounter.Core.Stacking;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AstroCounter.Core.Processing;

/// <summary>
/// Turns the dark linear result into a picture fit for viewing. Nothing is drawn in, sharpened or denoised: the sky
/// is made neutral and every pixel is brightened by one common curve that keeps its colour.
/// </summary>
internal static class AutoStretch
{
    private const float TargetSky = 0.13f;

    public static LinearFrame Apply(LinearFrame source)
    {
        var sky = source.Planes.Select(p => SkyStats.Of(p, source.Width, source.Height)).ToArray();
        float span = Math.Max(1e-5f, 4.0f * sky.Average(s => s.Sigma));

        // Midtone curve that lifts the sky from just above black to the target level.
        float white = Math.Max(WhiteLevel(source, sky), span * 20f);
        float x = span / white;
        float m = x * (1f - TargetSky) / ((x * (1f - (2f * TargetSky))) + TargetSky);

        var result = new LinearFrame(source.Width, source.Height);
        Parallel.For(0, source.Height, y =>
        {
            Span<float> v = stackalloc float[3];
            for (int i = y * source.Width, end = i + source.Width; i < end; i++)
            {
                for (int c = 0; c < 3; c++) v[c] = Math.Max(0f, (source.Planes[c][i] - sky[c].Level + span) / white);
                float lum = (0.25f * v[0]) + (0.5f * v[1]) + (0.25f * v[2]);
                float gain = lum > 1e-9f ? Curve(Math.Min(1f, lum), m) / lum : 0f;
                for (int c = 0; c < 3; c++) v[c] *= gain;

                // Too bright for its colour: fade towards white just enough to fit.
                float max = Math.Max(v[0], Math.Max(v[1], v[2]));
                if (max > 1f)
                {
                    float grey = Math.Min(1f, lum * gain);
                    float keep = max - grey > 1e-6f ? (1f - grey) / (max - grey) : 0f;
                    for (int c = 0; c < 3; c++) v[c] = grey + ((v[c] - grey) * keep);
                }

                for (int c = 0; c < 3; c++) result.Planes[c][i] = v[c];
            }
        });
        return result;
    }

    private static float Curve(float x, float m) => (m - 1f) * x / ((((2f * m) - 1f) * x) - m);

    private static float WhiteLevel(LinearFrame f, (float Level, float Sigma)[] sky)
    {
        int n = f.Width * f.Height;
        int step = Math.Max(1, n / 400_000);
        var sample = new List<float>((n / step) + 1);
        for (int i = 0; i < n; i += step)
        {
            sample.Add(Math.Max(
                f.Planes[0][i] - sky[0].Level,
                Math.Max(f.Planes[1][i] - sky[1].Level, f.Planes[2][i] - sky[2].Level)));
        }

        sample.Sort();
        return sample[(int)((sample.Count - 1) * 0.9998)];
    }

    /// <summary>
    /// Evens out the sky: undoes the darkening towards the corners (a property of the lens, so stars get brighter
    /// there too) and subtracts the smooth glow of light pollution or the Moon. Both are fitted to the sky between
    /// the stars and bend only gently, so small objects stay; a Milky Way filling the frame can lose contrast.
    /// </summary>
    public static void RemoveGradient(LinearFrame f, bool correctVignette) => ApplySky(f, FitSky(f, correctVignette));

    /// <summary>Measures the shading and the glow without changing the photo.</summary>
    public static SkyShape FitSky(LinearFrame f, bool correctVignette)
    {
        double half = Math.Sqrt(((double)f.Width * f.Width) + ((double)f.Height * f.Height)) / 2;
        var shape = new SkyShape();
        Parallel.For(0, 3, c =>
        {
            var points = SampleSky(f, f.Planes[c], half);

            // Only a sky brighter than black shows the shape of the lens shading.
            if (correctVignette && points.Min(p => p.Z) > 0.002)
            {
                var shading = FitSurface(points.Select(p => (p.U, p.V, Z: Math.Log(p.Z))).ToList(), ShadingTerms);
                if (shading != null)
                {
                    Array.Copy(shading, 5, shape.Shade[c], 0, 3);
                    points = points.Select(p => (p.U, p.V, p.Z / SkyShape.ShadeAt(shape.Shade[c], (p.U * p.U) + (p.V * p.V)))).ToList();
                }
            }

            var glow = FitSurface(points, GlowTerms);
            if (glow == null) return;
            glow[0] -= points.Average(p => Evaluate(glow, GlowTerms(p.U, p.V)));
            shape.Glow[c] = glow;
        });
        return shape;
    }

    public static void ApplySky(LinearFrame f, SkyShape shape)
    {
        double half = Math.Sqrt(((double)f.Width * f.Width) + ((double)f.Height * f.Height)) / 2;
        for (int c = 0; c < 3; c++)
        {
            var plane = f.Planes[c];
            var (shade, glow) = (shape.Shade[c], shape.Glow[c]);
            bool shaded = shade.Any(v => v != 0);
            Parallel.For(0, f.Height, y =>
            {
                double v = (y + 0.5 - (f.Height / 2.0)) / half, v2 = v * v;

                // Along one row the glow is a plain polynomial in u.
                double g0 = glow[0] + (glow[2] * v) + (glow[5] * v2) + (glow[9] * v2 * v) + (glow[14] * v2 * v2);
                double g1 = glow[1] + (glow[4] * v) + (glow[8] * v2) + (glow[13] * v2 * v);
                double g2 = glow[3] + (glow[7] * v) + (glow[12] * v2), g3 = glow[6] + (glow[11] * v), g4 = glow[10];
                for (int x = 0, i = y * f.Width; x < f.Width; x++, i++)
                {
                    double u = (x + 0.5 - (f.Width / 2.0)) / half;
                    float value = plane[i];
                    if (shaded) value /= (float)SkyShape.ShadeAt(shade, (u * u) + v2);
                    plane[i] = value - (float)(g0 + (u * (g1 + (u * (g2 + (u * (g3 + (u * g4))))))));
                }
            });
        }
    }

    /// <summary>
    /// Takes faint tints out of the empty sky, such as green or purple patches a phone lens leaves behind. Only the
    /// colour is touched, never the brightness, and only as far as it is weaker than the grain of the picture: the
    /// colour of a nebula that clearly stands out stays.
    /// </summary>
    public static void NeutraliseSky(LinearFrame f)
    {
        const int cells = 24;
        int w = f.Width, h = f.Height, cw = (w + cells - 1) / cells, ch = (h + cells - 1) / cells;
        if (cw < 24 || ch < 24) return;
        float limit = 1.5f * f.Planes.Average(p => SkyStats.Of(p, w, h).Sigma);
        var mesh = new float[3][];
        Parallel.For(0, 3, c =>
        {
            var plane = f.Planes[c];
            var values = new float[cells * cells];
            var cell = new float[((cw + 2) / 3) * ((ch + 2) / 3)];
            for (int k = 0; k < values.Length; k++)
            {
                int n = 0, x0 = (k % cells) * cw, y0 = (k / cells) * ch;
                for (int y = y0; y < Math.Min(h, y0 + ch); y += 3)
                {
                    for (int x = x0; x < Math.Min(w, x0 + cw); x += 3) cell[n++] = plane[(y * w) + x];
                }

                values[k] = n == 0 ? float.NaN : Selection.Nth(cell.AsSpan(0, n), n * 2 / 5);
            }

            // Smoothed, so that single bright objects do not leave a mark; cells beyond the edge do not count.
            mesh[c] = new float[values.Length];
            for (int k = 0; k < values.Length; k++)
            {
                float sum = 0f, total = 0f;
                for (int y = Math.Max(0, (k / cells) - 2); y <= Math.Min(cells - 1, (k / cells) + 2); y++)
                {
                    for (int x = Math.Max(0, (k % cells) - 2); x <= Math.Min(cells - 1, (k % cells) + 2); x++)
                    {
                        float v = values[(y * cells) + x];
                        if (float.IsNaN(v)) continue;
                        int dx = x - (k % cells), dy = y - (k / cells);
                        float share = MathF.Exp(-((dx * dx) + (dy * dy)) / 1.5f);
                        sum += v * share;
                        total += share;
                    }
                }

                mesh[c][k] = total > 0f ? sum / total : 0f;
            }

            float middle = Selection.Nth((float[])mesh[c].Clone(), mesh[c].Length / 2);
            for (int k = 0; k < values.Length; k++) mesh[c][k] -= middle;
        });

        for (int k = 0; k < cells * cells; k++)
        {
            float lum = (0.25f * mesh[0][k]) + (0.5f * mesh[1][k]) + (0.25f * mesh[2][k]);
            for (int c = 0; c < 3; c++) mesh[c][k] = limit * MathF.Tanh((mesh[c][k] - lum) / limit);
        }

        Parallel.For(0, h, y =>
        {
            float v = Math.Clamp(((y + 0.5f) / ch) - 0.5f, 0f, cells - 1.001f);
            int r = (int)v;
            float fv = v - r;
            for (int x = 0, i = y * w; x < w; x++, i++)
            {
                float u = Math.Clamp(((x + 0.5f) / cw) - 0.5f, 0f, cells - 1.001f);
                int k = (r * cells) + (int)u;
                float fu = u - (int)u;
                for (int c = 0; c < 3; c++)
                {
                    var m = mesh[c];
                    f.Planes[c][i] -= ((1f - fv) * (((1f - fu) * m[k]) + (fu * m[k + 1]))) + (fv * (((1f - fu) * m[k + cells]) + (fu * m[k + cells + 1])));
                }
            }
        });
    }

    private static double[] GlowTerms(double u, double v) =>
    [
        1, u, v, u * u, u * v, v * v, u * u * u, u * u * v, u * v * v, v * v * v,
        u * u * u * u, u * u * u * v, u * u * v * v, u * v * v * v, v * v * v * v,
    ];

    internal static double[] ShadingTerms(double u, double v)
    {
        double r = (u * u) + (v * v);
        return [1, u, v, u * v, (u * u) - (v * v), r, r * r, r * r * r];
    }

    /// <summary>Sky brightness on a coarse grid; positions run from -1 to 1 along the diagonal.</summary>
    private static List<(double U, double V, double Z)> SampleSky(LinearFrame f, float[] plane, double half)
    {
        const int cells = 24;
        int cw = Math.Max(8, f.Width / cells), ch = Math.Max(8, f.Height / cells);
        var points = new List<(double, double, double)>();
        var cell = new float[((cw + 2) / 3) * ((ch + 2) / 3)];
        for (int y = 0; y + ch <= f.Height; y += ch)
        {
            for (int x = 0; x + cw <= f.Width; x += cw)
            {
                int n = 0;
                for (int yy = y; yy < y + ch; yy += 3)
                {
                    for (int xx = x; xx < x + cw; xx += 3) cell[n++] = plane[(yy * f.Width) + xx];
                }

                points.Add(((x + (cw / 2.0) - (f.Width / 2.0)) / half, (y + (ch / 2.0) - (f.Height / 2.0)) / half, Selection.Nth(cell.AsSpan(0, n), n * 2 / 5)));
            }
        }

        return points;
    }

    internal static double[]? FitSurface(List<(double U, double V, double Z)> points, Func<double, double, double[]> terms)
    {
        int n = terms(0, 0).Length;
        double[]? fit = null;
        for (int pass = 0; pass < 4; pass++)
        {
            var m = new double[n, n + 1];
            foreach (var p in points)
            {
                var t = terms(p.U, p.V);
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++) m[i, j] += t[i] * t[j];
                    m[i, n] += t[i] * p.Z;
                }
            }

            var next = FrameAligner.Solve(m);
            if (next == null) break;
            fit = next;
            var residuals = points.Select(p => p.Z - Evaluate(next, terms(p.U, p.V))).ToArray();
            double sigma = Math.Sqrt(residuals.Average(r => r * r));

            // Nebulae stand above the sky: drop bright cells sooner than dark ones.
            var kept = points.Where((_, i) => residuals[i] < 1.5 * sigma && residuals[i] > -2.5 * sigma).ToList();
            if (kept.Count < 60) break;
            points = kept;
        }

        return fit;
    }

    private static double Evaluate(double[] c, double[] t)
    {
        double sum = 0;
        for (int i = 0; i < c.Length; i++) sum += c[i] * t[i];
        return sum;
    }
}

/// <summary>Uneven light of one photo, per colour: what the lens takes away and what the sky glow adds.</summary>
internal sealed class SkyShape
{
    public const int Stride = 18;
    public const float MinShade = 0.15f;
    public const float MaxShade = 1.3f;

    public double[][] Shade { get; } = [new double[3], new double[3], new double[3]];
    public double[][] Glow { get; } = [new double[15], new double[15], new double[15]];

    public static double ShadeAt(double[] shade, double r)
        => Math.Clamp(Math.Exp(r * (shade[0] + (r * (shade[1] + (r * shade[2]))))), MinShade, MaxShade);

    public float[] ToArray() => Enumerable.Range(0, 3).SelectMany(c => Shade[c].Concat(Glow[c])).Select(v => (float)v).ToArray();
}

internal static class SkyStats
{
    /// <summary>Median sky level and noise, from the darker half of the pixels so stars do not count.</summary>
    public static (float Level, float Sigma) Of(float[] plane, int width, int height)
    {
        // Noise is taken in small blocks: over a whole frame the sky's own gradient would pass for noise.
        const int block = 32;
        var levels = new List<float>();
        var sigmas = new List<float>();
        int stepX = Math.Max(block, width / 40), stepY = Math.Max(block, height / 30);
        var buffer = new float[block * block];
        for (int y = 0; y + block <= height; y += stepY)
        {
            for (int x = 0; x + block <= width; x += stepX)
            {
                for (int r = 0; r < block; r++) Array.Copy(plane, ((y + r) * width) + x, buffer, r * block, block);
                float median = Selection.Nth(buffer, buffer.Length / 2);
                levels.Add(median);
                sigmas.Add(median - Selection.Nth(buffer.AsSpan(0, (buffer.Length / 2) + 1), (int)(buffer.Length * 0.1587)));
            }
        }

        if (levels.Count == 0) return (0f, 1e-6f);
        levels.Sort();
        sigmas.Sort();
        return (levels[levels.Count / 2], Math.Max(1e-6f, sigmas[sigmas.Count / 2]));
    }
}
