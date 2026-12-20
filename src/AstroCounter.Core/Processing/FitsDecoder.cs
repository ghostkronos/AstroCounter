namespace AstroCounter.Core.Processing;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SkiaSharp;

/// <summary>
/// Minimal reader for uncompressed FITS images (mono or 3-plane RGB, BITPIX 8/16/32/-32/-64).
/// Pixel data is linearly stretched to 8 bits for display and detection.
/// </summary>
public static class FitsDecoder
{
    private const int BlockSize = 2880;
    private const int CardSize = 80;

    /// <summary>Pixels as stored (bottom row first unless <see cref="TopDown"/>), one plane per channel.</summary>
    internal sealed record RawImage(float[] Values, int Width, int Height, int Channels, int BitPix, bool TopDown);

    internal static RawImage ReadRaw(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var header = ReadHeader(stream);
        if (!header.ContainsKey("SIMPLE"))
        {
            throw new InvalidDataException($"Geçerli bir FITS dosyası değil: {filePath}");
        }

        // Some writers keep the primary HDU empty and put the picture in the first IMAGE extension.
        if (GetInt(header, "NAXIS", 0) == 0)
        {
            header = ReadHeader(stream);
        }

        int bitpix = GetInt(header, "BITPIX", 0);
        int naxis = GetInt(header, "NAXIS", 0);
        int width = GetInt(header, "NAXIS1", 0);
        int height = GetInt(header, "NAXIS2", 0);
        int planes = naxis >= 3 ? GetInt(header, "NAXIS3", 1) : 1;
        if (naxis < 2 || width <= 0 || height <= 0 || bitpix is not (8 or 16 or 32 or -32 or -64))
        {
            throw new InvalidDataException($"Desteklenmeyen FITS görüntüsü (sıkıştırılmış veya 2 boyutlu değil): {filePath}");
        }

        int channels = planes >= 3 ? 3 : 1;
        long planePixels = (long)width * height;
        if (planePixels * channels > int.MaxValue / 2)
        {
            throw new InvalidDataException($"FITS görüntüsü çok büyük: {filePath}");
        }

        double zero = GetDouble(header, "BZERO", 0.0);
        double scale = GetDouble(header, "BSCALE", 1.0);
        int bytesPerSample = Math.Abs(bitpix) / 8;

        var values = new float[planePixels * channels];
        var row = new byte[width * bytesPerSample];
        for (int c = 0; c < channels; c++)
        {
            for (int y = 0; y < height; y++)
            {
                stream.ReadExactly(row);
                long offset = (c * planePixels) + ((long)y * width);
                for (int x = 0; x < width; x++)
                {
                    var sample = row.AsSpan(x * bytesPerSample, bytesPerSample);
                    double raw = bitpix switch
                    {
                        8 => sample[0],
                        16 => BinaryPrimitives.ReadInt16BigEndian(sample),
                        32 => BinaryPrimitives.ReadInt32BigEndian(sample),
                        -32 => BinaryPrimitives.ReadSingleBigEndian(sample),
                        _ => BinaryPrimitives.ReadDoubleBigEndian(sample),
                    };
                    values[offset + x] = (float)((raw * scale) + zero);
                }
            }
        }

        // FITS stores the bottom row first unless the capture software says otherwise.
        bool isTopDown = header.TryGetValue("ROWORDER", out var order) &&
                         order.Equals("TOP-DOWN", StringComparison.OrdinalIgnoreCase);
        return new RawImage(values, width, height, channels, bitpix, isTopDown);
    }

    public static SKBitmap Decode(string filePath)
    {
        var (values, width, height, channels, bitpix, topDown) = ReadRaw(filePath);
        long planePixels = (long)width * height;

        var (black, white) = ComputeStretch(values, bitpix);
        float gain = 255f / (white - black);

        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        unsafe
        {
            byte* basePtr = (byte*)bitmap.GetPixels();
            for (int y = 0; y < height; y++)
            {
                byte* dst = basePtr + (y * bitmap.RowBytes);
                long srcRow = (long)(topDown ? y : height - 1 - y) * width;
                for (int x = 0; x < width; x++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        float v = values[((channels == 3 ? c : 0) * planePixels) + srcRow + x];
                        dst[(x * 4) + c] = float.IsFinite(v) ? (byte)Math.Clamp(MathF.Round((v - black) * gain), 0f, 255f) : (byte)0;
                    }

                    dst[(x * 4) + 3] = 255;
                }
            }
        }

        return bitmap;
    }

    /// <summary>
    /// 8-bit data is shown as stored. Deeper linear data uses common limits for all channels, taken from
    /// the 0.05 and 99.95 percentiles so single hot pixels do not crush the faint signal.
    /// </summary>
    private static (float Black, float White) ComputeStretch(float[] values, int bitpix)
    {
        if (bitpix == 8) return (0f, 255f);

        int step = Math.Max(1, values.Length / 500_000);
        var sample = new List<float>((values.Length / step) + 1);
        for (int i = 0; i < values.Length; i += step)
        {
            if (float.IsFinite(values[i])) sample.Add(values[i]);
        }

        if (sample.Count == 0) return (0f, 1f);

        sample.Sort();
        float black = sample[(int)((sample.Count - 1) * 0.0005)];
        float white = sample[(int)((sample.Count - 1) * 0.9995)];
        if (white <= black) white = sample[^1];
        if (white <= black) white = black + 1f;
        return (black, white);
    }

    private static Dictionary<string, string> ReadHeader(Stream stream)
    {
        var cards = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var block = new byte[BlockSize];
        while (true)
        {
            stream.ReadExactly(block);
            for (int i = 0; i < BlockSize; i += CardSize)
            {
                string card = Encoding.ASCII.GetString(block, i, CardSize);
                string key = card[..8].TrimEnd();
                if (key == "END") return cards;
                if (card[8] != '=') continue;

                string value = card[10..].Trim();
                if (value.StartsWith('\''))
                {
                    int end = value.IndexOf('\'', 1);
                    value = (end > 0 ? value[1..end] : value[1..]).Trim();
                }
                else
                {
                    int slash = value.IndexOf('/');
                    if (slash >= 0) value = value[..slash].Trim();
                }

                cards[key] = value;
            }
        }
    }

    private static int GetInt(Dictionary<string, string> header, string key, int fallback)
        => (int)GetDouble(header, key, fallback);

    private static double GetDouble(Dictionary<string, string> header, string key, double fallback)
        => header.TryGetValue(key, out var text) &&
           double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : fallback;
}
