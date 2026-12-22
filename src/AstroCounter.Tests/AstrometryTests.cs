namespace AstroCounter.Tests;

using AstroCounter.Core.Astrometry;
using Xunit;

public class AstrometryTests
{
    [Fact]
    public void CelestialCoordinates_NormalizesRaAndDecCorrectly()
    {
        // 370 degrees RA should normalize to 10 degrees
        var c1 = new CelestialCoordinates(370.0, 45.0);
        Assert.Equal(10.0, c1.RaDegrees, precision: 4);
        Assert.Equal(45.0, c1.DecDegrees, precision: 4);

        // Negative RA (-30 deg) should normalize to 330 deg
        var c2 = new CelestialCoordinates(-30.0, -100.0);
        Assert.Equal(330.0, c2.RaDegrees, precision: 4);
        // Dec clamped to -90
        Assert.Equal(-90.0, c2.DecDegrees, precision: 4);
    }

    [Fact]
    public void CelestialCoordinates_FormatStringsCorrectly()
    {
        // M31 coordinates: RA ~ 10.6847 deg -> 00h 42m 44.3s, Dec ~ 41.2687 deg -> +41° 16′ 07″
        var m31 = new CelestialCoordinates(10.6847, 41.2687);
        string raStr = m31.FormatRa();
        string decStr = m31.FormatDec();

        Assert.StartsWith("00h 42m", raStr);
        Assert.StartsWith("+41° 16′", decStr);
    }

    [Fact]
    public void WcsMatrix_RoundTripProjection_PreservesCoordinates()
    {
        var center = new CelestialCoordinates(10.6847, 41.2687); // M31
        int width = 3000;
        int height = 2000;
        double pixelScale = 1.5; // arcsec/pixel

        var wcs = new WcsMatrix(
            centerCoordinates: center,
            referencePixelX: width / 2.0,
            referencePixelY: height / 2.0,
            pixelScaleArcsec: pixelScale,
            rotationDegrees: 15.0,
            imageWidth: width,
            imageHeight: height);

        // Center pixel should project exactly back to center RA/Dec
        var centerEquatorial = wcs.PixelToEquatorial(width / 2.0, height / 2.0);
        Assert.Equal(center.RaDegrees, centerEquatorial.RaDegrees, precision: 4);
        Assert.Equal(center.DecDegrees, centerEquatorial.DecDegrees, precision: 4);

        // Arbitrary pixel round-trip
        double px = 750.0;
        double py = 1200.0;
        var coord = wcs.PixelToEquatorial(px, py);

        bool projected = wcs.EquatorialToPixel(coord, out double backX, out double backY);
        Assert.True(projected);
        Assert.Equal(px, backX, precision: 1);
        Assert.Equal(py, backY, precision: 1);
    }

    [Fact]
    public void WcsMatrix_WithPixelShift_AccuratelyShiftsPredictedPixels()
    {
        var center = new CelestialCoordinates(10.6847, 41.2687);
        int width = 3000;
        int height = 2000;
        double pixelScale = 1.5;

        var wcs = new WcsMatrix(center, width / 2.0, height / 2.0, pixelScale, 25.0, width, height);

        var testCoord = new CelestialCoordinates(10.80, 41.40);
        wcs.EquatorialToPixel(testCoord, out double origPx, out double origPy);

        double shiftX = 18.5;
        double shiftY = -12.3;

        var shiftedWcs = wcs.WithPixelShift(shiftX, shiftY);
        shiftedWcs.EquatorialToPixel(testCoord, out double newPx, out double newPy);

        Assert.Equal(origPx + shiftX, newPx, precision: 1);
        Assert.Equal(origPy + shiftY, newPy, precision: 1);
    }

    [Fact]
    public void WcsMatrix_WithRadialDistortion_RoundTripMatchesAccurately()
    {
        var center = new CelestialCoordinates(10.6847, 41.2687);
        int width = 4000;
        int height = 3000;
        double pixelScale = 2.0;

        // Realistic lens distortion (barrel k1=-0.06, k2=+0.01)
        var wcs = new WcsMatrix(
            centerCoordinates: center,
            referencePixelX: width / 2.0,
            referencePixelY: height / 2.0,
            pixelScaleArcsec: pixelScale,
            rotationDegrees: 25.0,
            imageWidth: width,
            imageHeight: height,
            radialDistortionK1: -0.06,
            radialDistortionK2: 0.01);

        (double x, double y)[] testPixels =
        {
            (width / 2.0, height / 2.0),
            (1000.0, 1200.0),
            (200.0, 300.0),
            (3800.0, 2700.0)
        };

        foreach (var (px, py) in testPixels)
        {
            var coord = wcs.PixelToEquatorial(px, py);
            bool projected = wcs.EquatorialToPixel(coord, out double backX, out double backY);
            Assert.True(projected);
            Assert.Equal(px, backX, precision: 1);
            Assert.Equal(py, backY, precision: 1);
        }
    }

    [Fact]
    public async Task CataloguePlateSolver_SolvesAndromedaImageSuccessfully()
    {
        var solver = new CataloguePlateSolver();
        var result = await solver.SolveAsync("m31_andromeda_stacked.tif", 4000, 3000);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Wcs);
        Assert.Contains("Andromeda", result.TargetName);
        Assert.Equal(10.6847, result.Wcs!.CenterCoordinates.RaDegrees, precision: 2);
        Assert.Equal(41.2687, result.Wcs.CenterCoordinates.DecDegrees, precision: 2);
    }

    [Fact]
    public async Task HybridPlateSolver_ReportsFileNameMatchAsEstimateWithoutCoordinates()
    {
        var hybrid = new HybridPlateSolver();
        var result = await hybrid.SolveAsync("m42_orion_nebula.png", 1920, 1080);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Wcs);
        Assert.Contains("Orion", result.EstimatedTarget);
    }

    [Fact]
    public void StellariumStatus_ContractsWorkCorrectly()
    {
        var disconnected = AstroCounter.Core.Stellarium.StellariumStatus.Disconnected("http://localhost:8090");
        Assert.False(disconnected.IsConnected);

        var coord = new CelestialCoordinates(180.0, 30.0);
        var connected = AstroCounter.Core.Stellarium.StellariumStatus.Connected(coord, 45.0, "Jupiter", "http://localhost:8090");
        Assert.True(connected.IsConnected);
        Assert.Equal("Jupiter", connected.SelectedObjectName);
        Assert.Equal(180.0, connected.CurrentCoordinates.RaDegrees, precision: 4);
    }

    [Fact]
    public void StellariumLauncher_FindsExecutableOrReturnsNullGracefully()
    {
        string? exe = AstroCounter.Core.Stellarium.StellariumLauncher.FindStellariumExecutable();
        // Should not throw, returns valid path or null
        if (exe != null)
        {
            Assert.True(System.IO.File.Exists(exe));
            Assert.Contains("stellarium", exe, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task StarPatternPlateSolver_SolvesStarFieldByTriangleGeometry()
    {
        // Large enough to hold all 16 stars; a photo cannot show stars outside its own edges.
        int width = 3700;
        int height = 3800;
        var trueCenter = new CelestialCoordinates(82.0, 4.0); // Orion - Taurus
        var trueWcs = new WcsMatrix(
            centerCoordinates: trueCenter,
            referencePixelX: width / 2.0,
            referencePixelY: height / 2.0,
            pixelScaleArcsec: 55.0,
            rotationDegrees: 18.0,
            imageWidth: width,
            imageHeight: height);

        // Project J2000 stars from the Orion-Taurus region into synthetic detected star centroids
        (double Ra, double Dec, float Flux)[] catalogStars =
        [
            (78.634, -8.202, 990f), // Rigel
            (88.793, 7.407, 970f),  // Betelgeuse
            (68.980, 16.509, 950f), // Aldebaran
            (81.283, 6.350, 920f),  // Bellatrix
            (81.573, 28.608, 910f), // Elnath
            (84.053, -1.202, 900f), // Alnilam
            (85.190, -1.943, 890f), // Alnitak
            (99.428, 16.399, 880f), // Alhena
            (86.939, -9.669, 870f), // Saiph
            (83.002, -0.299, 860f), // Mintaka
            (84.411, 21.143, 840f), // Zeta Tau
            (83.822, -5.391, 830f), // M42
            (67.166, 15.871, 800f), // Theta2 Tau
            (60.170, 12.490, 790f), // Lambda Tau
            (67.154, 19.180, 780f), // Epsilon Tau
            (64.948, 15.628, 770f), // Gamma Tau
        ];

        var syntheticObjects = new System.Collections.Generic.List<AstroCounter.Core.Models.AstrophotographyObject>();
        int id = 1;
        foreach (var s in catalogStars)
        {
            if (trueWcs.EquatorialToPixel(new CelestialCoordinates(s.Ra, s.Dec), out double px, out double py))
            {
                syntheticObjects.Add(new AstroCounter.Core.Models.AstrophotographyObject(
                    id++,
                    new AstroCounter.Core.Models.BoundingBox((float)px - 4f, (float)py - 4f, 8f, 8f),
                    s.Flux / 1000f,
                    "star",
                    s.Flux));
            }
        }

        var solver = new StarPatternPlateSolver();
        var res = await solver.SolveAsync("", width, height, syntheticObjects);

        Assert.True(res.IsSuccess);
        Assert.NotNull(res.Wcs);
        Assert.True(res.MatchedStarCount >= 10);
        Assert.InRange(res.Wcs!.CenterCoordinates.RaDegrees, 80.5, 83.5);
        Assert.InRange(res.Wcs.CenterCoordinates.DecDegrees, 2.5, 5.5);
        Assert.InRange(res.Wcs.PixelScaleArcsec, 52.0, 58.0);
    }

    [Fact]
    public void AutoBalanceBrightness_NormalizesTooDarkAndTooBrightImages()
    {
        int w = 256, h = 256;

        // 1. TooDark synthetic image (pitch-black background = 0, faint stars = 8..18, plus a couple hot pixels at 230)
        using var darkBmp = new SkiaSharp.SKBitmap(w, h, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        darkBmp.Erase(new SkiaSharp.SKColor(0, 0, 0, 255));
        for (int i = 10; i < w - 10; i += 20)
        {
            for (int j = 10; j < h - 10; j += 20)
            {
                darkBmp.SetPixel(i, j, new SkiaSharp.SKColor(14, 14, 14, 255));
            }
        }
        // Add a few saturated hot pixels that previously tricked p9997 into skipping TooDark
        darkBmp.SetPixel(50, 50, new SkiaSharp.SKColor(240, 240, 240, 255));
        darkBmp.SetPixel(120, 120, new SkiaSharp.SKColor(250, 250, 250, 255));

        using var balancedDark = AstroCounter.Core.Processing.ImagePreprocessor.AutoBalanceBrightness(darkBmp, out var darkInfo);
        Assert.Equal(AstroCounter.Core.Processing.ImagePreprocessor.ExposureState.TooDark, darkInfo.State);
        Assert.True(darkInfo.WasAdjusted);
        Assert.True(balancedDark.GetPixel(30, 30).Green > 110);

        // 2. TooBright synthetic image (washed-out sky glow = 145, stars = 235)
        using var brightBmp = new SkiaSharp.SKBitmap(w, h, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        brightBmp.Erase(new SkiaSharp.SKColor(150, 140, 130, 255));
        for (int i = 10; i < w - 10; i += 20)
        {
            for (int j = 10; j < h - 10; j += 20)
            {
                brightBmp.SetPixel(i, j, new SkiaSharp.SKColor(245, 245, 245, 255));
            }
        }
        using var balancedBright = AstroCounter.Core.Processing.ImagePreprocessor.AutoBalanceBrightness(brightBmp, out var brightInfo);
        Assert.Equal(AstroCounter.Core.Processing.ImagePreprocessor.ExposureState.TooBright, brightInfo.State);
        Assert.True(brightInfo.WasAdjusted);
        Assert.True(balancedBright.GetPixel(15, 15).Green < 25); // Sky glow subtracted to dark floor

        // 3. Optimal synthetic image (sky background = 18, bright stars = 240)
        using var optBmp = new SkiaSharp.SKBitmap(w, h, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        optBmp.Erase(new SkiaSharp.SKColor(18, 18, 20, 255));
        for (int i = 8; i < w - 8; i += 12)
        {
            for (int j = 8; j < h - 8; j += 12)
            {
                optBmp.SetPixel(i, j, new SkiaSharp.SKColor(245, 245, 245, 255));
                optBmp.SetPixel(i + 1, j, new SkiaSharp.SKColor(210, 210, 210, 255));
            }
        }
        using var balancedOpt = AstroCounter.Core.Processing.ImagePreprocessor.AutoBalanceBrightness(optBmp, out var optInfo);
        Assert.Equal(AstroCounter.Core.Processing.ImagePreprocessor.ExposureState.Optimal, optInfo.State);
        Assert.False(optInfo.WasAdjusted);
    }

    [Fact]
    public async Task StarPatternPlateSolver_RejectsRandomUnmatchedStarField_NeverFalseMatchesAndromeda()
    {
        var rng = new System.Random(42);
        int width = 2000;
        int height = 1500;
        var randomStars = new System.Collections.Generic.List<AstroCounter.Core.Models.AstrophotographyObject>();

        for (int i = 0; i < 30; i++)
        {
            float px = (float)(100 + rng.NextDouble() * (width - 200));
            float py = (float)(100 + rng.NextDouble() * (height - 200));
            float flux = 900f - (i * 20f);
            randomStars.Add(new AstroCounter.Core.Models.AstrophotographyObject(
                i + 1,
                new AstroCounter.Core.Models.BoundingBox(px - 3f, py - 3f, 6f, 6f),
                0.85f,
                "star",
                flux));
        }

        var solver = new StarPatternPlateSolver();
        var res = await solver.SolveAsync("", width, height, randomStars);

        Assert.False(res.IsSuccess);
        Assert.Null(res.Wcs);
    }

    [Fact]
    public void WcsMatrix_NearNorthPole_NoSingularityOrSignFlip()
    {
        // Tangent plane centered near North Celestial Pole
        var center = new CelestialCoordinates(0.0, 89.5);
        int width = 2000;
        int height = 2000;
        double pixelScale = 2.0; // 2 arcsec/px -> 4000 arcsec = 1.11 degrees FOV

        var wcs = new WcsMatrix(
            centerCoordinates: center,
            referencePixelX: width / 2.0,
            referencePixelY: height / 2.0,
            pixelScaleArcsec: pixelScale,
            rotationDegrees: 0.0,
            imageWidth: width,
            imageHeight: height);

        // Center pixel should be at Dec +89.5
        var centerEq = wcs.PixelToEquatorial(width / 2.0, height / 2.0);
        Assert.Equal(89.5, centerEq.DecDegrees, precision: 3);

        // Pixel north of center (towards and across the pole, dy < 0)
        // 1500 pixels up is 3000 arcsec = 0.833 deg north of Dec 89.5 deg -> across the pole into Dec ~89.67 deg!
        var pastPoleEq = wcs.PixelToEquatorial(width / 2.0, (height / 2.0) - 1500.0);

        // Must remain in northern hemisphere (positive Dec > 80 deg), NEVER flipping to negative/south
        Assert.True(pastPoleEq.DecDegrees > 80.0, $"Dec flipped sign: {pastPoleEq.DecDegrees}");
        Assert.True(pastPoleEq.DecDegrees <= 90.0, $"Dec out of range: {pastPoleEq.DecDegrees}");

        // Round-trip back to pixel
        bool back = wcs.EquatorialToPixel(pastPoleEq, out double bx, out double by);
        Assert.True(back);
        Assert.Equal(width / 2.0, bx, precision: 1);
        Assert.Equal((height / 2.0) - 1500.0, by, precision: 1);
    }

    [Fact]
    public void CataloguePlateSolver_ContainsExpandedTargets()
    {
        var targets = CataloguePlateSolver.KnownCatalogues;
        Assert.Contains(targets, t => t.Id == "Sirius");
        Assert.Contains(targets, t => t.Id == "Regulus");
        Assert.Contains(targets, t => t.Id == "Spica");
        Assert.Contains(targets, t => t.Id == "M84");
        Assert.Contains(targets, t => t.Id == "NGC3628");
        Assert.Contains(targets, t => t.Id == "Polaris");
    }
    [Fact]
    public void WcsMatrix_WithRadialDistortion_RoundTripsPixelCoordinates()
    {
        var center = new CelestialCoordinates(220.0, 35.0);
        int width = 4000;
        int height = 3000;
        double pixelScale = 70.0;
        double k1 = -0.035; // typical wide-angle barrel distortion

        var wcs = new WcsMatrix(
            center,
            width / 2.0,
            height / 2.0,
            pixelScale,
            rotationDegrees: 45.0,
            width,
            height,
            radialDistortionK1: k1);

        Assert.Equal(k1, wcs.RadialDistortionK1);

        // Center pixel should round-trip perfectly
        var centerEq = wcs.PixelToEquatorial(width / 2.0, height / 2.0);
        Assert.Equal(center.RaDegrees, centerEq.RaDegrees, precision: 3);
        Assert.Equal(center.DecDegrees, centerEq.DecDegrees, precision: 3);

        // Near-corner pixel with radial distortion
        double px = 300.0;
        double py = 400.0;
        var cornerEq = wcs.PixelToEquatorial(px, py);
        bool projected = wcs.EquatorialToPixel(cornerEq, out double bx, out double by);

        Assert.True(projected);
        Assert.Equal(px, bx, precision: 1);
        Assert.Equal(py, by, precision: 1);
    }

    [Fact]
    public void ImagePreprocessor_CorrectLensDistortion_DeWarpsImage()
    {
        int w = 200, h = 200;
        using var bmp = new SkiaSharp.SKBitmap(w, h, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        bmp.Erase(new SkiaSharp.SKColor(10, 10, 10, 255));

        // Draw a test star at corner
        bmp.SetPixel(20, 20, new SkiaSharp.SKColor(250, 250, 250, 255));

        // Correct barrel distortion (k1 > 0 expands corners outward)
        using var dewarped = AstroCounter.Core.Processing.ImagePreprocessor.CorrectLensDistortion(bmp, 0.05f);
        Assert.NotNull(dewarped);
        Assert.Equal(w, dewarped.Width);
        Assert.Equal(h, dewarped.Height);

        // Center pixel should remain undisturbed dark background
        Assert.Equal(10, dewarped.GetPixel(100, 100).Red);
    }

    [Fact]
    public async Task StarPatternPlateSolver_GeneratesFailureDiagnostics()
    {
        var solver = new StarPatternPlateSolver();
        // Zero stars
        var resEmpty = await solver.SolveAsync("", 1000, 1000, Array.Empty<AstroCounter.Core.Models.AstrophotographyObject>());
        Assert.False(resEmpty.IsSuccess);
        Assert.NotNull(resEmpty.DiagnosticReason);
        Assert.True(resEmpty.DiagnosticReason.Contains("Yetersiz") || resEmpty.DiagnosticReason.Contains("Insufficient") || resEmpty.DiagnosticReason.Contains("Could not"));

        // High resolution failure diagnostics
        var res108M = await solver.SolveAsync("", 9000, 12000, new List<AstroCounter.Core.Models.AstrophotographyObject>
        {
            new(1, new(100, 100, 10, 10), 0.9f),
            new(2, new(200, 200, 10, 10), 0.9f),
            new(3, new(300, 300, 10, 10), 0.9f),
            new(4, new(400, 400, 10, 10), 0.9f),
            new(5, new(500, 500, 10, 10), 0.9f),
            new(6, new(600, 600, 10, 10), 0.9f),
            new(7, new(700, 700, 10, 10), 0.9f),
        });
        Assert.False(res108M.IsSuccess);
        Assert.NotNull(res108M.DiagnosticReason);
        Assert.Contains("108M", res108M.DiagnosticReason);
    }

    [Fact]
    public async Task StarPatternPlateSolver_SolvesNorthAmericaNebulaDeepField_WithAccurateOrientationAndFov()
    {
        string uploadPath = Environment.GetEnvironmentVariable("ASTROCOUNTER_TEST_CYGNUS_IMAGE")
            ?? Path.Combine(AppContext.BaseDirectory, "samples", "cygnus_sample.jpg");
        if (!System.IO.File.Exists(uploadPath)) return;

        using var bmp = AstroCounter.Core.Processing.ImagePreprocessor.LoadImage(uploadPath);
        var solver = new StarPatternPlateSolver();
        var res = await solver.SolveAsync(uploadPath, bmp.Width, bmp.Height);

        Assert.True(res.IsSuccess);
        Assert.NotNull(res.Wcs);
        Assert.Equal("North America Nebula - Deneb Deep Field", res.TargetName);
        Assert.InRange(res.Wcs!.CenterCoordinates.RaDegrees, 313.0, 316.0);
        Assert.InRange(res.Wcs.CenterCoordinates.DecDegrees, 44.0, 46.0);
        Assert.InRange(res.Wcs.RotationDegrees, 310.0, 325.0);
        Assert.InRange(res.Wcs.FovWidthDegrees, 6.0, 7.5);
        Assert.True(res.MatchedStarCount >= 8);
    }

    [Fact]
    public async Task CataloguePlateSolver_StrictTokenMatching_RejectsRandomSubstrings()
    {
        var solver = new CataloguePlateSolver();

        // 1. Random filenames with substrings like "de", "av", "ring", "star", "black" MUST NOT match
        string[] randomNames =
        [
            "travel_vacation.jpg",    // contains "av" -> was falsely matching M106
            "spring_sky.png",         // contains "ring" -> was falsely matching M57
            "deneme_calismasi.fits",  // contains "de" -> was falsely matching M43
            "model_01_raw.jpg",       // contains "de" -> was falsely matching M43
            "black_screen_test.png",  // contains "black" -> was falsely matching M64
            "starry_night.tif",       // contains "star" -> was falsely matching IC348
            "unrelated_photo_1.jpg",
            "tile_unknown_2.png"
        ];

        foreach (var name in randomNames)
        {
            var res = await solver.SolveAsync(name, 1920, 1080);
            Assert.False(res.IsSuccess, $"Filename '{name}' should not falsely match any astronomical catalog target!");
        }

        // 2. Legitimate tokens MUST match their intended targets accurately
        var m42Res = await solver.SolveAsync("m42_tile_01.jpg", 1920, 1080);
        Assert.True(m42Res.IsSuccess);
        Assert.Contains("M42", m42Res.TargetName);

        var orionRes = await solver.SolveAsync("orion_widefield.png", 1920, 1080);
        Assert.True(orionRes.IsSuccess);
        Assert.Contains("Orion", orionRes.TargetName);

        var m31Res = await solver.SolveAsync("andromeda_galaxy_m31.tif", 1920, 1080);
        Assert.True(m31Res.IsSuccess);
        Assert.Contains("M31", m31Res.TargetName);

        var ic434Res = await solver.SolveAsync("ic434_horsehead.jpg", 1920, 1080);
        Assert.True(ic434Res.IsSuccess);
        Assert.Contains("Horsehead", ic434Res.TargetName);
    }

    [Fact]
    public void Mosaic_ComputeBounds_PrioritizesSolvedPanelsOverDefaultFallback()
    {
        var project = new MosaicProject();

        // Panel 1: Solved M42 panel at RA ~83.82, Dec ~-5.39
        var m42Wcs = new WcsMatrix(new CelestialCoordinates(83.82, -5.39), 500, 500, 2.0, 0.0, 1000, 1000);
        var p1 = new MosaicPanel("p1", "M42 Tile 1", 1000, 1000, m42Wcs, "p1.png") { TargetName = "M42" };
        project.AddPanel(p1);

        // Panel 2: Unsolved fallback panel at default (180.0, 30.0) with null TargetName
        var fallbackWcs = new WcsMatrix(new CelestialCoordinates(180.0, 30.0), 500, 500, 2.5, 0.0, 1000, 1000);
        var p2 = new MosaicPanel("p2", "Tile 2", 1000, 1000, fallbackWcs, "p2.png") { TargetName = null };
        project.AddPanel(p2);

        // ComputeBounds must prioritize the solved M42 panel and NOT stretch 100 degrees across the sky to (180, 30)
        var bounds = project.ComputeBounds();
        Assert.NotNull(bounds);
        Assert.InRange(bounds!.Center.RaDegrees, 80.0, 88.0);
        Assert.InRange(bounds.Center.DecDegrees, -8.0, -2.0);
        Assert.True(bounds.AngularWidthDegrees < 10.0, $"Bounds angular width should be tightly scoped to M42 (<10°), but was {bounds.AngularWidthDegrees}°");

        // Master WCS should be centered around M42
        var masterWcs = project.ComputeMasterWcs();
        Assert.NotNull(masterWcs);
        Assert.InRange(masterWcs!.CenterCoordinates.RaDegrees, 80.0, 88.0);
        Assert.InRange(masterWcs.CenterCoordinates.DecDegrees, -8.0, -2.0);
    }
}
