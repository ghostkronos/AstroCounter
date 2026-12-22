namespace AstroCounter.Tests;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Export;
using AstroCounter.Core.Models;
using AstroCounter.Core.Processing;
using SkiaSharp;
using Xunit;

public class BugRegressionTests
{
    private static AstrophotographyObject Star(int id, double x, double y, string panelId)
        => new(id, new BoundingBox((float)(x - 5), (float)(y - 5), 10, 10), 0.95f, "star", 0, 0, Snr: 40f, PanelId: panelId);

    [Theory]
    [InlineData(false, false, 0.0, 2.0)]
    [InlineData(true, false, 25.0, 2.0)]
    [InlineData(false, true, 25.0, 2.0)]
    [InlineData(true, true, 25.0, 2.0)]
    [InlineData(false, false, 25.0, 40.0)]
    [InlineData(true, false, 25.0, 40.0)]
    [InlineData(false, true, 25.0, 40.0)]
    [InlineData(true, true, 25.0, 40.0)]
    public void TryAlign_HandlesMirroredPanelsAndReferences(bool mirrored, bool referenceFlipped, double refRotation, double arcsecPerPixel)
    {
        const int size = 2000;
        var refWcs = new WcsMatrix(new CelestialCoordinates(83.8, -5.4), size / 2.0, size / 2.0, arcsecPerPixel, refRotation, size, size,
            isFlippedHorizontally: referenceFlipped);
        var refPanel = new MosaicPanel("p1", "Reference", size, size, refWcs, "p1.png") { TargetName = "M42" };
        var panel = new MosaicPanel("p2", "Other", size, size, null, "p2.png");

        var random = new Random(7);
        var refStars = new List<AstrophotographyObject>();
        var panelStars = new List<AstrophotographyObject>();
        var truth = new List<(double X, double Y, CelestialCoordinates Sky)>();
        double angle = 12.0 * Math.PI / 180.0;
        for (int i = 0; i < 16; i++)
        {
            double rx = 500 + (random.NextDouble() * 1000);
            double ry = 500 + (random.NextDouble() * 1000);
            double dx = rx - 80, dy = ry - 60;
            double ux = (Math.Cos(angle) * dx) + (Math.Sin(angle) * dy);
            double uy = (-Math.Sin(angle) * dx) + (Math.Cos(angle) * dy);
            if (mirrored) ux = size - ux;

            refStars.Add(Star(i + 1, rx, ry, "p1"));
            panelStars.Add(Star(100 + i, ux, uy, "p2"));
            truth.Add((ux, uy, refWcs.PixelToEquatorial(rx, ry)));
        }

        var result = MosaicStarAligner.TryAlign(panel, panelStars, refPanel, refStars);

        Assert.True(result.IsSuccess, result.Message);
        foreach (var (x, y, sky) in truth)
        {
            double errorArcsec = result.SolvedWcs!.PixelToEquatorial(x, y).AngularDistanceTo(sky) * 3600.0;
            Assert.True(errorArcsec < arcsecPerPixel * 4.0, $"Star is {errorArcsec / arcsecPerPixel:F1} px off its true position");
        }
    }

    [Fact]
    public async Task Counter_DoesNotMergeStarsOfUnsolvedPanels()
    {
        var project = new MosaicProject();
        for (int i = 1; i <= 2; i++)
        {
            var placeholder = new WcsMatrix(new CelestialCoordinates(180.0, 30.0), 500, 500, 2.5, 0.0, 1000, 1000);
            project.AddPanel(new MosaicPanel($"p{i}", $"Panel {i}", 1000, 1000, placeholder, $"missing{i}.png")
            {
                DetectedStars = [Star(1, 500, 500, $"p{i}")],
            });
        }

        var result = await MosaicStarCounter.CountMosaicStarsAsync(project);

        Assert.Equal(2, result.TotalUniqueStars);
        Assert.All(result.AllObjects, o => Assert.False(o.HasCelestialCoordinates));
    }

    [Fact]
    public async Task Counter_UsesFullResolutionPixelsInsteadOfQuickImportStars()
    {
        using var bitmap = new SKBitmap(600, 600);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(10, 10, 12));
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            foreach (var (x, y) in new[] { (100f, 120f), (300f, 310f), (480f, 200f), (200f, 450f) })
            {
                canvas.DrawCircle(x, y, 3, paint);
            }
        }

        var project = new MosaicProject();
        var wcs = new WcsMatrix(new CelestialCoordinates(310.0, 45.0), 300, 300, 3.0, 0.0, 600, 600);
        var panel = new MosaicPanel("p1", "Panel", 600, 600, wcs)
        {
            CachedBitmap = bitmap,
            DetectedStars = [Star(1, 50, 50, "p1")],
        };
        project.AddPanel(panel);

        var result = await MosaicStarCounter.CountMosaicStarsAsync(project);

        Assert.Equal(4, result.TotalUniqueStars);
    }

    [Fact]
    public void AnomalyDetector_MatchesCatalogStarsAcrossZeroHourRightAscension()
    {
        // Put a detection on a real catalog star sitting just above RA 0h, seen from a frame centred below it.
        var star = HipparcosCatalog.QueryRegion(0.0, 0.0, 90.0, 8.0, maxResults: 5000)
            .Where(s => s.RaDeg < 0.05 && Math.Abs(s.DecDeg) < 80)
            .OrderBy(s => s.Mag)
            .First();
        const double arcsecPerPixel = 60.0;
        var wcs = new WcsMatrix(new CelestialCoordinates(star.RaDeg, star.DecDeg), 500, 500, arcsecPerPixel, 0.0, 1000, 1000);

        // 20 px east of the star in RA crosses the 0h line, still within the match radius.
        wcs.EquatorialToPixel(new CelestialCoordinates(star.RaDeg - 0.08, star.DecDeg), out double x, out double y);
        var detection = new AstrophotographyObject(1, new BoundingBox((float)x - 3, (float)y - 3, 6, 6), 0.95f, "bright_star", 0, 0, Snr: 30f);

        var result = TransientAnomalyDetector.DetectAnomalies([detection], wcs, 1000, 1000);

        Assert.False(result[0].IsAnomaly);
    }

    [Fact]
    public async Task HybridSolver_NeverTurnsAFileNameIntoCoordinates()
    {
        string path = Path.Combine(Path.GetTempPath(), $"orion_{Guid.NewGuid():N}.png");
        try
        {
            using (var bitmap = new SKBitmap(640, 480))
            {
                bitmap.Erase(SKColors.Black);
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                using var stream = File.Create(path);
                data.SaveTo(stream);
            }

            var result = await new HybridPlateSolver().SolveAsync(path, 640, 480);

            // A locally installed ASTAP also fails on a blank frame, so this holds with or without it.
            Assert.False(result.IsSuccess);
            Assert.Null(result.Wcs);
            Assert.NotNull(result.EstimatedTarget);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CoordinateText_NeverShowsSixtySeconds()
    {
        var coords = new CelestialCoordinates(179.99999999, 29.99999999);

        Assert.Equal("12h 00m 00.0s", coords.FormatRa());
        Assert.Equal("+30° 00′ 00.0″", coords.FormatDec());
    }

    [Fact]
    public void LoadImage_ReadsSixteenBitFits()
    {
        const int width = 4, height = 3;
        string path = Path.Combine(Path.GetTempPath(), $"astro_{Guid.NewGuid():N}.fits");
        try
        {
            var header = new StringBuilder();
            foreach (var card in new[]
            {
                "SIMPLE  =                    T", "BITPIX  =                   16", "NAXIS   =                    2",
                $"NAXIS1  = {width,20}", $"NAXIS2  = {height,20}", "BZERO   =                32768", "END",
            })
            {
                header.Append(card.PadRight(80));
            }

            var data = new byte[2880];
            // The first stored row is the bottom of the picture; its first pixel is the only bright one.
            for (int i = 0; i < width * height; i++)
            {
                BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(i * 2), (short)(i == 0 ? 30000 : -32768));
            }

            using (var stream = File.Create(path))
            {
                stream.Write(Encoding.ASCII.GetBytes(header.ToString().PadRight(2880)));
                stream.Write(data);
            }

            using var bitmap = ImagePreprocessor.LoadImage(path);

            Assert.Equal(width, bitmap.Width);
            Assert.Equal(height, bitmap.Height);
            Assert.Equal(255, bitmap.GetPixel(0, height - 1).Red);
            Assert.Equal(0, bitmap.GetPixel(0, 0).Red);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(1, 64, 48, ".dng")]
    [InlineData(6, 48, 64, ".dng")]
    [InlineData(6, 48, 64, ".tif")] // some stacking programs name their raw files so
    public void LoadImage_DevelopsDngAtSensorSizeAndAppliesOrientationOnce(int orientation, int width, int height, string extension)
    {
        string path = Path.Combine(Path.GetTempPath(), $"astro_{Guid.NewGuid():N}{extension}");
        try
        {
            WriteBayerDng(path, 64, 48, orientation);

            using var bitmap = ImagePreprocessor.LoadImage(path);

            Assert.Equal(width, bitmap.Width);
            Assert.Equal(height, bitmap.Height);
            var centre = bitmap.GetPixel(width / 2, height / 2);
            var corner = bitmap.GetPixel(2, 2);
            Assert.Equal(255, centre.Alpha);
            Assert.True(centre.Red > corner.Red + 100, $"Bright square was lost: {centre} vs {corner}");
            Assert.True(corner.Red < 60, $"Dark sky was brightened to {corner.Red}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A minimal uncompressed 16-bit RGGB DNG: a bright square in the middle of a dark frame.</summary>
    private static void WriteBayerDng(string path, int width, int height, int orientation)
    {
        var pixels = new byte[width * height * 2];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool bright = Math.Abs(x - (width / 2)) < 8 && Math.Abs(y - (height / 2)) < 8;
                BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(((y * width) + x) * 2), (ushort)(bright ? 50000 : 1000));
            }
        }

        static byte[] Longs(params int[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();
        static byte[] Short(int value) => BitConverter.GetBytes((ushort)value);

        var identity = Longs(1, 1, 0, 1, 0, 1, 0, 1, 1, 1, 0, 1, 0, 1, 0, 1, 1, 1);
        var model = Encoding.ASCII.GetBytes("AstroCounter Test\0");
        // (tag, type, count, value); tags must be in ascending order.
        var tags = new List<(int Tag, int Type, int Count, byte[] Value)>
        {
            (254, 4, 1, Longs(0)), (256, 4, 1, Longs(width)), (257, 4, 1, Longs(height)),
            (258, 3, 1, Short(16)), (259, 3, 1, Short(1)), (262, 3, 1, Short(32803)),
            (273, 4, 1, Longs(0)), (274, 3, 1, Short(orientation)), (277, 3, 1, Short(1)),
            (278, 4, 1, Longs(height)), (279, 4, 1, Longs(pixels.Length)), (284, 3, 1, Short(1)),
            (33421, 3, 2, [2, 0, 2, 0]), (33422, 1, 4, [0, 1, 1, 2]),
            (50706, 1, 4, [1, 4, 0, 0]), (50708, 2, model.Length, model),
            (50717, 4, 1, Longs(65535)), (50721, 10, 9, identity), (50778, 3, 1, Short(21)),
        };

        int extraStart = 8 + 2 + (tags.Count * 12) + 4;
        int pixelStart = extraStart + tags.Where(t => t.Value.Length > 4).Sum(t => t.Value.Length + (t.Value.Length % 2));

        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write(8);
        writer.Write((ushort)tags.Count);
        var extra = new MemoryStream();
        foreach (var (tag, type, count, value) in tags)
        {
            writer.Write((ushort)tag);
            writer.Write((ushort)type);
            writer.Write(count);
            if (tag == 273)
            {
                writer.Write(pixelStart);
            }
            else if (value.Length <= 4)
            {
                var inline = new byte[4];
                value.CopyTo(inline, 0);
                writer.Write(inline);
            }
            else
            {
                writer.Write(extraStart + (int)extra.Length);
                extra.Write(value);
                if (value.Length % 2 == 1) extra.WriteByte(0);
            }
        }

        writer.Write(0);
        writer.Write(extra.ToArray());
        writer.Write(pixels);
    }

    [Fact]
    public void Export_PlacesMarkersFromSkyCoordinatesWhenBoxesAreInViewerCanvasSpace()
    {
        string source = Path.Combine(Path.GetTempPath(), $"astro_{Guid.NewGuid():N}.png");
        string output = Path.Combine(Path.GetTempPath(), $"astro_{Guid.NewGuid():N}.png");
        try
        {
            using (var bitmap = new SKBitmap(800, 600))
            {
                bitmap.Erase(SKColors.Black);
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                using var stream = File.Create(source);
                data.SaveTo(stream);
            }

            var wcs = new WcsMatrix(new CelestialCoordinates(310.0, 45.0), 400, 300, 3.0, 0.0, 800, 600);
            var sky = wcs.PixelToEquatorial(200, 150);
            // The box itself is far away, as it is while the equirectangular view is active.
            var obj = Star(1, 700, 500, "p1").WithCelestialCoordinates(sky.RaDegrees, sky.DecDegrees, "p1");
            var config = new ExportConfig(Format: "PNG", IncludeBoundingBoxes: true, IncludeLabels: false, IncludeWatermark: false);

            ResultExporter.ExportAdvancedImage(source, [obj], output, config, wcs);

            using var exported = SKBitmap.Decode(output);
            Assert.True(HasColour(exported, 200, 150), "No marker at the star's position in the photo");
            Assert.False(HasColour(exported, 700, 500), "Marker was drawn at the viewer canvas position");
        }
        finally
        {
            File.Delete(source);
            File.Delete(output);
        }
    }

    private static bool HasColour(SKBitmap bitmap, int cx, int cy)
    {
        for (int y = cy - 14; y <= cy + 14; y++)
        {
            for (int x = cx - 14; x <= cx + 14; x++)
            {
                if (bitmap.GetPixel(x, y).Green > 60) return true;
            }
        }

        return false;
    }
}
