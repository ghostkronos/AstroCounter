namespace AstroCounter.Tests;

using System;
using System.IO;
using System.Linq;
using AstroCounter.Core.Library;
using AstroCounter.Core.Processing;
using ImageMagick;
using SkiaSharp;
using Xunit;

public sealed class PhotoLookTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"astro_look_{Guid.NewGuid():N}");
    public PhotoLookTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static double Gauss(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

    private static SKBitmap Paint(int w, int h, Func<int, int, double> level)
    {
        var picture = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte v = (byte)Math.Clamp(level(x, y), 0, 255);
                picture.SetPixel(x, y, new SKColor(v, v, v));
            }
        }

        return picture;
    }

    private static double Mean(SKBitmap p, int x0, int y0, int side) =>
        Enumerable.Range(0, side * side).Average(i => (double)p.GetPixel(x0 + (i % side), y0 + (i / side)).Green);

    private static double Spread(SKBitmap p, int x0, int y0, int side)
    {
        double mean = Mean(p, x0, y0, side);
        return Math.Sqrt(Enumerable.Range(0, side * side).Average(i => Math.Pow(p.GetPixel(x0 + (i % side), y0 + (i / side)).Green - mean, 2)));
    }

    /// <summary>A picture whose four corners differ, saved lying down with each of the eight notes a camera can write.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Jpg_IsReadUpright(int note)
    {
        string path = Path.Combine(_dir, $"turned{note}.jpg");
        using (var image = new MagickImage(MagickColors.Black, 120, 80))
        {
            using var red = new MagickImage(MagickColors.Red, 40, 30);
            using var blue = new MagickImage(MagickColors.Blue, 40, 30);
            image.Composite(red, 0, 0, CompositeOperator.Over);
            image.Composite(blue, 80, 0, CompositeOperator.Over);
            image.Quality = 98;
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)note);
            image.SetProfile(exif);
            image.Orientation = (ImageMagick.Orientation)note;
            image.Write(path);
        }

        Assert.Equal(note, (int)PictureOrientation.Of(path));
        using var expected = new MagickImage(path);
        expected.AutoOrient();
        using var pixels = expected.GetPixels();
        using var read = ImagePreprocessor.LoadImage(path);

        Assert.Equal(((int)expected.Width, (int)expected.Height), (read.Width, read.Height));
        foreach (var (x, y) in new[] { (15, 15), (read.Width - 15, 15), (15, read.Height - 15), (read.Width - 15, read.Height - 15) })
        {
            var want = pixels.GetPixel(x, y).ToColor()!;
            Assert.InRange(Math.Abs(read.GetPixel(x, y).Red - (want.R / 257)), 0, 12);
            Assert.InRange(Math.Abs(read.GetPixel(x, y).Blue - (want.B / 257)), 0, 12);
        }
    }

    [Fact]
    public void OldPlaceOfATurnedPhoto_IsGivenUp_OnlyOnce()
    {
        string path = Path.Combine(_dir, "phone.jpg");
        using (var image = new MagickImage(MagickColors.Black, 120, 80))
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)6);
            image.SetProfile(exif);
            image.Orientation = ImageMagick.Orientation.RightTop;
            image.Write(path);
        }

        var panel = new Core.Astrometry.MosaicPanel("a", "phone", 120, 80, new Core.Astrometry.WcsMatrix(new(10, 20), 60, 40, 30, 0, 120, 80), path) { PlaceSearch = Core.Astrometry.PlaceSearch.Finished, Vignette = 40 };
        var saved = SavedPhoto.Capture(new PhotoItem(panel) { Stamp = FileStamp.Of(path) }, 0);
        Assert.Same(saved, saved.StandUp());

        var old = (saved with { Upright = false }).StandUp();
        Assert.Equal((80, 120), (old.Width, old.Height));
        Assert.Null(old.Wcs);
        Assert.Null(old.Stamp);
        Assert.Equal(40, old.Vignette);
    }

    [Fact]
    public void Vignette_EvensOutTheCorners_AndLeavesTheMiddle()
    {
        const int w = 900, h = 600;
        var r = new Random(3);
        double half = Math.Sqrt((w * w) + (h * h)) / 2;
        using var dark = Paint(w, h, (x, y) =>
        {
            double d = (Math.Pow(x - (w / 2), 2) + Math.Pow(y - (h / 2), 2)) / (half * half);
            return (60 * Math.Exp(-0.7 * d)) + (Gauss(r) * 2);
        });
        using var even = new PhotoLook(Vignette: 100).Apply(dark);
        Assert.InRange(Mean(dark, 10, 10, 40), 25, 38);
        Assert.InRange(Mean(even, 10, 10, 40), 54, 66);
        Assert.InRange(Mean(even, (w / 2) - 20, (h / 2) - 20, 40), 57, 63);
        using var part = new PhotoLook(Vignette: 50).Apply(dark);
        Assert.InRange(Mean(part, 10, 10, 40), 36, 52);
    }

    [Fact]
    public void Denoise_SmoothsTheSky_AndKeepsTheStars()
    {
        const int w = 700, h = 500;
        var r = new Random(4);
        (int X, int Y)[] stars = [(100, 90), (350, 128), (351, 260), (600, 400), (20, 480)];
        using var grainy = Paint(w, h, (x, y) => 40 + (Gauss(r) * 6)
            + stars.Sum(s => 150 * Math.Exp(-(Math.Pow(x - s.X, 2) + Math.Pow(y - s.Y, 2)) / 3.4)));
        using var smooth = new PhotoLook(Denoise: 100).Apply(grainy);
        Assert.True(Spread(smooth, 200, 300, 80) < 0.4 * Spread(grainy, 200, 300, 80), $"{Spread(smooth, 200, 300, 80)} / {Spread(grainy, 200, 300, 80)}");
        foreach (var (x, y) in stars) Assert.InRange(smooth.GetPixel(x, y).Green - grainy.GetPixel(x, y).Green, -14, 14);
        Assert.InRange(Mean(smooth, 200, 300, 80) - Mean(grainy, 200, 300, 80), -1, 1);

        // No seams where the strips meet.
        double Row(int y) => Enumerable.Range(150, 150).Average(x => (double)smooth.GetPixel(x, y).Green);
        for (int y = 100; y < 160; y++) Assert.InRange(Math.Abs(Row(y) - Row(y + 1)), 0, 1.2);
    }

    [Fact]
    public void NothingChosen_ChangesNothing()
    {
        var r = new Random(5);
        using var picture = Paint(200, 150, (_, _) => 30 + (Gauss(r) * 5));
        using var shown = PhotoLook.Original.Apply(picture);
        Assert.True(picture.GetPixelSpan().SequenceEqual(shown.GetPixelSpan()));
    }
}
