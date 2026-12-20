namespace AstroCounter.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Models;
using AstroCounter.Core.Processing;
using SkiaSharp;
using Xunit;

/// <summary>Counts and catalogue answers checked against known truth, not against what the code returned before.</summary>
public class CountingAccuracyTests
{
    private const int W = 1200, H = 900;

    private static SKBitmap Render(double sky, double noise, IEnumerable<(double X, double Y, double Peak)> stars, int seed = 5)
    {
        var r = new Random(seed);
        var img = new double[W * H];
        for (int i = 0; i < img.Length; i++)
        {
            img[i] = sky + (Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble()) * noise);
        }

        foreach (var (cx, cy, peak) in stars)
        {
            for (int y = Math.Max(0, (int)cy - 8); y <= Math.Min(H - 1, (int)cy + 8); y++)
            {
                for (int x = Math.Max(0, (int)cx - 8); x <= Math.Min(W - 1, (int)cx + 8); x++)
                {
                    img[(y * W) + x] += peak * Math.Exp(-(((x - cx) * (x - cx)) + ((y - cy) * (y - cy))) / (2 * 1.3 * 1.3));
                }
            }
        }

        var bytes = new byte[W * H * 4];
        for (int i = 0; i < img.Length; i++)
        {
            byte v = (byte)Math.Clamp(Math.Round(img[i]), 0, 255);
            bytes[i * 4] = bytes[(i * 4) + 1] = bytes[(i * 4) + 2] = v;
            bytes[(i * 4) + 3] = 255;
        }

        var bmp = new SKBitmap(W, H, SKColorType.Bgra8888, SKAlphaType.Opaque);
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, bmp.GetPixels(), bytes.Length);
        return bmp;
    }

    private static (List<AstrophotographyObject> Counted, StarDetection Raw, float Threshold) Count(SKBitmap bmp)
    {
        var found = PhotometricStarFinder.Detect(bmp, new TilingConfig(DefaultConfidenceThreshold: 0.25f, MinConfidence: 0.02f));
        float t = AutoConfidenceCalculator.ComputeOptimalThreshold(found.Stars, false, found.NoiseIsReliable ? found.NoisePeakSnrs : null);
        return (found.Stars.Where(s => s.Confidence >= t).ToList(), found, t);
    }

    [Theory]
    [InlineData(30, 5)]
    [InlineData(80, 9)]
    [InlineData(6, 4)] // partly crushed to black
    public void EmptySky_HasNoStars(double sky, double noise)
    {
        using var bmp = Render(sky, noise, []);
        Assert.InRange(Count(bmp).Counted.Count, 0, 5);
    }

    [Fact]
    public void Count_MatchesTheStarsInThePicture_AndTheNoiseEstimateHolds()
    {
        var r = new Random(1);
        var truth = Enumerable.Range(0, 400)
            .Select(i => (X: 20 + (i % 25 * 46) + (r.NextDouble() * 14), Y: 20 + (i / 25 * 54) + (r.NextDouble() * 14), Peak: 25 + (r.NextDouble() * 150)))
            .ToList();
        using var bmp = Render(40, 5, truth);

        var (counted, raw, threshold) = Count(bmp);
        int real = counted.Count(o => truth.Any(t => Math.Abs(t.X - o.CenterX) < 2 && Math.Abs(t.Y - o.CenterY) < 2));

        Assert.True(real >= 396, $"Only {real} of 400 stars were found");
        Assert.InRange(counted.Count - real, 0, 12);

        // Well below the automatic limit noise floods in, and the estimate has to say so.
        const float low = 0.30f;
        Assert.True(threshold > low);
        int falseAtLow = raw.Stars.Count(s => s.Confidence >= low) - 400;
        int estimated = AutoConfidenceCalculator.EstimateFalseCount(raw.NoisePeakSnrs, low);
        Assert.InRange(estimated, falseAtLow * 0.7, falseAtLow * 1.3);
    }

    [Fact]
    public void Confidence_AndSignalToNoise_AreTheSameScale()
    {
        Assert.Equal(0.25f, ConfidenceClassifier.ConfidenceFromSnr(3f), 4);
        Assert.Equal(0.50f, ConfidenceClassifier.ConfidenceFromSnr(5f), 4);
        Assert.Equal(0.80f, ConfidenceClassifier.ConfidenceFromSnr(10f), 4);
        foreach (float snr in new[] { 1f, 2.9f, 3.1f, 4.9f, 7f, 10f, 25f, 200f })
        {
            Assert.Equal(snr, ConfidenceClassifier.EstimateEquivalentSnrSigma(ConfidenceClassifier.ConfidenceFromSnr(snr)), 0.02f * snr);
        }
    }

    [Theory]
    [InlineData(292.2472, 47.9695, 10.5)] // HAT-P-7
    [InlineData(107.6002, -39.0973, 10.5)] // WASP-121
    [InlineData(26.6329, 2.7004, 9.5)] // WASP-76
    public void Catalogue_HoldsRealStars(double ra, double dec, double magnitude)
    {
        var star = Assert.Single(GaiaTychoCatalog.QueryRegion(ra, dec, 5.0 / 3600, 12));
        Assert.Equal(magnitude, star.Mag, 0.2);
    }

    [Fact]
    public void Catalogue_SmallConesFindEveryStar()
    {
        foreach (var s in GaiaTychoCatalog.QueryRegion(305, 38, 3, 9, 1000))
        {
            Assert.Contains(GaiaTychoCatalog.QueryRegion(s.RaDeg, s.DecDeg, 3.0 / 3600, 12), o => o.SourceId == s.SourceId);
        }
    }

    [Fact]
    public void Catalogue_FollowsTheMilkyWay()
    {
        // Real stars crowd towards the galactic plane; generated ones do not.
        int plane = GaiaTychoCatalog.QueryRegion(266.4, -29.0, 8, 10.5, 100_000).Count + GaiaTychoCatalog.QueryRegion(305, 38, 8, 10.5, 100_000).Count;
        int poles = GaiaTychoCatalog.QueryRegion(192.86, 27.13, 8, 10.5, 100_000).Count + GaiaTychoCatalog.QueryRegion(12.86, -27.13, 8, 10.5, 100_000).Count;
        Assert.True(plane > poles * 2, $"{plane} stars near the plane, {poles} near the poles");
    }

    [Fact]
    public void Transient_OnlyBrightNewcomersAreReported()
    {
        var centre = new CelestialCoordinates(305, 38);
        var wcs = new WcsMatrix(centre, 1000, 1000, 6.0, 0, 2000, 2000);
        double limit = GaiaTychoCatalog.CompletenessMagnitude, zero = limit + 4.5;
        AstrophotographyObject At(int id, double x, double y, double mag)
        {
            float snr = (float)Math.Pow(10, (zero - mag) / 2.5);
            return new AstrophotographyObject(id, new BoundingBox((float)x - 4, (float)y - 4, 8, 8), ConfidenceClassifier.ConfidenceFromSnr(snr), "star", Snr: snr);
        }

        var list = new List<AstrophotographyObject>();
        var known = new List<(double X, double Y)>();
        foreach (var s in GaiaTychoCatalog.QueryRegion(centre.RaDegrees, centre.DecDegrees, 2.5, 10.5, 5000))
        {
            if (!wcs.EquatorialToPixel(s.ToCoordinates(), out double x, out double y) || x < 30 || y < 30 || x > 1970 || y > 1970) continue;
            known.Add((x, y));
            list.Add(At(list.Count + 1, x, y, s.Mag));
        }

        (double X, double Y) Empty(int skip) => (
            from x in Enumerable.Range(10, 180) from y in Enumerable.Range(10, 180)
            where known.All(k => Math.Abs(k.X - (x * 10)) > 25 || Math.Abs(k.Y - (y * 10)) > 25)
                && wcs.PixelToEquatorial(x * 10, y * 10) is var at && GaiaTychoCatalog.QueryRegion(at.RaDegrees, at.DecDegrees, 0.035, 12, 1).Count == 0
            select (x * 10.0, y * 10.0)).Skip(skip).First();

        // Fainter than the catalogue goes: an ordinary star, however clear it is in the photo.
        var (fx, fy) = Empty(0);
        list.Add(At(90001, fx, fy, limit + 1));
        Assert.DoesNotContain(TransientAnomalyDetector.DetectAnomalies(list, wcs, 2000, 2000, requireCalibration: true), o => o.IsAnomaly);

        var (nx, ny) = Empty(400);
        list.Add(At(90002, nx, ny, 7.0));
        var flagged = TransientAnomalyDetector.DetectAnomalies(list, wcs, 2000, 2000, requireCalibration: true).Where(o => o.IsAnomaly).ToList();
        Assert.Equal(90002, Assert.Single(flagged).Id);
    }

    [Fact]
    public void Refiner_RecoversLensDistortionFromRealCatalogueStars()
    {
        var wcs = new WcsMatrix(new CelestialCoordinates(192.86, 27.13), W / 2.0, H / 2.0, 14.0, 0, W, H);
        var stars = new List<(double X, double Y, double Peak)>();
        var checks = new List<(double X, double Y, double Bx, double By)>();
        foreach (var s in GaiaTychoCatalog.QueryRegion(192.86, 27.13, 4, 10.5, 5000))
        {
            if (!wcs.EquatorialToPixel(s.ToCoordinates(), out double x, out double y) || x < 5 || y < 5 || x > W - 5 || y > H - 5) continue;
            double ux = (x - (W / 2.0)) / W, uy = (y - (H / 2.0)) / W;
            double bend = 1 + (0.03 * ((ux * ux) + (uy * uy)));
            double bx = (W / 2.0) + (ux * W * bend), by = (H / 2.0) + (uy * W * bend);
            stars.Add((bx, by, Math.Min(230, 20 * Math.Pow(10, (10.5 - s.Mag) / 2.5))));
            checks.Add((x, y, bx, by));
        }

        string path = Path.Combine(Path.GetTempPath(), $"astro_refine_{Guid.NewGuid():N}.png");
        try
        {
            using (var bmp = Render(15, 1.5, stars))
            using (var data = bmp.Encode(SKEncodedImageFormat.Png, 100))
            using (var file = File.Create(path))
            {
                data.SaveTo(file);
            }

            CatalogLockRefiner.Refine(path, wcs, out var report);
            Assert.NotNull(report);
            Assert.True(report!.MatchedStars >= 25, $"Matched {report.MatchedStars} of {stars.Count} stars");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Refiner_UsesFaintStarsInTheNarrowViewOfATelescope()
    {
        if (GaiaTychoCatalog.CompletenessMagnitude < 13) return; // The large catalogue is not installed.
        var truth = new WcsMatrix(new CelestialCoordinates(192.86, 27.13), W / 2.0, H / 2.0, 3.0, 0, W, H);
        var start = new WcsMatrix(new CelestialCoordinates(192.86, 27.13), (W / 2.0) + 5, (H / 2.0) - 4, 3.0, 0, W, H);
        var sky = GaiaTychoCatalog.QueryRegion(192.86, 27.13, 2, 13, 5000)
            .Select(s => (Coord: s.ToCoordinates(), Inside: truth.EquatorialToPixel(s.ToCoordinates(), out double x, out double y), X: x, Y: y, s.Mag))
            .Where(s => s.Inside && s.X > 5 && s.Y > 5 && s.X < W - 5 && s.Y < H - 5).ToList();
        string path = Path.Combine(Path.GetTempPath(), $"astro_narrow_{Guid.NewGuid():N}.png");
        try
        {
            using (var bmp = Render(15, 1.5, sky.Select(s => (s.X, s.Y, Math.Min(230, 25 * Math.Pow(10, (13 - s.Mag) / 2.5)))).ToList()))
            using (var data = bmp.Encode(SKEncodedImageFormat.Png, 100))
            using (var file = File.Create(path))
            {
                data.SaveTo(file);
            }

            var refined = CatalogLockRefiner.Refine(path, start, out var report);
            Assert.True(report?.MatchedStars >= 15, $"Matched {report?.MatchedStars} of {sky.Count} stars");
            var errors = sky.Select(s => refined.EquatorialToPixel(s.Coord, out double x, out double y) ? Math.Sqrt(Math.Pow(x - s.X, 2) + Math.Pow(y - s.Y, 2)) : 99).Order().ToList();
            Assert.True(errors[errors.Count * 9 / 10] < 1.0, $"90% of the stars within {errors[errors.Count * 9 / 10]:F2} px");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WholeFrameLock_PutsEveryStarInItsPlace_OrLeavesTheSolutionAlone(bool realSky)
    {
        // A wide phone lens, solved roughly: shifted, slightly turned, and bent towards the corners.
        var truth = new WcsMatrix(new CelestialCoordinates(305, 38), W / 2.0, H / 2.0, 170.0, 20, W, H);
        var start = new WcsMatrix(new CelestialCoordinates(305, 38), (W / 2.0) + 3, (H / 2.0) - 2, 170.3, 20.1, W, H);
        (double X, double Y) Bend(double x, double y)
        {
            double ux = (x - (W / 2.0)) / W, uy = (y - (H / 2.0)) / W, k = 1 + (0.03 * ((ux * ux) + (uy * uy)));
            return ((W / 2.0) + (ux * W * k), (H / 2.0) + (uy * W * k));
        }

        var r = new Random(8);
        var sky = new List<(CelestialCoordinates Coord, double X, double Y, double Mag)>();
        foreach (var s in GaiaTychoCatalog.QueryRegion(305, 38, 45, 7.5, 20000))
        {
            if (!truth.EquatorialToPixel(s.ToCoordinates(), out double x, out double y)) continue;
            var (bx, by) = Bend(x, y);
            if (bx > 3 && by > 3 && bx < W - 3 && by < H - 3) sky.Add((s.ToCoordinates(), bx, by, s.Mag));
        }

        var stars = sky.Select((s, i) =>
        {
            float snr = (float)Math.Pow(10, (9.5 - s.Mag) / 2.5);
            double x = realSky ? s.X + (r.NextDouble() * 0.4) - 0.2 : r.NextDouble() * W;
            double y = realSky ? s.Y + (r.NextDouble() * 0.4) - 0.2 : r.NextDouble() * H;
            return new AstrophotographyObject(i, new BoundingBox((float)x - 3, (float)y - 3, 6, 6), 0.9f, "star", Snr: snr);
        }).ToList();

        var result = WholeFrameLock.Refine("", start, stars, default);
        if (!realSky)
        {
            Assert.Null(result);
            return;
        }

        Assert.NotNull(result);
        var errors = sky.Select(s => result!.Value.Wcs.EquatorialToPixel(s.Coord, out double x, out double y) ? Math.Sqrt(Math.Pow(x - s.X, 2) + Math.Pow(y - s.Y, 2)) : 99).Order().ToList();
        Assert.True(errors[(int)(errors.Count * 0.98)] < 0.7, $"98% of the stars should be within 0.7 px, not {errors[(int)(errors.Count * 0.98)]:F2}");
    }

    [Fact]
    public void Transient_TellsGalaxyCoresAndPlanetsFromNewcomers()
    {
        // Andromeda to Pisces, as a phone sees it: the core of M31 and Saturn are no star, and no supernova either.
        var wcs = new WcsMatrix(new CelestialCoordinates(8, 22), 1000, 1000, 100.0, 0, 2000, 2000);
        var list = new List<AstrophotographyObject>();
        void Add(CelestialCoordinates at, double mag)
        {
            if (!wcs.EquatorialToPixel(at, out double x, out double y) || x < 30 || y < 30 || x > 1970 || y > 1970) return;
            float snr = (float)Math.Pow(10, (12 - mag) / 2.5);
            list.Add(new AstrophotographyObject(list.Count + 1, new BoundingBox((float)x - 4, (float)y - 4, 8, 8), ConfidenceClassifier.ConfidenceFromSnr(snr), "star", Snr: snr));
        }

        foreach (var s in GaiaTychoCatalog.QueryRegion(8, 22, 38, 7.5, 20000)) Add(s.ToCoordinates(), s.Mag);
        Add(new CelestialCoordinates(10.685, 41.269), 6.0);
        int core = list.Count;
        Add(new CelestialCoordinates(13.9, 3.2), 0.6);
        int planet = list.Count;
        Add(new CelestialCoordinates(8.31, 22.17), 5.0);
        int nova = list.Count;

        var flagged = TransientAnomalyDetector.DetectAnomalies(list, wcs, 2000, 2000, requireCalibration: true).Where(o => o.IsAnomaly).ToList();

        Assert.DoesNotContain(flagged, o => o.Id == core);
        Assert.Contains(flagged.Single(o => o.Id == planet).AnomalyType!, new[] { "Gezegen ya da asteroit olabilir", "Possibly a planet or asteroid" });
        Assert.DoesNotContain("planet", flagged.Single(o => o.Id == nova).AnomalyType!);
        Assert.Equal(2, flagged.Count);
    }
}
