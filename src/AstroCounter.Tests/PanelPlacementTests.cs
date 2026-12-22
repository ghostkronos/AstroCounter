namespace AstroCounter.Tests;

using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Export;
using AstroCounter.Core.Models;
using SkiaSharp;
using Xunit;

public class PanelPlacementTests
{
    private const int W = 1000, H = 750;

    /// <summary>A phone's main camera (25 mm) with an ordinary lens error: about 71 x 56 degrees.</summary>
    private static WcsMatrix Wide(double ra, double dec, double turn, SkyProjection lens = SkyProjection.Rectilinear) =>
        new(new CelestialCoordinates(ra, dec), (W / 2.0) + 3, (H / 2.0) - 2, 286, turn, W, H, 0.012, -0.003, projection: lens);

    private static MosaicProject Neighbours(SkyProjection lens = SkyProjection.Rectilinear)
    {
        var project = new MosaicProject();
        project.AddPanel(new MosaicPanel("a", "a", W, H, Wide(300, 35, 8, lens), "a.png", "a"));
        project.AddPanel(new MosaicPanel("b", "b", W, H, Wide(325, 40, -5, lens), "b.png", "b"));
        return project;
    }

    [Theory]
    [InlineData(SkyProjection.Rectilinear)]
    [InlineData(SkyProjection.Fisheye)]
    public void SharedStar_IsDrawnOnce_OutToTheCorners(SkyProjection lens)
    {
        var project = Neighbours(lens);
        var canvas = project.ComputeMasterWcs()!;
        var (a, b) = (new PanelPlacement(project.Panels[0], canvas, 0), new PanelPlacement(project.Panels[1], canvas, 1));
        Assert.True(a.FollowsSky && b.FollowsSky);

        int shared = 0;
        for (int y = 0; y <= H; y += 25)
        for (int x = 0; x <= W; x += 25)
        {
            var sky = project.Panels[0].Wcs!.PixelToEquatorial(x, y);
            if (!project.Panels[1].Wcs!.EquatorialToPixel(sky, out double bx, out double by) || bx < 0 || by < 0 || bx > W || by > H) continue;
            Assert.True(a.ToCanvas(x, y, out double x1, out double y1));
            Assert.True(b.ToCanvas(bx, by, out double x2, out double y2));
            Assert.InRange(Math.Sqrt(Math.Pow(x1 - x2, 2) + Math.Pow(y1 - y2, 2)), 0, 0.1);
            shared++;
        }
        Assert.True(shared > 200, $"{shared}");
    }

    [Fact]
    public void ToPhoto_IsTheWayBack_AndTheOutlineIsTheEdge()
    {
        var project = Neighbours();
        var place = new PanelPlacement(project.Panels[0], project.ComputeMasterWcs(), 0);
        for (int y = 0; y <= H; y += 75)
        for (int x = 0; x <= W; x += 100)
        {
            Assert.True(place.ToCanvas(x, y, out double cx, out double cy));
            Assert.True(place.ToPhoto(cx, cy, out double px, out double py));
            Assert.Equal(x, px, 1);
            Assert.Equal(y, py, 1);
            Assert.InRange(cx, place.MinX - 2, place.MaxX + 2);
            Assert.InRange(cy, place.MinY - 2, place.MaxY + 2);
        }
        Assert.True(place.ToCanvas(W / 2.0, H / 2.0, out double mx, out double my));
        Assert.True(place.Covers(mx, my, 0.01));
        Assert.False(place.Covers(place.MinX - 5, my, 0.01));
    }

    [Fact]
    public void PhotoWithoutAPlace_StaysAFlatCard()
    {
        var project = Neighbours();
        var unknown = new MosaicPanel("c", "c", W, H, MosaicPanel.PlaceholderWcs(W, H), "c.png");
        var canvas = project.ComputeMasterWcs();
        var card = new PanelPlacement(unknown, canvas, 2);
        var (m11, _, _, m22, x0, y0) = MosaicProject.GetPanelCanvasTransform(unknown, canvas, 2);

        Assert.False(card.FollowsSky);
        Assert.True(card.ToCanvas(100, 200, out double x, out double y));
        Assert.Equal((x0 + (100 * m11), y0 + (200 * m22)), (x, y));
        Assert.True(card.ToPhoto(x, y, out double px, out double py));
        Assert.Equal(100, px, 6);
        Assert.Equal(200, py, 6);
        Assert.Equal(m11, card.Scale, 6);
    }

    [Fact]
    public void EdgeOverlaps_FollowEveryChangeOfTheLayout()
    {
        var project = Neighbours();
        var upper = project.Panels[1];
        project.UpdatePanelEdgeOverlaps();
        Assert.True(upper.HasOverlappingPerimeter);
        long first = upper.OverlapMaskHash;

        upper.Wcs = Wide(335, 42, -5);
        project.UpdatePanelEdgeOverlaps();
        Assert.NotEqual(first, upper.OverlapMaskHash);

        project.Panels[0].IsVisible = false;
        project.UpdatePanelEdgeOverlaps();
        Assert.False(upper.HasOverlappingPerimeter);

        project.Panels[0].IsVisible = true;
        project.UpdatePanelEdgeOverlaps();
        Assert.True(upper.HasOverlappingPerimeter);
    }

    [Fact]
    public void ExportedMap_ShowsTheStarsOfBothPhotosAtOnePlace()
    {
        string folder = Directory.CreateTempSubdirectory("astro_map_").FullName;
        try
        {
            var project = new MosaicProject();
            var source = Neighbours();
            var stars = new List<CelestialCoordinates>();
            for (double dec = 5; dec <= 70; dec += 9)
            for (double ra = 285; ra <= 340; ra += 9)
            {
                stars.Add(new CelestialCoordinates(ra, dec));
            }

            // One photo holds the stars in red, the other in green: together they are yellow, apart they are not.
            foreach (var (p, colour) in source.Panels.Zip([new SKColor(255, 0, 0), new SKColor(0, 255, 0)]))
            {
                string path = Path.Combine(folder, p.Name + ".png");
                using var bmp = new SKBitmap(W, H, SKColorType.Bgra8888, SKAlphaType.Opaque);
                using (var canvas = new SKCanvas(bmp))
                using (var paint = new SKPaint { Color = colour, IsAntialias = true })
                {
                    canvas.Clear(SKColors.Black);
                    foreach (var s in stars)
                    {
                        if (p.Wcs!.EquatorialToPixel(s, out double x, out double y)) canvas.DrawCircle((float)x, (float)y, 3f, paint);
                    }
                }
                using (var file = File.Create(path)) bmp.Encode(file, SKEncodedImageFormat.Png, 100);
                project.AddPanel(new MosaicPanel(p.Id, p.Name, W, H, p.Wcs!, path, p.Name));
            }
            project.UseFeatheredBlending = false;
            // The one in front has to let the other through, or its stars would hide those behind.
            project.Panels[^1].Opacity = 0.5;

            string output = Path.Combine(folder, "map.png");
            var config = new ExportConfig("PNG", IncludeBoundingBoxes: false, IncludeLabels: false, IncludeWatermark: false, ResolutionMode: "Native");
            var master = project.ComputeMasterWcs()!;
            ResultExporter.ExportAdvancedImage(null, [], output, config, master, mosaicProject: project);

            using var map = SKBitmap.Decode(output);
            var bounds = ResultExporter.ComputeMosaicExportBounds(project, master);
            Assert.Equal((bounds.PixelWidth, bounds.PixelHeight), (map.Width, map.Height));
            int both = 0;
            foreach (var s in stars)
            {
                bool inBoth = project.Panels.All(p => p.Wcs!.EquatorialToPixel(s, out double x, out double y) && x > 8 && y > 8 && x < W - 8 && y < H - 8);
                if (!inBoth || !master.EquatorialToPixel(s, out double mx, out double my)) continue;
                var c = map.GetPixel((int)Math.Round(mx - bounds.MinX), (int)Math.Round(my - bounds.MinY));
                Assert.True(c.Red > 90 && c.Green > 90, $"{s}: {c}");
                both++;
            }
            Assert.True(both >= 10, $"{both}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(1.0, 0, 200)]
    [InlineData(0.5, 100, 100)]
    public void ExportedMap_ThePhotoInFrontHidesTheOneBehind_AsFarAsItIsSolid(double opacity, int red, int green)
    {
        string folder = Directory.CreateTempSubdirectory("astro_map_").FullName;
        try
        {
            var project = new MosaicProject();
            foreach (var (p, colour) in Neighbours().Panels.Zip([new SKColor(200, 0, 0), new SKColor(0, 200, 0)]))
            {
                string path = Path.Combine(folder, p.Name + ".png");
                using var bmp = new SKBitmap(W, H, SKColorType.Bgra8888, SKAlphaType.Opaque);
                bmp.Erase(colour);
                using (var file = File.Create(path)) bmp.Encode(file, SKEncodedImageFormat.Png, 100);
                project.AddPanel(new MosaicPanel(p.Id, p.Name, W, H, p.Wcs!, path, p.Name));
            }

            project.UseFeatheredBlending = false;
            project.Panels[^1].Opacity = opacity;
            string output = Path.Combine(folder, "map.png");
            var config = new ExportConfig("PNG", IncludeBoundingBoxes: false, IncludeLabels: false, IncludeWatermark: false, ResolutionMode: "Native");
            var master = project.ComputeMasterWcs()!;
            ResultExporter.ExportAdvancedImage(null, [], output, config, master, mosaicProject: project);

            using var map = SKBitmap.Decode(output);
            var bounds = ResultExporter.ComputeMosaicExportBounds(project, master);
            int both = 0;
            for (double dec = 5; dec <= 70; dec += 5)
            for (double ra = 285; ra <= 340; ra += 5)
            {
                var s = new CelestialCoordinates(ra, dec);
                bool inBoth = project.Panels.All(p => p.Wcs!.EquatorialToPixel(s, out double x, out double y) && x > 8 && y > 8 && x < W - 8 && y < H - 8);
                if (!inBoth || !master.EquatorialToPixel(s, out double mx, out double my)) continue;
                var c = map.GetPixel((int)Math.Round(mx - bounds.MinX), (int)Math.Round(my - bounds.MinY));
                Assert.InRange(c.Red, red - 4, red + 4);
                Assert.InRange(c.Green, green - 4, green + 4);
                both++;
            }

            Assert.True(both >= 10, $"{both}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
