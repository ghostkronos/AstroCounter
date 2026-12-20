namespace AstroCounter.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Processing;
using AstroCounter.Core.Stacking;
using Xunit;

/// <summary>The fast ways of doing things must give the same answers as the plain ones.</summary>
public sealed class SpeedPathTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"astro_speedtest_{Guid.NewGuid():N}");

    public SpeedPathTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Selection_FindsTheSameValueAsSorting()
    {
        var r = new Random(1);
        for (int trial = 0; trial < 400; trial++)
        {
            int n = r.Next(1, 300), kinds = r.Next(1, 400);
            var values = Enumerable.Range(0, n).Select(_ => (float)r.Next(kinds)).ToArray();
            int rank = r.Next(n);
            float expected = values.OrderBy(v => v).ElementAt(rank);
            Assert.Equal(expected, Selection.Nth(values, rank));
            Assert.All(values.Take(rank), v => Assert.True(v <= expected));
        }
    }

    [Fact]
    public void FrameStore_GivesBackWhatWentToDisk()
    {
        var r = new Random(2);
        var frames = Enumerable.Range(0, 4).Select(_ => Enumerable.Range(0, 5000).Select(_ => (ushort)r.Next(65536)).ToArray()).ToArray();
        long onDisk = 0;
        var store = new FrameStore(_dir, memoryBudget: 25_000, needDisk: b => onDisk += b);
        var kept = frames.Select(f => store.Put((ushort[])f.Clone())).ToArray();
        Assert.Equal(20_000, onDisk);
        for (int i = 0; i < 4; i++)
        {
            var part = new ushort[1234];
            kept[i].Read(part, 777);
            Assert.Equal(frames[i].Skip(777).Take(1234), part);
            Assert.Equal(frames[i], kept[i].ReadAll(5000));
        }

        foreach (var k in kept) k.Dispose();
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void LosslessJpeg_IsReadExactly(int components)
    {
        const int width = 64, height = 37;
        var r = new Random(components);
        var samples = Enumerable.Range(0, width * height).Select(i => (ushort)(i % 50 == 0 ? r.Next(65536) : 2000 + r.Next(300))).ToArray();
        var jpeg = EncodeLosslessJpeg(samples, width, height, components);
        var file = new byte[jpeg.Length + 11];
        jpeg.CopyTo(file, 11);
        var (values, w, h) = LosslessJpeg.Decode(file, 11, jpeg.Length);
        Assert.Equal((width, height), (w, h));
        Assert.Equal(samples, values);
    }

    /// <summary>Plain encoder: predictor 1, every length class with a five-bit code.</summary>
    private static byte[] EncodeLosslessJpeg(ushort[] samples, int width, int height, int components)
    {
        var o = new List<byte>();
        void Put(params int[] v) => o.AddRange(v.Select(b => (byte)b));
        int columns = width / components;
        Put(0xFF, 0xD8, 0xFF, 0xC4, 0, 19 + 17, 0);
        for (int l = 1; l <= 16; l++) Put(l == 5 ? 17 : 0);
        for (int s = 0; s <= 16; s++) Put(s);
        Put(0xFF, 0xC3, 0, 8 + (3 * components), 16, height >> 8, height & 255, columns >> 8, columns & 255, components);
        for (int c = 0; c < components; c++) Put(c, 0x11, 0);
        Put(0xFF, 0xDA, 0, 6 + (2 * components), components);
        for (int c = 0; c < components; c++) Put(c, 0);
        Put(1, 0, 0);

        ulong bits = 0;
        int held = 0;
        void Bits(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                bits = (bits << 1) | (uint)((value >> i) & 1);
                if (++held < 8) continue;
                Put((int)bits & 255);
                if ((bits & 255) == 255) Put(0);
                (bits, held) = (0, 0);
            }
        }

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width) + x;
                int guess = x >= components ? samples[i - components] : y > 0 ? samples[i - width] : 32768;
                int d = (short)(samples[i] - guess);
                int size = 0;
                while (Math.Abs(d) >> size != 0) size++;
                Bits(size, 5);
                if (size < 16) Bits(d >= 0 ? d : d + (1 << size) - 1, size);
            }
        }

        while (held != 0) Bits(1, 1);
        Put(0xFF, 0xD9);
        return o.ToArray();
    }

    private static RawPhoto Photo(int width, int height, int orientation, Func<int, int, int, double> light)
    {
        int[] pattern = [0, 1, 1, 2];
        var values = new ushort[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int colour = pattern[((y & 1) * 2) + (x & 1)];
                values[(y * width) + x] = (ushort)(1 + 64 + Math.Round(light(x, y, colour) * (4095 - 64)));
            }
        }

        return new RawPhoto
        {
            Values = values, SensorWidth = width, SensorHeight = height, Pattern = pattern, Black = [64, 64, 64, 64],
            WhiteLevel = 4095, Orientation = orientation,
            Colour = new RawColour([2f, 1f, 1.6f], [1.5f, -0.4f, -0.1f, -0.2f, 1.4f, -0.2f, 0f, -0.5f, 1.5f]),
        };
    }

    [Fact]
    public void RawPhoto_DevelopsGreyLightToGrey()
    {
        float[] white = [2f, 1f, 1.6f];
        var raw = Photo(80, 60, 6, (x, y, c) => (0.05 + (0.002 * x)) / white[c]);
        var frame = new LinearFrame(raw.Width, raw.Height);
        raw.Develop(frame, raw.Values, raw.Colour, null);
        Assert.Equal((60, 80), (frame.Width, frame.Height));
        for (int v = 4; v < 76; v++)
        {
            // Turned a quarter: going down the upright photo is going along the sensor.
            int i = (v * 60) + 30;
            Assert.All(frame.Planes, p => Assert.Equal(0.05 + (0.002 * v), p[i], 0.002));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(8)]
    public void Card_DevelopsLikeTheProcessor(int orientation)
    {
        var r = new Random(4);
        var raw = Photo(122, 90, orientation, (x, y, c) => r.NextDouble() * 0.7);
        using var card = GpuFrames.TryCreate(raw.Width, raw.Height);
        if (card == null) return; // No graphics card here.
        var dark = raw.Values.Select(_ => 64f + r.Next(20)).ToArray();
        var expected = new LinearFrame(raw.Width, raw.Height);
        raw.Develop(expected, raw.Values, raw.Colour, dark);
        card.SetDark(dark);
        var actual = new LinearFrame(raw.Width, raw.Height);
        using (var slot = card.Rent(CancellationToken.None))
        {
            slot.Develop(raw, raw.Values, raw.Colour);
            slot.Download(actual);
        }

        for (int c = 0; c < 3; c++)
        {
            Assert.True(expected.Planes[c].Zip(actual.Planes[c], (a, b) => Math.Abs(a - b)).Max() < 1e-4, $"plane {c}");
        }
    }

    [Fact]
    public void DeepCatalogue_FindsExactlyTheStarsOfACircle()
    {
        var r = new Random(5);
        var stars = Enumerable.Range(0, 60_000)
            .Select(i => (Ra: r.NextDouble() * 360, Dec: i % 10 == 0 ? (i % 20 == 0 ? 1 : -1) * (86 + (r.NextDouble() * 4)) : (r.NextDouble() * 172) - 86, Mag: 10 + (r.NextDouble() * 5)))
            .ToList();
        string path = Path.Combine(_dir, "deep.bin");
        WriteDeep(path, stars);
        using var catalogue = DeepStarCatalog.TryOpen(path);
        Assert.NotNull(catalogue);
        Assert.Equal((60_000, 15.0), (catalogue.Count, catalogue.FaintestMagnitude));

        foreach (var (ra, dec, radius) in new[] { (0.01, 10.0, 4.0), (359.9, -45.0, 6.0), (120.0, 89.0, 3.0), (40.0, -90.0, 2.5), (200.0, 84.5, 5.0), (77.0, 0.0, 40.0), (300.0, 30.0, 0.5) })
        {
            var centre = new CelestialCoordinates(ra, dec);
            int expected = stars.Count(s => s.Mag < 13.5 && centre.AngularDistanceTo(new CelestialCoordinates(s.Ra, s.Dec)) <= radius);
            var found = new List<GaiaTychoStar>();
            catalogue.Query(ra, dec, radius, 13.5, int.MaxValue, found);
            Assert.InRange(found.Count, expected - 2, expected + 2);
        }

        // A damaged file is refused, not half read.
        File.WriteAllBytes(Path.Combine(_dir, "short.bin"), File.ReadAllBytes(path)[..^3]);
        Assert.Null(DeepStarCatalog.TryOpen(Path.Combine(_dir, "short.bin")));
        Assert.Null(DeepStarCatalog.TryOpen(Path.Combine(_dir, "missing.bin")));
    }

    private static void WriteDeep(string path, List<(double Ra, double Dec, double Mag)> stars)
    {
        static int Columns(int b) => Math.Max(1, (int)Math.Round(360 * Math.Cos((b - 89.5) * Math.PI / 180)));
        var first = new int[181];
        for (int b = 0; b < 180; b++) first[b + 1] = first[b] + Columns(b);
        var placed = stars.Select(s =>
        {
            int band = Math.Min(179, (int)(s.Dec + 90));
            double across = s.Ra * Columns(band) / 360;
            return (Cell: first[band] + (int)across, X: (ushort)((across % 1) * 65536), Y: (ushort)((s.Dec + 90 - band) * 65536), Mag: (ushort)Math.Round(s.Mag * 1000));
        }).OrderBy(s => s.Cell).ThenBy(s => s.Mag).ToList();

        using var w = new BinaryWriter(File.Create(path));
        w.Write("GDEP"u8);
        w.Write(1);
        w.Write(placed.Count);
        w.Write(15000);
        var counts = new int[first[180] + 1];
        foreach (var s in placed) counts[s.Cell + 1]++;
        int sum = 0;
        foreach (int c in counts) w.Write(sum += c);
        foreach (var s in placed)
        {
            w.Write(s.X);
            w.Write(s.Y);
            w.Write(s.Mag);
            w.Write((byte)60);
        }
    }

    [Fact]
    public void Catalogue_HoldsEachStarOnce_BrightestFirst()
    {
        foreach (var (ra, dec) in new[] { (305.0, 38.0), (192.86, 27.13), (56.75, 24.1) })
        {
            var stars = GaiaTychoCatalog.QueryRegion(ra, dec, 1.0, 13, 100_000);
            Assert.True(stars.Zip(stars.Skip(1), (a, b) => a.Mag <= b.Mag).All(ok => ok));
            for (int i = 0; i < stars.Count; i++)
            {
                for (int j = i + 1; j < stars.Count && stars[j].Mag - stars[i].Mag < 0.05; j++)
                {
                    double apart = stars[i].ToCoordinates().AngularDistanceTo(stars[j].ToCoordinates()) * 3600;
                    Assert.True(apart > 0.5, $"The same star twice at {stars[i].RaDeg:F4} {stars[i].DecDeg:F4}, magnitude {stars[i].Mag:F2}");
                }
            }
        }
    }
}
