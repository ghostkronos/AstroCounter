namespace AstroCounter.Tests;

using AstroCounter.Core.Astrometry;
using SkiaSharp;
using Xunit;

/// <summary>
/// Photos through real lenses: from fisheye to telephoto, with bent edges and an optical centre off the middle. The
/// lens is worked out here on its own, not with <see cref="WcsMatrix"/>, so the solver is not checked against itself.
/// </summary>
public class LensTests
{
    private const int W = 1800, H = 1200;
    private static readonly double Half = Math.Sqrt(((double)W * W) + ((double)H * H)) / 2;

    /// <summary>Lens with a focal length in 35 mm terms; bend is the share by which the corner moves in or out.</summary>
    private sealed record Lens(double Ra, double Dec, double Roll, double Focal, double Bend = 0, bool Fisheye = false, double Aside = 0)
    {
        private double F => Focal / 21.63 * Half;

        private (double X, double Y) Middle => ((W / 2.0) + (Aside * W), (H / 2.0) - (Aside * W * 0.6));

        private double Radius(double angle)
        {
            double r = Fisheye ? F * angle : F * Math.Tan(angle), u = r / Half;
            return r * (1 + (Bend * u * u));
        }

        private double Widest => Fisheye ? 1.75 : Bend < 0 ? Math.Min(1.45, Math.Atan(Half / F * Math.Sqrt(1 / (-3 * Bend)))) : 1.45;

        public CelestialCoordinates At(double x, double y)
        {
            double dx = x - Middle.X, dy = y - Middle.Y, r = Math.Sqrt((dx * dx) + (dy * dy)), lo = 0, hi = Widest;
            if (r < 1e-9) return new CelestialCoordinates(Ra, Dec);
            for (int i = 0; i < 60; i++)
            {
                double mid = (lo + hi) / 2;
                if (Radius(mid) < r) lo = mid; else hi = mid;
            }

            double s = Math.Sin(lo) / r, along = Math.Cos(lo), turn = Roll * Math.PI / 180, a = Ra * Math.PI / 180, d = Dec * Math.PI / 180;
            double east = ((-Math.Cos(turn) * dx) + (Math.Sin(turn) * dy)) * s, north = ((-Math.Sin(turn) * dx) - (Math.Cos(turn) * dy)) * s;
            double vx = (along * Math.Cos(d) * Math.Cos(a)) - (east * Math.Sin(a)) - (north * Math.Sin(d) * Math.Cos(a));
            double vy = (along * Math.Cos(d) * Math.Sin(a)) + (east * Math.Cos(a)) - (north * Math.Sin(d) * Math.Sin(a));
            return CelestialCoordinates.FromRadians(Math.Atan2(vy, vx), Math.Asin(Math.Clamp((along * Math.Sin(d)) + (north * Math.Cos(d)), -1, 1)));
        }

        public (double X, double Y)? See(CelestialCoordinates c)
        {
            double a = c.RaRadians - (Ra * Math.PI / 180), d = c.DecRadians, d0 = Dec * Math.PI / 180, turn = Roll * Math.PI / 180;
            double angle = Math.Acos(Math.Clamp((Math.Sin(d0) * Math.Sin(d)) + (Math.Cos(d0) * Math.Cos(d) * Math.Cos(a)), -1, 1));
            if (angle > Widest) return null;
            double east = Math.Cos(d) * Math.Sin(a), north = (Math.Cos(d0) * Math.Sin(d)) - (Math.Sin(d0) * Math.Cos(d) * Math.Cos(a));
            double s = Radius(angle) / Math.Max(1e-12, Math.Sqrt((east * east) + (north * north)));
            return (Middle.X + (s * ((-Math.Cos(turn) * east) - (Math.Sin(turn) * north))), Middle.Y + (s * ((Math.Sin(turn) * east) - (Math.Cos(turn) * north))));
        }

        /// <summary>Angle of one pixel in the middle of the photo.</summary>
        public double Pixel => Math.Atan(1 / F) * 180 / Math.PI;
    }

    [Theory]
    [InlineData(82, 4, 20, 13, 0.0, false, 0.0)]        // phone, 0.5x camera
    [InlineData(300, 38, 200, 13, -0.08, false, 0.0)]
    [InlineData(190, 55, 75, 16, -0.05, false, 0.0)]
    [InlineData(82, 4, 310, 24, 0.0, false, 0.0)]       // phone, main camera
    [InlineData(300, 32, 20, 24, -0.10, false, 0.0)]
    [InlineData(28, 54, 100, 24, 0.06, false, 0.0)]
    [InlineData(14, 38, 250, 24, -0.05, false, 0.03)]
    [InlineData(210, 35, 40, 50, -0.03, false, 0.0)]
    [InlineData(242, 30, 140, 50, 0.05, false, 0.02)]
    [InlineData(320, 50, 10, 85, 0.0, false, 0.0)]
    [InlineData(88, 32, 60, 85, -0.05, false, 0.0)]
    [InlineData(82, 4, 160, 15, 0.0, true, 0.0)]
    [InlineData(300, 38, 30, 24, 0.0, true, 0.0)]
    [InlineData(190, 58, 280, 24, -0.05, true, 0.0)]
    public async Task Photo_SitsOnTheSkyUpToItsCorners(double ra, double dec, double roll, double focal, double bend, bool fisheye, double aside)
    {
        var lens = new Lens(ra, dec, roll, focal, bend, fisheye, aside);
        var result = await Solve(lens);
        Assert.True(result.IsSuccess, result.Message);
        var wcs = result.Wcs!;

        // Up to here both kinds of lens fit the middle; a straight lens taken for a fisheye loses the stars in the corners.
        if (focal <= 24) Assert.Equal(fisheye ? SkyProjection.Fisheye : SkyProjection.Rectilinear, wcs.Projection);
        foreach (var (x, y, limit) in new[]
        {
            (W / 2.0, H / 2.0, 0.5), (0, H / 2.0, 1.0), (W, H / 2.0, 1.0), (W / 2.0, 0, 1.0), (W / 2.0, H, 1.0),
            (0, 0, 3.0), (W, 0, 3.0), (0, H, 3.0), (W, H, 3.0),
        })
        {
            var sky = lens.At(x, y);
            double off = wcs.PixelToEquatorial(x, y).AngularDistanceTo(sky) / lens.Pixel;
            Assert.True(off < limit, $"({x}, {y}) is {off:F2} px off the sky");

            // And back: the same point of the sky is drawn where the photo has it.
            Assert.True(wcs.EquatorialToPixel(sky, out double bx, out double by));
            Assert.InRange(Math.Sqrt(Math.Pow(bx - x, 2) + Math.Pow(by - y, 2)), 0, limit * 2.5);
        }
    }

    [Theory]
    [InlineData(SkyProjection.Map, 120, 88)]
    [InlineData(SkyProjection.Rectilinear, 120, 88)]
    [InlineData(SkyProjection.Fisheye, 240, 99)]
    public void Projection_ThereAndBackIsTheSamePixel(SkyProjection projection, double scale, double reach)
    {
        var wcs = new WcsMatrix(new CelestialCoordinates(120, 62), 900, 600, scale, 33, 1800, 1200, projection: projection);
        int seen = 0;
        for (int x = -900; x <= 2700; x += 150)
        {
            for (int y = -600; y <= 1800; y += 150)
            {
                var sky = wcs.PixelToEquatorial(x, y);
                if (wcs.CenterCoordinates.AngularDistanceTo(sky) > reach) continue;
                Assert.True(wcs.EquatorialToPixel(sky, out double bx, out double by));
                Assert.Equal(x, bx, 3);
                Assert.Equal(y, by, 3);
                seen++;
            }
        }

        Assert.True(seen > 200, $"{seen}");
    }

    [Fact]
    public void Fisheye_AnglesGrowEvenlyFromTheCentre()
    {
        var wcs = new WcsMatrix(new CelestialCoordinates(200, 10), 900, 600, 360, 0, 1800, 1200, projection: SkyProjection.Fisheye);
        foreach (double angle in new[] { 1.0, 30.0, 60.0, 90.0 })
        {
            Assert.Equal(angle, wcs.CenterCoordinates.AngularDistanceTo(wcs.PixelToEquatorial(900 + (angle * 10), 600)), 6);
        }
    }

    [Fact]
    public void WithProjection_KeepsTheMiddleOfThePhoto()
    {
        foreach (bool mirrored in new[] { false, true })
        {
            var start = new WcsMatrix(new CelestialCoordinates(80, 20), 700, 500, 100, 215, W, H, isFlippedHorizontally: mirrored);
            var fisheye = start.WithProjection(SkyProjection.Fisheye);
            Assert.Equal(SkyProjection.Fisheye, fisheye.Projection);
            foreach (var (x, y) in new[] { (900, 600), (960, 600), (900, 660), (850, 560) })
            {
                Assert.True(fisheye.EquatorialToPixel(start.PixelToEquatorial(x, y), out double bx, out double by));
                Assert.InRange(Math.Abs(bx - x) + Math.Abs(by - y), 0, 1.5);
            }
        }
    }

    private static async Task<PlateSolvingResult> Solve(Lens lens)
    {
        string path = Path.Combine(Path.GetTempPath(), $"astro_lens_{Guid.NewGuid():N}.png");
        try
        {
            double faintest = lens.Focal >= 85 ? 9 : lens.Focal >= 50 ? 8 : 6.8;
            using (var bitmap = new SKBitmap(W, H))
            {
                using var canvas = new SKCanvas(bitmap);
                using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.8f);
                canvas.Clear(new SKColor(12, 13, 18));
                foreach (var s in HipparcosCatalog.AllStars.ToArray())
                {
                    if (s.Mag > faintest || lens.See(s.ToCoordinates()) is not { } p || p.X < -9 || p.Y < -9 || p.X > W + 9 || p.Y > H + 9) continue;
                    double mag = s.Mag - (faintest - 7.2);
                    using var paint = new SKPaint { IsAntialias = true, MaskFilter = blur, Color = SKColors.White.WithAlpha((byte)Math.Clamp(300 - (28 * mag), 70, 255)) };
                    canvas.DrawCircle((float)(p.X + 0.5), (float)(p.Y + 0.5), (float)Math.Clamp(7.5 - (0.9 * mag), 1.3, 9), paint);
                }

                canvas.Flush();
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                using var file = File.Create(path);
                data.SaveTo(file);
            }

            return await new HybridPlateSolver().SolveAsync(path, W, H);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
