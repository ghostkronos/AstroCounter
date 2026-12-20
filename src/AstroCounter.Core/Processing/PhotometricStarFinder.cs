namespace AstroCounter.Core.Processing;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AstroCounter.Core.Models;
using SkiaSharp;

/// <summary>
/// Stars of one picture. <see cref="NoisePeakSnrs"/> holds the strength of the peaks noise alone produced
/// (ascending); it is only meaningful when <see cref="NoiseIsReliable"/>.
/// </summary>
public sealed record StarDetection(List<AstrophotographyObject> Stars, float[] NoisePeakSnrs, bool NoiseIsReliable);

/// <summary>
/// High-precision Astronomical Photometry and Star Extractor (DAOStarFinder / SEP standard).
/// Performs 2D background modeling, local sigma-clipping, and point-spread-function peak detection.
/// Detection runs on a lightly smoothed (3x3 matched filter) luminance image, which suppresses
/// single-pixel sensor / JPEG noise that would otherwise be reported as thousands of false stars.
/// </summary>
public static class PhotometricStarFinder
{
    /// <summary>
    /// Fast star extraction optimized for plate solving and astrometric pattern matching.
    /// Downsamples massive multi-megapixel images to maxDimension (default 2048px) so star centroids
    /// are extracted in < 200ms without freezing the CPU or blowing up LOH memory.
    /// Star coordinates are automatically scaled back to exact full sensor resolution.
    /// </summary>
    public static List<AstrophotographyObject> DetectStarsFast(
        SKBitmap bitmap,
        TilingConfig? config = null,
        int maxDimension = 2048,
        CancellationToken cancellationToken = default)
    {
        config ??= new TilingConfig(DefaultConfidenceThreshold: 0.20f, MinConfidence: 0.05f);

        if (bitmap.Width <= maxDimension && bitmap.Height <= maxDimension)
        {
            return DetectStars(bitmap, config, cancellationToken: cancellationToken);
        }

        float scale = (float)maxDimension / Math.Max(bitmap.Width, bitmap.Height);
        int newW = Math.Max(64, (int)Math.Round(bitmap.Width * scale));
        int newH = Math.Max(64, (int)Math.Round(bitmap.Height * scale));

        using var scaledBmp = bitmap.Resize(new SKImageInfo(newW, newH, bitmap.ColorType, bitmap.AlphaType), AveragingSampling);
        if (scaledBmp == null)
        {
            return DetectStars(bitmap, config, cancellationToken: cancellationToken);
        }

        var scaledStars = DetectStars(scaledBmp, config, cancellationToken: cancellationToken);
        float invScale = 1.0f / scale;
        var rescaledList = new List<AstrophotographyObject>(scaledStars.Count);

        for (int i = 0; i < scaledStars.Count; i++)
        {
            var s = scaledStars[i];
            rescaledList.Add(s with
            {
                Box = RescaleBox(s.Box, invScale)
            });
        }

        return rescaledList;
    }


    private const int GridSize = 64;

    /// <summary>
    /// Maps a box found in a downscaled copy back to full size. Pixel centres scale as (c + 0.5) / s - 0.5;
    /// plain c / s shifts every star up and left by about half a source pixel.
    /// </summary>
    private static BoundingBox RescaleBox(BoundingBox box, float invScale)
    {
        float cx = ((box.X + (box.Width / 2f) + 0.5f) * invScale) - 0.5f;
        float cy = ((box.Y + (box.Height / 2f) + 0.5f) * invScale) - 0.5f;
        float w = box.Width * invScale;
        float h = box.Height * invScale;
        return new BoundingBox(cx - (w / 2f), cy - (h / 2f), w, h);
    }

    /// <summary>Detects stars without estimating how many of them are noise.</summary>
    public static List<AstrophotographyObject> DetectStars(
        SKBitmap bitmap,
        TilingConfig config,
        IProgress<float>? progress = null,
        CancellationToken cancellationToken = default,
        bool isCompressedFormat = false)
        => Detect(bitmap, config, progress, cancellationToken, isCompressedFormat, measureNoise: false).Stars;

    /// <summary>
    /// Detects stars and, with <paramref name="measureNoise"/>, repeats the same search on the negative of the
    /// picture. Stars are only ever brighter than the sky, so whatever the negative yields is noise, and noise
    /// produces about as many bright peaks as dark ones. That makes the false detections countable.
    /// </summary>
    public static StarDetection Detect(
        SKBitmap bitmap,
        TilingConfig config,
        IProgress<float>? progress = null,
        CancellationToken cancellationToken = default,
        bool isCompressedFormat = false,
        bool measureNoise = true)
    {
        // Phone and camera frames beyond 4096 px are binned: less memory, and less noise per pixel.
        if (bitmap.Width > 4096 || bitmap.Height > 4096)
        {
            float scale = 4096f / Math.Max(bitmap.Width, bitmap.Height);
            int newW = (int)Math.Round(bitmap.Width * scale);
            int newH = (int)Math.Round(bitmap.Height * scale);
            using var scaledBmp = bitmap.Resize(new SKImageInfo(newW, newH, bitmap.ColorType, bitmap.AlphaType), AveragingSampling);
            if (scaledBmp != null)
            {
                var scaled = Detect(scaledBmp, config, progress, cancellationToken, isCompressedFormat, measureNoise);
                float invScale = 1.0f / scale;
                return scaled with { Stars = scaled.Stars.ConvertAll(s => s with { Box = RescaleBox(s.Box, invScale) }) };
            }
        }

        return DetectOnLuminance(
            ExtractLuminance(bitmap), bitmap.Width, bitmap.Height,
            config?.MinConfidence ?? 0.02f, progress, cancellationToken, isCompressedFormat, measureNoise);
    }

    /// <summary>Same search on a luminance plane scaled to 0..255 (it may hold fractions, as stacked frames do).</summary>
    internal static StarDetection DetectOnLuminance(
        float[] raw,
        int width,
        int height,
        float minConfidence,
        IProgress<float>? progress = null,
        CancellationToken cancellationToken = default,
        bool isCompressedFormat = false,
        bool measureNoise = false)
    {
        float[] fine = Smooth3x3(raw, width, height);
        float[] soft = Smooth3x3(fine, width, height);
        progress?.Report(0.15f);

        // The noise is measured on the very planes that are searched. Deriving it from the raw pixels assumes
        // neighbouring pixels are independent, which no demosaiced, denoised or JPEG picture satisfies.
        var fineSky = new SkyModel(fine, width, height, isCompressedFormat ? 0.60f : 0.30f);
        var softSky = new SkyModel(soft, width, height, isCompressedFormat ? 0.45f : 0.22f);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(0.35f);

        float minSnr = Math.Max(MinScanSnr, ConfidenceClassifier.EstimateEquivalentSnrSigma(minConfidence));
        var stars = FindPeaks(raw, fine, soft, fineSky, softSky, width, height, minSnr, isCompressedFormat, cancellationToken);
        progress?.Report(measureNoise ? 0.70f : 1.0f);

        float[] noise = Array.Empty<float>();
        bool reliable = false;
        if (measureNoise)
        {
            float blackShare = raw.Count(v => v < 0.5f) / (float)raw.Length;
            Negate(raw);
            Negate(fine);
            Negate(soft);
            fineSky.Negate();
            softSky.Negate();
            noise = FindPeaks(raw, fine, soft, fineSky, softSky, width, height, minSnr, isCompressedFormat, cancellationToken)
                .ConvertAll(s => s.Snr).ToArray();
            Array.Sort(noise);

            // A sky crushed to black has no room for dark peaks, so its negative says nothing about the noise.
            reliable = blackShare < 0.002f;
            progress?.Report(1.0f);
        }

        return new StarDetection(stars, noise, reliable);
    }

    /// <summary>Peaks below this are not even candidates; they outnumber the stars by far.</summary>
    private const float MinScanSnr = 2.5f;

    private static readonly SKSamplingOptions AveragingSampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    private static void Negate(float[] values)
    {
        for (int i = 0; i < values.Length; i++) values[i] = -values[i];
    }

    /// <summary>Background level and noise on a coarse mesh, interpolated between the mesh centres.</summary>
    private sealed class SkyModel
    {
        private readonly int _cols;
        private readonly int _rows;
        private readonly float[] _level;
        private readonly float[] _sigma;

        public float MedianLevel { get; private set; }
        public float MedianSigma { get; }

        public SkyModel(float[] plane, int width, int height, float sigmaFloor)
        {
            _cols = (width + GridSize - 1) / GridSize;
            _rows = (height + GridSize - 1) / GridSize;
            _level = new float[_cols * _rows];
            _sigma = new float[_cols * _rows];

            Parallel.For(0, _rows,
                () => ArrayPool<float>.Shared.Rent(GridSize * GridSize),
                (gy, _, sample) =>
                {
                    int y1 = Math.Min(height, (gy + 1) * GridSize);
                    for (int gx = 0; gx < _cols; gx++)
                    {
                        int x0 = gx * GridSize;
                        int n = Math.Min(width, x0 + GridSize) - x0;
                        int count = 0;
                        for (int y = gy * GridSize; y < y1; y++)
                        {
                            Array.Copy(plane, (y * width) + x0, sample, count, n);
                            count += n;
                        }

                        (_level[(gy * _cols) + gx], _sigma[(gy * _cols) + gx]) = ComputeSkyStats(sample, count);
                    }

                    return sample;
                },
                sample => ArrayPool<float>.Shared.Return(sample));

            MedianLevel = Median(_level);
            MedianSigma = Math.Max(sigmaFloor, Median(_sigma));

            // Nebulosity and dense clusters inflate the local figure; do not let them hide the stars inside.
            float ceiling = Math.Max(sigmaFloor, MedianSigma * 2.5f);
            for (int i = 0; i < _sigma.Length; i++) _sigma[i] = Math.Clamp(_sigma[i], sigmaFloor, ceiling);
        }

        public void Negate()
        {
            PhotometricStarFinder.Negate(_level);
            MedianLevel = -MedianLevel;
        }

        /// <summary>Within a stretch of this many pixels the same mesh points are used, and so the next ones at most.</summary>
        public const int HalfCell = GridSize / 2;

        /// <summary>A brightness no source between x and the following two half cells can stay below.</summary>
        public float Least(int x, int y, float minSnr, float minNet)
        {
            int gx = Math.Clamp((int)MathF.Floor(((x + 0.5f) / GridSize) - 0.5f), 0, _cols - 1);
            int gy = Math.Clamp((int)MathF.Floor(((y + 0.5f) / GridSize) - 0.5f), 0, _rows - 1);
            float bySnr = float.MaxValue, byNet = float.MaxValue;
            for (int r = gy; r <= Math.Min(gy + 1, _rows - 1); r++)
            {
                for (int c = gx; c <= Math.Min(gx + 2, _cols - 1); c++)
                {
                    int i = (r * _cols) + c;
                    bySnr = Math.Min(bySnr, _level[i] + (minSnr * _sigma[i]));
                    byNet = Math.Min(byNet, _level[i] + minNet);
                }
            }

            // Interpolation rounds; stay on the safe side.
            float least = Math.Max(bySnr, byNet);
            return least - (1e-4f * (1f + Math.Abs(least)));
        }

        public (float Level, float Sigma) At(int x, int y)
        {
            float fy = ((y + 0.5f) / GridSize) - 0.5f;
            float fx = ((x + 0.5f) / GridSize) - 0.5f;
            int gy0 = Math.Clamp((int)MathF.Floor(fy), 0, _rows - 1);
            int gx0 = Math.Clamp((int)MathF.Floor(fx), 0, _cols - 1);
            int gy1 = Math.Min(gy0 + 1, _rows - 1);
            int gx1 = Math.Min(gx0 + 1, _cols - 1);
            float wy = Math.Clamp(fy - gy0, 0f, 1f);
            float wx = Math.Clamp(fx - gx0, 0f, 1f);
            return (Mix(_level), Mix(_sigma));

            float Mix(float[] g) =>
                ((1f - wy) * (((1f - wx) * g[(gy0 * _cols) + gx0]) + (wx * g[(gy0 * _cols) + gx1]))) +
                (wy * (((1f - wx) * g[(gy1 * _cols) + gx0]) + (wx * g[(gy1 * _cols) + gx1])));
        }

        private static float Median(float[] values)
        {
            var copy = (float[])values.Clone();
            Array.Sort(copy);
            return copy[copy.Length / 2];
        }
    }

    private static List<AstrophotographyObject> FindPeaks(
        float[] raw,
        float[] fine,
        float[] soft,
        SkyModel fineSky,
        SkyModel softSky,
        int width,
        int height,
        float minSnr,
        bool isCompressedFormat,
        CancellationToken cancellationToken)
    {
        // The fine plane suits sharp stars, the soft one wide or defocused stars.
        var candidates = ScanPlane(raw, fine, fineSky, width, height, minSnr, isCompressedFormat, isFine: true, cancellationToken);
        candidates.AddRange(ScanPlane(raw, soft, softSky, width, height, minSnr, isCompressedFormat, isFine: false, cancellationToken));

        var merged = NmsFilter.ApplyNms(candidates, iouThreshold: 0.35f);
        return SuppressHaloSubPeaks(merged, fine, fineSky, width, height);
    }

    private static List<AstrophotographyObject> ScanPlane(
        float[] raw,
        float[] plane,
        SkyModel sky,
        int width,
        int height,
        float minSnr,
        bool isCompressedFormat,
        bool isFine,
        CancellationToken cancellationToken)
    {
        int border = isFine ? 4 : 6;
        float minNet = isCompressedFormat ? 2.0f : 0.75f;
        var rows = new List<AstrophotographyObject>?[Math.Max(0, height)];

        Parallel.For(border, Math.Max(border, height - border), new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            List<AstrophotographyObject>? found = null;
            int row = y * width;
            for (int x = border; x < width - border; x++)
            {
                x = NextPeak(plane, sky, width, x, width - border, y, minSnr, minNet);
                if (x >= width - border) break;
                float centre = plane[row + x];
                if (!IsLocalMaximum(plane, width, x, y, centre)) continue;

                var (level, sigma) = sky.At(x, y);
                float net = centre - level;
                float snr = net / sigma;
                if (snr < minSnr || net < minNet) continue;

                float rawNet = raw[row + x] - level;
                float peak = Math.Max(rawNet, net);
                if (isFine)
                {
                    // Optics spread a star over its neighbours; a hot pixel keeps at most a quarter after smoothing.
                    if (net < 0.32f * rawNet && rawNet > 8.0f) continue;

                    // JPEG block edges and ringing are one-dimensional: a star has support on most sides.
                    if (isCompressedFormat && peak < 16.0f)
                    {
                        float support = level + (0.15f * peak);
                        int sides = (raw[row + x - 1] > support ? 1 : 0) + (raw[row + x + 1] > support ? 1 : 0) +
                                    (raw[row + x - width] > support ? 1 : 0) + (raw[row + x + width] > support ? 1 : 0);
                        if (sides < 3) continue;
                    }
                }

                var (cx, cy) = Centroid(raw, width, height, x, y, level, (isFine ? 2 : 3) + (raw[row + x] >= 235f ? 2 : 0));
                float reference = isFine ? peak : net;
                float radius = MeasureFwhmRadius(isFine ? raw : plane, width, height, (int)MathF.Round(cx), (int)MathF.Round(cy), level + (reference / 2f));
                float size = Math.Clamp(radius * 2.4f, isFine ? 6.0f : 8.0f, 54.0f);
                float confidence = ConfidenceClassifier.ConfidenceFromSnr(snr);

                (found ??= new List<AstrophotographyObject>()).Add(new AstrophotographyObject(
                    Id: 0,
                    Box: new BoundingBox(cx - (size / 2f), cy - (size / 2f), size, size),
                    Confidence: confidence,
                    ClassName: size > 36.0f && peak < 45.0f && snr < 9.0f ? "galaxy"
                        : confidence >= 0.80f ? "bright_star"
                        : confidence >= 0.50f ? "star" : "faint_star",
                    Snr: snr));
            }

            rows[y] = found;
        });

        var all = new List<AstrophotographyObject>();
        foreach (var r in rows)
        {
            if (r != null) all.AddRange(r);
        }

        return all;
    }

    /// <summary>
    /// Skips pixels that cannot be a star, many at a time: too dark for this part of the sky, or with a brighter
    /// neighbour. Never skips one that the exact tests would accept.
    /// </summary>
    private static int NextPeak(float[] plane, SkyModel sky, int width, int x, int end, int y, float minSnr, float minNet)
    {
        int row = y * width;
        while (x + Vector<float>.Count <= end)
        {
            int stop = Math.Min(end, ((x / SkyModel.HalfCell) + 1) * SkyModel.HalfCell);
            var floor = new Vector<float>(sky.Least(x, y, minSnr, minNet));
            for (; x < stop && x + Vector<float>.Count <= end; x += Vector<float>.Count)
            {
                var c = new Vector<float>(plane, row + x);
                if (!Vector.GreaterThanAny(c, floor)) continue;
                var good = Vector.GreaterThanOrEqual(c, floor)
                    & Vector.GreaterThanOrEqual(c, new Vector<float>(plane, row + x - 1))
                    & Vector.GreaterThanOrEqual(c, new Vector<float>(plane, row + x + 1))
                    & Vector.GreaterThanOrEqual(c, new Vector<float>(plane, row + x - width))
                    & Vector.GreaterThanOrEqual(c, new Vector<float>(plane, row + x + width));
                if (!Vector.EqualsAny(good, Vector<int>.AllBitsSet)) continue;
                for (int i = 0; i < Vector<float>.Count; i++)
                {
                    if (good[i] != 0) return x + i;
                }
            }
        }

        return x;
    }

    private static bool IsLocalMaximum(float[] plane, int width, int x, int y, float centre)
    {
        for (int dy = -1; dy <= 1; dy++)
        {
            int row = (y + dy) * width;
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                float v = plane[row + x + dx];
                if (v > centre || (v == centre && (dy < 0 || (dy == 0 && dx < 0)))) return false;
            }
        }

        return true;
    }

    private static (float X, float Y) Centroid(float[] raw, int width, int height, int x, int y, float level, int radius)
    {
        float sum = 0f, sx = 0f, sy = 0f;
        for (int yy = Math.Max(0, y - radius); yy <= Math.Min(height - 1, y + radius); yy++)
        {
            for (int xx = Math.Max(0, x - radius); xx <= Math.Min(width - 1, x + radius); xx++)
            {
                float w = Math.Max(0f, raw[(yy * width) + xx] - level);
                sum += w;
                sx += w * (xx - x);
                sy += w * (yy - y);
            }
        }

        if (sum <= 0f) return (x, y);
        float dx = sx / sum, dy = sy / sum;
        return Math.Abs(dx) <= 1.8f && Math.Abs(dy) <= 1.8f ? (x + dx, y + dy) : (x, y);
    }

    private static List<AstrophotographyObject> SuppressHaloSubPeaks(
        List<AstrophotographyObject> stars,
        float[] smoothedLuminance,
        SkyModel sky,
        int width,
        int height)
    {
        if (stars.Count <= 1) return stars;

        // Sort brightest/largest first so parent stars claim their Airy disc & diffraction halo
        var ordered = new List<AstrophotographyObject>(stars);
        ordered.Sort((a, b) =>
        {
            int cmp = b.Confidence.CompareTo(a.Confidence);
            if (cmp != 0) return cmp;
            cmp = b.Box.Width.CompareTo(a.Box.Width);
            if (cmp != 0) return cmp;
            return b.Snr.CompareTo(a.Snr);
        });

        // Halo radius is at most 54 * 0.55 + 2 px, so kept stars are bucketed in 32 px cells and only the
        // surrounding cells are searched (a dense field used to take minutes here).
        const float haloCell = 32f;
        var keptGrid = new Dictionary<(int, int), List<int>>();
        var kept = new List<AstrophotographyObject>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            var cand = ordered[i];
            float cx = cand.CenterX;
            float cy = cand.CenterY;
            bool insideParentHalo = false;

            int cxi = Math.Clamp((int)Math.Round(cx), 0, width - 1);
            int cyi = Math.Clamp((int)Math.Round(cy), 0, height - 1);
            float candPeak = smoothedLuminance[(cyi * width) + cxi];
            float level = sky.At(cxi, cyi).Level;

            int gcx = (int)MathF.Floor(cx / haloCell);
            int gcy = (int)MathF.Floor(cy / haloCell);
            var nearby = new List<int>();
            for (int ox = -1; ox <= 1; ox++)
            {
                for (int oy = -1; oy <= 1; oy++)
                {
                    if (keptGrid.TryGetValue((gcx + ox, gcy + oy), out var cell)) nearby.AddRange(cell);
                }
            }

            nearby.Sort();
            foreach (int j in nearby)
            {
                var parent = kept[j];
                float dx = cx - parent.CenterX;
                float dy = cy - parent.CenterY;
                float distSq = (dx * dx) + (dy * dy);
                float haloRadius = Math.Max(parent.Box.Width * 0.55f, 5.0f) + 2.0f;
                if (distSq <= haloRadius * haloRadius)
                {
                    if (distSq <= 25.0f)
                    {
                        insideParentHalo = true;
                        break;
                    }

                    // Check for a clear dark valley between parent and candidate: if a valley exists, keep companion star
                    float minAlong = float.MaxValue;
                    for (int step = 1; step <= 3; step++)
                    {
                        float t = step * 0.25f;
                        int sx = Math.Clamp((int)Math.Round(parent.CenterX + (dx * t)), 0, width - 1);
                        int sy = Math.Clamp((int)Math.Round(parent.CenterY + (dy * t)), 0, height - 1);
                        float v = smoothedLuminance[(sy * width) + sx];
                        if (v < minAlong) minAlong = v;
                    }

                    if (minAlong - level >= (candPeak - level) * 0.78f)
                    {
                        insideParentHalo = true;
                        break;
                    }
                }
            }

            if (!insideParentHalo)
            {
                if (!keptGrid.TryGetValue((gcx, gcy), out var own)) keptGrid[(gcx, gcy)] = own = new List<int>();
                own.Add(kept.Count);
                kept.Add(cand);
            }
        }

        // Re-assign sequential IDs
        for (int i = 0; i < kept.Count; i++)
        {
            kept[i] = kept[i] with { Id = i + 1 };
        }
        return kept;
    }

    /// <summary>
    /// Converts the bitmap to a luminance (0..255) matrix. Handles BGRA, RGBA and grayscale layouts.
    /// </summary>
    private static unsafe float[] ExtractLuminance(SKBitmap bitmap)
    {
        SKBitmap? converted = null;
        var source = bitmap;
        var colorType = bitmap.ColorType;

        if (colorType != SKColorType.Bgra8888 && colorType != SKColorType.Rgba8888 && colorType != SKColorType.Gray8)
        {
            converted = bitmap.Copy(SKColorType.Bgra8888)
                        ?? throw new InvalidOperationException("Görsel piksel formatı dönüştürülemedi.");
            source = converted;
            colorType = SKColorType.Bgra8888;
        }

        try
        {
            int w = source.Width;
            int h = source.Height;
            var result = new float[w * h];

            byte* basePtr = (byte*)source.GetPixels().ToPointer();
            int bytesPerPixel = source.BytesPerPixel;
            int rowBytes = source.RowBytes;

            int redIdx = colorType == SKColorType.Rgba8888 ? 0 : 2;
            int blueIdx = colorType == SKColorType.Rgba8888 ? 2 : 0;
            bool gray = colorType == SKColorType.Gray8;

            Parallel.For(0, h, y =>
            {
                byte* row = basePtr + ((long)y * rowBytes);
                int rowOffset = y * w;
                if (gray)
                {
                    for (int x = 0; x < w; x++)
                    {
                        result[rowOffset + x] = row[x * bytesPerPixel];
                    }
                }
                else
                {
                    for (int x = 0; x < w; x++)
                    {
                        byte* p = row + (x * bytesPerPixel);
                        result[rowOffset + x] = (p[redIdx] * 0.299f) + (p[1] * 0.587f) + (p[blueIdx] * 0.114f);
                    }
                }
            });

            return result;
        }
        finally
        {
            converted?.Dispose();
        }
    }

    /// <summary>Separable [1 2 1]/4 smoothing with edge clamping.</summary>
    private static float[] Smooth3x3(float[] src, int w, int h)
    {
        var tmp = new float[src.Length];
        var dst = new float[src.Length];

        Parallel.For(0, h, y =>
        {
            var row = src.AsSpan(y * w, w);
            var to = tmp.AsSpan(y * w, w);
            to[0] = (row[0] + (2f * row[0]) + row[Math.Min(1, w - 1)]) * 0.25f;
            int x = 1;
            for (; x + Vector<float>.Count < w; x += Vector<float>.Count)
            {
                var sum = new Vector<float>(row[(x - 1)..]) + (2f * new Vector<float>(row[x..])) + new Vector<float>(row[(x + 1)..]);
                (sum * 0.25f).CopyTo(to[x..]);
            }

            for (; x < w; x++) to[x] = (row[x - 1] + (2f * row[x]) + row[Math.Min(x + 1, w - 1)]) * 0.25f;
        });

        Parallel.For(0, h, y =>
        {
            var up = tmp.AsSpan(Math.Max(0, y - 1) * w, w);
            var mid = tmp.AsSpan(y * w, w);
            var down = tmp.AsSpan(Math.Min(h - 1, y + 1) * w, w);
            var to = dst.AsSpan(y * w, w);
            int x = 0;
            for (; x + Vector<float>.Count <= w; x += Vector<float>.Count)
            {
                var sum = new Vector<float>(up[x..]) + (2f * new Vector<float>(mid[x..])) + new Vector<float>(down[x..]);
                (sum * 0.25f).CopyTo(to[x..]);
            }

            for (; x < w; x++) to[x] = (up[x] + (2f * mid[x]) + down[x]) * 0.25f;
        });

        return dst;
    }

    /// <summary>
    /// Stars only add light, so the pixels below the median are clean sky: their spread is the noise.
    /// </summary>
    private static (float Median, float Sigma) ComputeSkyStats(float[] buffer, int count)
    {
        if (count == 0) return (0f, 0f);

        int half = count / 2;
        float median = Selection.Nth(buffer.AsSpan(0, count), half);
        double sum = 0;
        for (int i = 0; i < half; i++)
        {
            double d = buffer[i] - median;
            sum += d * d;
        }

        float rms = half > 0 ? (float)Math.Sqrt(sum / half) : 0f;
        float quartile = (median - Selection.Nth(buffer.AsSpan(0, half + 1), count / 4)) * 1.4826f;

        // The quartile resists dark dust lanes; it reads zero when most of the sky is one flat level.
        return (median, quartile > 0.02f ? Math.Min(rms, quartile) : rms);
    }

    private static float MeasureFwhmRadius(float[] lum, int width, int height, int cx, int cy, float halfMax)
    {
        // Measure horizontal and vertical extent where luminance drops below halfMax
        int rx = 1;
        while (cx + rx < width && lum[(cy * width) + cx + rx] > halfMax && rx < 24) rx++;
        int lx = 1;
        while (cx - lx >= 0 && lum[(cy * width) + cx - lx] > halfMax && lx < 24) lx++;

        int dy = 1;
        while (cy + dy < height && lum[((cy + dy) * width) + cx] > halfMax && dy < 24) dy++;
        int uy = 1;
        while (cy - uy >= 0 && lum[((cy - uy) * width) + cx] > halfMax && uy < 24) uy++;

        float avgRadius = (rx + lx + dy + uy) / 4.0f;
        return Math.Max(2.5f, avgRadius);
    }
}
