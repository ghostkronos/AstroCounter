namespace AstroCounter.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AstroCounter.Core.Processing;
using AstroCounter.Core.Stacking;
using Xunit;

public sealed class ImageStackerTests : IDisposable
{
    private const int W = 900, H = 640;
    private const float Sky = 0.02f, Noise = 0.004f;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"astro_stacktest_{Guid.NewGuid():N}");

    public ImageStackerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static List<(double X, double Y, double Flux)> Field(int seed, int count = 260)
    {
        var r = new Random(seed);
        return Enumerable.Range(0, count)
            .Select(_ => ((r.NextDouble() * 1100) - 100, (r.NextDouble() * 840) - 100, 0.02 * Math.Pow(1 - r.NextDouble(), -0.8)))
            .ToList();
    }

    /// <summary>One exposure: the field turned and shifted, bent by the lens, with fresh noise.</summary>
    private string Shoot(
        string name, List<(double X, double Y, double Flux)> field, int seed,
        double degrees = 0, double dx = 0, double dy = 0, double lens = 0, double sigma = 1.3, bool trail = false, double haze = 1.0, double exposure = 1.0)
    {
        var r = new Random(seed);
        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
        var planes = new float[3][];
        double a = degrees * Math.PI / 180;
        for (int c = 0; c < 3; c++)
        {
            planes[c] = new float[W * H];
            for (int i = 0; i < W * H; i++) planes[c][i] = (float)(Sky + (Gauss() * Noise));
        }

        foreach (var (fx, fy, flux) in field)
        {
            double ux = fx - (W / 2.0), uy = fy - (H / 2.0);
            double x = (ux * Math.Cos(a)) - (uy * Math.Sin(a)) + dx, y = (ux * Math.Sin(a)) + (uy * Math.Cos(a)) + dy;
            double bend = 1 + (lens * ((x * x) + (y * y)) / (W * W / 4.0));
            x = (x * bend) + (W / 2.0);
            y = (y * bend) + (H / 2.0);
            double peak = Math.Min(flux, 0.9) * haze * 1.69 / (sigma * sigma);
            int reach = (int)Math.Ceiling(sigma * 5);
            for (int py = Math.Max(0, (int)y - reach); py <= Math.Min(H - 1, (int)y + reach); py++)
            {
                for (int px = Math.Max(0, (int)x - reach); px <= Math.Min(W - 1, (int)x + reach); px++)
                {
                    float v = (float)(peak * Math.Exp(-(((px - x) * (px - x)) + ((py - y) * (py - y))) / (2 * sigma * sigma)));
                    for (int c = 0; c < 3; c++) planes[c][(py * W) + px] += v;
                }
            }
        }

        if (trail)
        {
            for (int x = 0; x < W; x++)
            {
                int y = 200 + (x / 4);
                for (int c = 0; c < 3; c++) planes[c][(y * W) + x] += 0.3f;
            }
        }

        if (exposure != 1.0)
        {
            // Less light, but the camera's own noise stays.
            foreach (var p in planes)
            {
                for (int i = 0; i < p.Length; i++) p[i] = (float)((p[i] * exposure) + (Gauss() * 0.0001));
            }
        }

        // Display-encoded, as a camera would store it.
        foreach (var p in planes)
        {
            for (int i = 0; i < p.Length; i++)
            {
                float v = Math.Clamp(p[i], 0f, 1f);
                p[i] = v <= 0.0031308f ? v * 12.92f : (1.055f * MathF.Pow(v, 1f / 2.4f)) - 0.055f;
            }
        }

        string path = Path.Combine(_dir, name);
        new LinearFrame(W, H, planes).SavePng(path);
        return path;
    }

    private static LinearFrame ReadLinear(string path)
    {
        using var tif = BitMiracle.LibTiff.Classic.Tiff.Open(path, "r");
        var frame = new LinearFrame(W, H);
        var bytes = new byte[W * 12];
        for (int y = 0; y < H; y++)
        {
            Assert.True(tif.ReadScanline(bytes, y));
            for (int x = 0; x < W; x++)
            {
                for (int c = 0; c < 3; c++) frame.Planes[c][(y * W) + x] = BitConverter.ToSingle(bytes, ((x * 3) + c) * 4);
            }
        }

        return frame;
    }

    [Fact]
    public async Task Stack_AlignsTurnedFrames_RemovesSatellite_AndSkipsBadPhotos()
    {
        var field = Field(1);
        var lights = new List<string>();
        for (int i = 0; i < 9; i++)
        {
            lights.Add(Shoot($"l{i}.png", field, 100 + i, degrees: (i - 4) * 0.6, dx: (i - 4) * 7.3, dy: (i - 4) * -3.1, lens: 0.015, trail: i == 4));
        }

        string blurred = Shoot("blur.png", field, 300, sigma: 3.4);
        string other = Shoot("other.png", Field(99), 301);
        lights.Add(blurred);
        lights.Add(other);

        var result = await ImageStacker.StackAsync(new StackingOptions(lights, Path.Combine(_dir, "out.png")));

        Assert.True(File.Exists(result.PreviewPath));
        Assert.False(result.Frames.Single(f => f.Path == blurred).Used);
        Assert.False(result.Frames.Single(f => f.Path == other).Used);
        var used = result.Frames.Where(f => f.Used).ToList();
        Assert.Equal(9, used.Count);
        Assert.All(used, f => Assert.True(f.AlignmentErrorPixels < 0.45, $"{Path.GetFileName(f.Path)}: {f.AlignmentErrorPixels:F2} px"));

        // Nine photos can lower the noise threefold at best.
        Assert.InRange(result.NoiseReduction, 2.3, 3.3);

        // No trace of the satellite: without rejection it would leave 0.3 / 9 = 0.033 above the sky.
        var stack = ReadLinear(result.LinearPath);
        var along = Enumerable.Range(150, 600).Select(x => stack.Planes[1][((200 + (x / 4)) * W) + x]).OrderBy(v => v).ToList();
        Assert.InRange(along[300], Sky - 0.003, Sky + 0.003);
    }

    [Fact]
    public async Task Stack_IsTheSameWithAndWithoutAGraphicsCard()
    {
        using (var card = GpuFrames.TryCreate(W, H))
        {
            if (card == null) return; // Nothing to compare here.
        }

        var field = Field(21);
        var lights = Enumerable.Range(0, 7).Select(i => Shoot($"g{i}.png", field, 900 + i, degrees: i * 0.4, dx: i * 3.3, lens: 0.01, trail: i == 2)).ToList();
        var withCard = await ImageStacker.StackAsync(new StackingOptions(lights, Path.Combine(_dir, "card.png")));
        StackingResult without;
        Environment.SetEnvironmentVariable("ASTROCOUNTER_NO_GPU", "1");
        try
        {
            without = await ImageStacker.StackAsync(new StackingOptions(lights, Path.Combine(_dir, "plain.png")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASTROCOUNTER_NO_GPU", null);
        }

        Assert.Equal(without.Frames.Count(f => f.Used), withCard.Frames.Count(f => f.Used));
        LinearFrame a = ReadLinear(withCard.LinearPath), b = ReadLinear(without.LinearPath);
        var apart = a.Planes[1].Zip(b.Planes[1], (x, y) => Math.Abs(x - y)).OrderBy(v => v).ToArray();
        Assert.True(apart[apart.Length / 2] < 1e-4, $"typical difference {apart[apart.Length / 2]}");

        // Rejection can tip over on single pixels, no more.
        Assert.True(apart[(int)(apart.Length * 0.999)] < Noise, $"largest differences {apart[(int)(apart.Length * 0.999)]}");
    }

    [Fact]
    public async Task Stack_KeepsStarBrightnessAndPosition()
    {
        var field = Field(5);
        var lights = Enumerable.Range(0, 6).Select(i => Shoot($"p{i}.png", field, 500 + i, degrees: i * 0.2, dx: i * 2.37, haze: i == 5 ? 0.6 : 1)).ToList();

        var result = await ImageStacker.StackAsync(new StackingOptions(lights, Path.Combine(_dir, "flux.png")));
        Assert.Equal(6, result.Frames.Count(f => f.Used));

        // Compare the stack with each photo it may have been laid on; one must match star by star.
        var stack = ReadLinear(result.LinearPath);
        double best = lights.Min(path =>
        {
            var single = LinearFrame.Load(path);
            var ratios = new List<double>();
            for (int y = 60; y < H - 60; y++)
            {
                for (int x = 60; x < W - 60; x++)
                {
                    float v = single.Planes[1][(y * W) + x];
                    if (v > 0.25f && v < 0.8f) ratios.Add((stack.Planes[1][(y * W) + x] - Sky) / (v - Sky));
                }
            }

            return ratios.Count == 0 ? 9 : ratios.Average(q => Math.Abs(q - 1));
        });
        Assert.True(best < 0.10, $"Star pixels differ by {best:P0} from the reference photo");
    }

    [Fact]
    public async Task Stack_SubtractsDarkFrames()
    {
        var field = Field(7);
        var r = new Random(3);
        var hot = Enumerable.Range(0, 200).Select(_ => r.Next(W * H)).ToArray();
        string AddHot(string path)
        {
            var f = LinearFrame.Load(path);
            foreach (var p in f.Planes)
            {
                foreach (int i in hot) p[i] = Math.Min(1f, p[i] + 0.4f);
                for (int i = 0; i < p.Length; i++) p[i] = p[i] <= 0.0031308f ? p[i] * 12.92f : (1.055f * MathF.Pow(p[i], 1f / 2.4f)) - 0.055f;
            }

            f.SavePng(path);
            return path;
        }

        // A perfectly tracked session: hot pixels stay on the same spot, so only darks can remove them.
        var lights = Enumerable.Range(0, 4).Select(i => AddHot(Shoot($"h{i}.png", field, 700 + i))).ToList();
        var darks = Enumerable.Range(0, 3).Select(i => AddHot(Shoot($"d{i}.png", [], 800 + i))).ToList();

        var result = await ImageStacker.StackAsync(new StackingOptions(lights, Path.Combine(_dir, "dark.png"), Darks: darks));

        var stack = ReadLinear(result.LinearPath);
        var excess = hot.Select(i => stack.Planes[1][i]).OrderBy(v => v).ToList();
        Assert.True(excess[100] < 0.02, $"Hot pixels are still at {excess[100]:F3}");
    }

    [Fact]
    public async Task Stack_RecognisesDarksAmongThePhotos_AndIsNotFooledByHotPixels()
    {
        var field = Field(21, 120);
        var r = new Random(4);
        var hot = Enumerable.Range(0, 400).Select(_ => r.Next(W * H)).ToArray();
        string AddHot(string path, float sky)
        {
            var f = LinearFrame.Load(path);
            foreach (var p in f.Planes)
            {
                for (int i = 0; i < p.Length; i++) p[i] = Math.Max(0f, p[i] + sky);
                foreach (int i in hot) p[i] = Math.Min(1f, p[i] + 0.5f);
                for (int i = 0; i < p.Length; i++) p[i] = p[i] <= 0.0031308f ? p[i] * 12.92f : (1.055f * MathF.Pow(p[i], 1f / 2.4f)) - 0.055f;
            }

            f.SavePng(path);
            return path;
        }

        // A phone on a tripod: the sky moves, the hot pixels do not, and they outnumber the stars.
        var lights = Enumerable.Range(0, 5).Select(i => AddHot(Shoot($"m{i}.png", field, 900 + i, degrees: i * 0.3, dx: i * 4), 0.1f)).ToList();
        var darks = Enumerable.Range(0, 6).Select(i => AddHot(Shoot($"k{i}.png", [], 950 + i), -Sky)).ToList();

        var alone = await ImageStacker.StackAsync(new StackingOptions(lights, Path.Combine(_dir, "m1.png")));
        Assert.Equal(5, alone.Frames.Count(f => f.Used));
        Assert.True(Peak(alone) > 0.3, "Without darks the photos were laid on their hot pixels instead of the stars");

        var mixed = await ImageStacker.StackAsync(new StackingOptions([.. darks, .. lights], Path.Combine(_dir, "m2.png")));
        Assert.Equal(6, mixed.Frames.Count(f => f.IsDark));
        Assert.Equal(5, mixed.Frames.Count(f => f.Used));
        Assert.True(Peak(mixed) > 0.3);

        // Average height of the bright stars; a misaligned stack smears them out.
        double Peak(StackingResult result)
        {
            var stack = ReadLinear(result.LinearPath);
            return field.Where(s => s.Flux > 0.8).Select(s =>
            {
                float best = 0;
                for (int y = Math.Max(0, (int)s.Y - 12); y < Math.Min(H, (int)s.Y + 13); y++)
                {
                    for (int x = Math.Max(0, (int)s.X - 22); x < Math.Min(W, (int)s.X + 23); x++)
                    {
                        if (!hot.Contains((y * W) + x)) best = Math.Max(best, stack.Planes[1][(y * W) + x]);
                    }
                }

                return (double)best;
            }).DefaultIfEmpty(1).Average();
        }
    }

    [Fact]
    public async Task Stack_BrightensVeryDarkPhotos_InsteadOfTakingThemForDarkFrames()
    {
        var field = Field(7);
        var lights = Enumerable.Range(0, 5).Select(i => Shoot($"a{i}.png", field, 700 + i, dx: i * 3, dy: i * 2)).ToList();
        lights.Add(Shoot("dim.png", field, 720, degrees: 1, dx: 9, dy: 4, exposure: 0.3));
        lights.Add(Shoot("black.png", field, 721, dx: -8, dy: 6, exposure: 0.05));

        var result = await ImageStacker.StackAsync(new StackingOptions(lights, Path.Combine(_dir, "even.png")));

        Assert.All(result.Frames, f => Assert.True(f.Used, $"{Path.GetFileName(f.Path)}: {f.Problem} {f.IsDark}"));
        Assert.Equal(["dim.png", "black.png"], result.Frames.Where(f => f.Brightened).Select(f => Path.GetFileName(f.Path)));

        // The stars are as bright as in a normal photo, not pulled down by the dark ones.
        var only = await ImageStacker.StackAsync(new StackingOptions(lights.Take(5).ToList(), Path.Combine(_dir, "bright.png")));
        var (all, bright) = (ReadLinear(result.LinearPath), ReadLinear(only.LinearPath));
        var peaks = Enumerable.Range(0, W * H).OrderByDescending(i => bright.Planes[1][i]).Take(200).ToList();
        double ratio = peaks.Average(i => all.Planes[1][i]) / peaks.Average(i => bright.Planes[1][i]);
        Assert.InRange(ratio, 0.8, 1.2);
    }

    [Fact]
    public async Task Stack_GoesByTheSizeOfMostPhotos()
    {
        string finished = Path.Combine(_dir, "0_finished.png");
        new LinearFrame(300, 200).SavePng(finished);
        var field = Field(31);
        var lights = Enumerable.Range(0, 3).Select(i => Shoot($"s{i}.png", field, 40 + i, dx: i * 3)).ToList();

        var result = await ImageStacker.StackAsync(new StackingOptions([finished, .. lights], Path.Combine(_dir, "size.png")));

        Assert.Equal((W, H), (result.Width, result.Height));
        Assert.Equal([finished], result.Frames.Where(f => !f.Used).Select(f => f.Path));
    }

    [Fact]
    public async Task Stack_ExplainsWhyItCannotWork()
    {
        string only = Shoot("one.png", Field(1), 1);
        await Assert.ThrowsAsync<StackingException>(() => ImageStacker.StackAsync(new StackingOptions([only], Path.Combine(_dir, "x.png"))));

        string a = Shoot("a.png", Field(11), 2), b = Shoot("b.png", Field(12), 3);
        await Assert.ThrowsAsync<StackingException>(() => ImageStacker.StackAsync(new StackingOptions([a, b], Path.Combine(_dir, "x.png"))));
        Assert.False(File.Exists(Path.Combine(_dir, "x.png")));
    }

    [Fact]
    public async Task Stack_CanBeCancelled()
    {
        var field = Field(1);
        var lights = Enumerable.Range(0, 3).Select(i => Shoot($"c{i}.png", field, i)).ToList();
        using var cts = new CancellationTokenSource();
        var progress = new Immediate(p => { if (p.Fraction > 0.2) cts.Cancel(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ImageStacker.StackAsync(new StackingOptions(lights, Path.Combine(_dir, "c.png")), progress, cts.Token));
    }

    private sealed class Immediate(Action<StackingProgress> action) : IProgress<StackingProgress>
    {
        public void Report(StackingProgress value) => action(value);
    }
}
