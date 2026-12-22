namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AstroCounter.Core.Models;
using AstroCounter.Core.Processing;
using AstroCounter.Core.Stacking;

/// <summary>
/// Last step of a plate solution: pairs the stars found in the photo with catalogue stars over the whole frame and
/// fits one smooth lens model to all of them. A wide phone lens is several pixels off towards the edges when only the
/// handful of stars that solved the photo are used, and every identification there would name the wrong star.
/// </summary>
internal static class WholeFrameLock
{
    internal const int MinPairs = 40;

    /// <summary>
    /// Returns null when the evidence is too thin to improve on the given solution. Limits are meant for a photo of
    /// 12 megapixels and grow with larger ones; <paramref name="loosen"/> widens them for stars drawn out to trails.
    /// <paramref name="bySize"/> takes the largest stars for the brightest ones, not those that stand out most.
    /// </summary>
    public static (WcsMatrix Wcs, int Pairs, double MedianError)? Refine(
        string imagePath, WcsMatrix start, IReadOnlyList<AstrophotographyObject>? detected, CancellationToken ct, double loosen = 1, bool bySize = false)
    {
        int w = start.ImageWidth, h = start.ImageHeight;
        var stars = (detected is { Count: >= MinPairs } ? detected : Detect(imagePath, w, h, ct))
            .Where(s => s.Snr > 0).OrderByDescending(s => bySize ? Size(s) : s.Snr).Select(s => (X: (double)s.CenterX, Y: (double)s.CenterY)).ToArray();
        if (stars.Length < MinPairs) return null;

        // The model runs from the ideal, undistorted frame to the photo.
        var ideal = start.IdealPlane();
        var centre = start.PixelToEquatorial(w / 2.0, h / 2.0);
        double diagonal = Math.Sqrt(((double)w * w) + ((double)h * h));
        double pixel = PixelUnit(w, h) * loosen;
        double radius = Math.Min(89.0, diagonal * start.PixelScaleArcsec / 3600.0 * 0.54);
        var catalogue = new List<(double Tx, double Ty, double Px, double Py)>();
        foreach (var s in GaiaTychoCatalog.QueryRegion(centre.RaDegrees, centre.DecDegrees, radius, GaiaTychoCatalog.CompletenessMagnitude, 60_000))
        {
            var c = s.ToCoordinates();
            if (start.EquatorialToPixel(c, out double px, out double py) && px > 0 && py > 0 && px < w && py < h
                && ideal.EquatorialToPixel(c, out double tx, out double ty))
            {
                catalogue.Add((tx, ty, px, py));
            }
        }

        if (catalogue.Count < MinPairs) return null;

        double half = diagonal / 2;
        double[] Terms(double tx, double ty, int order) => Powers((tx - (w / 2.0)) / half, (ty - (h / 2.0)) / half, order);
        (double[] X, double[] Y, int Order)? model = null;
        (double X, double Y) Predict((double Tx, double Ty, double Px, double Py) c)
        {
            if (model is not { } m) return (c.Px, c.Py);
            var t = Terms(c.Tx, c.Ty, m.Order);
            return (Dot(m.X, t), Dot(m.Y, t));
        }

        // Few bright stars with a wide search first, then ever more stars ever closer.
        List<(int C, int S)> pairs = [];
        double error = 0;
        foreach (var (count, reach, order) in new[] { (100, 0.010, 2), (200, 0.007, 3), (400, 0.004, 3), (400, 0.0030, 5), (400, 0.0030, 5), (800, 0.0016, 5), (1600, 0.0012, 5), (1600, 0.0010, 5) })
        {
            ct.ThrowIfCancellationRequested();
            var photo = stars.Take(count).ToArray();
            var sky = catalogue.Take((int)(count * 1.3)).ToArray();
            pairs = Match(sky.Select(Predict).ToArray(), photo, Math.Max(3.0 * pixel, reach * diagonal));
            for (int pass = 0; pass < 6; pass++)
            {
                int terms = Powers(0, 0, order).Length;
                int use = pairs.Count >= terms * 4 ? order : pairs.Count >= 40 ? 3 : 2;
                if (pairs.Count < 18) return null;
                var fit = Fit(pairs.Select(p => (Terms(sky[p.C].Tx, sky[p.C].Ty, use), photo[p.S].X, photo[p.S].Y)).ToList());
                if (fit == null) return null;
                model = (fit.Value.X, fit.Value.Y, use);

                var errors = pairs.Select(p => Distance(Predict(sky[p.C]), photo[p.S])).ToArray();
                error = Median(errors);

                // The corners bend most and fit last. Judged by the calm middle they would all be thrown out, and the
                // model would never learn about them, so every ring is measured against itself.
                int Ring(int i) => (int)(Math.Pow(Distance(photo[pairs[i].S], (w / 2.0, h / 2.0)) / half, 2) * 6);
                var usual = Enumerable.Range(0, pairs.Count).GroupBy(Ring).ToDictionary(g => g.Key, g => g.Count() < 6 ? error : Median(g.Select(i => errors[i]).ToArray()));
                var kept = pairs.Where((_, i) => errors[i] <= Math.Max(pixel, 3.0 * usual[Ring(i)])).ToList();
                if (kept.Count == pairs.Count) break;
                pairs = kept;
            }
        }

        // Would a wrong position match as well? Ask the same question of a sky pushed aside.
        var all = catalogue.Take(2080).Select(Predict).ToArray();
        var found = stars.Take(1600).ToArray();
        int real = Match(all, found, 2.5 * pixel).Count;
        int chance = Match(all.Select(p => (p.X + (47 * pixel), p.Y + (31 * pixel))).ToArray(), found, 2.5 * pixel).Count;
        if (pairs.Count < MinPairs || error > 1.5 * pixel || real < (chance * 2.5) + 20) return null;

        var final = model!.Value;
        return ToWcs(ideal, final.X, final.Y, final.Order) is { } wcs ? (wcs, pairs.Count, error) : null;
    }

    /// <summary>
    /// Brightness that keeps growing when a star is burnt out. Under a bright sky even the brightest star stands out
    /// little, because it cannot be more than white, but it is still larger than the others.
    /// </summary>
    internal static double Size(AstrophotographyObject s) => s.Snr * Math.Sqrt(Math.Max(1.0, s.Box.Width * (double)s.Box.Height));

    /// <summary>Star images are blurred over more pixels in photos beyond 12 megapixels.</summary>
    private static double PixelUnit(int w, int h) => Math.Max(1.0, Math.Sqrt(((double)w * w) + ((double)h * h)) / 5000.0);

    /// <summary>
    /// How well a solution puts the brightest catalogue stars on stars of the photo, from 0 to 1. The middle, the
    /// edges and the corners count alike, although there are far fewer stars in the corners.
    /// </summary>
    internal static double Agreement(WcsMatrix wcs, IReadOnlyList<AstrophotographyObject> detected, double loosen = 1)
    {
        int w = wcs.ImageWidth, h = wcs.ImageHeight;
        double half = Math.Sqrt(((double)w * w) + ((double)h * h)) / 2, reach = 3.0 * PixelUnit(w, h) * loosen;
        var photo = detected.Where(s => s.Snr > 0).OrderByDescending(s => s.Snr).Take(2400).Select(s => (X: (double)s.CenterX, Y: (double)s.CenterY)).ToArray();
        var centre = wcs.PixelToEquatorial(w / 2.0, h / 2.0);
        var sky = new List<(double X, double Y)>();
        foreach (var s in GaiaTychoCatalog.QueryRegion(centre.RaDegrees, centre.DecDegrees, Math.Min(89.0, half * wcs.PixelScaleArcsec / 3600.0 * 1.08), GaiaTychoCatalog.CompletenessMagnitude, 20_000))
        {
            if (sky.Count >= Math.Clamp(photo.Length / 2, MinPairs, 1200)) break;
            if (wcs.EquatorialToPixel(s.ToCoordinates(), out double x, out double y) && x > 0 && y > 0 && x < w && y < h) sky.Add((x, y));
        }

        const int zones = 4;
        int Zone((double X, double Y) p) => Math.Min(zones - 1, (int)(Distance(p, (w / 2.0, h / 2.0)) / half * zones));
        var good = new double[zones];
        var count = new int[zones];
        foreach (var p in sky) count[Zone(p)]++;
        foreach (var (c, s) in Match(sky.ToArray(), photo, reach)) good[Zone(sky[c])] += 1 - Math.Pow(Distance(sky[c], photo[s]) / reach, 2);
        var shares = Enumerable.Range(0, zones).Where(z => count[z] >= 8).Select(z => good[z] / count[z]).ToArray();
        return shares.Length == 0 ? 0 : shares.Average();
    }

    /// <summary>Puts a lens model, given from the ideal plane to the photo, into a solution. Null when it folds.</summary>
    internal static WcsMatrix? ToWcs(WcsMatrix ideal, double[] modelX, double[] modelY, int order)
    {
        int w = ideal.ImageWidth, h = ideal.ImageHeight;
        double half = Math.Sqrt(((double)w * w) + ((double)h * h)) / 2;
        var control = new List<ThinPlateSplineWarp.ControlPoint>();
        const int nx = 14, ny = 14;
        for (int j = 0; j <= ny; j++)
        {
            for (int i = 0; i <= nx; i++)
            {
                // Grid in the photo, followed back to the ideal frame.
                double sx = w * ((double)i / nx), sy = h * ((double)j / ny), tx = sx, ty = sy;
                for (int k = 0; k < 30; k++)
                {
                    var t = Powers((tx - (w / 2.0)) / half, (ty - (h / 2.0)) / half, order);
                    double ex = sx - Dot(modelX, t), ey = sy - Dot(modelY, t);
                    tx += ex;
                    ty += ey;
                    if ((ex * ex) + (ey * ey) < 1e-6) break;
                }

                if (!double.IsFinite(tx) || !double.IsFinite(ty) || Math.Abs(tx - sx) > w || Math.Abs(ty - sy) > h) return null;
                control.Add(new ThinPlateSplineWarp.ControlPoint(sx, sy, tx, ty));
            }
        }

        var warp = ThinPlateSplineWarp.Create(control, w, h, regularization: 1e-9, addCornerStabilizers: false);
        if (warp == null) return null;
        return ideal.WithLens(0, 0, warp);
    }

    internal static IReadOnlyList<AstrophotographyObject> Detect(string path, int w, int h, CancellationToken ct)
    {
        using var bitmap = ImagePreprocessor.LoadImage(path);
        if (bitmap.Width != w || bitmap.Height != h) return [];
        return PhotometricStarFinder.Detect(bitmap, new TilingConfig(MinConfidence: ConfidenceClassifier.ConfidenceFromSnr(5f)), null, ct, measureNoise: false).Stars;
    }

    /// <summary>Pairs that are each other's nearest neighbour.</summary>
    internal static List<(int C, int S)> Match((double X, double Y)[] sky, (double X, double Y)[] photo, double reach)
    {
        static int[] Nearest((double X, double Y)[] from, (double X, double Y)[] to, double reach)
        {
            var cells = Enumerable.Range(0, to.Length).ToLookup(i => ((int)Math.Floor(to[i].X / reach), (int)Math.Floor(to[i].Y / reach)));
            return from.Select(p =>
            {
                int best = -1, cx = (int)Math.Floor(p.X / reach), cy = (int)Math.Floor(p.Y / reach);
                double limit = reach;
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        foreach (int i in cells[(cx + dx, cy + dy)])
                        {
                            double d = Distance(p, to[i]);
                            if (d < limit) (limit, best) = (d, i);
                        }
                    }
                }

                return best;
            }).ToArray();
        }

        var there = Nearest(sky, photo, reach);
        var back = Nearest(photo, sky, reach);
        return Enumerable.Range(0, sky.Length).Where(c => there[c] >= 0 && back[there[c]] == c).Select(c => (c, there[c])).ToList();
    }

    internal static (double[] X, double[] Y)? Fit(List<(double[] T, double X, double Y)> rows)
    {
        int n = rows[0].T.Length;
        var mx = new double[n, n + 1];
        var my = new double[n, n + 1];
        foreach (var (t, x, y) in rows)
        {
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    mx[i, j] += t[i] * t[j];
                    my[i, j] += t[i] * t[j];
                }

                mx[i, n] += t[i] * x;
                my[i, n] += t[i] * y;
            }
        }

        var fx = FrameAligner.Solve(mx);
        var fy = FrameAligner.Solve(my);
        return fx == null || fy == null ? null : (fx, fy);
    }

    internal static double[] Powers(double u, double v, int order)
    {
        var t = new List<double>();
        for (int total = 0; total <= order; total++)
        {
            for (int b = 0; b <= total; b++) t.Add(Math.Pow(u, total - b) * Math.Pow(v, b));
        }

        return t.ToArray();
    }

    internal static double Dot(double[] a, double[] b)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b)
        => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    private static double Median(double[] values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
    }
}
