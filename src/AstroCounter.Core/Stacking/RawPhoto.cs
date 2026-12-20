namespace AstroCounter.Core.Stacking;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

/// <summary>How the colours of a session are developed: the same for every photo, or the sky would change hue.</summary>
/// <param name="White">Gain per camera colour (red, green, blue).</param>
/// <param name="Matrix">Camera colours to linear sRGB, row by row.</param>
internal sealed record RawColour(float[] White, float[] Matrix);

/// <summary>
/// A DNG as the sensor saw it: one colour per pixel, before any processing. Dark frames can only be subtracted
/// correctly at this stage. Reads the common kind of file (2x2 pattern, uncompressed or lossless JPEG); null for
/// anything else, which the general decoder then handles.
/// </summary>
internal sealed class RawPhoto
{
    /// <summary>Sensor values, unrotated, plus one: zero is kept free to mean "no data". Emptied once stored elsewhere.</summary>
    public required ushort[] Values { get; set; }
    public required int SensorWidth { get; init; }
    public required int SensorHeight { get; init; }

    /// <summary>Colour of the four pixels of the pattern: 0 red, 1 green, 2 blue.</summary>
    public required int[] Pattern { get; init; }
    public required float[] Black { get; init; }
    public required float WhiteLevel { get; init; }
    public required int Orientation { get; init; }
    public required RawColour Colour { get; init; }

    public bool Turned => Orientation >= 5;
    public int Width => Turned ? SensorHeight : SensorWidth;
    public int Height => Turned ? SensorWidth : SensorHeight;

    public bool SameKind(RawPhoto o)
        => SensorWidth == o.SensorWidth && SensorHeight == o.SensorHeight && Orientation == o.Orientation
        && WhiteLevel == o.WhiteLevel && Pattern.AsSpan().SequenceEqual(o.Pattern) && Black.AsSpan().SequenceEqual(o.Black);

    /// <summary>Median of the green pixels, 0 (black) to 1 (full scale).</summary>
    public float Level()
    {
        var sample = new List<float>();
        for (int y = 0; y < SensorHeight; y += 31)
        {
            for (int x = y & 1; x < SensorWidth; x += 31)
            {
                int p = ((y & 1) * 2) + (x & 1);
                if (Pattern[p] == 1) sample.Add((Values[(y * SensorWidth) + x] - 1 - Black[p]) / (WhiteLevel - Black[p]));
            }
        }

        sample.Sort();
        return sample.Count == 0 ? 0f : sample[sample.Count / 2];
    }

    /// <summary>Where a pixel of the upright photo lies on the sensor: x = X[0] + X[1]*u + X[2]*v, same for y.</summary>
    public (int[] X, int[] Y) ToSensor()
    {
        int r = SensorWidth - 1, b = SensorHeight - 1;
        return Orientation switch
        {
            2 => ([r, -1, 0], [0, 0, 1]),
            3 => ([r, -1, 0], [b, 0, -1]),
            4 => ([0, 1, 0], [b, 0, -1]),
            5 => ([0, 0, 1], [0, 1, 0]),
            6 => ([0, 0, 1], [b, -1, 0]),
            7 => ([r, 0, -1], [b, -1, 0]),
            8 => ([r, 0, -1], [0, 1, 0]),
            _ => ([0, 1, 0], [0, 0, 1]),
        };
    }

    /// <summary>
    /// Develops to linear colour without a graphics card; <see cref="GpuFrames"/> does the same on one.
    /// The missing colours are filled in with the linear filters of Malvar, He and Cutler: unlike edge-guided
    /// methods they do not knit patterns out of the noise, which matters when many noisy photos are averaged.
    /// The lens correction that phones store in the file is left out on purpose: they work it out for each scene, and
    /// under a night sky it puts red and green patches into the picture.
    /// </summary>
    public void Develop(LinearFrame target, ushort[] values, RawColour colour, float[]? dark)
    {
        int w = SensorWidth, h = SensorHeight;
        var lin = new float[w * h];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w) + x, p = ((y & 1) * 2) + (x & 1);
                float v = (values[i] - 1 - (dark?[i] ?? Black[p])) / (WhiteLevel - Black[p]);
                lin[i] = Math.Min(1f, v * colour.White[Pattern[p]]);
            }
        });

        var (ax, ay) = ToSensor();
        var m = colour.Matrix;
        Parallel.For(0, Height, v =>
        {
            for (int u = 0; u < Width; u++)
            {
                int x = ax[0] + (ax[1] * u) + (ax[2] * v), y = ay[0] + (ay[1] * u) + (ay[2] * v);
                float At(int dx, int dy) => lin[(Mirror(y + dy, h) * w) + Mirror(x + dx, w)];
                float c = At(0, 0), r, g, b;
                int own = Pattern[((y & 1) * 2) + (x & 1)];
                float left = At(-1, 0) + At(1, 0), up = At(0, -1) + At(0, 1), left2 = At(-2, 0) + At(2, 0), up2 = At(0, -2) + At(0, 2);
                float corners = At(-1, -1) + At(1, -1) + At(-1, 1) + At(1, 1);
                if (own == 1)
                {
                    g = c;
                    float across = ((5f * c) + (4f * left) - corners - left2 + (0.5f * up2)) / 8f;
                    float along = ((5f * c) + (4f * up) - corners - up2 + (0.5f * left2)) / 8f;
                    bool redRow = Pattern[((y & 1) * 2) + ((x + 1) & 1)] == 0;
                    (r, b) = redRow ? (across, along) : (along, across);
                }
                else
                {
                    g = ((4f * c) + (2f * (left + up)) - left2 - up2) / 8f;
                    float other = ((6f * c) + (2f * corners) - (1.5f * (left2 + up2))) / 8f;
                    (r, b) = own == 0 ? (c, other) : (other, c);
                }

                int i = (v * Width) + u;
                target.Planes[0][i] = (m[0] * r) + (m[1] * g) + (m[2] * b);
                target.Planes[1][i] = (m[3] * r) + (m[4] * g) + (m[5] * b);
                target.Planes[2][i] = (m[6] * r) + (m[7] * g) + (m[8] * b);
            }
        });
    }

    private static int Mirror(int i, int n) => i < 0 ? -i : i >= n ? (2 * (n - 1)) - i : i;

    /// <summary>Reads a DNG, or returns null when it is not of the kind handled here.</summary>
    public static RawPhoto? TryLoad(string path)
    {
        if (!Path.GetExtension(path).Equals(".dng", StringComparison.OrdinalIgnoreCase)) return null;
        byte[] data = File.ReadAllBytes(path);
        try
        {
            return new Reader(data).Read();
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidDataException or OverflowException)
        {
            return null;
        }
    }

    private sealed class Reader(byte[] data)
    {
        private readonly bool _little = data.Length > 8 && data[0] == 'I';

        private ushort U16(int o) => _little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(o));
        private uint U32(int o) => _little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(o)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(o));

        private readonly record struct Entry(int Type, int Count, int Offset);

        private Dictionary<int, Entry> Directory(uint offset)
        {
            var tags = new Dictionary<int, Entry>();
            int at = checked((int)offset), n = U16(at);
            for (int i = 0; i < n; i++)
            {
                int o = at + 2 + (12 * i), type = U16(o + 2), count = checked((int)U32(o + 4));
                int size = type switch { 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 => 8, _ => 1 };
                tags[U16(o)] = new Entry(type, count, checked(size * count) <= 4 ? o + 8 : checked((int)U32(o + 8)));
            }

            return tags;
        }

        private double[]? Numbers(Dictionary<int, Entry> tags, int tag)
        {
            if (!tags.TryGetValue(tag, out var e) || e.Count > 1_000_000) return null;
            var v = new double[e.Count];
            for (int i = 0; i < v.Length; i++)
            {
                v[i] = e.Type switch
                {
                    3 => U16(e.Offset + (2 * i)),
                    4 or 13 => U32(e.Offset + (4 * i)),
                    5 => U32(e.Offset + (8 * i)) / (double)U32(e.Offset + (8 * i) + 4),
                    10 => (int)U32(e.Offset + (8 * i)) / (double)(int)U32(e.Offset + (8 * i) + 4),
                    1 or 7 => data[e.Offset + i],
                    _ => throw new InvalidDataException(),
                };
            }

            return v;
        }

        private int Int(Dictionary<int, Entry> tags, int tag, int missing) => Numbers(tags, tag) is { Length: > 0 } v ? (int)v[0] : missing;

        public RawPhoto? Read()
        {
            if (U16(2) != 42) return null;
            var main = Directory(U32(4));
            var raw = new[] { main }
                .Concat((Numbers(main, 330) ?? []).Select(o => Directory((uint)o)))
                .FirstOrDefault(t => Int(t, 262, 0) == 32803 && Int(t, 254, 0) == 0);
            if (raw == null) return null;

            int w = Int(raw, 256, 0), h = Int(raw, 257, 0), bits = Int(raw, 258, 16);
            int[] pattern = (Numbers(raw, 33422) ?? []).Select(v => (int)v).ToArray();
            if (w < 64 || h < 64 || (long)w * h > 400_000_000 || Int(raw, 277, 1) != 1) return null;
            if (pattern.Length != 4 || pattern.Any(p => p is < 0 or > 2) || pattern.Count(p => p == 1) != 2 || pattern[0] == pattern[1] || pattern[0] == pattern[2]) return null;

            // Anything that would need more care goes to the general decoder.
            if (raw.ContainsKey(50712) || raw.ContainsKey(50715) || raw.ContainsKey(50716)) return null;
            if (Numbers(raw, 50829) is { } area && !area.SequenceEqual([0.0, 0.0, h, w])) return null;

            float white = Int(raw, 50717, (1 << bits) - 1);
            var levels = Numbers(raw, 50714) ?? [0.0];
            var repeat = Numbers(raw, 50713) ?? [1.0, 1.0];
            float[] black = new float[4];
            for (int p = 0; p < 4; p++)
            {
                int row = (p / 2) % (int)repeat[0], col = (p % 2) % (int)repeat[1];
                if (repeat[0] > 2 || repeat[1] > 2) return null;
                black[p] = (float)levels[(row * (int)repeat[1]) + col];
            }

            var colour = ReadColour(main);
            if (colour == null || white <= black.Max()) return null;
            var values = ReadValues(raw, w, h, bits);
            if (values == null) return null;

            return new RawPhoto
            {
                Values = values, SensorWidth = w, SensorHeight = h, Pattern = pattern, Black = black, WhiteLevel = white,
                Orientation = Int(main, 274, 1), Colour = colour,
            };
        }

        private RawColour? ReadColour(Dictionary<int, Entry> main)
        {
            var neutral = Numbers(main, 50728);
            bool secondIsDaylight = main.ContainsKey(50722) && Int(main, 50778, 0) != 21;
            var xyzToCamera = Numbers(main, secondIsDaylight ? 50722 : 50721);
            if (neutral is not { Length: 3 } || xyzToCamera is not { Length: 9 } || neutral.Any(v => v is not (> 0.01 and < 100))) return null;

            double[] srgbToXyz = [0.412453, 0.357580, 0.180423, 0.212671, 0.715160, 0.072169, 0.019334, 0.119193, 0.950227];
            var camera = new double[3, 3];
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    for (int k = 0; k < 3; k++) camera[i, j] += xyzToCamera[(i * 3) + k] * srgbToXyz[(k * 3) + j];
                }

                double sum = camera[i, 0] + camera[i, 1] + camera[i, 2];
                if (Math.Abs(sum) < 1e-6) return null;
                for (int j = 0; j < 3; j++) camera[i, j] /= sum;
            }

            var inverse = new float[9];
            for (int j = 0; j < 3; j++)
            {
                var m = new double[3, 4];
                for (int i = 0; i < 3; i++)
                {
                    for (int k = 0; k < 3; k++) m[i, k] = camera[i, k];
                    m[i, 3] = i == j ? 1 : 0;
                }

                var column = FrameAligner.Solve(m);
                if (column == null) return null;
                for (int i = 0; i < 3; i++) inverse[(i * 3) + j] = (float)column[i];
            }

            // The smallest gain is 1, so that a burnt-out star comes out white.
            double least = neutral.Max();
            return new RawColour(neutral.Select(v => (float)(least / v)).ToArray(), inverse);
        }

        private ushort[]? ReadValues(Dictionary<int, Entry> raw, int w, int h, int bits)
        {
            bool tiled = raw.ContainsKey(322);
            int tw = tiled ? Int(raw, 322, w) : w, th = tiled ? Int(raw, 323, h) : Math.Min(h, Int(raw, 278, h));
            var offsets = Numbers(raw, tiled ? 324 : 273);
            var sizes = Numbers(raw, tiled ? 325 : 279);
            int across = (w + tw - 1) / tw, down = (h + th - 1) / th, compression = Int(raw, 259, 1);
            if (offsets == null || sizes == null || offsets.Length != across * down || sizes.Length != offsets.Length) return null;
            if (compression != 7 && (compression != 1 || bits != 16)) return null;

            var values = new ushort[w * h];
            for (int t = 0; t < offsets.Length; t++)
            {
                int x0 = (t % across) * tw, y0 = (t / across) * th;
                int cols = Math.Min(tw, w - x0), rows = Math.Min(th, h - y0), from = (int)offsets[t];
                if (compression == 7)
                {
                    var (part, pw, ph) = LosslessJpeg.Decode(data, from, (int)sizes[t]);
                    if (pw != tw || ph < rows) return null;
                    for (int y = 0; y < rows; y++)
                    {
                        for (int x = 0; x < cols; x++) values[((y0 + y) * w) + x0 + x] = (ushort)Math.Min(65534, part[(y * pw) + x] + 1);
                    }
                }
                else
                {
                    for (int y = 0; y < rows; y++)
                    {
                        for (int x = 0; x < cols; x++) values[((y0 + y) * w) + x0 + x] = (ushort)(Math.Min((ushort)65533, U16(from + (2 * ((y * tw) + x)))) + 1);
                    }
                }
            }

            return values;
        }
    }
}

/// <summary>Lossless JPEG (ITU T.81, process 14), the way raw files pack their sensor values.</summary>
internal static class LosslessJpeg
{
    public static (ushort[] Values, int Width, int Height) Decode(byte[] data, int start, int length)
    {
        int at = start + 2, end = start + length, width = 0, height = 0, parts = 0, bits = 0;
        var tables = new uint[4][];
        var ids = new int[4];
        if (data[start] != 0xFF || data[start + 1] != 0xD8) throw new InvalidDataException();
        while (at < end)
        {
            if (data[at] != 0xFF) throw new InvalidDataException();
            int marker = data[at + 1], size = (data[at + 2] << 8) | data[at + 3], body = at + 4;
            at += 2 + size;
            if (marker == 0xC3)
            {
                (bits, height, width, parts) = (data[body], (data[body + 1] << 8) | data[body + 2], (data[body + 3] << 8) | data[body + 4], data[body + 5]);
                if (parts is < 1 or > 4) throw new InvalidDataException();
                for (int i = 0; i < parts; i++)
                {
                    ids[i] = data[body + 6 + (3 * i)];
                    if (data[body + 7 + (3 * i)] != 0x11) throw new InvalidDataException();
                }
            }
            else if (marker == 0xC4)
            {
                for (int o = body; o < at;)
                {
                    int id = data[o] & 15;
                    tables[id] = BuildTable(data, o + 1, out int used);
                    o += 1 + used;
                }
            }
            else if (marker == 0xDD && ((data[body] << 8) | data[body + 1]) != 0)
            {
                throw new InvalidDataException();
            }
            else if (marker == 0xDA)
            {
                if (width == 0 || data[body] != parts) throw new InvalidDataException();
                var use = new uint[parts][];
                for (int i = 0; i < parts; i++) use[i] = tables[data[body + 2 + (2 * i)] >> 4] ?? throw new InvalidDataException();
                int predictor = data[body + 1 + (2 * parts)], shift = data[body + 3 + (2 * parts)] & 15;
                return (Scan(data, at, end, use, width, height, parts, bits, predictor, shift), width * parts, height);
            }
        }

        throw new InvalidDataException();
    }

    /// <summary>For every 16-bit prefix: length of the code it starts with, and the number of extra bits to read.</summary>
    private static uint[] BuildTable(byte[] data, int at, out int used)
    {
        var table = new uint[65536];
        int code = 0, symbol = at + 16;
        for (int len = 1; len <= 16; len++)
        {
            for (int n = data[at + len - 1]; n > 0; n--, code++, symbol++)
            {
                int first = code << (16 - len), many = 1 << (16 - len);
                if (data[symbol] > 16 || first + many > 65536) throw new InvalidDataException();
                Array.Fill(table, ((uint)len << 8) | data[symbol], first, many);
            }

            code <<= 1;
        }

        used = symbol - at;
        return table;
    }

    private static ushort[] Scan(byte[] data, int at, int end, uint[][] tables, int width, int height, int parts, int bits, int predictor, int shift)
    {
        // A zero byte follows every FF inside the data; without them the bits can be read eight bytes at a time.
        var clean = new byte[end - at + 16];
        int n = 0;
        while (at < end)
        {
            int run = data.AsSpan(at, end - at).IndexOf((byte)0xFF);
            if (run < 0) run = end - at;
            Buffer.BlockCopy(data, at, clean, n, run);
            n += run;
            at += run;
            if (at >= end) break;
            if (at + 1 >= end || data[at + 1] != 0) break;
            clean[n++] = 0xFF;
            at += 2;
        }

        int row = width * parts;
        var values = new ushort[row * height];
        long bit = 0, last = n * 8L;
        int start = 1 << (bits - shift - 1);
        for (int y = 0; y < height; y++)
        {
            int o = y * row;
            for (int x = 0; x < row; x++)
            {
                var table = tables[parts == 1 ? 0 : x % parts];
                ulong window = BinaryPrimitives.ReadUInt64BigEndian(clean.AsSpan((int)(bit >> 3))) << (int)(bit & 7);
                uint entry = table[window >> 48];
                int len = (int)(entry >> 8), extra = (int)(entry & 255), diff = 0;
                if (len == 0) throw new InvalidDataException();
                if (extra == 16)
                {
                    diff = 32768;
                    bit += len;
                }
                else
                {
                    if (extra > 0)
                    {
                        diff = (int)((window << len) >> (64 - extra));
                        if (diff < 1 << (extra - 1)) diff -= (1 << extra) - 1;
                    }

                    bit += len + extra;
                }

                int guess;
                if (y == 0) guess = x < parts ? start : values[x - parts];
                else if (x < parts) guess = values[o + x - row];
                else
                {
                    int left = values[o + x - parts], above = values[o + x - row], corner = values[o + x - row - parts];
                    guess = predictor switch
                    {
                        1 => left,
                        2 => above,
                        3 => corner,
                        4 => left + above - corner,
                        5 => left + ((above - corner) >> 1),
                        6 => above + ((left - corner) >> 1),
                        7 => (left + above) >> 1,
                        _ => throw new InvalidDataException(),
                    };
                }

                values[o + x] = (ushort)(guess + diff);
            }

            if (bit > last) throw new InvalidDataException();
        }

        if (shift > 0)
        {
            for (int i = 0; i < values.Length; i++) values[i] <<= shift;
        }

        return values;
    }
}
