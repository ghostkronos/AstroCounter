namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// Decides whether a proposed place in the sky is proven by the photo.
///
/// The pattern search compares tens of millions of triangles, so somewhere in the sky seven or eight stars always fit
/// roughly by accident. A count alone therefore proves nothing, and neither does a small residual after a lens
/// correction: a flexible enough correction runs through any points. What is asked here is how often a sky full of
/// unrelated stars would fit as well. That expected number of false alarms pays for every place that was tried, and
/// for every pair of stars that the lens model needs just to be determined.
/// </summary>
internal static class PlaceEvidence
{
    /// <summary>At most one wrong place in ten thousand photos, if stars were spread at random.</summary>
    public const double Required = -4.0;

    /// <summary>log10 of the number of triangle pairs compared: 816 x 1140 in each of 28 regions, and mirrored.</summary>
    private const double LogPlacesTried = 7.8;

    /// <summary>Lens models: a tilted plane, and curves of second and third order.</summary>
    private static readonly int[] Orders = [1, 2, 3];

    /// <summary>True when chance cannot explain how well the photo fits the catalogue at this place.</summary>
    public static bool IsProven(IReadOnlyList<StarPatternPlateSolver.DetectedStar> photo, WcsMatrix place)
        => LogFalseAlarms(photo, place) <= Required;

    /// <summary>
    /// log10 of the number of equally good fits that chance alone would give; below 0 means unlikely.
    /// The photo stars must be sorted from brightest to faintest.
    /// </summary>
    public static double LogFalseAlarms(IReadOnlyList<StarPatternPlateSolver.DetectedStar> photo, WcsMatrix place)
    {
        int w = place.ImageWidth, h = place.ImageHeight;
        double diagonal = Math.Sqrt(((double)w * w) + ((double)h * h));
        var sky = SkyIn(place);

        double best = double.MaxValue;
        int stages = 0;
        foreach (int count in new[] { 20, 35, 70, 140, 300 })
        {
            var stars = photo.Take(count).Select(s => (s.X, s.Y)).ToArray();
            var catalogue = sky.Take((int)(stars.Length * 1.3)).ToArray();
            if (stars.Length < 6 || catalogue.Length < 6) break;
            stages++;
            foreach (int order in Orders)
            {
                best = Math.Min(best, Fit(stars, catalogue, order, w, h, diagonal));
            }

            if (stars.Length < count) break;
        }

        return best == double.MaxValue ? best : best + LogPlacesTried + Math.Log10(stages * Orders.Length);
    }

    /// <summary>Number of photo stars that have a catalogue star in their place.</summary>
    public static int CountMatches(IReadOnlyList<StarPatternPlateSolver.DetectedStar> photo, WcsMatrix place)
    {
        double diagonal = Math.Sqrt(((double)place.ImageWidth * place.ImageWidth) + ((double)place.ImageHeight * place.ImageHeight));
        var stars = photo.Select(s => (s.X, s.Y)).ToArray();
        return WholeFrameLock.Match(SkyIn(place).Take((int)(stars.Length * 1.3)).Select(s => (s.X, s.Y)).ToArray(), stars, 0.003 * diagonal).Count;
    }

    /// <summary>The catalogue stars in the photo, brightest first, with their place in the ideal plane as model terms.</summary>
    private static List<(double[] Terms, double X, double Y)> SkyIn(WcsMatrix place)
    {
        int w = place.ImageWidth, h = place.ImageHeight;
        double diagonal = Math.Sqrt(((double)w * w) + ((double)h * h)), half = diagonal / 2;
        var ideal = place.IdealPlane();

        var sky = new List<(double[] Terms, double X, double Y)>();
        var centre = place.PixelToEquatorial(w / 2.0, h / 2.0);
        double radius = Math.Min(89.0, diagonal * place.PixelScaleArcsec / 3600.0 * 0.54);
        foreach (var s in GaiaTychoCatalog.QueryRegion(centre.RaDegrees, centre.DecDegrees, radius, GaiaTychoCatalog.CompletenessMagnitude, 1500))
        {
            var c = s.ToCoordinates();
            if (place.EquatorialToPixel(c, out double x, out double y) && x > 0 && y > 0 && x < w && y < h
                && ideal.EquatorialToPixel(c, out double tx, out double ty))
            {
                sky.Add((WholeFrameLock.Powers((tx - (w / 2.0)) / half, (ty - (h / 2.0)) / half, Orders[^1]), x, y));
            }
        }

        return sky;
    }

    /// <summary>Fits one lens model, ever closer, and returns the best score met on the way.</summary>
    private static double Fit((double X, double Y)[] stars, (double[] Terms, double X, double Y)[] sky, int order, int w, int h, double diagonal)
    {
        int terms = (order + 1) * (order + 2) / 2;
        double start = 0.012 * diagonal, best = double.MaxValue;
        var predicted = sky.Select(s => (s.X, s.Y)).ToArray();
        double[] radii = [0.012, 0.008, 0.005, 0.0035, 0.0025, 0.0018, 0.0012, 0.0008];
        for (int step = 0; step < radii.Length; step++)
        {
            double reach = Math.Max(1.0, radii[step] * diagonal);
            var pairs = WholeFrameLock.Match(predicted, stars, reach);
            if (step > 0)
            {
                // The pairs that fix the model could have been any of the stars, each with any neighbour in reach.
                double neighbours = Math.Max(1.0, sky.Length * Math.PI * start * start / ((double)w * h));
                double choices = LogChoose(stars.Length, terms) + (terms * Math.Log10(neighbours)) + Math.Log10(radii.Length);
                double Score(double chance) => LogTail(stars.Length - terms, pairs.Count - terms, chance) + choices;

                // Chance never counts for less than the density says, so the slow count is only needed for a better score.
                double density = 1 - Math.Exp(-sky.Length * Math.PI * reach * reach / ((double)w * h));
                if (Score(density) < best) best = Math.Min(best, Score(Math.Max(density, ChanceInShiftedSky(predicted, stars, reach, w, h))));
            }

            if (pairs.Count < terms + 2) break;
            var fit = WholeFrameLock.Fit(pairs.Select(p => (sky[p.C].Terms[..terms], stars[p.S].X, stars[p.S].Y)).ToList());
            if (fit is not { } f) break;
            predicted = sky.Select(s => (WholeFrameLock.Dot(f.X, s.Terms[..terms]), WholeFrameLock.Dot(f.Y, s.Terms[..terms]))).ToArray();
        }

        return best;
    }

    /// <summary>
    /// Share of the photo stars that find a partner in the same sky pushed aside, where every pair is chance. In star
    /// clouds this is more than the mean density says.
    /// </summary>
    private static double ChanceInShiftedSky((double X, double Y)[] sky, (double X, double Y)[] stars, double reach, int w, int h)
    {
        const int shifts = 8;
        double found = 0, push = Math.Max(3 * reach, 0.03 * Math.Sqrt((double)w * h));
        for (int i = 0; i < shifts; i++)
        {
            var (dy, dx) = Math.SinCos(2 * Math.PI * i / shifts);
            found += WholeFrameLock.Match(sky.Select(p => (p.X + (push * dx), p.Y + (push * dy))).ToArray(), stars, reach).Count;
        }

        return Math.Min(1.0, found / (shifts * stars.Length));
    }

    /// <summary>log10 of the chance of at least <paramref name="hits"/> successes in <paramref name="tries"/>.</summary>
    internal static double LogTail(int tries, int hits, double chance)
    {
        if (hits <= 0 || hits > tries || chance >= 1) return 0;
        if (chance <= 0) return double.NegativeInfinity;
        double sum = 0, first = double.NaN;
        for (int k = hits; k <= tries; k++)
        {
            double term = LogChoose(tries, k) + (k * Math.Log10(chance)) + ((tries - k) * Math.Log10(1 - chance));
            if (double.IsNaN(first)) first = term;
            sum += Math.Pow(10, term - first);
        }

        return Math.Min(0, first + Math.Log10(sum));
    }

    /// <summary>log10 of the number of ways to choose <paramref name="k"/> out of <paramref name="n"/>.</summary>
    internal static double LogChoose(int n, int k)
    {
        double sum = 0;
        for (int i = 1; i <= k; i++) sum += Math.Log10((double)(n - k + i) / i);
        return sum;
    }
}
