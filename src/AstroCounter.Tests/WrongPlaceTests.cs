namespace AstroCounter.Tests;

using AstroCounter.Core.Astrometry;
using SkiaSharp;
using Xunit;

/// <summary>
/// The solver may say that it does not know a place, but must never name a wrong one. Every frame here is drawn from
/// the star catalogue, so its true place is known, or from random numbers, so that it has none.
/// </summary>
public class WrongPlaceTests
{
    private const int W = 1600, H = 1100;

    /// <summary>
    /// The frame that was placed in Perseus (RA 50.1, Dec +46.75) with 8 stars, and others that were misplaced.
    /// </summary>
    [Theory]
    [InlineData(83.8, -1.0, 45.0, 0.0, false)]
    [InlineData(165.0, 55.0, 90.0, 0.0, false)]
    [InlineData(160.1, -25.0, 138.9, 40.0, false)]
    [InlineData(202.2, 23.3, 95.9, 200.0, false)]
    [InlineData(178.3, 56.8, 73.1, 75.0, true)]
    [InlineData(303.5, -18.3, 106.3, 310.0, true)]
    public async Task RealSky_IsPlacedRightOrNotAtAll(double ra, double dec, double scale, double roll, bool mirrored)
    {
        var truth = Truth(ra, dec, scale, roll, mirrored);
        var result = await Solve(Sky(truth));
        if (result.IsSuccess) AssertAt(truth, result, 3.0);
        else Assert.Null(result.Wcs);
    }

    /// <summary>Frames that were solved before the proof was asked for stay solved, and as exactly.</summary>
    [Theory]
    [InlineData(83.8, -1.0, 70.0, 0.0, 0.0)]
    [InlineData(83.8, -1.0, 55.0, 0.0, 0.0)]
    [InlineData(310.0, 42.0, 110.0, 0.0, 0.0)]
    [InlineData(310.0, 42.0, 130.0, 0.0, 0.0)]
    [InlineData(305.0, 40.0, 90.0, 0.0, 0.0)]
    [InlineData(204.4, 67.8, 129.7, 120.0, 0.0)]
    [InlineData(24.8, 36.7, 113.8, 250.0, 0.0)]
    [InlineData(306.2428, 29.6278, 94.8123, 138.384, 0.034499)]
    public async Task RealSky_StaysSolved(double ra, double dec, double scale, double roll, double bend)
    {
        var truth = Truth(ra, dec, scale, roll, false);
        var result = await Solve(Sky(truth, bend));
        Assert.True(result.IsSuccess, result.Message);
        AssertAt(truth, result, 1.0, bend);
    }

    /// <summary>One in six of these used to get a place.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task RandomStars_HaveNoPlace(int group)
    {
        for (int seed = (group * 10) + 1; seed <= (group * 10) + 10; seed++)
        {
            var r = new Random(seed);
            var stars = Enumerable.Range(0, r.Next(40, 1200))
                .Select(_ => (r.NextDouble() * W, r.NextDouble() * H, Math.Max(0.5, 8 + (2 * Math.Log10(Math.Max(1e-6, r.NextDouble()))))))
                .ToList();
            var result = await Solve(stars);
            Assert.False(result.IsSuccess, $"Seed {seed}: {result.Message}");
            Assert.Null(result.Wcs);
        }
    }

    /// <summary>A lens correction must not make a place look good that it does not belong to.</summary>
    [Fact]
    public async Task LensCorrection_DoesNotBendAWrongPlaceIntoTheSky()
    {
        var stars = Sky(Truth(83.8, -1.0, 45.0, 0, false));
        var wrong = Truth(50.1, 46.75, 45.0, 0, false);
        await WithFrame(stars, path =>
        {
            var refined = CatalogLockRefiner.Refine(path, wrong, out var report);
            Assert.Null(report);
            Assert.Same(wrong, refined);
            return Task.FromResult(0);
        });
    }

    [Theory]
    [InlineData(83.8, -1.0, 45.0)]
    [InlineData(30.0, 20.0, 60.0)]
    [InlineData(200.0, 75.0, 120.0)]
    [InlineData(265.0, -25.0, 80.0)]
    public void Evidence_ProvesTheTruePlaceAndNoOther(double ra, double dec, double scale)
    {
        var truth = Truth(ra, dec, scale, 25, false);
        var photo = Sky(truth).OrderBy(s => s.Mag).Take(300).Select(s => new StarPatternPlateSolver.DetectedStar(s.X, s.Y, 10 - s.Mag)).ToList();

        // As roughly as the pattern search finds it: some pixels aside, slightly turned and scaled.
        var rough = new WcsMatrix(truth.CenterCoordinates, (W / 2.0) + 5, (H / 2.0) - 4, scale * 1.003, 25.2, W, H);
        Assert.True(PlaceEvidence.IsProven(photo, rough), $"True place: {PlaceEvidence.LogFalseAlarms(photo, rough):F1}");

        var r = new Random(3);
        for (int i = 0; i < 25; i++)
        {
            var other = Truth(r.NextDouble() * 360, (r.NextDouble() * 160) - 80, scale * (0.7 + (0.6 * r.NextDouble())), r.NextDouble() * 360, i % 2 == 1);
            if (other.CenterCoordinates.AngularDistanceTo(truth.CenterCoordinates) < 5) continue;
            Assert.False(PlaceEvidence.IsProven(photo, other), $"{other.CenterCoordinates}: {PlaceEvidence.LogFalseAlarms(photo, other):F1}");
        }
    }

    [Fact]
    public void LogTail_IsTheBinomialTail()
    {
        Assert.Equal(Math.Log10(11.0 / 1024), PlaceEvidence.LogTail(10, 9, 0.5), 9);
        Assert.Equal(-300, PlaceEvidence.LogTail(150, 150, 0.01), 6);
        Assert.Equal(0, PlaceEvidence.LogTail(10, 0, 0.5));
        Assert.Equal(0, PlaceEvidence.LogTail(5, 6, 0.5));
        Assert.Equal(0, PlaceEvidence.LogTail(-2, -3, 0.5));
    }

    private static WcsMatrix Truth(double ra, double dec, double scale, double roll, bool mirrored)
        => new(new CelestialCoordinates(ra, dec), W / 2.0, H / 2.0, scale, roll, W, H, isFlippedHorizontally: mirrored);

    /// <summary>Where a barrel lens puts a point of the undistorted frame.</summary>
    private static (double X, double Y) Bend(double x, double y, double bend)
    {
        double u = (x - (W / 2.0)) / W, v = (y - (H / 2.0)) / W, k = 1 - (2 * bend * ((u * u) + (v * v)));
        return ((W / 2.0) + (u * W * k), (H / 2.0) + (v * W * k));
    }

    private static List<(double X, double Y, double Mag)> Sky(WcsMatrix wcs, double bend = 0)
    {
        var stars = new List<(double X, double Y, double Mag)>();
        foreach (var s in HipparcosCatalog.AllStars.ToArray())
        {
            if (s.Mag > 8 || wcs.CenterCoordinates.AngularDistanceTo(s.ToCoordinates()) > 60) continue;
            if (!wcs.EquatorialToPixel(s.ToCoordinates(), out double x, out double y)) continue;
            (x, y) = Bend(x, y, bend);
            if (x > -9 && y > -9 && x < W + 9 && y < H + 9) stars.Add((x, y, s.Mag));
        }

        return stars;
    }

    private static Task<PlateSolvingResult> Solve(List<(double X, double Y, double Mag)> stars)
        => WithFrame(stars, path => new HybridPlateSolver().SolveAsync(path, W, H));

    private static async Task<T> WithFrame<T>(List<(double X, double Y, double Mag)> stars, Func<string, Task<T>> use)
    {
        string path = Path.Combine(Path.GetTempPath(), $"astro_place_{Guid.NewGuid():N}.png");
        try
        {
            using (var bitmap = new SKBitmap(W, H))
            {
                using var canvas = new SKCanvas(bitmap);
                using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.8f);
                canvas.Clear(new SKColor(12, 13, 18));
                foreach (var (x, y, mag) in stars)
                {
                    using var paint = new SKPaint { IsAntialias = true, MaskFilter = blur, Color = SKColors.White.WithAlpha((byte)Math.Clamp(300 - (28 * mag), 70, 255)) };
                    canvas.DrawCircle((float)(x + 0.5), (float)(y + 0.5), (float)Math.Max(1.3, 7.5 - (0.9 * mag)), paint);
                }

                canvas.Flush();
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                using var file = File.Create(path);
                data.SaveTo(file);
            }

            return await use(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Compares the places of known sky positions in the photo, over the whole frame.</summary>
    private static void AssertAt(WcsMatrix truth, PlateSolvingResult result, double pixels, double bend = 0)
    {
        for (int i = 1; i < 10; i++)
        {
            for (int j = 1; j < 10; j++)
            {
                double x = W * i / 10.0, y = H * j / 10.0;
                Assert.True(result.Wcs!.EquatorialToPixel(truth.PixelToEquatorial(x, y), out double px, out double py), result.Message);
                var (tx, ty) = Bend(x, y, bend);
                double off = Math.Sqrt(Math.Pow(px - tx - 0.5, 2) + Math.Pow(py - ty - 0.5, 2));
                Assert.True(off < pixels, $"{off:F1} px off at {x:F0}, {y:F0}: {result.Message}");
            }
        }
    }
}
