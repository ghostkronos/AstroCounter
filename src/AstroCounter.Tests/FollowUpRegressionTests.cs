namespace AstroCounter.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Export;
using AstroCounter.Core.Models;
using AstroCounter.Core.Processing;
using BitMiracle.LibTiff.Classic;
using SkiaSharp;
using Xunit;

/// <summary>Regression tests for the second round of review fixes.</summary>
public class FollowUpRegressionTests
{
    [Theory]
    [InlineData("a", "b")]
    [InlineData("b", "a")]
    public void MergedStar_CountsWhenAnyPhotoPassesItsOwnThreshold_WhateverTheLayerOrder(string first, string second)
    {
        var star = new AstrophotographyObject(1, new BoundingBox(0, 0, 10, 10), 0.30f, PanelId: first)
        {
            Observations = [new PanelObservation(first, 0.30f), new PanelObservation(second, 0.30f)],
        };
        var result = new DetectionResult([star], 100, 100, 1, TimeSpan.Zero, "test", 0.25f);
        var thresholds = new Dictionary<string, float> { ["a"] = 0.24f, ["b"] = 0.34f };

        Assert.Equal(1, result.Filter(0.25f, null, thresholds).TotalCount);
    }

    [Fact]
    public void Csv_WritesPhotoPixelsEvenWhenTheBoxIsOnAViewerCanvas()
    {
        string path = Path.Combine(Path.GetTempPath(), $"astro_{Guid.NewGuid():N}.csv");
        try
        {
            var obj = new AstrophotographyObject(1, new BoundingBox(1000, 2000, 8, 8), 0.9f, "star", PanelId: "p1")
            {
                PhotoBox = new BoundingBox(95, 45, 10, 10),
            };
            ResultExporter.ExportToCsv([obj], path);

            var cells = File.ReadAllLines(path)[1].Split(',');
            Assert.Equal("100.00", cells[9]);
            Assert.Equal("50.00", cells[10]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LoadImage_ReadsTiledFloatTiff()
    {
        const int size = 64;
        string path = Path.Combine(Path.GetTempPath(), $"astro_{Guid.NewGuid():N}.tif");
        try
        {
            using (var tiff = Tiff.Open(path, "w"))
            {
                tiff.SetField(TiffTag.IMAGEWIDTH, size);
                tiff.SetField(TiffTag.IMAGELENGTH, size);
                tiff.SetField(TiffTag.SAMPLESPERPIXEL, 1);
                tiff.SetField(TiffTag.BITSPERSAMPLE, 32);
                tiff.SetField(TiffTag.SAMPLEFORMAT, SampleFormat.IEEEFP);
                tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISBLACK);
                tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
                tiff.SetField(TiffTag.TILEWIDTH, 16);
                tiff.SetField(TiffTag.TILELENGTH, 16);

                var tile = new float[16 * 16];
                var bytes = new byte[tile.Length * 4];
                for (int ty = 0; ty < size; ty += 16)
                {
                    for (int tx = 0; tx < size; tx += 16)
                    {
                        for (int i = 0; i < tile.Length; i++)
                        {
                            int x = tx + (i % 16), y = ty + (i / 16);
                            tile[i] = x >= 24 && x < 40 && y >= 24 && y < 40 ? 0.9f : 0.05f;
                        }

                        Buffer.BlockCopy(tile, 0, bytes, 0, bytes.Length);
                        tiff.WriteTile(bytes, tx, ty, 0, 0);
                    }
                }
            }

            using var bitmap = ImagePreprocessor.LoadImage(path);

            Assert.Equal(size, bitmap.Width);
            Assert.True(bitmap.GetPixel(32, 32).Red > 200, $"centre {bitmap.GetPixel(32, 32)}");
            Assert.True(bitmap.GetPixel(4, 4).Red < 50, $"corner {bitmap.GetPixel(4, 4)}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DownscaledDetection_KeepsStarCentresInPlace()
    {
        using var bitmap = new SKBitmap(6000, 3000);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(8, 8, 8));
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            canvas.DrawCircle(3000.5f, 1500.5f, 9, paint);
            canvas.DrawCircle(5500.5f, 2500.5f, 9, paint);
        }

        var stars = PhotometricStarFinder.DetectStarsFast(bitmap, maxDimension: 2000);

        foreach (var (x, y) in new[] { (3000.5f, 1500.5f), (5500.5f, 2500.5f) })
        {
            var nearest = stars.OrderBy(s => Math.Abs(s.CenterX - x) + Math.Abs(s.CenterY - y)).First();
            Assert.InRange(nearest.CenterX, x - 1.0f, x + 1.0f);
            Assert.InRange(nearest.CenterY, y - 1.0f, y + 1.0f);
        }
    }

    [Fact]
    public void MosaicExport_ReducedPanelsStillLineUpWithTheirMarkers()
    {
        string output = Path.Combine(Path.GetTempPath(), $"astro_{Guid.NewGuid():N}.png");
        var bitmaps = new List<SKBitmap>();
        try
        {
            var project = new MosaicProject();
            var objects = new List<AstrophotographyObject>();
            // Side by side without overlap, so blending does not dim either star.
            foreach (var (id, ra) in new[] { ("a", 100.0), ("b", 102.2) })
            {
                var wcs = new WcsMatrix(new CelestialCoordinates(ra, 20), 1500, 1000, 2.0, 0.0, 3000, 2000);
                var bmp = new SKBitmap(3000, 2000);
                using (var canvas = new SKCanvas(bmp))
                {
                    canvas.Clear(SKColors.Black);
                    using var paint = new SKPaint { Color = SKColors.White };
                    canvas.DrawCircle(700, 600, 40, paint);
                }

                bitmaps.Add(bmp);
                project.AddPanel(new MosaicPanel(id, id, 3000, 2000, wcs, $"{id}.png") { TargetName = "Test", CachedSkiaBitmap = bmp });
                var sky = wcs.PixelToEquatorial(700, 600);
                objects.Add(new AstrophotographyObject(objects.Count + 1, new BoundingBox(695, 595, 10, 10), 0.9f, "star",
                    RaDegrees: sky.RaDegrees, DecDegrees: sky.DecDegrees, PanelId: id));
            }

            var config = new ExportConfig("PNG", IncludeBoundingBoxes: true, IncludeLabels: false, IncludeWatermark: false,
                ResolutionMode: "Custom", CustomWidth: 1200, ApplyDisplayAdjustments: false);
            ResultExporter.ExportAdvancedImage(null, objects, output, config, null, null, project);

            using var exported = SKBitmap.Decode(output);
            var green = new List<(int X, int Y)>();
            for (int y = 0; y < exported.Height; y++)
            {
                for (int x = 0; x < exported.Width; x++)
                {
                    var c = exported.GetPixel(x, y);
                    if (c.Green > 120 && c.Red < 120) green.Add((x, y));
                }
            }

            Assert.NotEmpty(green);
            // Two markers: split them by x and check each marker's centre sits on the white disc.
            double midX = green.Average(g => g.X);
            foreach (var cluster in new[] { green.Where(g => g.X < midX).ToList(), green.Where(g => g.X >= midX).ToList() })
            {
                int cx = (int)Math.Round(cluster.Average(g => g.X));
                int cy = (int)Math.Round(cluster.Average(g => g.Y));
                var centre = exported.GetPixel(cx, cy);
                Assert.True(centre.Red > 150 && centre.Green > 150 && centre.Blue > 150, $"Marker at ({cx},{cy}) is not on its star: {centre}");
            }
        }
        finally
        {
            bitmaps.ForEach(b => b.Dispose());
            File.Delete(output);
        }
    }
}
