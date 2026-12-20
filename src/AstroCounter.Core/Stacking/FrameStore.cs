namespace AstroCounter.Core.Stacking;

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>How a light value is packed into 16 bits. 0 means "no data here".</summary>
internal static class FrameCode
{
    public const float Offset = 0.1f;
    public const float Scale = 65534f / 1.3f;

    public static ushort Encode(float v)
        => float.IsNaN(v) ? (ushort)0 : (ushort)(1 + (int)Math.Clamp(((v + Offset) * Scale) + 0.5f, 0f, 65534f));
}

/// <summary>Packed values of a photo between two steps: on the graphics card, in memory or on disk.</summary>
internal sealed class StoredFrame : IDisposable
{
    private readonly string? _file;
    private Action? _released;
    private ushort[]? _memory;

    public StoredFrame(IDisposable onCard, Action released) => (OnCard, _released) = (onCard, released);
    public StoredFrame(ushort[] memory, Action released) => (_memory, _released) = (memory, released);
    public StoredFrame(string file) => _file = file;

    public IDisposable? OnCard { get; private set; }
    public ushort[]? InMemory => _memory;

    public void Read(Span<ushort> target, long offset)
    {
        if (_memory != null)
        {
            _memory.AsSpan((int)offset, target.Length).CopyTo(target);
            return;
        }

        using var handle = File.OpenHandle(_file!);
        var bytes = MemoryMarshal.AsBytes(target);
        for (long at = offset * 2; bytes.Length > 0;)
        {
            int read = RandomAccess.Read(handle, bytes, at);
            if (read == 0) throw new EndOfStreamException();
            bytes = bytes[read..];
            at += read;
        }
    }

    /// <summary>The values themselves when they are in memory, otherwise a copy from disk.</summary>
    public ushort[] ReadAll(int length)
    {
        if (_memory != null) return _memory;
        var all = new ushort[length];
        Read(all, 0);
        return all;
    }

    public void Dispose()
    {
        OnCard?.Dispose();
        OnCard = null;
        _memory = null;
        Interlocked.Exchange(ref _released, null)?.Invoke();
        if (_file != null) File.Delete(_file);
    }
}

/// <summary>Keeps packed photos in memory while there is plenty of it, and in temporary files after that.</summary>
internal sealed class FrameStore(string folder, long memoryBudget, Action<long> needDisk)
{
    private long _left = memoryBudget;
    private int _files;

    public StoredFrame Put(ushort[] values)
    {
        long bytes = values.Length * 2L;
        if (Interlocked.Add(ref _left, -bytes) >= 0) return new StoredFrame(values, () => Interlocked.Add(ref _left, bytes));
        Interlocked.Add(ref _left, bytes);
        needDisk(bytes);
        string path = Path.Combine(folder, $"f{Interlocked.Increment(ref _files)}.bin");
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            stream.Write(MemoryMarshal.AsBytes<ushort>(values));
        }

        return new StoredFrame(path);
    }
}
