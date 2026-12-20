namespace AstroCounter.Core.Stacking;

using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using AstroCounter.Core.Processing;
using BitMiracle.LibTiff.Classic;
using ImageMagick;

/// <summary>
/// A photo as light intensity: red, green and blue planes of floats where 1.0 is the sensor's full scale.
/// Averaging and dark subtraction are only correct on such linear values, not on display-encoded ones.
/// </summary>
internal sealed class LinearFrame
{
    public int Width { get; }
    public int Height { get; }
    public float[][] Planes { get; }

    public LinearFrame(int width, int height, float[][]? planes = null)
    {
        Width = width;
        Height = height;
        Planes = planes ?? [new float[width * height], new float[width * height], new float[width * height]];
    }

    private static readonly float[] ToLinear = BuildToLinear();

    private static float[] BuildToLinear()
    {
        var table = new float[65536];
        for (int i = 0; i < table.Length; i++)
        {
            double v = i / 65535.0;
            table[i] = (float)(v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4));
        }

        return table;
    }

    public static LinearFrame Load(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".fits" or ".fit" or ".fts" ? LoadFits(path) : LoadPicture(path, ext == ".dng");
    }

    private static LinearFrame LoadPicture(string path, bool isDng)
    {
        var settings = new MagickReadSettings();
        if (isDng)
        {
            settings.Format = MagickFormat.Dng;
            settings.SetDefine(MagickFormat.Dng, "use-camera-wb", "true");
            settings.SetDefine(MagickFormat.Dng, "no-auto-bright", "true");
        }

        try
        {
            using var image = new MagickImage(new FileInfo(path), settings);
            image.AutoOrient();
            int w = (int)image.Width, h = (int)image.Height;
            using var pixels = image.GetPixelsUnsafe();
            ushort[] rgb = pixels.ToShortArray(PixelMapping.RGB)
                ?? throw new InvalidDataException($"Piksel okunamadı / Could not read pixels: {Path.GetFileName(path)}");

            var frame = new LinearFrame(w, h);
            var (r, g, b) = (frame.Planes[0], frame.Planes[1], frame.Planes[2]);
            Parallel.For(0, h, y =>
            {
                for (int i = y * w, end = i + w; i < end; i++)
                {
                    r[i] = ToLinear[rgb[i * 3]];
                    g[i] = ToLinear[rgb[(i * 3) + 1]];
                    b[i] = ToLinear[rgb[(i * 3) + 2]];
                }
            });
            return frame;
        }
        catch (MagickException ex)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)}: {ex.Message}", ex);
        }
    }

    private static LinearFrame LoadFits(string path)
    {
        var raw = FitsDecoder.ReadRaw(path);
        int w = raw.Width, h = raw.Height, plane = w * h;
        float scale = raw.BitPix switch { 8 => 1f / 255f, 16 => 1f / 65535f, 32 => 1f / 4294967295f, _ => 1f };
        if (raw.BitPix < 0)
        {
            float max = 0f;
            foreach (float v in raw.Values)
            {
                if (float.IsFinite(v) && v > max) max = v;
            }

            if (max > 1.5f) scale = max <= 65535f ? 1f / 65535f : 1f / max;
        }

        var frame = new LinearFrame(w, h);
        for (int c = 0; c < 3; c++)
        {
            int source = raw.Channels == 3 ? c * plane : 0;
            for (int y = 0; y < h; y++)
            {
                int from = source + ((raw.TopDown ? y : h - 1 - y) * w);
                for (int x = 0; x < w; x++)
                {
                    float v = raw.Values[from + x] * scale;
                    frame.Planes[c][(y * w) + x] = float.IsFinite(v) ? v : 0f;
                }
            }
        }

        return frame;
    }

    /// <summary>Writes the untouched linear values as a 32-bit float TIFF, for further work in other programs.</summary>
    public void SaveLinearTiff(string path)
    {
        using var tif = Tiff.Open(path, "w") ?? throw new IOException($"Yazılamadı / Could not write: {path}");
        tif.SetField(TiffTag.IMAGEWIDTH, Width);
        tif.SetField(TiffTag.IMAGELENGTH, Height);
        tif.SetField(TiffTag.SAMPLESPERPIXEL, 3);
        tif.SetField(TiffTag.BITSPERSAMPLE, 32);
        tif.SetField(TiffTag.SAMPLEFORMAT, SampleFormat.IEEEFP);
        tif.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
        tif.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
        tif.SetField(TiffTag.ROWSPERSTRIP, 16);
        var line = new float[Width * 3];
        var bytes = new byte[line.Length * 4];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                for (int c = 0; c < 3; c++) line[(x * 3) + c] = Planes[c][(y * Width) + x];
            }

            Buffer.BlockCopy(line, 0, bytes, 0, bytes.Length);
            if (!tif.WriteScanline(bytes, y)) throw new IOException($"Yazılamadı / Could not write: {path}");
        }
    }

    /// <summary>Writes the planes, already display-encoded to 0..1, as a 16-bit PNG.</summary>
    public void SavePng(string path)
    {
        var rows = new byte[Height * ((Width * 6) + 1)];
        Parallel.For(0, Height, y =>
        {
            int o = y * ((Width * 6) + 1);
            var line = new ushort[Width * 3];
            for (int x = 0, i = y * Width; x < Width; x++, i++)
            {
                for (int c = 0; c < 3; c++) line[(x * 3) + c] = (ushort)MathF.Round(Math.Clamp(Planes[c][i], 0f, 1f) * 65535f);
            }

            // Filter 1: differences from the pixel to the left, byte by byte.
            rows[o] = 1;
            var bytes = rows.AsSpan(o + 1, Width * 6);
            for (int k = 0; k < line.Length; k++)
            {
                int left = k < 3 ? 0 : line[k - 3];
                bytes[2 * k] = (byte)((line[k] >> 8) - (left >> 8));
                bytes[(2 * k) + 1] = (byte)(line[k] - left);
            }
        });

        // Packed in pieces on all cores; a flushed deflate piece can simply be followed by the next.
        const int piece = 1 << 20;
        int n = (rows.Length + piece - 1) / piece;
        var packed = new byte[n][];
        Parallel.For(0, n, i =>
        {
            using var stream = new MemoryStream();
            using var deflate = new DeflateStream(stream, CompressionLevel.Fastest, leaveOpen: true);
            deflate.Write(rows, i * piece, Math.Min(piece, rows.Length - (i * piece)));
            deflate.Flush();

            // Taken before the stream is closed, which would add an end mark.
            packed[i] = stream.ToArray();
        });

        using var file = File.Create(path);
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, Width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), Height);
        (head[8], head[9]) = (16, 2);
        Chunk(file, "IHDR"u8, head);
        Chunk(file, "IDAT"u8, [0x78, 0x01]);
        foreach (var p in packed) Chunk(file, "IDAT"u8, p);
        var end = new byte[] { 0x03, 0x00, 0, 0, 0, 0 };
        BinaryPrimitives.WriteUInt32BigEndian(end.AsSpan(2), Adler32(rows));
        Chunk(file, "IDAT"u8, end);
        Chunk(file, "IEND"u8, []);
    }

    private static void Chunk(Stream file, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        file.Write(type);
        file.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, type), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(number, crc);
        file.Write(number);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 255] ^ (crc >> 8);
        return crc;
    }

    private static uint Adler32(byte[] data)
    {
        uint a = 1, b = 0;
        for (int i = 0; i < data.Length;)
        {
            for (int end = Math.Min(data.Length, i + 5552); i < end; i++)
            {
                a += data[i];
                b += a;
            }

            a %= 65521;
            b %= 65521;
        }

        return (b << 16) | a;
    }
}
