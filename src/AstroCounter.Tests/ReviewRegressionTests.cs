namespace AstroCounter.Tests;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Export;
using AstroCounter.Core.Models;
using AstroCounter.Core.Processing;
using SkiaSharp;
using Xunit;

/// <summary>Regression tests for the bugs found in the full-project review.</summary>
public class ReviewRegressionTests
{
    private static AstrophotographyObject Star(int id, double x, double y, string panelId, float conf = 0.9f)
        => new(id, new BoundingBox((float)(x - 5), (float)(y - 5), 10, 10), conf, "star", 0, 0, Snr: 30f, PanelId: panelId);

    [Fact]
    public void ConeQuery_NearThePole_ReturnsEveryStarInside()
    {
        var index = new SpatialHashIndex<int>();
        for (int i = 0; i < 72; i++)
        {
            index.Insert(i * 5.0, 70.0, i);
        }

        var found = new List<int>();
        index.QueryCone(37.95, 89.26, 32.0, found);

        Assert.Equal(72, found.Distinct().Count());
    }

    [Fact]
    public void ConeQuery_AtMidDeclination_CoversTheWholeSmallCircle()
    {
        var index = new SpatialHashIndex<int>();
        int inside = 0;
        for (int i = 0; i < 360; i++)
        {
            double ra = i, dec = 70.0;
            index.Insert(ra, dec, i);
            if (new CelestialCoordinates(100, 70).AngularDistanceTo(new CelestialCoordinates(ra, dec)) <= 25.0) inside++;
        }

        var found = new List<int>();
        index.QueryCone(100, 70, 25, found);

        Assert.True(found.Distinct().Count() >= inside, $"{found.Distinct().Count()} of {inside}");
    }

    [Fact]
    public void Wcs_RoundTripsFarOffAxis()
    {
        var wcs = new WcsMatrix(new CelestialCoordinates(180, 20), 2000, 1500, 100.0, 0.0, 4000, 3000);

        foreach (var (x, y) in new[] { (4000.0, 3000.0), (0.0, 0.0), (3500.0, 200.0), (2000.0, 1500.0) })
        {
            var sky = wcs.PixelToEquatorial(x, y);
            Assert.True(wcs.EquatorialToPixel(sky, out double bx, out double by));
            Assert.InRange(Math.Abs(bx - x), 0, 0.01);
            Assert.InRange(Math.Abs(by - y), 0, 0.01);
        }
    }

    private static MosaicPanel CountedPanel(string id, WcsMatrix wcs, params AstrophotographyObject[] stars)
    {
        string path = $"{id}.png";
        return new MosaicPanel(id, id, wcs.ImageWidth, wcs.ImageHeight, wcs, path)
        {
            TargetName = "Test field",
            CountedStars = stars,
            CountedStarsKey = string.Create(CultureInfo.CurrentCulture, $"|{0.02f:F3}|{path}"),
        };
    }

    [Fact]
    public async Task MosaicCount_MergesOverlapStarsOfCameraLensPanelsDespiteHalfPixelResidual()
    {
        // 30″/px panels: alignment residuals of half a pixel are 15″, far above a fixed 3″ tolerance.
        var wcsA = new WcsMatrix(new CelestialCoordinates(100, 20), 500, 500, 30.0, 0.0, 1000, 1000);
        var wcsB = new WcsMatrix(new CelestialCoordinates(103, 20), 500, 500, 30.0, 0.0, 1000, 1000);
        var sky = new CelestialCoordinates(101.5, 20.1);
        wcsA.EquatorialToPixel(sky, out double ax, out double ay);
        wcsB.EquatorialToPixel(sky, out double bx, out double by);

        var project = new MosaicProject();
        project.AddPanel(CountedPanel("a", wcsA, Star(1, ax, ay, "a")));
        project.AddPanel(CountedPanel("b", wcsB, Star(1, bx + 0.5, by, "b")));

        var result = await MosaicStarCounter.CountMosaicStarsAsync(project);

        Assert.Equal(1, result.TotalUniqueStars);
    }

    [Fact]
    public async Task MosaicCount_KeepsCloseStarsOfOnePhotoApart()
    {
        var wcs = new WcsMatrix(new CelestialCoordinates(100, 20), 500, 500, 0.5, 0.0, 1000, 1000);
        var other = new WcsMatrix(new CelestialCoordinates(110, 20), 500, 500, 0.5, 0.0, 1000, 1000);
        var project = new MosaicProject();
        project.AddPanel(CountedPanel("a", wcs, Star(1, 400, 400, "a"), Star(2, 404, 400, "a")));
        project.AddPanel(CountedPanel("b", other, Star(1, 500, 500, "b")));

        var result = await MosaicStarCounter.CountMosaicStarsAsync(project);

        Assert.Equal(3, result.TotalUniqueStars);
        Assert.Equal(0, result.OverlapDetectionsCount);
    }

    [Fact]
    public async Task MosaicCount_MergesStarsNextToThePole()
    {
        var wcsA = new WcsMatrix(new CelestialCoordinates(0, 89.5), 500, 500, 2.0, 0.0, 1000, 1000);
        var wcsB = new WcsMatrix(new CelestialCoordinates(180, 89.5), 500, 500, 2.0, 0.0, 1000, 1000);
        var s1 = new CelestialCoordinates(40, 89.7);
        var s2 = new CelestialCoordinates(40.15, 89.7); // about 1.6″ away
        wcsA.EquatorialToPixel(s1, out double ax, out double ay);
        wcsB.EquatorialToPixel(s2, out double bx, out double by);

        var project = new MosaicProject();
        project.AddPanel(CountedPanel("a", wcsA, Star(1, ax, ay, "a")));
        project.AddPanel(CountedPanel("b", wcsB, Star(1, bx, by, "b")));

        var result = await MosaicStarCounter.CountMosaicStarsAsync(project);

        Assert.Equal(1, result.TotalUniqueStars);
    }

    [Fact]
    public void MasterCanvas_IgnoresThePlaceholderOfUnsolvedPhotos()
    {
        var solved = new MosaicProject();
        solved.AddPanel(new MosaicPanel("a", "a", 3000, 2000, new WcsMatrix(new CelestialCoordinates(202.5, 47.2), 1500, 1000, 2.0, 0, 3000, 2000), "a.png") { TargetName = "M51" });
        solved.AddPanel(new MosaicPanel("b", "b", 3000, 2000, new WcsMatrix(new CelestialCoordinates(202.9, 47.2), 1500, 1000, 2.0, 0, 3000, 2000), "b.png") { TargetName = "M51" });
        double expected = solved.ComputeMasterWcs()!.PixelScaleArcsec;

        solved.AddPanel(new MosaicPanel("c", "c", 3000, 2000, new WcsMatrix(new CelestialCoordinates(180, 30), 1500, 1000, 2.5, 0, 3000, 2000), "c.png"));

        Assert.Equal(expected, solved.ComputeMasterWcs()!.PixelScaleArcsec, precision: 3);
    }

    [Fact]
    public void Fusion_DoesNotCountASecondAiBoxOnTheSameStar()
    {
        var photo = new List<AstrophotographyObject> { new(1, new BoundingBox(95, 95, 10, 10), 0.9f, "star", Snr: 20f) };
        var yolo = new List<AstrophotographyObject>
        {
            new(1, new BoundingBox(95, 95, 10, 10), 0.8f, "star"),
            new(2, new BoundingBox(88, 88, 26, 26), 0.6f, "star"),
        };

        var fused = FusionDetectionEngine.FuseDetections(photo, yolo);

        Assert.Single(fused);
    }

    [Fact]
    public void Fusion_KeepsNearZeroAiScoresBelowTheVisibleTier()
    {
        var photo = new List<AstrophotographyObject> { new(1, new BoundingBox(95, 95, 10, 10), 0.9f, "star", Snr: 20f) };
        var yolo = new List<AstrophotographyObject> { new(1, new BoundingBox(400, 400, 6, 6), 0.03f, "star", Snr: 2.0f) };

        var fused = FusionDetectionEngine.FuseDetections(photo, yolo);

        Assert.All(fused.Where(o => o.CenterX > 300), o => Assert.True(o.Confidence < 0.1f));
    }

    [Fact]
    public void StarFinder_ReportsTheTrueCentreOfStarsAtTheImageEdge()
    {
        using var bitmap = new SKBitmap(200, 200);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(8, 8, 8));
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            canvas.DrawCircle(6, 100, 3, paint);
            canvas.DrawCircle(100, 5, 3, paint);
        }

        var stars = PhotometricStarFinder.DetectStars(bitmap, new TilingConfig(DefaultConfidenceThreshold: 0.2f, MinConfidence: 0.05f));

        Assert.Contains(stars, s => Math.Abs(s.CenterX - 6) < 1.5 && Math.Abs(s.CenterY - 100) < 1.5);
        Assert.Contains(stars, s => Math.Abs(s.CenterX - 100) < 1.5 && Math.Abs(s.CenterY - 5) < 1.5);
    }

    [Fact]
    public void Csv_QuotesNamesThatContainSeparators()
    {
        string path = Path.Combine(Path.GetTempPath(), $"astro_{Guid.NewGuid():N}.csv");
        try
        {
            var obj = new AstrophotographyObject(1, new BoundingBox(1, 2, 3, 4), 0.5f, "star, \"double\"", 0, 0);
            ResultExporter.ExportToCsv([obj], path);

            string row = File.ReadAllLines(path)[1];
            Assert.StartsWith("1,\"star, \"\"double\"\"\",", row);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
