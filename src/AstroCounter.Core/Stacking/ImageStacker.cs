namespace AstroCounter.Core.Stacking;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Processing;

public sealed record StackingOptions(
    IReadOnlyList<string> Lights,
    string OutputPath,
    IReadOnlyList<string>? Darks = null,
    IReadOnlyList<string>? Flats = null,
    float RejectionSigma = 3.0f,
    bool SkipBadFrames = true,
    bool ReduceGradient = true);

public readonly record struct StackingProgress(double Fraction, string Message);

/// <summary>Why a photo was left out of a stack. The names are saved with the photo: do not change them.</summary>
public enum FrameProblem
{
    None,
    Unreadable,
    OtherSize,
    TooFewStars,
    NoMatch,
    Blurred,
    Clouded,
}

/// <summary>What happened to one photo. <see cref="Problem"/> is a sentence for the user, null when it was used.</summary>
/// <param name="IsDark">Recognised as a dark frame among the photos and used to clean the others.</param>
public sealed record StackedFrame(string Path, string? Problem, int Stars, double AlignmentErrorPixels, bool IsDark = false)
{
    /// <summary>The same as <see cref="Problem"/>, whatever the language.</summary>
    public FrameProblem Reason { get; init; }
    public bool Used => Problem == null && !IsDark;

    /// <summary>It was much darker than the others and was brightened to match them.</summary>
    public bool Brightened { get; init; }
}

/// <param name="PreviewPath">Brightened picture, ready to look at and to analyse.</param>
/// <param name="LinearPath">The same picture before brightening, 32-bit, for other programs.</param>
/// <param name="NoiseReduction">How many times lower the sky noise is than in a single photo.</param>
public sealed record StackingResult(
    string PreviewPath,
    string LinearPath,
    int Width,
    int Height,
    IReadOnlyList<StackedFrame> Frames,
    double NoiseReduction);

/// <summary>A stack that cannot be made, with a message meant for the user.</summary>
public sealed class StackingException(string message) : Exception(message);

/// <summary>
/// Combines photos of the same sky into one: calibrates, aligns on the stars, then averages every pixel over all
/// photos while leaving out values that do not belong (satellites, aircraft, cosmic rays).
/// Frames wait on disk between the steps, so the number of photos is not limited by memory.
/// </summary>
public static class ImageStacker
{
    private const int MinStars = 8;
    private const long BandBytes = 512L * 1024 * 1024;

    private static string T(string tr, string en) => CataloguePlateSolver.UseTurkishLanguage ? tr : en;

    private sealed class Frame(string path)
    {
        public string Path { get; } = path;
        public string? Problem { get; private set; }
        public FrameProblem Reason { get; private set; }
        public void LeaveOut(FrameProblem reason, string problem) => (Reason, Problem) = (reason, problem);
        public StoredFrame? Data { get; set; }

        /// <summary>Set when the photo is kept as raw sensor values instead of colours.</summary>
        public RawPhoto? Raw { get; set; }
        public SkyShape? Shape { get; set; }
        public List<AlignStar> Stars { get; set; } = [];
        public double Spread { get; set; }
        public (float Level, float Sigma)[] Sky { get; set; } = [];
        public FrameTransform? Transform { get; set; }
        public float Gain { get; set; } = 1f;
        public float Weight { get; set; } = 1f;
        public float RawLevel { get; set; }
        public bool IsDark { get; set; }

        /// <summary>What a photo much darker than the others is multiplied by before anything else is done with it.</summary>
        public float Lift { get; set; } = 1f;
        public (int Width, int Height) Size { get; set; }
    }

    public static Task<StackingResult> StackAsync(
        StackingOptions options,
        IProgress<StackingProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => Task.Run(() => Stack(options, progress, cancellationToken), cancellationToken);

    private static StackingResult Stack(StackingOptions options, IProgress<StackingProgress>? progress, CancellationToken ct)
    {
        var paths = options.Lights.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count < 2) throw new StackingException(T("Stacklemek için en az 2 fotoğraf gerekir.", "Stacking needs at least 2 photos."));

        string work = Path.Combine(Path.GetTempPath(), $"AstroCounter_stack_{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        try
        {
            bool onCard = false;
            try
            {
                return Run(options, paths, work, useCard: true, ref onCard, progress, ct);
            }
            catch (Exception ex) when (onCard && ex is not (StackingException or OperationCanceledException or IOException))
            {
                // The card failed midway (driver restart, memory taken by a game): the processor can do all of it.
                System.Diagnostics.Debug.WriteLine($"GPU stacking failed, using the CPU: {ex}");
                return Run(options, paths, work, useCard: false, ref onCard, progress, ct);
            }
        }
        catch (OutOfMemoryException)
        {
            throw new StackingException(T("Bellek yetmedi. Diğer programları kapatıp yeniden deneyin.", "Out of memory. Close other programs and try again."));
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
                // Windows clears the temp folder later.
            }
        }
    }

    /// <summary>What all photos of a session have in common while they are developed.</summary>
    private sealed class Session : IDisposable
    {
        public int Width, Height;
        public RawColour? Colour;
        public float[]? RawDark;
        public LinearFrame? Dark, Flat;
        public GpuFrames? Card;
        public List<Frame> Frames = [];
        private readonly ConcurrentBag<LinearFrame> _spare = [];

        public LinearFrame Borrow() => _spare.TryTake(out var f) ? f : new LinearFrame(Width, Height);
        public void Return(LinearFrame f) => _spare.Add(f);

        public void Dispose()
        {
            foreach (var f in Frames) f.Data?.Dispose();
            Card?.Dispose();
        }
    }

    private static StackingResult Run(
        StackingOptions options, List<string> paths, string work, bool useCard, ref bool onCard, IProgress<StackingProgress>? progress, CancellationToken ct)
    {
        using var session = new Session();
        var frames = paths.Select(p => new Frame(p)).ToList();
        session.Frames.AddRange(frames);
        long free = FreeMemory();
        var store = new FrameStore(work, free * 45 / 100, bytes => EnsureDiskSpace(work, bytes));

        // 1. Read every photo.
        int done = 0;
        void Read(int i)
        {
            var f = frames[i];
            try
            {
                Load(f, store);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                f.LeaveOut(FrameProblem.Unreadable, T("Dosya okunamadı", "The file could not be read"));
            }

            int count = Interlocked.Increment(ref done);
            progress?.Report(new(0.25 * count / frames.Count, T($"Fotoğraflar okunuyor ({count}/{frames.Count})", $"Reading the photos ({count}/{frames.Count})")));
        }

        // The first one shows how much memory each needs while it is read.
        Read(0);
        bool light = frames[0].Raw != null && frames.All(f => f.Path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase));
        RunAll(1, frames.Count, Workers(free, frames[0].Size, light ? 8 : 30, ct), Read);

        // The size most photos share is the right one; a finished picture may have slipped in among them.
        var readable = frames.Where(f => f.Problem == null).ToList();
        int width = 0, height = 0;
        if (readable.Count > 0) (width, height) = readable.GroupBy(f => f.Size).OrderByDescending(g => g.Count()).First().Key;
        (session.Width, session.Height) = (width, height);
        foreach (var f in readable.Where(f => f.Size != (width, height)))
        {
            f.LeaveOut(FrameProblem.OtherSize, T(
                $"Boyutu diğerlerinden farklı ({f.Size.Width}×{f.Size.Height})",
                $"Its size differs from the others ({f.Size.Width}×{f.Size.Height})"));
            f.Data!.Dispose();
        }

        // 2. Calibrate and measure. Dark frames thrown in with the photos are put to their proper use.
        MarkDarks(session, frames);
        var lights = frames.Where(f => f.Problem == null && !f.IsDark).ToList();
        if (useCard && width > 0) session.Card = GpuFrames.TryCreate(width, height);
        onCard = session.Card != null;
        if (width > 0)
        {
            progress?.Report(new(0.25, T("Düzeltme kareleri hazırlanıyor", "Preparing the calibration frames")));
            PrepareCalibration(session, options, lights, frames.Where(f => f.IsDark).ToList(), store, ct);
        }

        EvenOutBrightness(lights);
        foreach (var f in frames.Where(f => f.IsDark)) f.Data!.Dispose();
        done = 0;
        RunAll(0, lights.Count, Workers(free, (width, height), 34, ct), i =>
        {
            var f = lights[i];
            var image = session.Borrow();
            using (var slot = session.Card?.Rent(ct))
            {
                Develop(session, f, slot, image);
                slot?.Download(image);
                if (options.ReduceGradient)
                {
                    // The lens darkens the same corners in every photo while the sky moves across them. Evened out only
                    // after stacking, the edges covered by fewer photos would stay behind as bright and dark bands.
                    f.Shape = AutoStretch.FitSky(image, correctVignette: session.Flat == null);
                    if (slot != null)
                    {
                        slot.ApplySky(f.Shape);
                        slot.Download(image);
                    }
                    else
                    {
                        AutoStretch.ApplySky(image, f.Shape);
                    }
                }
            }

            f.Sky = image.Planes.AsParallel().AsOrdered().Select(p => SkyStats.Of(p, width, height)).ToArray();
            MeasureStars(f, image);
            session.Return(image);
            if (f.Stars.Count < MinStars)
            {
                f.LeaveOut(FrameProblem.TooFewStars, T("Yeterince yıldız bulunamadı", "Too few stars were found"));
                f.Data!.Dispose();
            }

            int count = Interlocked.Increment(ref done);
            progress?.Report(new(0.27 + (0.33 * count / lights.Count), T($"Yıldızlar aranıyor ({count}/{lights.Count})", $"Finding the stars ({count}/{lights.Count})")));
        });

        var good = lights.Where(f => f.Problem == null).ToList();
        if (good.Count < 2)
        {
            throw new StackingException(T(
                "En az 2 kullanılabilir fotoğraf gerekli. Diğerlerinde yeterince yıldız yok, boyutları farklı ya da dosyaları okunamıyor.",
                "At least 2 usable photos are needed. The others show too few stars, differ in size or cannot be read."));
        }

        if (options.SkipBadFrames) FlagBadFrames(good);
        foreach (var f in good.Where(f => f.Problem != null)) f.Data!.Dispose();
        good = good.Where(f => f.Problem == null).ToList();

        // 3. The sharpest, starriest photo near the middle of the session overlaps best with all others.
        int margin = good.Count >= 5 ? good.Count / 4 : 0;
        var reference = good.Skip(margin).Take(good.Count - (2 * margin))
            .OrderBy(f => f.Lift > 1f).ThenByDescending(f => f.Stars.Count / (f.Spread * f.Spread)).First();

        // 4. Align and resample onto the reference.
        done = 0;
        double before = 0;
        var chosen = good;
        RunAll(0, chosen.Count, Workers(free, (width, height), 34, ct), i =>
        {
            var f = chosen[i];
            f.Transform = f == reference
                ? FrameTransform.Identity.WithQuality(f.Stars.Count, 0)
                : FrameAligner.Align(reference.Stars, f.Stars, width, height);
            var source = f.Data!;
            if (f.Transform == null)
            {
                f.LeaveOut(FrameProblem.NoMatch, T("Yıldızları diğer fotoğraflarla eşleşmedi", "Its stars did not match the other photos"));
            }
            else
            {
                f.Gain = MeasureGain(reference, f);
                float noise = f.Sky.Average(s => s.Sigma) * f.Gain;
                f.Weight = 1f / (noise * noise);
                var image = session.Borrow();
                using (var slot = session.Card?.Rent(ct))
                {
                    Develop(session, f, slot, image);
                    if (slot != null)
                    {
                        if (f.Shape != null) slot.ApplySky(f.Shape);
                        if (f == reference) slot.Download(image);
                        f.Data = slot.Resample(f.Transform, f == reference, f.Sky, reference.Sky, f.Gain, store);
                    }
                    else
                    {
                        if (f.Shape != null) AutoStretch.ApplySky(image, f.Shape);
                        f.Data = store.Put(Resample(image, f, reference, ct));
                    }
                }

                if (f == reference) before = SmoothedNoise(image);
                session.Return(image);
            }

            source.Dispose();
            int count = Interlocked.Increment(ref done);
            progress?.Report(new(0.60 + (0.20 * count / chosen.Count), T($"Yıldızlar hizalanıyor ({count}/{chosen.Count})", $"Aligning the stars ({count}/{chosen.Count})")));
        });

        good = good.Where(f => f.Problem == null).ToList();
        if (good.Count < 2)
        {
            throw new StackingException(T(
                "Fotoğraflar birbirine hizalanamadı. Hepsi gökyüzünün aynı bölgesini gösteriyor mu?",
                "The photos could not be aligned. Do they all show the same part of the sky?"));
        }

        // 5. Combine.
        float mean = good.Average(f => f.Weight);
        foreach (var f in good) f.Weight /= mean;
        float floor = reference.Sky.Average(s => s.Sigma);
        var stack = session.Borrow();
        var packed = good.Select(f => f.Data!).ToList();
        var weights = good.Select(f => f.Weight).ToArray();
        var levels = reference.Sky.Select(s => s.Level).ToArray();
        void Report(double p) => progress?.Report(new(0.80 + (0.13 * p), T("Fotoğraflar birleştiriliyor", "Combining the photos")));
        Report(0);
        if (session.Card != null)
        {
            session.Card.Combine(packed, weights, stack, options.RejectionSigma, levels, floor, Report, ct);
        }
        else
        {
            Combine(packed, weights, stack.Planes, width, height, options.RejectionSigma, levels, floor, FrameCode.Scale, FrameCode.Offset, Report, ct);
        }

        double after = SmoothedNoise(stack);

        // 6. Save both versions.
        ct.ThrowIfCancellationRequested();
        progress?.Report(new(0.94, T("Kaydediliyor", "Saving")));
        string preview = Path.ChangeExtension(options.OutputPath, ".png");
        string linear = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(preview))!, Path.GetFileNameWithoutExtension(preview) + T("_ham.tif", "_linear.tif"));
        var view = new LinearFrame(width, height, stack.Planes.Select(p => (float[])p.Clone()).ToArray());
        RunAll(0, 2, new ParallelOptions(), i =>
        {
            if (i == 0)
            {
                stack.SaveLinearTiff(linear);
                return;
            }

            if (options.ReduceGradient)
            {
                AutoStretch.RemoveGradient(view, correctVignette: false);
                AutoStretch.NeutraliseSky(view);
            }

            AutoStretch.Apply(view).SavePng(preview);
        });
        progress?.Report(new(1.0, T("Hazır", "Done")));

        return new StackingResult(
            preview, linear, width, height,
            frames.Select(f => new StackedFrame(f.Path, f.Problem, f.Stars.Count, f.Transform?.RmsPixels ?? 0, f.IsDark) { Reason = f.Reason, Brightened = f.Lift > 1f && f.Problem == null }).ToList(),
            after > 0 ? before / after : 1.0);
    }

    private static long FreeMemory()
    {
        GC.Collect();
        var info = GC.GetGCMemoryInfo();
        return Math.Max(1L << 30, info.TotalAvailableMemoryBytes - info.MemoryLoadBytes);
    }

    /// <summary>How many photos to work on at once, given what one needs while it is in hand.</summary>
    private static ParallelOptions Workers(long free, (int Width, int Height) size, int bytesPerPixel, CancellationToken ct)
    {
        long each = Math.Max(1, (long)size.Width * size.Height * bytesPerPixel);
        return new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = (int)Math.Clamp(free * 4 / 10 / each, 1, Environment.ProcessorCount) };
    }

    private static void Load(Frame f, FrameStore store)
    {
        if (RawPhoto.TryLoad(f.Path) is { } raw)
        {
            (f.Raw, f.Size, f.RawLevel) = (raw, (raw.Width, raw.Height), raw.Level());
            f.Data = store.Put(raw.Values);
            raw.Values = [];
            return;
        }

        var image = LinearFrame.Load(f.Path);
        f.Size = (image.Width, image.Height);
        f.RawLevel = SkyStats.Of(image.Planes[1], image.Width, image.Height).Level;
        f.Data = store.Put(Pack(image));
    }

    private static ushort[] Pack(LinearFrame image)
    {
        int n = image.Width * image.Height;
        var codes = new ushort[3 * n];
        for (int c = 0; c < 3; c++)
        {
            var plane = image.Planes[c];
            int o = c * n;
            Parallel.For(0, image.Height, y =>
            {
                for (int i = y * image.Width, end = i + image.Width; i < end; i++) codes[o + i] = FrameCode.Encode(plane[i]);
            });
        }

        return codes;
    }

    /// <summary>Turns a stored photo into calibrated colours: on the card when a slot is given, else in <paramref name="image"/>.</summary>
    private static void Develop(Session session, Frame f, GpuFrames.Slot? slot, LinearFrame image)
    {
        bool more = session.Dark != null || session.Flat != null;
        int n = session.Width * session.Height;
        if (f.Raw is { } raw)
        {
            var values = f.Data!.ReadAll(n);
            if (slot == null)
            {
                raw.Develop(image, values, session.Colour!, session.RawDark);
            }
            else
            {
                slot.Develop(raw, values, session.Colour!);
                if (more) slot.Download(image);
            }
        }
        else
        {
            var codes = f.Data!.ReadAll(3 * n);
            for (int c = 0; c < 3; c++)
            {
                var plane = image.Planes[c];
                int o = c * n;
                Parallel.For(0, session.Height, y =>
                {
                    for (int i = y * session.Width, end = i + session.Width; i < end; i++) plane[i] = ((codes[o + i] - 1) / FrameCode.Scale) - FrameCode.Offset;
                });
            }
        }

        if (more) Calibrate(image, session.Dark, session.Flat);
        if (f.Lift > 1f)
        {
            if (slot != null && f.Raw != null && !more) slot.Download(image);
            float lift = f.Lift;
            foreach (var plane in image.Planes)
            {
                Parallel.For(0, session.Height, y =>
                {
                    for (int i = y * session.Width, end = i + session.Width; i < end; i++) plane[i] *= lift;
                });
            }
        }

        if (slot != null && (more || f.Raw == null || f.Lift > 1f)) slot.Upload(image);
    }

    private static void PrepareCalibration(
        Session session, StackingOptions options, List<Frame> lights, List<Frame> strayDarks, FrameStore store, CancellationToken ct)
    {
        var raw = lights.FirstOrDefault(f => f.Raw != null)?.Raw;
        session.Colour = raw?.Colour;
        var darks = options.Darks is { Count: > 0 } ? LoadCalibration(session, options.Darks, store, ct) : strayDarks;
        var flats = LoadCalibration(session, options.Flats ?? [], store, ct);
        if (darks.Count > 0)
        {
            // Sensor minus sensor is exact; once the missing colours are filled in, a hot pixel has spread.
            if (raw != null && lights.Concat(darks).All(f => f.Raw != null && f.Raw.SameKind(raw)))
            {
                session.RawDark = new float[raw.SensorWidth * raw.SensorHeight];
                Combine(
                    darks.Select(f => f.Data!).ToList(), Equal(darks), [session.RawDark], raw.SensorWidth, raw.SensorHeight,
                    3f, [0f], 1e-4f * raw.WhiteLevel, 1f, 0f, null, ct);
                session.Card?.SetDark(session.RawDark);
            }
            else
            {
                session.Dark = MakeMaster(session, darks, store, ct);
            }
        }

        if (flats.Count > 0)
        {
            var flat = MakeMaster(session, flats, store, ct);
            NormalizeFlat(flat);
            session.Flat = flat;
        }

        foreach (var f in darks.Concat(flats)) f.Data!.Dispose();
    }

    private static float[] Equal(List<Frame> frames) => Enumerable.Repeat(1f, frames.Count).ToArray();

    private static void RunAll(int from, int to, ParallelOptions options, Action<int> body)
    {
        try
        {
            Parallel.For(from, to, options, body);
        }
        catch (AggregateException ex)
        {
            // Callers expect the plain error, not a bundle of them.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.Flatten().InnerExceptions[0]).Throw();
        }
    }

    /// <summary>Photos taken with the lens covered: next to nothing in them while the others show a bright sky.</summary>
    private static void MarkDarks(Session session, List<Frame> frames)
    {
        const float black = 0.01f;
        var read = frames.Where(f => f.Problem == null).ToList();
        var lit = read.Where(f => f.RawLevel >= black).Select(f => f.RawLevel).OrderBy(v => v).ToList();
        if (lit.Count < 2) return;
        float typical = lit[lit.Count / 2];
        var suspects = read.Where(f => f.RawLevel < black && f.RawLevel < typical * 0.1f).ToList();
        if (suspects.Count == 0) return;

        // A shot of the sky that came out far too dark looks the same at first, but it shows the stars of the others.
        var model = read.Where(f => f.RawLevel >= typical).OrderBy(f => f.RawLevel).First();
        session.Colour ??= model.Raw?.Colour;
        var stars = RealStars(session, model);
        foreach (var f in suspects)
        {
            var own = stars.Count >= MinStars ? RealStars(session, f) : [];
            f.IsDark = own.Count < MinStars || FrameAligner.Align(stars, own, session.Width, session.Height) == null;
        }
    }

    /// <summary>
    /// The stars of a photo without hot pixels, which stand in the same places in dark frames: the light of a star
    /// always falls on the pixels around it too.
    /// </summary>
    private static List<AlignStar> RealStars(Session session, Frame f)
    {
        const float spill = 0.42f;
        var image = session.Borrow();
        Develop(session, f, null, image);
        var lum = MeasureStars(f, image);
        session.Return(image);
        int w = session.Width, h = session.Height;
        return f.Stars.Where(s =>
        {
            int cx = (int)Math.Round(s.X), cy = (int)Math.Round(s.Y);
            if (cx < 2 || cy < 2 || cx >= w - 2 || cy >= h - 2) return false;
            int top = (cy * w) + cx;
            for (int y = cy - 1; y <= cy + 1; y++)
            {
                for (int x = cx - 1; x <= cx + 1; x++)
                {
                    if (lum[(y * w) + x] > lum[top]) top = (y * w) + x;
                }
            }

            float around = lum[top - 1] + lum[top + 1] + lum[top - w] + lum[top + w] + lum[top - w - 1] + lum[top - w + 1] + lum[top + w - 1] + lum[top + w + 1];
            return (around / 8) - 40f > spill * (lum[top] - 40f);
        }).ToList();
    }

    /// <summary>
    /// Finds photos that came out much darker than the rest, by a short exposure or a wrong setting, and brings them
    /// to the brightness of the others before stars are looked for and compared. Their stronger noise still gives them
    /// less weight when the photos are combined.
    /// </summary>
    private static void EvenOutBrightness(List<Frame> lights)
    {
        const float muchDarker = 0.45f, most = 40f;
        if (lights.Count < 2) return;
        var levels = lights.Select(f => f.RawLevel).OrderBy(v => v).ToList();
        float typical = levels[levels.Count / 2];
        if (typical <= 0f) return;
        foreach (var f in lights.Where(f => f.RawLevel < typical * muchDarker))
        {
            f.Lift = Math.Clamp(typical / Math.Max(f.RawLevel, typical / most), 1f, most);
        }
    }

    private static void EnsureDiskSpace(string folder, long needed)
    {
        long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
        if (free < needed + (1L << 30))
        {
            throw new StackingException(T(
                $"Geçici dosyalar için diskte yer yok: yaklaşık {needed / 1e9:F0} GB boş alan gerekiyor.",
                $"Not enough disk space for temporary files: about {needed / 1e9:F0} GB is needed."));
        }
    }

    private static List<Frame> LoadCalibration(Session session, IReadOnlyList<string> paths, FrameStore store, CancellationToken ct)
    {
        var frames = paths.Select(p => new Frame(p)).ToList();
        session.Frames.AddRange(frames);
        foreach (var f in frames)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(f.Path);
            try
            {
                Load(f, store);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                throw new StackingException(T($"Düzeltme karesi okunamadı: {name}", $"Calibration frame could not be read: {name}"));
            }

            if (f.Size != (session.Width, session.Height))
            {
                throw new StackingException(T(
                    $"Düzeltme karesinin boyutu fotoğraflarla aynı olmalı: {name}",
                    $"Calibration frames must have the size of the photos: {name}"));
            }
        }

        return frames;
    }

    /// <summary>Averages calibration frames as colours.</summary>
    private static LinearFrame MakeMaster(Session session, List<Frame> frames, FrameStore store, CancellationToken ct)
    {
        foreach (var f in frames)
        {
            if (f.Raw == null) continue;
            ct.ThrowIfCancellationRequested();
            var image = session.Borrow();
            f.Raw.Develop(image, f.Data!.ReadAll(session.Width * session.Height), session.Colour ?? f.Raw.Colour, null);
            f.Data.Dispose();
            f.Data = store.Put(Pack(image));
            f.Raw = null;
            session.Return(image);
        }

        var master = new LinearFrame(session.Width, session.Height);
        Combine(
            frames.Select(f => f.Data!).ToList(), Equal(frames), master.Planes, session.Width, session.Height,
            3f, [0f, 0f, 0f], 1e-4f, FrameCode.Scale, FrameCode.Offset, null, ct);
        return master;
    }

    private static void NormalizeFlat(LinearFrame flat)
    {
        foreach (var plane in flat.Planes)
        {
            float level = SkyStats.Of(plane, flat.Width, flat.Height).Level;
            if (level < 0.01f) throw new StackingException(T("Flat kareleri çok karanlık.", "The flat frames are too dark."));
            for (int i = 0; i < plane.Length; i++) plane[i] = Math.Clamp(plane[i] / level, 0.1f, 4f);
        }
    }

    private static void Calibrate(LinearFrame image, LinearFrame? dark, LinearFrame? flat)
    {
        for (int c = 0; c < 3; c++)
        {
            var p = image.Planes[c];
            if (dark != null)
            {
                var d = dark.Planes[c];
                for (int i = 0; i < p.Length; i++) p[i] -= d[i];
            }

            if (flat != null)
            {
                var d = flat.Planes[c];
                for (int i = 0; i < p.Length; i++) p[i] /= d[i];
            }
        }
    }

    private static float[] MeasureStars(Frame f, LinearFrame image)
    {
        int w = image.Width, h = image.Height;
        var lum = new float[w * h];
        var (red, green, blue) = (image.Planes[0], image.Planes[1], image.Planes[2]);
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++) lum[i] = (0.25f * red[i]) + (0.5f * green[i]) + (0.25f * blue[i]);
        });

        // Linear skies are nearly black; bring the noise to a level the star finder is made for.
        var (level, sigma) = SkyStats.Of(lum, w, h);
        float gain = 4f / sigma;
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++) lum[i] = ((lum[i] - level) * gain) + 40f;
        });

        var found = PhotometricStarFinder.DetectOnLuminance(lum, w, h, ConfidenceClassifier.ConfidenceFromSnr(6f)).Stars;
        f.Stars = DropTrails(lum, w, h, found.Select(s => new AlignStar(s.CenterX, s.CenterY, s.Snr)).OrderByDescending(s => s.Snr).ToList());
        f.Spread = MeasureSpread(lum, w, h, f.Stars);
        return lum;
    }

    /// <summary>
    /// A satellite trail breaks up into hundreds of bright "stars" that would dominate the alignment. They are
    /// drawn out in one direction; when most stars are, the photo itself is trailed and they stay.
    /// </summary>
    private static List<AlignStar> DropTrails(float[] lum, int w, int h, List<AlignStar> stars)
    {
        var round = stars.Where(s => !IsDrawnOut(lum, w, h, s)).ToList();
        return round.Count >= Math.Max(MinStars, stars.Count / 3) ? round : stars;
    }

    private static bool IsDrawnOut(float[] lum, int w, int h, AlignStar s)
    {
        const int r = 6;
        int cx = (int)Math.Round(s.X), cy = (int)Math.Round(s.Y);
        if (cx < r || cy < r || cx >= w - r || cy >= h - r) return false;
        float limit = 40f + (0.25f * (lum[(cy * w) + cx] - 40f));
        double sum = 0, mx = 0, my = 0, xx = 0, yy = 0, xy = 0;
        for (int y = -r; y <= r; y++)
        {
            for (int x = -r; x <= r; x++)
            {
                double v = lum[((cy + y) * w) + cx + x] - limit;
                if (v <= 0 || (x * x) + (y * y) > r * r) continue;
                sum += v;
                mx += v * x;
                my += v * y;
                xx += v * x * x;
                yy += v * y * y;
                xy += v * x * y;
            }
        }

        if (sum <= 0) return false;
        mx /= sum;
        my /= sum;
        xx = (xx / sum) - (mx * mx);
        yy = (yy / sum) - (my * my);
        xy = (xy / sum) - (mx * my);
        double mean = (xx + yy) / 2, diff = Math.Sqrt(Math.Pow((xx - yy) / 2, 2) + (xy * xy));
        return mean + diff > 2.5 && mean + diff > 4.0 * Math.Max(0.1, mean - diff);
    }

    /// <summary>Typical distance of a star's light from its centre: larger when out of focus or trailed.</summary>
    private static double MeasureSpread(float[] lum, int w, int h, List<AlignStar> stars)
    {
        const int r = 7;
        var values = new List<double>();
        foreach (var s in stars.Skip(Math.Min(5, stars.Count / 10)).Take(80))
        {
            int cx = (int)Math.Round(s.X), cy = (int)Math.Round(s.Y);
            if (cx < r || cy < r || cx >= w - r || cy >= h - r) continue;
            float limit = 40f + (0.1f * (lum[(cy * w) + cx] - 40f));
            double sum = 0, moment = 0;
            for (int y = -r; y <= r; y++)
            {
                for (int x = -r; x <= r; x++)
                {
                    float v = lum[((cy + y) * w) + cx + x];
                    if (v <= limit) continue;
                    double d = Math.Sqrt(Math.Pow(cx + x - s.X, 2) + Math.Pow(cy + y - s.Y, 2));
                    sum += v - 40f;
                    moment += d * (v - 40f);
                }
            }

            if (sum > 0) values.Add(moment / sum);
        }

        if (values.Count == 0) return 1.0;
        values.Sort();
        return Math.Max(0.3, values[values.Count / 2]);
    }

    /// <summary>Marks photos clearly worse than the rest. Needs enough photos to know what is normal.</summary>
    private static void FlagBadFrames(List<Frame> frames)
    {
        if (frames.Count < 4) return;
        var spreads = frames.Select(f => f.Spread).OrderBy(v => v).ToList();
        var counts = frames.Select(f => f.Stars.Count).OrderBy(v => v).ToList();
        double normalSpread = spreads[spreads.Count / 2];
        double normalCount = counts[counts.Count / 2];
        foreach (var f in frames)
        {
            if (f.Spread > normalSpread * 1.5)
            {
                f.LeaveOut(FrameProblem.Blurred, T("Bulanık ya da yıldızları iz yapmış", "Blurred, or its stars are trailed"));
            }
            else if (f.Stars.Count < normalCount * 0.35 && f.Lift <= 1f)
            {
                f.LeaveOut(FrameProblem.Clouded, T("Çok az yıldız var (bulut olabilir)", "Very few stars (clouds, perhaps)"));
            }
        }
    }

    /// <summary>Brightness factor that makes the stars of a photo as bright as the reference's (haze, exposure).</summary>
    private static float MeasureGain(Frame reference, Frame f)
    {
        if (f == reference) return 1f;
        float refNoise = reference.Sky.Average(s => s.Sigma), noise = f.Sky.Average(s => s.Sigma);
        var ratios = new List<float>();
        foreach (var r in reference.Stars.Take(400))
        {
            var (x, y) = f.Transform!.Map(r.X, r.Y);
            foreach (var s in f.Stars.Take(600))
            {
                if (Math.Abs(s.X - x) < 1.5 && Math.Abs(s.Y - y) < 1.5)
                {
                    ratios.Add(r.Snr * refNoise / (s.Snr * noise));
                    break;
                }
            }
        }

        if (ratios.Count < 8) return 1f;
        ratios.Sort();

        // Blur lowers a star's peak without losing light, so small differences are left alone.
        float gain = ratios[ratios.Count / 2];
        // The sky of a very dark photo gives its brightness only roughly; its stars tell the rest.
        float most = f.Lift > 1f || reference.Lift > 1f ? 12f : 2.5f;
        return gain is > 0.85f and < 1.18f ? 1f : Math.Clamp(gain, 1f / most, most);
    }

    private static ushort[] Resample(LinearFrame source, Frame f, Frame reference, CancellationToken ct)
    {
        if (f == reference) return Pack(source);
        int width = source.Width, height = source.Height, n = width * height;
        var target = new ushort[3 * n];
        Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
        {
            Span<float> wx = stackalloc float[4];
            Span<float> wy = stackalloc float[4];
            for (int x = 0; x < width; x++)
            {
                int i = (y * width) + x;
                var (sx, sy) = f.Transform!.Map(x, y);
                int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
                if (ix < 1 || iy < 1 || ix >= width - 2 || iy >= height - 2)
                {
                    continue;
                }

                CubicWeights((float)(sx - ix), wx);
                CubicWeights((float)(sy - iy), wy);
                for (int c = 0; c < 3; c++)
                {
                    var p = source.Planes[c];
                    float sum = 0f;
                    for (int r = 0; r < 4; r++)
                    {
                        int o = ((iy - 1 + r) * width) + ix - 1;
                        sum += wy[r] * ((wx[0] * p[o]) + (wx[1] * p[o + 1]) + (wx[2] * p[o + 2]) + (wx[3] * p[o + 3]));
                    }

                    // Same sky level and star brightness in every photo, or the odd-value test would misfire.
                    target[(c * n) + i] = FrameCode.Encode(((sum - f.Sky[c].Level) * f.Gain) + reference.Sky[c].Level);
                }
            }
        });
        return target;
    }

    /// <summary>Catmull-Rom interpolation.</summary>
    private static void CubicWeights(float t, Span<float> w)
    {
        float t2 = t * t, t3 = t2 * t;
        w[0] = 0.5f * (-t3 + (2f * t2) - t);
        w[1] = 0.5f * ((3f * t3) - (5f * t2) + 2f);
        w[2] = 0.5f * ((-3f * t3) + (4f * t2) + t);
        w[3] = 0.5f * (t3 - t2);
    }

    private static void Combine(
        List<StoredFrame> frames, float[] weights, float[][] result, int width, int height, float kappa, float[] sky, float noiseFloor,
        float scale, float shift, Action<double>? progress, CancellationToken ct)
    {
        int n = frames.Count;
        int bandRows = (int)Math.Clamp(BandBytes / ((long)n * width * 2), 1, height);
        var band = frames.Select(f => f.InMemory ?? new ushort[bandRows * width]).ToArray();
        for (int c = 0; c < result.Length; c++)
        {
            var plane = result[c];
            for (int y0 = 0; y0 < height; y0 += bandRows)
            {
                ct.ThrowIfCancellationRequested();
                int rows = Math.Min(bandRows, height - y0);
                int offset = ((c * height) + y0) * width;
                var start = new int[n];
                for (int i = 0; i < n; i++)
                {
                    if (frames[i].InMemory != null) start[i] = offset;
                    else frames[i].Read(band[i].AsSpan(0, rows * width), offset);
                }

                float level = sky[c];
                Parallel.For(0, rows, () => (Values: new float[n], Weights: new float[n], Sorted: new float[n]), (row, _, buffer) =>
                {
                    for (int x = 0; x < width; x++)
                    {
                        int at = (row * width) + x, count = 0;
                        for (int i = 0; i < n; i++)
                        {
                            ushort code = band[i][start[i] + at];
                            if (code == 0) continue;
                            buffer.Values[count] = ((code - 1) / scale) - shift;
                            buffer.Weights[count++] = weights[i];
                        }

                        plane[((y0 + row) * width) + x] = count == 0
                            ? level
                            : RobustMean(buffer.Values, buffer.Weights, buffer.Sorted, count, kappa, level, noiseFloor);
                    }

                    return buffer;
                }, _ => { });
                progress?.Invoke((c + ((double)(y0 + rows) / height)) / result.Length);
            }
        }
    }

    /// <summary>Weighted mean of the values that agree with the median.</summary>
    private static float RobustMean(float[] values, float[] weights, float[] sorted, int n, float kappa, float sky, float noiseFloor)
    {
        if (n == 1) return values[0];

        Array.Copy(values, sorted, n);
        Array.Sort(sorted, 0, n);

        // With two values nothing tells which is wrong, but a satellite or aircraft is always the brighter one.
        if (n == 2)
        {
            float gap = sorted[1] - sorted[0];
            return gap > (2f * kappa * noiseFloor) + (0.3f * Math.Max(0f, sorted[0] - sky))
                ? sorted[0]
                : ((values[0] * weights[0]) + (values[1] * weights[1])) / (weights[0] + weights[1]);
        }

        float median = n % 2 == 1 ? sorted[n / 2] : (sorted[(n / 2) - 1] + sorted[n / 2]) * 0.5f;
        for (int i = 0; i < n; i++) sorted[i] = Math.Abs(values[i] - median);
        Array.Sort(sorted, 0, n);
        float spread = 1.4826f * (n % 2 == 1 ? sorted[n / 2] : (sorted[(n / 2) - 1] + sorted[n / 2]) * 0.5f);

        // Few values can agree by chance and make the spread far too small. On a star, seeing changes the value
        // from photo to photo as well, so allow for a share of its brightness.
        spread = Math.Max(spread, (0.8f * noiseFloor) + (0.06f * Math.Max(0f, median - sky)));
        float limit = kappa * spread;
        float sum = 0f, total = 0f;
        for (int i = 0; i < n; i++)
        {
            if (Math.Abs(values[i] - median) > limit) continue;
            sum += values[i] * weights[i];
            total += weights[i];
        }

        return total > 0f ? sum / total : median;
    }

    /// <summary>Sky noise of the green plane averaged over 4x4 pixels, where resampling no longer affects it.</summary>
    private static double SmoothedNoise(LinearFrame f)
    {
        int w = f.Width / 4, h = f.Height / 4;
        var small = new float[w * h];
        var p = f.Planes[1];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                float sum = 0f;
                for (int yy = 0; yy < 4; yy++)
                {
                    int o = (((y * 4) + yy) * f.Width) + (x * 4);
                    sum += p[o] + p[o + 1] + p[o + 2] + p[o + 3];
                }

                small[(y * w) + x] = sum / 16f;
            }
        });

        // Differences between neighbours, so that slow changes of the sky do not pass for noise.
        var steps = new List<float>();
        for (int y = 0; y < h; y += 2)
        {
            for (int x = 0; x + 1 < w; x += 2) steps.Add(Math.Abs(small[(y * w) + x] - small[(y * w) + x + 1]));
        }

        steps.Sort();
        return steps[steps.Count / 2];
    }
}
