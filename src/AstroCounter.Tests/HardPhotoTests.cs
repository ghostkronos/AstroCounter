namespace AstroCounter.Tests;

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Models;
using BitMiracle.LibTiff.Classic;
using SkiaSharp;
using Xunit;

/// <summary>
/// What spoils real night photos: clouds, long exposures, very large frames, burnt out stars and linear stacks.
/// The photos are drawn from the star catalogue, so the true place is known.
/// </summary>
public class HardPhotoTests
{
    [Theory]
    [InlineData(300, 38, 40)]
    [InlineData(330, 29, 330)]
    public async Task Clouds_DoNotHideThePlace(double ra, double dec, double roll)
    {
        var sky = new Night(1800, 1200, ra, dec, 95, roll);
        sky.AddStars(sigma: 1.1, peak: 0.5);
        var r = new Random(7);
        for (int i = 0; i < 160; i++) sky.AddSpot(r.NextDouble() * 1800, r.NextDouble() * 1200, 12 + (r.NextDouble() * 25), 0.05 + (r.NextDouble() * 0.15));
        await AssertPlaced(sky, middle: 1.0, corner: 6.0);
    }

    /// <summary>The stars run on during the exposure. Every star has to be placed on its own trail.</summary>
    [Theory]
    [InlineData(226, 38, 140, 0.35)]
    [InlineData(300, 38, 20, 0.5)]
    public async Task Trails_AreFollowedToTheEdges(double ra, double dec, double roll, double degrees)
    {
        var sky = new Night(2400, 1600, ra, dec, 70, roll, bend: 0.012);
        sky.AddStars(sigma: 1.1, peak: 0.8, trail: degrees);
        double halfTrail = degrees * 3600 / 70 / 2;
        await AssertPlaced(sky, middle: 0.7 * halfTrail, corner: halfTrail);
    }

    /// <summary>The air moves the stars about by the same angle, which is more pixels here.</summary>
    [Fact]
    public async Task VeryLargeFrame_IsLockedToTheCorners()
    {
        var sky = new Night(7200, 5400, 226, 37, 39, 100, bend: 0.012);
        sky.AddStars(sigma: 4.5, peak: 0.9, wobble: 1.8);
        await AssertPlaced(sky, middle: 2.0, corner: 8.0);
    }

    /// <summary>
    /// In the lit middle the brightest stars stand out less than what a badly aligned frame left at the dark edge.
    /// </summary>
    [Fact]
    public async Task BurntOutStarsInHaze_StillFitTheLens()
    {
        var sky = new Night(2400, 1600, 352, 29, 70, 331, bend: 0.03);
        sky.AddStars(sigma: 1.4, peak: 4.0);
        sky.AddSpot(1200, 800, 420, 0.8);
        var r = new Random(11);
        for (int i = 0; i < 700; i++)
        {
            double turn = r.NextDouble() * 2 * Math.PI, far = 0.8 + (r.NextDouble() * 0.6);
            sky.AddSpot(1200 + (1200 * far * Math.Cos(turn)), 800 + (800 * far * Math.Sin(turn)), 1.0, 0.7);
        }

        await AssertPlaced(sky, middle: 1.0, corner: 5.0);
    }

    /// <summary>A linear stack keeps its sky in the lowest hundredth of the range, with or without one full star.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinearFloatStack_IsNotLoadedBlack(bool oneFullStar)
    {
        var sky = new Night(1800, 1200, 335, 29, 95, 61);
        sky.AddStars(sigma: 1.2, peak: 0.6);
        await AssertPlaced(sky, middle: 1.0, corner: 4.0, path =>
        {
            using var tiff = Tiff.Open(path, "w");
            tiff.SetField(TiffTag.IMAGEWIDTH, sky.W);
            tiff.SetField(TiffTag.IMAGELENGTH, sky.H);
            tiff.SetField(TiffTag.SAMPLESPERPIXEL, 1);
            tiff.SetField(TiffTag.BITSPERSAMPLE, 32);
            tiff.SetField(TiffTag.SAMPLEFORMAT, SampleFormat.IEEEFP);
            tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISBLACK);
            tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
            tiff.SetField(TiffTag.ROWSPERSTRIP, 1);
            var row = new byte[sky.W * 4];
            for (int y = 0; y < sky.H; y++)
            {
                var values = Enumerable.Range(0, sky.W).Select(x => 0.0009f + (sky.At(x, y) * 0.005f)).ToArray();
                if (oneFullStar && y == 600) values[900] = 1f;
                Buffer.BlockCopy(values, 0, row, 0, row.Length);
                tiff.WriteScanline(row, y);
            }
        });
    }

    private static async Task AssertPlaced(Night sky, double middle, double corner, Action<string>? save = null)
    {
        string path = Path.Combine(Path.GetTempPath(), $"astro_hard_{Guid.NewGuid():N}{(save == null ? ".png" : ".tif")}");
        try
        {
            (save ?? sky.SavePng)(path);
            var result = await new HybridPlateSolver().SolveAsync(path, sky.W, sky.H);
            Assert.True(result.IsSuccess, result.Message);
            for (int i = 0; i <= 8; i++)
            {
                for (int j = 0; j <= 8; j++)
                {
                    // Ideal points whose place in the photo lies inside the frame.
                    double tx = sky.W * i / 8.0, ty = sky.H * j / 8.0;
                    var (x, y) = sky.Bend(tx, ty);
                    if (x < 0 || y < 0 || x > sky.W || y > sky.H) continue;
                    Assert.True(result.Wcs!.EquatorialToPixel(sky.Truth.PixelToEquatorial(tx, ty), out double px, out double py));
                    double off = Math.Sqrt(Math.Pow(px - x, 2) + Math.Pow(py - y, 2)), far = Math.Sqrt(Math.Pow((2 * x / sky.W) - 1, 2) + Math.Pow((2 * y / sky.H) - 1, 2)) / Math.Sqrt(2);
                    Assert.True(off < middle + ((corner - middle) * far * far), $"{off:F1} px off at {x:F0}, {y:F0}: {result.Message}");
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class Night
    {
        private readonly float[] _light;
        private readonly double _bend;

        public Night(int w, int h, double ra, double dec, double scale, double roll, double bend = 0)
        {
            (W, H, _bend, _light) = (w, h, bend, new float[w * h]);
            Truth = new WcsMatrix(new CelestialCoordinates(ra, dec), w / 2.0, h / 2.0, scale, roll, w, h, projection: SkyProjection.Rectilinear);
            var r = new Random(3);
            for (int i = 0; i < _light.Length; i++) _light[i] = (float)(0.05 + (0.008 * (r.NextDouble() + r.NextDouble() - 1)));
        }

        public int W { get; }

        public int H { get; }

        public WcsMatrix Truth { get; }

        public float At(int x, int y) => Math.Clamp(_light[(y * W) + x], 0f, 1f);

        public (double X, double Y) Bend(double x, double y)
        {
            double u = x - (W / 2.0), v = y - (H / 2.0), k = 1 + (_bend * 4 * ((u * u) + (v * v)) / (((double)W * W) + ((double)H * H)));
            return ((W / 2.0) + (u * k), (H / 2.0) + (v * k));
        }

        public void AddStars(double sigma, double peak, double trail = 0, double wobble = 0)
        {
            var r = new Random(5);
            int steps = trail == 0 ? 1 : (int)(trail * 3600 / Truth.PixelScaleArcsec * 1.5) + 1;
            foreach (var s in HipparcosCatalog.AllStars.ToArray())
            {
                var c = s.ToCoordinates();
                if (s.Mag > 7.8 || Truth.CenterCoordinates.AngularDistanceTo(c) > 60) continue;
                for (int i = 0; i < steps; i++)
                {
                    double turn = steps == 1 ? 0 : trail * (((double)i / (steps - 1)) - 0.5);
                    if (!Truth.EquatorialToPixel(new CelestialCoordinates((c.RaDegrees + turn + 360) % 360, c.DecDegrees), out double x, out double y)) continue;
                    (x, y) = Bend(x, y);
                    x += wobble * Math.Sqrt(12) * (r.NextDouble() - 0.5);
                    y += wobble * Math.Sqrt(12) * (r.NextDouble() - 0.5);
                    AddSpot(x, y, sigma, peak * Math.Pow(10, -0.4 * (s.Mag - 3.5)) / (steps == 1 ? 1 : 1.5));
                }
            }
        }

        public void AddSpot(double x, double y, double sigma, double peak)
        {
            int reach = (int)Math.Ceiling(sigma * Math.Sqrt(2 * Math.Log(Math.Max(2, peak / 0.0005))));
            for (int py = Math.Max(0, (int)y - reach); py <= Math.Min(H - 1, (int)y + reach); py++)
            {
                for (int px = Math.Max(0, (int)x - reach); px <= Math.Min(W - 1, (int)x + reach); px++)
                {
                    double d = ((px - x) * (px - x)) + ((py - y) * (py - y));
                    _light[(py * W) + px] += (float)(peak * Math.Exp(-d / (2 * sigma * sigma)));
                }
            }
        }

        public void SavePng(string path)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(W, H, SKColorType.Gray8, SKAlphaType.Opaque));
            var pixels = new byte[bitmap.RowBytes * H];
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++) pixels[(y * bitmap.RowBytes) + x] = (byte)(255 * At(x, y));
            }

            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(path);
            data.SaveTo(file);
        }
    }
}
