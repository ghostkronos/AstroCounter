namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AstroCounter.Core.Models;
using AstroCounter.Core.Processing;
using SkiaSharp;

/// <summary>
/// Detailed statistics and results for a full-resolution multi-panel celestial mosaic photometric count.
/// </summary>
public record MosaicCountingProgress(
    int CompletedPanels,
    int TotalPanels,
    int TotalRawStars,
    int TotalUniqueStars,
    string CurrentPanelName,
    float OverallPercent);

public record PanelCountDetail(
    string PanelId,
    string PanelName,
    int RawStarsCount,
    int UniqueStarsCount);

public class MosaicCountingResult
{
    public IReadOnlyList<AstrophotographyObject> AllObjects { get; }
    public int TotalUniqueStars => AllObjects.Count;
    public int RawDetectionsCount { get; }
    public int OverlapDetectionsCount { get; }
    public IReadOnlyList<PanelCountDetail> PanelDetails { get; }
    public TimeSpan ElapsedTime { get; }
    public WcsMatrix MasterWcs { get; }
    public int Tier1Count { get; }
    public int Tier2Count { get; }
    public int Tier3Count { get; }

    public MosaicCountingResult(
        IReadOnlyList<AstrophotographyObject> allObjects,
        int rawDetectionsCount,
        int overlapDetectionsCount,
        IReadOnlyList<PanelCountDetail> panelDetails,
        TimeSpan elapsedTime,
        WcsMatrix masterWcs)
    {
        AllObjects = allObjects;
        RawDetectionsCount = rawDetectionsCount;
        OverlapDetectionsCount = overlapDetectionsCount;
        PanelDetails = panelDetails;
        ElapsedTime = elapsedTime;
        MasterWcs = masterWcs;

        int t1 = 0, t2 = 0, t3 = 0;
        for (int i = 0; i < allObjects.Count; i++)
        {
            var obj = allObjects[i];
            if (obj.Tier == ConfidenceTier.Tier1_High) t1++;
            else if (obj.Tier == ConfidenceTier.Tier2_Medium) t2++;
            else if (obj.Tier == ConfidenceTier.Tier3_Low) t3++;
        }
        Tier1Count = t1;
        Tier2Count = t2;
        Tier3Count = t3;
    }
}

/// <summary>Which of the counts that photos already have are used, instead of looking for their stars again.</summary>
public enum CountReuse
{
    /// <summary>Only those made the way that is chosen now.</summary>
    Current,
    /// <summary>All of them, also out of date ones. The user is told and decides when to count again.</summary>
    All,
    /// <summary>None: the user asked to count again.</summary>
    None,
}

/// <summary>
/// High-throughput parallel astronomical photometric star counter for multi-tile mosaic sky atlases.
/// Analyzes each mosaic tile at 100% full sensor resolution (no downsampling) in parallel,
/// extracts sub-pixel stellar centroids, projects each observation into celestial sky coordinates (RA/Dec),
/// and deduplicates overlapping detections using spherical celestial spatial partitioning.
/// Capable of extracting, merging, and counting 100,000+ to 500,000+ stars across the entire sky mosaic.
/// </summary>
public static class MosaicStarCounter
{
    /// <summary>
    /// To be raised whenever the search for stars would find others than before in the same photo. Counts are kept
    /// between two runs of the app; those of an older version are then shown as out of date.
    /// </summary>
    public const int CountingVersion = 1;

    /// <summary>Raw photos are one version ahead: since then very dark ones are brightened when they are read.</summary>
    private static int VersionFor(string? filePath) =>
        CountingVersion + (string.Equals(System.IO.Path.GetExtension(filePath), ".dng", System.StringComparison.OrdinalIgnoreCase) ? 1 : 0);

    /// <summary>To be raised when the stars of several photos are put together in another way; that is then done again by itself.</summary>
    public const int MergingVersion = 1;

    /// <summary>
    /// Says how the stars of a photo were counted. A stored count (<see cref="MosaicPanel.CountedStarsKey"/>) with
    /// another key is out of date.
    /// </summary>
    /// <param name="mode">The method.</param>
    /// <param name="config">Its settings.</param>
    /// <param name="filePath">The photo.</param>
    /// <param name="model">The AI model, when it is not the one that comes with the app.</param>
    public static string CountKey(AstroCounter.Core.Inference.DetectionEngineMode? mode, TilingConfig config, string? filePath, string? model = null) =>
        // The first version wrote no number; counts of that time are recognised by its absence.
        $"{mode}{(VersionFor(filePath) is var version and > 1 ? $"#{version}" : "")}{(model == null ? "" : $"+{model}")}|{config.MinConfidence:F3}|{filePath}";

    /// <summary>The key of a count after its photo was moved to another folder: it still is the same photo.</summary>
    public static string? MovedKey(string? key, string? from, string? to) =>
        key != null && !string.IsNullOrEmpty(from) && key.EndsWith("|" + from, StringComparison.Ordinal) ? key[..^from.Length] + to : key;

    /// <summary>
    /// Analyzes all visible panels in the mosaic project at full resolution in parallel,
    /// merges detections in celestial coordinates, and returns the unified star count.
    /// </summary>
    public static async Task<MosaicCountingResult> CountMosaicStarsAsync(
        MosaicProject mosaicProject,
        TilingConfig? config = null,
        double matchToleranceArcsec = 3.0,
        IProgress<MosaicCountingProgress>? progress = null,
        WcsMatrix? targetWcs = null,
        AstroCounter.Core.Inference.IInferenceEngine? engine = null,
        EquirectangularProjection? equirectangularProjection = null,
        CountReuse reuse = CountReuse.Current,
        string? model = null,
        CancellationToken cancellationToken = default)
    {
        if (mosaicProject == null) throw new ArgumentNullException(nameof(mosaicProject));
        config ??= new TilingConfig(DefaultConfidenceThreshold: 0.25f, MinConfidence: 0.02f);

        var stopwatch = Stopwatch.StartNew();
        var activePanels = mosaicProject.Panels.Where(p => p.IsVisible).ToList();
        if (activePanels.Count == 0)
        {
            var fallbackWcs = new WcsMatrix(new CelestialCoordinates(0, 0), 1000, 1000, 2.0, 0, 2000, 2000);
            return new MosaicCountingResult(
                Array.Empty<AstrophotographyObject>(), 0, 0, Array.Empty<PanelCountDetail>(), TimeSpan.Zero, fallbackWcs);
        }

        // Master unified WCS for the complete mosaic canvas
        var masterWcs = mosaicProject.ComputeMasterWcs() ??
                        activePanels[0].Wcs ??
                        new WcsMatrix(new CelestialCoordinates(180, 30), 1000, 1000, 2.5, 0, 2000, 2000);

        // Taken now: the user may move layers while the rest runs in the background.
        var allPanels = mosaicProject.Panels.ToList();
        int totalPanels = activePanels.Count;
        int completedCount = 0;
        int rawDetectionsSum = 0;

        // Container for detections from each panel: Panel -> list of (local star, sky coordinate)
        var panelDetectionResults = new ConcurrentDictionary<string, List<(AstrophotographyObject Star, CelestialCoordinates Sky)>>();

        // Full-resolution frames are large and a DirectML session is not safe for concurrent runs.
        bool usesNeuralModel = engine != null && engine.Mode != AstroCounter.Core.Inference.DetectionEngineMode.Photometric;
        int maxConcurrency = usesNeuralModel ? 1 : Math.Clamp(Environment.ProcessorCount / 4, 1, 3);
        using var semaphore = new SemaphoreSlim(maxConcurrency);
        var recommendedThresholds = new ConcurrentDictionary<string, float>();

        var tasks = activePanels.Select(async panel =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool isTr = CataloguePlateSolver.UseTurkishLanguage;
                int currentDone = Volatile.Read(ref completedCount);
                progress?.Report(new MosaicCountingProgress(
                    currentDone,
                    totalPanels,
                    Volatile.Read(ref rawDetectionsSum),
                    Volatile.Read(ref rawDetectionsSum),
                    panel.Name,
                    Math.Max(0.05f, (float)currentDone / totalPanels * 0.80f)));

                // Detection runs on the thread pool so the caller (the UI) stays responsive.
                await Task.Run(async () =>
                {
                    string countKey = CountKey(engine?.Mode, config, panel.FilePath, model);
                    var stars = reuse == CountReuse.All || (reuse == CountReuse.Current && panel.CountedStarsKey == countKey) ? panel.CountedStars : null;

                    if (stars == null)
                    {
                        (stars, float recommended, var noise) = await DetectPanelStarsAsync(panel, config, engine, cancellationToken);
                        if (stars != null)
                        {
                            panel.CountedStars = stars;
                            panel.CountedStarsKey = countKey;
                            panel.CountedNoise = noise;
                            panel.DetectedStars ??= stars;
                            recommendedThresholds[panel.Id] = recommended;
                        }
                        else
                        {
                            // No pixel source available: fall back to whatever was detected earlier.
                            stars = panel.DetectedStars ?? Array.Empty<AstrophotographyObject>();
                        }
                    }

                    var panelStars = new List<(AstrophotographyObject Star, CelestialCoordinates Sky)>(stars.Count);
                    var panelWcs = panel.Wcs ?? masterWcs;
                    for (int i = 0; i < stars.Count; i++)
                    {
                        var s = stars[i];
                        // Convert star centroid to celestial equatorial coordinates (RA, Dec)
                        var sky = panelWcs.PixelToEquatorial(s.CenterX, s.CenterY);
                        panelStars.Add((s, sky));
                    }

                    panelDetectionResults[panel.Id] = panelStars;
                    Interlocked.Add(ref rawDetectionsSum, stars.Count);
                }, cancellationToken);

                int completed = Interlocked.Increment(ref completedCount);
                progress?.Report(new MosaicCountingProgress(
                    completed,
                    totalPanels,
                    rawDetectionsSum,
                    rawDetectionsSum,
                    panel.Name,
                    (float)completed / totalPanels * 0.85f));
            }
            finally
            {
                semaphore.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);
        cancellationToken.ThrowIfCancellationRequested();

        // Raised on the caller's context: these setters notify UI listeners.
        foreach (var panel in activePanels)
        {
            if (recommendedThresholds.TryGetValue(panel.Id, out float optimalConf))
            {
                panel.AutoConfidenceThreshold = optimalConf;
            }
        }

        // Step 2: Celestial Coordinate Merging & Deduplication across overlapping panels
        // Uses high-performance spherical angular hash partitioning
        bool tr = CataloguePlateSolver.UseTurkishLanguage;
        progress?.Report(new MosaicCountingProgress(
            totalPanels, totalPanels, rawDetectionsSum, 0,
            tr ? "aynı yıldızlar birleştiriliyor" : "joining the same stars",
            0.90f));

        var projectionWcs = targetWcs ?? masterWcs;

        // Same rule and same panel indexes as the viewer, so each star lands on its own photo.
        // It takes seconds for a large map, so not on the caller's thread.
        var (deduplicatedStars, overlapCount, panelDetails) = await Task.Run(
            () => MergeAndDeduplicate(
                activePanels, allPanels, panelDetectionResults, matchToleranceArcsec,
                allPanels.Count > 1 && !allPanels.Exists(p => p.IsSolved) ? null : projectionWcs,
                equirectangularProjection),
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        stopwatch.Stop();

        progress?.Report(new MosaicCountingProgress(
            totalPanels,
            totalPanels,
            rawDetectionsSum,
            deduplicatedStars.Count,
            tr ? "Tamamlandı" : "Completed",
            1.0f));

        return new MosaicCountingResult(
            deduplicatedStars,
            rawDetectionsSum,
            overlapCount,
            panelDetails,
            stopwatch.Elapsed,
            masterWcs);
    }

    private static async Task<(IReadOnlyList<AstrophotographyObject>? Stars, float Recommended, IReadOnlyList<float>? Noise)> DetectPanelStarsAsync(
        MosaicPanel panel,
        TilingConfig config,
        AstroCounter.Core.Inference.IInferenceEngine? engine,
        CancellationToken cancellationToken)
    {
        bool hasFile = !string.IsNullOrEmpty(panel.FilePath) && File.Exists(panel.FilePath);
        if (engine != null && hasFile)
        {
            var result = await engine.ProcessImageAsync(panel.FilePath!, config, null, cancellationToken);
            return (result.AllObjects, result.RecommendedConfidence, result.NoisePeakSnrs);
        }

        var cached = panel.CachedSkiaBitmap as SKBitmap ?? panel.CachedBitmap as SKBitmap;
        if (cached != null)
        {
            return Measure(cached);
        }

        if (!hasFile) return (null, 0f, null);

        using var bmp = ImagePreprocessor.LoadImage(panel.FilePath!);
        return Measure(bmp);

        (IReadOnlyList<AstrophotographyObject>, float, IReadOnlyList<float>?) Measure(SKBitmap bitmap)
        {
            var found = PhotometricStarFinder.Detect(bitmap, config, null, cancellationToken, panel.IsLossyFormat);
            var noise = found.NoiseIsReliable ? found.NoisePeakSnrs : null;
            return (found.Stars, AutoConfidenceCalculator.ComputeOptimalThreshold(found.Stars, panel.IsLossyFormat, noise), noise);
        }
    }

    /// <summary>
    /// Deduplicates multi-panel star observations within celestial coordinate angular tolerance
    /// and projects unified stars onto the master mosaic canvas coordinate system.
    /// </summary>
    private static (List<AstrophotographyObject> Deduplicated, int OverlapCount, List<PanelCountDetail> Details)
        MergeAndDeduplicate(
            List<MosaicPanel> panels,
            IReadOnlyList<MosaicPanel> allPanels,
            ConcurrentDictionary<string, List<(AstrophotographyObject Star, CelestialCoordinates Sky)>> panelDetections,
            double matchToleranceArcsec,
            WcsMatrix? projectionWcs,
            EquirectangularProjection? equirectangularProjection = null)
    {
        // Two photos of one star disagree by alignment residuals and lens distortion: a pixel or two of either photo.
        // A fixed few arcseconds is far below one pixel of a camera-lens frame, so overlaps were never merged.
        static double PanelTolerance(MosaicPanel p, double baseArcsec)
            => Math.Max(baseArcsec, p.IsSolved && p.Wcs != null ? p.Wcs.PixelScaleArcsec * 2.5 : 0.0);

        double maxToleranceArcsec = panels.Select(p => PanelTolerance(p, matchToleranceArcsec)).DefaultIfEmpty(matchToleranceArcsec).Max();

        // Cells are at least as large as the widest tolerance, so neighbours one cell away cover every match.
        double cellSizeDeg = Math.Max(30.0, maxToleranceArcsec) / 3600.0;
        int totalRaBins = (int)Math.Ceiling(360.0 / cellSizeDeg);
        var skyGrid = new Dictionary<long, List<CelestialStarRecord>>();

        var panelDetails = new List<PanelCountDetail>(panels.Count);
        int overlapCount = 0;
        int nextId = 1;
        var unifiedList = new List<CelestialStarRecord>(panelDetections.Values.Sum(v => v.Count));

        // Deterministic processing order following panel layer stack
        for (int pIdx = 0; pIdx < panels.Count; pIdx++)
        {
            var panel = panels[pIdx];
            if (!panelDetections.TryGetValue(panel.Id, out var detections) || detections.Count == 0)
            {
                panelDetails.Add(new PanelCountDetail(panel.Id, panel.Name, 0, 0));
                continue;
            }

            int panelUnique = 0;
            double panelTolerance = PanelTolerance(panel, matchToleranceArcsec);

            // A lone panel has nothing to merge with, so the caller's WCS is used as given.
            if (!panel.IsSolved && panels.Count > 1)
            {
                // The placeholder WCS says nothing about the sky, so these stars cannot be matched to other panels.
                foreach (var (star, sky) in detections)
                {
                    unifiedList.Add(new CelestialStarRecord(
                        nextId++, sky, star.Confidence, star.Snr, star.ClassName, star.Box.Width,
                        panel.Id, star.CenterX, star.CenterY) { HasSky = false });
                }

                panelDetails.Add(new PanelCountDetail(panel.Id, panel.Name, detections.Count, detections.Count));
                continue;
            }

            for (int i = 0; i < detections.Count; i++)
            {
                var (star, sky) = detections[i];

                double ra = ((sky.RaDegrees % 360.0) + 360.0) % 360.0;
                double dec = Math.Clamp(sky.DecDegrees, -89.9, 89.9);

                int raBin = (int)Math.Floor(ra / cellSizeDeg);
                int decBin = (int)Math.Floor(dec / cellSizeDeg);

                // RA cells shrink towards the poles: widen the RA search by 1/cos(Dec) at the cell edge nearest
                // the pole, and search every RA cell where the neighbourhood touches the pole.
                double edgeDec = Math.Min(90.0, Math.Abs(dec) + (2.0 * cellSizeDeg));
                double cosEdge = Math.Cos(edgeDec * (Math.PI / 180.0));
                int raSteps = cosEdge > 1e-6 ? (int)Math.Ceiling(1.0 / cosEdge) + 1 : totalRaBins;
                bool allRa = (2 * raSteps) + 1 >= totalRaBins;

                // Nearest earlier record from a different photo; one record takes at most one star per photo.
                CelestialStarRecord? match = null;
                double bestDistArcsec = double.MaxValue;

                int raFrom = allRa ? 0 : -raSteps;
                int raTo = allRa ? totalRaBins - 1 : raSteps;
                for (int dRa = raFrom; dRa <= raTo; dRa++)
                {
                    int neighborRa = allRa ? dRa : (raBin + dRa) % totalRaBins;
                    if (neighborRa < 0) neighborRa += totalRaBins;

                    for (int dDec = -1; dDec <= 1; dDec++)
                    {
                        long cellKey = (((long)neighborRa) << 32) ^ ((long)(decBin + dDec) & 0xFFFFFFFFL);
                        if (skyGrid.TryGetValue(cellKey, out var cellStars))
                        {
                            for (int k = 0; k < cellStars.Count; k++)
                            {
                                var existing = cellStars[k];
                                if (existing.PanelIds.Contains(panel.Id)) continue;

                                double distArcsec = sky.AngularDistanceTo(existing.Sky) * 3600.0;
                                double pairTolerance = Math.Max(panelTolerance, existing.ToleranceArcsec);
                                if (distArcsec <= pairTolerance && distArcsec < bestDistArcsec)
                                {
                                    bestDistArcsec = distArcsec;
                                    match = existing;
                                }
                            }
                        }
                    }
                }

                if (match != null)
                {
                    // Duplicate observation in overlap region: merge data
                    overlapCount++;
                    match.ObservationCount++;
                    match.PanelIds.Add(panel.Id);
                    match.Observations.Add(new PanelObservation(panel.Id, star.Confidence));
                    match.MaxConfidence = Math.Max(match.MaxConfidence, star.Confidence);
                    match.MaxSnr = Math.Max(match.MaxSnr, star.Snr);
                }
                else
                {
                    // New unique physical star
                    panelUnique++;
                    var rec = new CelestialStarRecord(
                        nextId++,
                        sky,
                        star.Confidence,
                        star.Snr,
                        star.ClassName,
                        star.Box.Width,
                        panel.Id,
                        star.CenterX,
                        star.CenterY) { ToleranceArcsec = panelTolerance };
                    rec.PanelIds.Add(panel.Id);

                    long myKey = (((long)raBin) << 32) ^ ((long)decBin & 0xFFFFFFFFL);
                    if (!skyGrid.TryGetValue(myKey, out var list))
                    {
                        list = new List<CelestialStarRecord>();
                        skyGrid[myKey] = list;
                    }
                    list.Add(rec);
                    unifiedList.Add(rec);
                }
            }

            panelDetails.Add(new PanelCountDetail(panel.Id, panel.Name, detections.Count, panelUnique));
        }

        // Every star sits on its own photo pixel, wherever the photo is drawn on the canvas.
        var placements = new Dictionary<string, PanelPlacement>(panels.Count);
        for (int pIdx = 0; pIdx < allPanels.Count; pIdx++)
        {
            var p = allPanels[pIdx];
            placements[p.Id] = new PanelPlacement(p, projectionWcs, pIdx);
        }

        // Project deduplicated stars into equirectangular or 2D master canvas coordinates
        var resultObjects = new List<AstrophotographyObject>(unifiedList.Count);
        for (int i = 0; i < unifiedList.Count; i++)
        {
            var u = unifiedList[i];
            double px, py;

            if (equirectangularProjection != null && !u.HasSky)
            {
                // Unsolved panels are not drawn on the sky canvas: keep the star in the count, off-canvas.
                px = -1000.0;
                py = -1000.0;
            }
            else if (equirectangularProjection != null)
            {
                equirectangularProjection.EquatorialToCanvas(u.Sky.RaDegrees, u.Sky.DecDegrees, out px, out py);
            }
            else if (!((placements.TryGetValue(u.FirstPanelId, out var place) && place.ToCanvas(u.LocalX, u.LocalY, out px, out py)) ||
                       (projectionWcs != null && projectionWcs.EquatorialToPixel(u.Sky, out px, out py))))
            {
                continue;
            }

            float size = equirectangularProjection != null
                ? Math.Clamp(u.EstimatedSize * 0.65f, 4.0f, 32.0f)
                : Math.Clamp(u.EstimatedSize, 4.0f, 60.0f);
            resultObjects.Add(new AstrophotographyObject(
                Id: u.Id,
                Box: new BoundingBox((float)(px - (size / 2.0)), (float)(py - (size / 2.0)), size, size),
                Confidence: u.MaxConfidence,
                ClassName: u.ClassName,
                TileOffsetX: 0,
                TileOffsetY: 0,
                Snr: u.MaxSnr,
                RaDegrees: u.HasSky ? u.Sky.RaDegrees : null,
                DecDegrees: u.HasSky ? u.Sky.DecDegrees : null,
                PanelId: u.FirstPanelId
            )
            {
                Observations = u.Observations.Count > 1 ? u.Observations : null,
                PhotoBox = new BoundingBox(
                    (float)(u.LocalX - (u.EstimatedSize / 2.0)), (float)(u.LocalY - (u.EstimatedSize / 2.0)),
                    u.EstimatedSize, u.EstimatedSize),
            });
        }

        return (resultObjects, overlapCount, panelDetails);
    }

    private sealed class CelestialStarRecord
    {
        public int Id { get; }
        public CelestialCoordinates Sky { get; }
        public float MaxConfidence { get; set; }
        public float MaxSnr { get; set; }
        public string ClassName { get; }
        public float EstimatedSize { get; }
        public string FirstPanelId { get; }
        public double LocalX { get; }
        public double LocalY { get; }
        public int ObservationCount { get; set; } = 1;
        public bool HasSky { get; init; } = true;
        public double ToleranceArcsec { get; init; }
        public HashSet<string> PanelIds { get; } = new(StringComparer.Ordinal);
        public List<PanelObservation> Observations { get; } = new();

        public CelestialStarRecord(
            int id,
            CelestialCoordinates sky,
            float confidence,
            float snr,
            string className,
            float estimatedSize,
            string firstPanelId,
            double localX,
            double localY)
        {
            Id = id;
            Sky = sky;
            MaxConfidence = confidence;
            MaxSnr = snr;
            ClassName = className;
            EstimatedSize = estimatedSize;
            FirstPanelId = firstPanelId;
            LocalX = localX;
            LocalY = localY;
            Observations.Add(new PanelObservation(firstPanelId, confidence));
        }
    }
}
