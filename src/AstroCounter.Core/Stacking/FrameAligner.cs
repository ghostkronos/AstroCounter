namespace AstroCounter.Core.Stacking;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>A star used for alignment, in pixels, with its signal-to-noise ratio.</summary>
internal readonly record struct AlignStar(double X, double Y, float Snr);

/// <summary>
/// Maps a pixel of the reference frame to the matching pixel of another frame: a projective transform plus, when
/// the stars call for it, a cubic correction for lens distortion.
/// </summary>
internal sealed class FrameTransform
{
    private readonly double[] _h;
    private readonly double[]? _cx;
    private readonly double[]? _cy;
    private readonly double _ox, _oy, _scale;

    public FrameTransform(double[] h, double ox = 0, double oy = 0, double scale = 1, double[]? cx = null, double[]? cy = null)
        => (_h, _ox, _oy, _scale, _cx, _cy) = (h, ox, oy, scale, cx, cy);

    public int MatchedStars { get; init; }
    public double RmsPixels { get; init; }

    public static FrameTransform Identity { get; } = new([1, 0, 0, 0, 1, 0, 0, 0]);

    public (double X, double Y) Map(double x, double y)
    {
        double w = (_h[6] * x) + (_h[7] * y) + 1.0;
        double px = ((_h[0] * x) + (_h[1] * y) + _h[2]) / w;
        double py = ((_h[3] * x) + (_h[4] * y) + _h[5]) / w;
        if (_cx != null && _cy != null)
        {
            Span<double> t = stackalloc double[10];
            CubicTerms((x - _ox) * _scale, (y - _oy) * _scale, t);
            for (int i = 0; i < 10; i++)
            {
                px += _cx[i] * t[i];
                py += _cy[i] * t[i];
            }
        }

        return (px, py);
    }

    /// <summary>
    /// The same numbers for the graphics card, with the straight part written as a displacement from the pixel.
    /// </summary>
    public float[] ToArray()
    {
        var t = new float[31];
        for (int i = 0; i < 8; i++) t[i] = (float)(i is 0 or 4 ? _h[i] - 1.0 : _h[i]);
        (t[8], t[9], t[10]) = ((float)_ox, (float)_oy, (float)_scale);
        for (int i = 0; i < 10 && _cx != null && _cy != null; i++) (t[11 + i], t[21 + i]) = ((float)_cx[i], (float)_cy[i]);
        return t;
    }

    public FrameTransform WithCubic(double ox, double oy, double scale, double[] cx, double[] cy)
        => new(_h, ox, oy, scale, cx, cy);

    public FrameTransform WithQuality(int matched, double rms)
        => new(_h, _ox, _oy, _scale, _cx, _cy) { MatchedStars = matched, RmsPixels = rms };

    public static void CubicTerms(double u, double v, Span<double> t)
    {
        t[0] = 1;
        t[1] = u;
        t[2] = v;
        t[3] = u * u;
        t[4] = u * v;
        t[5] = v * v;
        t[6] = u * u * u;
        t[7] = u * u * v;
        t[8] = u * v * v;
        t[9] = v * v * v;
    }
}

/// <summary>Finds how one frame lies over another by matching triangles of stars.</summary>
internal static class FrameAligner
{
    private const int PatternStars = 40;
    private const int FitStars = 600;
    private const double MaxScaleChange = 1.15;
    private const double ShapeTolerance = 0.006;

    private readonly record struct Triangle(int A, int B, int C, double R1, double R2, double Longest);

    /// <summary>Returns null when the two frames do not show the same stars.</summary>
    public static FrameTransform? Align(IReadOnlyList<AlignStar> reference, IReadOnlyList<AlignStar> frame, int width, int height)
    {
        // Hot pixels stay on the same spot while the sky moves on, and there can be more of them than stars. So look
        // first for a sky that moved, among everything that did not stay put. If there is none, the mount tracked.
        var moved = AlignAll(WithoutFixed(reference, frame), WithoutFixed(frame, reference), width, height);
        if (moved != null && moved.MatchedStars >= 12 && Shift(moved, width, height) > 1.0) return moved;
        return AlignAll(reference, frame, width, height);
    }

    private static double Shift(FrameTransform t, int width, int height)
        => new[] { (0.0, 0.0), (width, 0.0), (0.0, height), (width, (double)height), (width / 2.0, height / 2.0) }
            .Max(p =>
            {
                var (x, y) = t.Map(p.Item1, p.Item2);
                return Math.Sqrt(Math.Pow(x - p.Item1, 2) + Math.Pow(y - p.Item2, 2));
            });

    private static List<AlignStar> WithoutFixed(IReadOnlyList<AlignStar> stars, IReadOnlyList<AlignStar> other)
    {
        var grid = new StarGrid(other.ToArray(), 4.0);
        return stars.Where(s => grid.Nearest(s.X, s.Y, 0.7) < 0).ToList();
    }

    private static FrameTransform? AlignAll(IReadOnlyList<AlignStar> reference, IReadOnlyList<AlignStar> frame, int width, int height)
    {
        var refs = reference.OrderByDescending(s => s.Snr).Take(FitStars).ToArray();
        var stars = frame.OrderByDescending(s => s.Snr).Take(FitStars).ToArray();
        if (refs.Length < 5 || stars.Length < 5) return null;

        var grid = new StarGrid(stars, 16.0);
        var current = FindInitial(refs, stars, grid);
        if (current == null) return null;

        // The first guess rests on two stars; widen it to the whole frame step by step.
        double ox = width / 2.0, oy = height / 2.0, scale = 2.0 / Math.Max(width, height);
        foreach (double radius in new[] { 12.0, 8.0, 5.0, 3.0, 2.5 })
        {
            current = Fit(Match(refs, stars, grid, current, radius), ox, oy, scale);
            if (current == null) return null;
        }

        var pairs = Match(refs, stars, grid, current, 2.5);
        double rms = Rms(pairs, current);
        int needed = Math.Max(6, Math.Min(refs.Length, stars.Length) / 8);
        return pairs.Count >= needed && rms < 1.5 ? current.WithQuality(pairs.Count, rms) : null;
    }

    private static FrameTransform? FindInitial(AlignStar[] refs, AlignStar[] stars, StarGrid grid)
    {
        int nr = Math.Min(PatternStars, refs.Length), ns = Math.Min(PatternStars, stars.Length);
        const double cell = 0.01;
        var table = new Dictionary<(int, int), List<Triangle>>();
        foreach (var t in Triangles(refs, nr))
        {
            var key = ((int)Math.Floor(t.R1 / cell), (int)Math.Floor(t.R2 / cell));
            if (!table.TryGetValue(key, out var list)) table[key] = list = new List<Triangle>();
            list.Add(t);
        }

        var votes = new int[nr, ns];
        foreach (var t in Triangles(stars, ns))
        {
            int kx = (int)Math.Floor(t.R1 / cell), ky = (int)Math.Floor(t.R2 / cell);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (!table.TryGetValue((kx + dx, ky + dy), out var list)) continue;
                    foreach (var r in list)
                    {
                        // Same camera and lens: the sides must match in length too, not only in proportion.
                        double ratio = t.Longest / r.Longest;
                        if (ratio > MaxScaleChange || ratio < 1 / MaxScaleChange) continue;
                        if (Math.Abs(t.R1 - r.R1) > ShapeTolerance || Math.Abs(t.R2 - r.R2) > ShapeTolerance) continue;
                        votes[r.A, t.A]++;
                        votes[r.B, t.B]++;
                        votes[r.C, t.C]++;
                    }
                }
            }
        }

        var pairs = new List<(int R, int S, int V)>();
        for (int r = 0; r < nr; r++)
        {
            for (int s = 0; s < ns; s++)
            {
                if (votes[r, s] > 2) pairs.Add((r, s, votes[r, s]));
            }
        }

        pairs.Sort((a, b) => b.V.CompareTo(a.V));
        int limit = Math.Min(60, pairs.Count);
        int tested = Math.Min(120, refs.Length);
        FrameTransform? best = null;
        int bestHits = 4;
        for (int i = 0; i < limit; i++)
        {
            for (int j = i + 1; j < limit; j++)
            {
                if (pairs[i].R == pairs[j].R || pairs[i].S == pairs[j].S) continue;
                var candidate = Similarity(refs[pairs[i].R], refs[pairs[j].R], stars[pairs[i].S], stars[pairs[j].S]);
                if (candidate == null) continue;

                int hits = 0;
                for (int k = 0; k < tested; k++)
                {
                    var (x, y) = candidate.Map(refs[k].X, refs[k].Y);
                    if (grid.Nearest(x, y, 4.0) >= 0) hits++;
                }

                if (hits > bestHits)
                {
                    bestHits = hits;
                    best = candidate;
                }
            }
        }

        return best;
    }

    private static IEnumerable<Triangle> Triangles(AlignStar[] s, int n)
    {
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                for (int k = j + 1; k < n; k++)
                {
                    // Name each corner by the side opposite to it, longest first, so equal shapes line up.
                    double a = Distance(s[j], s[k]), b = Distance(s[i], s[k]), c = Distance(s[i], s[j]);
                    int x = i, y = j, z = k;
                    if (a < b) { (a, b) = (b, a); (x, y) = (y, x); }
                    if (b < c) { (b, c) = (c, b); (y, z) = (z, y); }
                    if (a < b) { (a, b) = (b, a); (x, y) = (y, x); }
                    if (a < 40 || c < 12 || b / a > 0.985 || c / b > 0.985) continue;

                    // A mirrored triangle has the same sides; the sign keeps the two apart.
                    double cross = ((s[y].X - s[x].X) * (s[z].Y - s[x].Y)) - ((s[y].Y - s[x].Y) * (s[z].X - s[x].X));
                    yield return new Triangle(x, y, z, cross > 0 ? b / a : -(b / a), c / a, a);
                }
            }
        }
    }

    private static double Distance(AlignStar a, AlignStar b)
        => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    private static FrameTransform? Similarity(AlignStar r0, AlignStar r1, AlignStar s0, AlignStar s1)
    {
        double dx = r1.X - r0.X, dy = r1.Y - r0.Y, ex = s1.X - s0.X, ey = s1.Y - s0.Y;
        double len = (dx * dx) + (dy * dy);
        if (len < 400) return null;
        double a = ((dx * ex) + (dy * ey)) / len, b = ((dx * ey) - (dy * ex)) / len;
        double size = Math.Sqrt((a * a) + (b * b));
        if (size > MaxScaleChange || size < 1 / MaxScaleChange) return null;
        return new FrameTransform([a, -b, s0.X - (a * r0.X) + (b * r0.Y), b, a, s0.Y - (b * r0.X) - (a * r0.Y), 0, 0]);
    }

    private static List<(AlignStar R, AlignStar S)> Match(AlignStar[] refs, AlignStar[] stars, StarGrid grid, FrameTransform t, double radius)
    {
        var best = new Dictionary<int, (AlignStar R, double D)>();
        foreach (var r in refs)
        {
            var (x, y) = t.Map(r.X, r.Y);
            int i = grid.Nearest(x, y, radius);
            if (i < 0) continue;
            double d = Math.Pow(stars[i].X - x, 2) + Math.Pow(stars[i].Y - y, 2);
            if (!best.TryGetValue(i, out var old) || d < old.D) best[i] = (r, d);
        }

        return best.Select(p => (p.Value.R, stars[p.Key])).ToList();
    }

    private static double Rms(List<(AlignStar R, AlignStar S)> pairs, FrameTransform t)
        => pairs.Count == 0 ? double.MaxValue : Math.Sqrt(pairs.Average(p => SquaredError(p, t)));

    private static double SquaredError((AlignStar R, AlignStar S) p, FrameTransform t)
    {
        var (x, y) = t.Map(p.R.X, p.R.Y);
        return Math.Pow(x - p.S.X, 2) + Math.Pow(y - p.S.Y, 2);
    }

    private static FrameTransform? Fit(List<(AlignStar R, AlignStar S)> pairs, double ox, double oy, double scale)
    {
        if (pairs.Count < 4) return null;
        FrameTransform? result = null;
        for (int pass = 0; pass < 3; pass++)
        {
            var fit = pairs.Count >= 15 ? FitProjective(pairs, ox, oy, scale) : FitSimilarity(pairs);
            if (fit == null) return null;

            // Bending the frame needs enough stars to be trusted, otherwise it follows their noise.
            if (pairs.Count >= 60)
            {
                var bent = FitCubic(pairs, fit, ox, oy, scale);
                if (bent != null && Rms(pairs, bent) < Rms(pairs, fit) * 0.85) fit = bent;
            }

            result = fit;
            double limit = Math.Max(0.15, 6.25 * Math.Pow(Rms(pairs, fit), 2));
            var kept = pairs.Where(p => SquaredError(p, fit) <= limit).ToList();
            if (kept.Count == pairs.Count || kept.Count < 6) break;
            pairs = kept;
        }

        return result;
    }

    private static FrameTransform? FitSimilarity(List<(AlignStar R, AlignStar S)> p)
    {
        double rx = p.Average(q => q.R.X), ry = p.Average(q => q.R.Y), sx = p.Average(q => q.S.X), sy = p.Average(q => q.S.Y);
        double a = 0, b = 0, n = 0;
        foreach (var (r, s) in p)
        {
            double dx = r.X - rx, dy = r.Y - ry, ex = s.X - sx, ey = s.Y - sy;
            a += (dx * ex) + (dy * ey);
            b += (dx * ey) - (dy * ex);
            n += (dx * dx) + (dy * dy);
        }

        if (n < 1) return null;
        a /= n;
        b /= n;
        return new FrameTransform([a, -b, sx - (a * rx) + (b * ry), b, a, sy - (b * rx) - (a * ry), 0, 0]);
    }

    private static FrameTransform? FitProjective(List<(AlignStar R, AlignStar S)> pairs, double ox, double oy, double k)
    {
        // Solved in coordinates of about -1..1; raw pixel values make the system lose precision.
        var m = new double[8, 9];
        foreach (var (r, s) in pairs)
        {
            double x = (r.X - ox) * k, y = (r.Y - oy) * k, u = (s.X - ox) * k, v = (s.Y - oy) * k;
            Accumulate(m, [x, y, 1, 0, 0, 0, -u * x, -u * y], u);
            Accumulate(m, [0, 0, 0, x, y, 1, -v * x, -v * y], v);
        }

        var h = Solve(m);
        if (h == null) return null;

        // Back to pixels: T^-1 * H * T.
        double[,] a = { { h[0], h[1], h[2] }, { h[3], h[4], h[5] }, { h[6], h[7], 1 } };
        double[,] t = { { k, 0, -k * ox }, { 0, k, -k * oy }, { 0, 0, 1 } };
        double[,] inverse = { { 1 / k, 0, ox }, { 0, 1 / k, oy }, { 0, 0, 1 } };
        var q = Multiply(inverse, Multiply(a, t));
        double w = q[2, 2];
        return Math.Abs(w) < 1e-9
            ? null
            : new FrameTransform([q[0, 0] / w, q[0, 1] / w, q[0, 2] / w, q[1, 0] / w, q[1, 1] / w, q[1, 2] / w, q[2, 0] / w, q[2, 1] / w]);
    }

    private static FrameTransform? FitCubic(List<(AlignStar R, AlignStar S)> pairs, FrameTransform t, double ox, double oy, double k)
    {
        var mx = new double[10, 11];
        var my = new double[10, 11];
        var row = new double[10];
        foreach (var (r, s) in pairs)
        {
            var (x, y) = t.Map(r.X, r.Y);
            FrameTransform.CubicTerms((r.X - ox) * k, (r.Y - oy) * k, row);
            Accumulate(mx, row, s.X - x);
            Accumulate(my, row, s.Y - y);
        }

        var cx = Solve(mx);
        var cy = Solve(my);
        return cx == null || cy == null ? null : t.WithCubic(ox, oy, k, cx, cy);
    }

    private static void Accumulate(double[,] m, double[] row, double value)
    {
        int n = row.Length;
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++) m[i, j] += row[i] * row[j];
            m[i, n] += row[i] * value;
        }
    }

    /// <summary>Solves the linear system stored as an n by n+1 matrix; null when it has no single solution.</summary>
    internal static double[]? Solve(double[,] m)
    {
        int n = m.GetLength(0);
        for (int c = 0; c < n; c++)
        {
            int p = c;
            for (int r = c + 1; r < n; r++)
            {
                if (Math.Abs(m[r, c]) > Math.Abs(m[p, c])) p = r;
            }

            if (Math.Abs(m[p, c]) < 1e-10) return null;
            if (p != c)
            {
                for (int j = 0; j <= n; j++) (m[p, j], m[c, j]) = (m[c, j], m[p, j]);
            }

            for (int r = 0; r < n; r++)
            {
                if (r == c) continue;
                double f = m[r, c] / m[c, c];
                for (int j = c; j <= n; j++) m[r, j] -= f * m[c, j];
            }
        }

        var x = new double[n];
        for (int i = 0; i < n; i++) x[i] = m[i, n] / m[i, i];
        return x;
    }

    private static double[,] Multiply(double[,] a, double[,] b)
    {
        var r = new double[3, 3];
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                for (int k = 0; k < 3; k++) r[i, j] += a[i, k] * b[k, j];
            }
        }

        return r;
    }

    private sealed class StarGrid
    {
        private readonly AlignStar[] _stars;
        private readonly double _cell;
        private readonly Dictionary<(int, int), List<int>> _cells = new();

        public StarGrid(AlignStar[] stars, double cell)
        {
            _stars = stars;
            _cell = cell;
            for (int i = 0; i < stars.Length; i++)
            {
                var key = Key(stars[i].X, stars[i].Y);
                if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = new List<int>();
                list.Add(i);
            }
        }

        private (int, int) Key(double x, double y) => ((int)Math.Floor(x / _cell), (int)Math.Floor(y / _cell));

        /// <summary>Index of the closest star within the radius (at most one cell), or -1.</summary>
        public int Nearest(double x, double y, double radius)
        {
            var (kx, ky) = Key(x, y);
            int best = -1;
            double bestDistance = radius * radius;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (!_cells.TryGetValue((kx + dx, ky + dy), out var list)) continue;
                    foreach (int i in list)
                    {
                        double ex = _stars[i].X - x, ey = _stars[i].Y - y;
                        double d = (ex * ex) + (ey * ey);
                        if (d < bestDistance)
                        {
                            bestDistance = d;
                            best = i;
                        }
                    }
                }
            }

            return best;
        }
    }
}
