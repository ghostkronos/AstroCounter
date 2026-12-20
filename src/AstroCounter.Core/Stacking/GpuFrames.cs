// Everything here is reached through TryCreate, which checks for Windows 10.
#pragma warning disable CA1416
namespace AstroCounter.Core.Stacking;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using ComputeSharp;

/// <summary>
/// The pixel-by-pixel part of stacking on a graphics card (DirectX 12, any maker). Every step has a twin that runs
/// on the processor and gives the same picture; that one is used where there is no suitable card.
/// </summary>
internal sealed class GpuFrames : IDisposable
{
    private const int Line = 4096;
    private const long Reserve = 600L << 20;

    /// <summary>Data worked on at once while combining; keeps each step far below Windows' two-second limit.</summary>
    private const long BandBytes = 192L << 20;

    private static readonly Lock Gate = new();
    private readonly GraphicsDevice _device;
    private readonly int _width, _height, _pixels;
    private readonly ConcurrentBag<Slot> _slots = [];
    private readonly SemaphoreSlim _free;
    private ReadOnlyBuffer<float>? _dark;
    private long _keep;

    private GpuFrames(GraphicsDevice device, int width, int height, int slots)
    {
        (_device, _width, _height, _pixels) = (device, width, height, width * height);
        _free = new SemaphoreSlim(slots, slots);
        _keep = ((long)device.DedicatedMemorySize * 6 / 10) - (slots * SlotBytes(width, height)) - Reserve;
    }

    private static long SlotBytes(int width, int height) => (long)width * height * 34;

    /// <summary>Null without a card that has its own memory, or when the photos are too large for it.</summary>
    public static GpuFrames? TryCreate(int width, int height)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10) || Environment.GetEnvironmentVariable("ASTROCOUNTER_NO_GPU") == "1") return null;
        try
        {
            var device = GraphicsDevice.GetDefault();
            long memory = (long)device.DedicatedMemorySize;
            if (!device.IsHardwareAccelerated || memory < 1900L << 20) return null;
            int slots = (int)Math.Min(4, memory / 2 / SlotBytes(width, height));
            return slots < 1 ? null : new GpuFrames(device, width, height, slots);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    public void SetDark(float[]? dark)
    {
        _dark?.Dispose();
        _dark = dark == null ? null : _device.AllocateReadOnlyBuffer(dark);
    }

    /// <summary>Borrows the card for one photo.</summary>
    public Slot Rent(CancellationToken ct)
    {
        _free.Wait(ct);
        try
        {
            return _slots.TryTake(out var slot) ? slot : new Slot(this);
        }
        catch
        {
            _free.Release();
            throw;
        }
    }

    public void Dispose()
    {
        while (_slots.TryTake(out var s)) s.Free();
        _dark?.Dispose();
        _free.Dispose();
    }

    private void Run<T>(int count, in T shader)
        where T : struct, IComputeShader, ComputeSharp.Descriptors.IComputeShaderDescriptor<T>
        => Run(Line, (count + Line - 1) / Line, 1, shader);

    /// <summary>One at a time: the library cannot prepare the same shader on two threads, and the card queues them anyway.</summary>
    private void Run<T>(int x, int y, int z, in T shader)
        where T : struct, IComputeShader, ComputeSharp.Descriptors.IComputeShaderDescriptor<T>
    {
        lock (Gate) _device.For(x, y, z, shader);
    }

    internal sealed class Slot : IDisposable
    {
        private readonly GpuFrames _owner;
        private readonly ReadWriteBuffer<float> _linear, _planes, _moved;
        private readonly ReadWriteBuffer<uint> _codes;
        private readonly ReadOnlyBuffer<uint> _raw;
        private readonly UploadBuffer<uint> _rawUp;
        private readonly ReadBackBuffer<float> _down;
        private readonly int _codeWords;

        internal Slot(GpuFrames owner)
        {
            _owner = owner;
            var d = owner._device;
            int n = owner._pixels;
            _codeWords = ((3 * n) + 1) / 2;
            _raw = d.AllocateReadOnlyBuffer<uint>((n + 1) / 2);
            _rawUp = d.AllocateUploadBuffer<uint>((n + 1) / 2);
            _linear = d.AllocateReadWriteBuffer<float>(n);
            _planes = d.AllocateReadWriteBuffer<float>(3 * n);
            _moved = d.AllocateReadWriteBuffer<float>((3 * n) + 1);
            _codes = d.AllocateReadWriteBuffer<uint>(_codeWords);
            _down = d.AllocateReadBackBuffer<float>(3 * n);
        }

        public void Develop(RawPhoto raw, ushort[] values, RawColour colour)
        {
            int w = raw.SensorWidth, h = raw.SensorHeight;
            values.AsSpan(0, w * h).CopyTo(MemoryMarshal.Cast<uint, ushort>(_rawUp.Span));
            _raw.CopyFrom(_rawUp);
            using var none = _owner._dark == null ? _owner._device.AllocateReadOnlyBuffer<float>(1) : null;
            float White(int p) => colour.White[raw.Pattern[p]] / (raw.WhiteLevel - raw.Black[p]);
            _owner.Run(w, h, 1, new CalibrateShader(
                _raw, none ?? _owner._dark!, _linear, w, none == null ? 1 : 0,
                new float4(raw.Black[0], raw.Black[1], raw.Black[2], raw.Black[3]),
                new float4(White(0), White(1), White(2), White(3))));

            var (ax, ay) = raw.ToSensor();
            var m = colour.Matrix;
            _owner.Run(raw.Width, raw.Height, 1, new DemosaicShader(
                _linear, _planes, w, h, raw.Width, raw.Width * raw.Height,
                new int4(raw.Pattern[0], raw.Pattern[1], raw.Pattern[2], raw.Pattern[3]),
                new int3(ax[0], ax[1], ax[2]), new int3(ay[0], ay[1], ay[2]),
                new float3(m[0], m[1], m[2]), new float3(m[3], m[4], m[5]), new float3(m[6], m[7], m[8])));
        }

        public void Upload(LinearFrame f)
        {
            for (int c = 0; c < 3; c++) _planes.CopyFrom(f.Planes[c], 0, c * _owner._pixels, _owner._pixels);
        }

        public void Download(LinearFrame f)
        {
            _planes.CopyTo(_down);
            for (int c = 0; c < 3; c++) _down.Span.Slice(c * _owner._pixels, _owner._pixels).CopyTo(f.Planes[c]);
        }

        public void ApplySky(SkyShape sky)
        {
            using var shape = _owner._device.AllocateReadOnlyBuffer(sky.ToArray());
            _owner.Run(_owner._width, _owner._height, 3, new SkyShader(_planes, shape, _owner._width, _owner._height, _owner._pixels));
        }

        /// <summary>Lays the photo over the reference and packs it; stays on the card while there is room.</summary>
        public StoredFrame Resample(FrameTransform map, bool same, (float Level, float Sigma)[] from, (float Level, float Sigma)[] to, float gain, FrameStore store)
        {
            var d = _owner._device;
            using var t = d.AllocateReadOnlyBuffer(map.ToArray());
            _owner.Run(_owner._width, _owner._height, 1, new ResampleShader(
                _planes, _moved, t, _owner._width, _owner._height, _owner._pixels, same ? 1 : 0, gain,
                new float3(from[0].Level, from[1].Level, from[2].Level), new float3(to[0].Level, to[1].Level, to[2].Level)));

            long bytes = _codeWords * 4L;
            if (Interlocked.Add(ref _owner._keep, -bytes) >= 0)
            {
                ReadWriteBuffer<uint>? kept = null;
                try
                {
                    kept = d.AllocateReadWriteBuffer<uint>(_codeWords);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Another program took the memory; this photo goes to main memory.
                }

                if (kept != null)
                {
                    Pack(kept);
                    return new StoredFrame(kept, () => Interlocked.Add(ref _owner._keep, bytes));
                }
            }

            Interlocked.Add(ref _owner._keep, bytes);
            Pack(_codes);
            var codes = new ushort[_codeWords * 2];
            _codes.CopyTo(MemoryMarshal.Cast<ushort, uint>(codes.AsSpan()));
            return store.Put(codes);
        }

        private void Pack(ReadWriteBuffer<uint> codes)
            => _owner.Run(_codeWords, new PackShader(_moved, codes, _codeWords, FrameCode.Offset, FrameCode.Scale));

        /// <summary>Gives the card back.</summary>
        public void Dispose()
        {
            _owner._slots.Add(this);
            _owner._free.Release();
        }

        internal void Free()
        {
            foreach (var b in new IDisposable[] { _linear, _planes, _moved, _codes, _raw, _rawUp, _down }) b.Dispose();
        }
    }

    /// <summary>Same result as the processor's version; medians are found by halving, without sorting.</summary>
    public void Combine(
        IReadOnlyList<StoredFrame> frames, float[] weights, LinearFrame result, float kappa, float[] sky, float noiseFloor,
        Action<double>? progress, CancellationToken ct)
    {
        while (_slots.TryTake(out var s)) s.Free();

        int n = frames.Count, pairs = (n + 1) / 2;
        int rows = (int)Math.Clamp(BandBytes / (4L * pairs * _width), 1, _height), size = rows * _width;
        using var stacked = _device.AllocateReadWriteBuffer<uint>(checked(size * pairs));
        using var output = _device.AllocateReadWriteBuffer<float>(size);
        using var down = _device.AllocateReadBackBuffer<float>(size);
        using var share = _device.AllocateReadOnlyBuffer(weights);
        using var empty = _device.AllocateReadWriteBuffer<uint>(1, AllocationMode.Clear);
        bool anyInMemory = frames.Any(f => f.OnCard == null);
        int words = (size / 2) + 1;
        using var up = anyInMemory ? _device.AllocateUploadBuffer<uint>(words) : null;
        using var first = anyInMemory ? _device.AllocateReadWriteBuffer<uint>(words) : null;
        using var second = anyInMemory ? _device.AllocateReadWriteBuffer<uint>(words) : null;

        for (int c = 0; c < 3; c++)
        {
            for (int y0 = 0; y0 < _height; y0 += rows)
            {
                ct.ThrowIfCancellationRequested();
                int count = Math.Min(rows, _height - y0) * _width, offset = (c * _pixels) + (y0 * _width);
                for (int k = 0; k < pairs; k++)
                {
                    var (a, ao) = Source(frames[2 * k], first);
                    var (b, bo) = (2 * k) + 1 < n ? Source(frames[(2 * k) + 1], second) : (empty, -1);
                    Run(count, new InterleaveShader(a, b, stacked, ao, bo, k, pairs, count));
                }

                Run(count, new CombineShader(stacked, share, output, pairs, n, count, kappa, sky[c], noiseFloor, FrameCode.Offset, FrameCode.Scale));
                output.CopyTo(down, 0, 0, count);
                down.Span[..count].CopyTo(result.Planes[c].AsSpan(y0 * _width));
                progress?.Invoke((c + ((double)(y0 + (count / _width)) / _height)) / 3.0);

                (ReadWriteBuffer<uint> Buffer, int Offset) Source(StoredFrame f, ReadWriteBuffer<uint>? target)
                {
                    if (f.OnCard is { } card) return ((ReadWriteBuffer<uint>)card, offset);
                    f.Read(MemoryMarshal.Cast<uint, ushort>(up!.Span)[..count], offset);
                    target!.CopyFrom(up);
                    return (target!, 0);
                }
            }
        }
    }
}

[ThreadGroupSize(DefaultThreadGroupSizes.XY)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct CalibrateShader(
    ReadOnlyBuffer<uint> raw, ReadOnlyBuffer<float> dark, ReadWriteBuffer<float> output,
    int width, int useDark, float4 black, float4 white) : IComputeShader
{
    public void Execute()
    {
        int x = ThreadIds.X, y = ThreadIds.Y, i = (y * width) + x, p = ((y & 1) * 2) + (x & 1);
        float v = (float)((raw[i >> 1] >> (16 * (i & 1))) & 0xFFFF) - 1f;
        v -= useDark != 0 ? dark[i] : black[p];
        output[i] = Hlsl.Min(1f, v * white[p]);
    }
}

[ThreadGroupSize(DefaultThreadGroupSizes.XY)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct DemosaicShader(
    ReadWriteBuffer<float> input, ReadWriteBuffer<float> output, int width, int height, int outWidth, int plane,
    int4 pattern, int3 toX, int3 toY, float3 red, float3 green, float3 blue) : IComputeShader
{
    private static int Mirror(int i, int n) => i < 0 ? -i : (i >= n ? (2 * (n - 1)) - i : i);

    private float At(int x, int y) => input[(Mirror(y, height) * width) + Mirror(x, width)];

    public void Execute()
    {
        int u = ThreadIds.X, v = ThreadIds.Y;
        int x = toX.X + (toX.Y * u) + (toX.Z * v), y = toY.X + (toY.Y * u) + (toY.Z * v);
        float c = At(x, y);
        float left = At(x - 1, y) + At(x + 1, y), up = At(x, y - 1) + At(x, y + 1);
        float left2 = At(x - 2, y) + At(x + 2, y), up2 = At(x, y - 2) + At(x, y + 2);
        float corners = At(x - 1, y - 1) + At(x + 1, y - 1) + At(x - 1, y + 1) + At(x + 1, y + 1);
        int own = pattern[((y & 1) * 2) + (x & 1)];
        float3 rgb;
        if (own == 1)
        {
            float across = ((5f * c) + (4f * left) - corners - left2 + (0.5f * up2)) / 8f;
            float along = ((5f * c) + (4f * up) - corners - up2 + (0.5f * left2)) / 8f;
            rgb = pattern[((y & 1) * 2) + ((x + 1) & 1)] == 0 ? new float3(across, c, along) : new float3(along, c, across);
        }
        else
        {
            float g = ((4f * c) + (2f * (left + up)) - left2 - up2) / 8f;
            float other = ((6f * c) + (2f * corners) - (1.5f * (left2 + up2))) / 8f;
            rgb = own == 0 ? new float3(c, g, other) : new float3(other, g, c);
        }

        int i = (v * outWidth) + u;
        output[i] = Hlsl.Dot(red, rgb);
        output[i + plane] = Hlsl.Dot(green, rgb);
        output[i + (2 * plane)] = Hlsl.Dot(blue, rgb);
    }
}

[ThreadGroupSize(DefaultThreadGroupSizes.XYZ)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct SkyShader(ReadWriteBuffer<float> planes, ReadOnlyBuffer<float> s, int width, int height, int plane) : IComputeShader
{
    public void Execute()
    {
        float half = Hlsl.Sqrt(((float)width * width) + ((float)height * height)) / 2f;
        float u = (ThreadIds.X + 0.5f - (width / 2f)) / half, v = (ThreadIds.Y + 0.5f - (height / 2f)) / half;
        int i = (ThreadIds.Z * plane) + (ThreadIds.Y * width) + ThreadIds.X, o = ThreadIds.Z * SkyShape.Stride;
        float r = (u * u) + (v * v), u2 = u * u, v2 = v * v;
        float fall = Hlsl.Clamp(Hlsl.Exp(r * (s[o] + (r * (s[o + 1] + (r * s[o + 2]))))), SkyShape.MinShade, SkyShape.MaxShade);
        float glow = s[o + 3] + (s[o + 4] * u) + (s[o + 5] * v) + (s[o + 6] * u2) + (s[o + 7] * u * v) + (s[o + 8] * v2)
            + (s[o + 9] * u2 * u) + (s[o + 10] * u2 * v) + (s[o + 11] * u * v2) + (s[o + 12] * v2 * v)
            + (s[o + 13] * u2 * u2) + (s[o + 14] * u2 * u * v) + (s[o + 15] * u2 * v2) + (s[o + 16] * u * v2 * v) + (s[o + 17] * v2 * v2);
        planes[i] = (planes[i] / fall) - glow;
    }
}

[ThreadGroupSize(DefaultThreadGroupSizes.XY)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct ResampleShader(
    ReadWriteBuffer<float> source, ReadWriteBuffer<float> target, ReadOnlyBuffer<float> t, int width, int height, int plane,
    int same, float gain, float3 from, float3 to) : IComputeShader
{
    private static float4 Cubic(float f)
    {
        float f2 = f * f, f3 = f2 * f;
        return 0.5f * new float4(-f3 + (2f * f2) - f, (3f * f3) - (5f * f2) + 2f, (-3f * f3) + (4f * f2) + f, f3 - f2);
    }

    public void Execute()
    {
        int i = (ThreadIds.Y * width) + ThreadIds.X;
        if (same != 0)
        {
            for (int c = 0; c < 3; c++) target[i + (c * plane)] = source[i + (c * plane)];
            return;
        }

        // Displacements instead of positions: single precision then holds them to a thousandth of a pixel.
        float x = ThreadIds.X, y = ThreadIds.Y;
        float bend = (t[6] * x) + (t[7] * y), w = bend + 1f;
        float dx = ((t[0] * x) + (t[1] * y) + t[2] - (x * bend)) / w;
        float dy = ((t[3] * x) + (t[4] * y) + t[5] - (y * bend)) / w;
        float u = (x - t[8]) * t[10], v = (y - t[9]) * t[10];
        dx += t[11] + (t[12] * u) + (t[13] * v) + (t[14] * u * u) + (t[15] * u * v) + (t[16] * v * v)
            + (t[17] * u * u * u) + (t[18] * u * u * v) + (t[19] * u * v * v) + (t[20] * v * v * v);
        dy += t[21] + (t[22] * u) + (t[23] * v) + (t[24] * u * u) + (t[25] * u * v) + (t[26] * v * v)
            + (t[27] * u * u * u) + (t[28] * u * u * v) + (t[29] * u * v * v) + (t[30] * v * v * v);
        int ix = ThreadIds.X + (int)Hlsl.Floor(dx), iy = ThreadIds.Y + (int)Hlsl.Floor(dy);
        if (ix < 1 || iy < 1 || ix >= width - 2 || iy >= height - 2)
        {
            for (int c = 0; c < 3; c++) target[i + (c * plane)] = -1000f;
            return;
        }

        float4 wx = Cubic(dx - Hlsl.Floor(dx)), wy = Cubic(dy - Hlsl.Floor(dy));
        for (int c = 0; c < 3; c++)
        {
            float sum = 0f;
            for (int r = 0; r < 4; r++)
            {
                int o = (c * plane) + ((iy - 1 + r) * width) + ix - 1;
                sum += wy[r] * Hlsl.Dot(wx, new float4(source[o], source[o + 1], source[o + 2], source[o + 3]));
            }

            target[i + (c * plane)] = ((sum - from[c]) * gain) + to[c];
        }
    }
}

[ThreadGroupSize(DefaultThreadGroupSizes.XY)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct PackShader(ReadWriteBuffer<float> input, ReadWriteBuffer<uint> output, int count, float offset, float scale) : IComputeShader
{
    private uint Encode(float v) => v < -999f ? 0u : 1u + (uint)Hlsl.Clamp(((v + offset) * scale) + 0.5f, 0f, 65534f);

    public void Execute()
    {
        int i = (ThreadIds.Y * DispatchSize.X) + ThreadIds.X;
        if (i < count) output[i] = Encode(input[2 * i]) | (Encode(input[(2 * i) + 1]) << 16);
    }
}

/// <summary>Brings the values of one pixel in all photos next to each other.</summary>
[ThreadGroupSize(DefaultThreadGroupSizes.XY)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct InterleaveShader(
    ReadWriteBuffer<uint> a, ReadWriteBuffer<uint> b, ReadWriteBuffer<uint> output, int offsetA, int offsetB, int k, int pairs, int count) : IComputeShader
{
    public void Execute()
    {
        int i = (ThreadIds.Y * DispatchSize.X) + ThreadIds.X;
        if (i >= count) return;
        int ia = i + offsetA, ib = i + offsetB;
        uint low = (a[ia >> 1] >> (16 * (ia & 1))) & 0xFFFF;
        uint high = 0;
        if (offsetB >= 0) high = (b[ib >> 1] >> (16 * (ib & 1))) & 0xFFFF;
        output[(i * pairs) + k] = low | (high << 16);
    }
}

[ThreadGroupSize(DefaultThreadGroupSizes.XY)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct CombineShader(
    ReadWriteBuffer<uint> data, ReadOnlyBuffer<float> weights, ReadWriteBuffer<float> output, int pairs, int frames, int count,
    float kappa, float sky, float noiseFloor, float offset, float scale) : IComputeShader
{
    private int Code(int start, int f) => (int)((data[start + (f >> 1)] >> (16 * (f & 1))) & 0xFFFF);

    /// <summary>Sum of the two middle values or, given a centre, of twice their distances from it.</summary>
    private int MiddleTwo(int start, int n, int centre2, int high)
    {
        int lo = 0, hi = high, below = 0, next = 1 << 29;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1, c = 0;
            for (int f = 0; f < frames; f++)
            {
                int v = Code(start, f);
                if (v == 0) continue;
                if (centre2 > 0) v = Hlsl.Abs((2 * v) - centre2);
                if (v <= mid) c++;
            }

            if (c > (n - 1) / 2)
            {
                hi = mid;
            }
            else
            {
                lo = mid + 1;
            }
        }

        for (int f = 0; f < frames; f++)
        {
            int v = Code(start, f);
            if (v == 0) continue;
            if (centre2 > 0) v = Hlsl.Abs((2 * v) - centre2);
            if (v <= lo)
            {
                below++;
            }
            else
            {
                next = Hlsl.Min(next, v);
            }
        }

        return lo + (below > n / 2 ? lo : next);
    }

    public void Execute()
    {
        int i = (ThreadIds.Y * DispatchSize.X) + ThreadIds.X;
        if (i >= count) return;
        int start = i * pairs, n = 0, low = 65536;
        for (int f = 0; f < frames; f++)
        {
            int v = Code(start, f);
            if (v == 0) continue;
            n++;
            low = Hlsl.Min(low, v);
        }

        if (n == 0)
        {
            output[i] = sky;
            return;
        }

        int middle = MiddleTwo(start, n, 0, 65535);
        float median = (((middle * 0.5f) - 1f) / scale) - offset, limit = 1e9f;
        if (n == 2)
        {
            float darker = ((low - 1f) / scale) - offset;
            if ((middle - (2 * low)) / scale > (2f * kappa * noiseFloor) + (0.3f * Hlsl.Max(0f, darker - sky)))
            {
                output[i] = darker;
                return;
            }
        }
        else if (n > 2)
        {
            float spread = 1.4826f * MiddleTwo(start, n, middle, 131071) / (4f * scale);
            limit = kappa * Hlsl.Max(spread, (0.8f * noiseFloor) + (0.06f * Hlsl.Max(0f, median - sky)));
        }

        float sum = 0f, total = 0f;
        for (int f = 0; f < frames; f++)
        {
            int v = Code(start, f);
            if (v == 0) continue;
            float d = ((2 * v) - middle) / (2f * scale);
            if (Hlsl.Abs(d) > limit) continue;
            sum += d * weights[f];
            total += weights[f];
        }

        output[i] = total > 0f ? median + (sum / total) : median;
    }
}
