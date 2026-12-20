namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Generic;
using System.Linq;
using AstroCounter.Core.Models;

/// <summary>
/// Represents a scientifically verified optical transient or supernova anomaly candidate.
/// </summary>
public readonly record struct TransientCandidate(
    double Ra,
    double Dec,
    float Flux,
    float Fwhm,
    float Ellipticity,
    bool IsSupernovaCandidate,
    string? HostGalaxyId,
    string AnomalyType);

/// <summary>
/// Scientific Dual-Verification Transient & Anomaly Hunter.
/// Identifies unexplained optical transients, supernovae, novae, and high-SNR anomalies
/// by cross-matching high-confidence detected celestial objects with high-density reference catalogs (Gaia DR3 / Tycho / Hipparcos).
/// Strictly caps candidate anomalies (maximum 1 or 2 per image) to prevent false positives from catalog depth limits.
/// </summary>
public static class TransientAnomalyDetector
{
    /// <summary>The brightness estimate is rough, so stay this far above the catalogue's limit.</summary>
    private const double CompletenessMargin = 1.0;

    private const int MinCalibrationStars = 12;

    /// <summary>
    /// Magnitude of a source of signal-to-noise 1, from the catalogue stars in the frame. Null with too few.
    /// </summary>
    private static double? EstimateZeroPoint(IReadOnlyList<AstrophotographyObject> detections, WcsMatrix wcs, double pixelScaleDeg)
    {
        double radius = Math.Max(pixelScaleDeg * 2.0, 0.003);
        var points = new List<double>();
        foreach (var obj in detections.Where(o => o.Snr >= 6f).OrderByDescending(o => o.Snr).Take(400))
        {
            var sky = wcs.PixelToEquatorial(obj.CenterX, obj.CenterY);
            var stars = GaiaTychoCatalog.QueryRegion(sky.RaDegrees, sky.DecDegrees, radius, GaiaTychoCatalog.CompletenessMagnitude, 1);
            if (stars.Count > 0)
            {
                points.Add(stars[0].Mag + (2.5 * Math.Log10(obj.Snr)));
            }
        }

        if (points.Count < MinCalibrationStars) return null;
        points.Sort();
        return points[points.Count / 2];
    }

    private const double PlanetBeltDegrees = 4.0;

    /// <summary>The core of a galaxy or a bright cluster is itself a bright source without a star catalogue entry.</summary>
    private static bool IsKnownDeepSkyObject(CelestialCoordinates at, double matchRadiusDeg)
    {
        foreach (var o in OpenNgcCatalog.QueryRegion(at.RaDegrees, at.DecDegrees, Math.Max(0.2, matchRadiusDeg), 12.0, 200))
        {
            double core = Math.Max(matchRadiusDeg, o.MajorAxisArcmin * 0.04 / 60.0);
            if (at.AngularDistanceTo(o.Coordinates) <= core) return true;
        }

        return false;
    }

    /// <summary>
    /// A star of the same brightness a little further off is the better explanation: the lens, not the sky, moved it.
    /// </summary>
    private static bool IsDisplacedStar(CelestialCoordinates at, double? magnitude, double matchRadiusDeg)
        => magnitude is { } m && GaiaTychoCatalog.QueryRegion(at.RaDegrees, at.DecDegrees, matchRadiusDeg * 3.0, m + 1.5, 50).Any(s => s.Mag > m - 1.5);

    private static double EclipticLatitude(CelestialCoordinates at)
    {
        const double rad = Math.PI / 180.0, tilt = 23.4393 * rad;
        double ra = at.RaDegrees * rad, dec = at.DecDegrees * rad;
        return Math.Asin((Math.Sin(dec) * Math.Cos(tilt)) - (Math.Cos(dec) * Math.Sin(tilt) * Math.Sin(ra))) / rad;
    }

    public static List<AstrophotographyObject> DetectAnomalies(
        IReadOnlyList<AstrophotographyObject> detections,
        WcsMatrix wcs,
        int imageWidth,
        int imageHeight,
        float minSnr = 7.5f,
        float minConfidence = 0.65f,
        int maxAnomalies = 2,
        bool requireCalibration = false)
    {
        if (detections == null || detections.Count == 0 || wcs == null)
        {
            return detections != null ? new List<AstrophotographyObject>(detections) : new List<AstrophotographyObject>();
        }

        double fovDeg = Math.Max(wcs.FovWidthDegrees, wcs.FovHeightDegrees);
        double pixelScaleDeg = fovDeg / Math.Max(Math.Max(imageWidth, imageHeight), 100);
        double imgDiag = Math.Sqrt(((double)imageWidth * imageWidth) + ((double)imageHeight * imageHeight));
        double cx = imageWidth / 2.0;
        double cy = imageHeight / 2.0;

        // Without knowing how bright a source is, "not in the catalogue" means nothing: every frame that reaches
        // fainter than the catalogue is full of such stars.
        double? zeroPoint = EstimateZeroPoint(detections, wcs, pixelScaleDeg);
        if (zeroPoint == null && requireCalibration)
        {
            return new List<AstrophotographyObject>(detections);
        }

        // Store candidate indices and their anomaly metadata
        var candidateList = new List<(int Index, float Score, string AnomalyType, bool MaybePlanet)>();

        for (int i = 0; i < detections.Count; i++)
        {
            var obj = detections[i];

            // Optical quality check: High SNR, authentic celestial source, safely inside optical active area (margin > 25px)
            if (obj.Snr >= minSnr && obj.Confidence >= minConfidence &&
                obj.CenterX > 25 && obj.CenterX < imageWidth - 25 &&
                obj.CenterY > 25 && obj.CenterY < imageHeight - 25)
            {
                // Pass 1: PSF Morphology Validation (Eliminates single-pixel cosmic ray spikes and elongated satellite streaks)
                float boxW = Math.Max(0.5f, obj.Box.Width);
                float boxH = Math.Max(0.5f, obj.Box.Height);
                float estimatedFwhm = (boxW + boxH) * 0.42f;
                float ellipticity = 1.0f - (Math.Min(boxW, boxH) / Math.Max(boxW, boxH));

                // Hot pixels and cosmic rays have FWHM < 1.1px; streaks have ellipticity > 0.45
                if (estimatedFwhm < 1.15f || ellipticity > 0.45f)
                {
                    continue;
                }

                double? magnitude = zeroPoint - (2.5 * Math.Log10(obj.Snr));
                if (magnitude > GaiaTychoCatalog.CompletenessMagnitude - CompletenessMargin)
                {
                    continue;
                }

                // A star far fainter than the source is a chance neighbour, not its explanation.
                double faintestMatch = (magnitude ?? 12.0) + 2.5;

                // Radial distance from optical center for adaptive distortion tolerance
                double dx = obj.CenterX - cx;
                double dy = obj.CenterY - cy;
                double rNorm = Math.Sqrt((dx * dx) + (dy * dy)) / Math.Max(1.0, 0.5 * imgDiag);

                // Adaptive match radius: expands gracefully towards lens corners to absorb residual lens distortion
                // For prominent/bright stars, expand radius significantly to avoid false anomaly alarms from residual distortion
                bool isProminent = obj.Confidence >= 0.80f || obj.ClassName == "bright_star";
                double effRadiusMult = isProminent ? 4.5 : (2.8 + (3.5 * rNorm));
                double matchRadiusDeg = Math.Max(pixelScaleDeg * effRadiusMult, 0.010);

                var eq = wcs.PixelToEquatorial(obj.CenterX, obj.CenterY);

                // 1. Query Gaia / Tycho high-density stellar catalog
                var nearbyStars = GaiaTychoCatalog.QueryRegion(
                    eq.RaDegrees,
                    eq.DecDegrees,
                    radiusDeg: matchRadiusDeg,
                    maxMag: faintestMatch,
                    maxResults: 500);

                bool hasCatalogStar = false;
                if (nearbyStars.Count > 0)
                {
                    foreach (var s in nearbyStars)
                    {
                        double distDeg = eq.AngularDistanceTo(new CelestialCoordinates(s.RaDeg, s.DecDeg));
                        if (distDeg <= matchRadiusDeg)
                        {
                            hasCatalogStar = true;
                            break;
                        }
                    }
                }

                // 2. Query Hipparcos catalogue fallback
                if (!hasCatalogStar)
                {
                    var hipStars = HipparcosCatalog.QueryRegion(
                        eq.RaDegrees,
                        eq.DecDegrees,
                        radiusDeg: matchRadiusDeg,
                        maxMag: faintestMatch,
                        maxResults: 500);

                    foreach (var s in hipStars)
                    {
                        double distDeg = eq.AngularDistanceTo(new CelestialCoordinates(s.RaDeg, s.DecDeg));
                        if (distDeg <= matchRadiusDeg)
                        {
                            hasCatalogStar = true;
                            break;
                        }
                    }
                }

                if (!hasCatalogStar && !IsKnownDeepSkyObject(eq, matchRadiusDeg) && !IsDisplacedStar(eq, magnitude, matchRadiusDeg))
                {
                    // No known catalog star exists at this location: ANOMALY CANDIDATE!
                    string anomalyType = CataloguePlateSolver.UseTurkishLanguage ? "Optik Transient / Bilinmeyen Cisim" : "Optical Transient / Uncataloged Source";

                    // Right on a star that should be much fainter: that star has most likely brightened.
                    if (GaiaTychoCatalog.QueryRegion(eq.RaDegrees, eq.DecDegrees, Math.Max(pixelScaleDeg * 1.5, 0.002), 12.0, 1).Count > 0)
                    {
                        anomalyType = CataloguePlateSolver.UseTurkishLanguage ? "Parlaklığı değişen yıldız olabilir" : "Possibly a variable star";
                    }

                    // Planets and bright asteroids are in no star catalogue and keep to the ecliptic.
                    bool nearEcliptic = Math.Abs(EclipticLatitude(eq)) <= PlanetBeltDegrees;
                    if (nearEcliptic)
                    {
                        anomalyType = CataloguePlateSolver.UseTurkishLanguage ? "Gezegen ya da asteroit olabilir" : "Possibly a planet or asteroid";
                    }

                    // Check if located in proximity to a known galaxy
                    foreach (var target in CataloguePlateSolver.KnownCatalogues)
                    {
                        if (target.Id.StartsWith("M") || target.Id.StartsWith("NGC"))
                        {
                            double distDeg = eq.AngularDistanceTo(new CelestialCoordinates(target.Coordinates.RaDegrees, target.Coordinates.DecDegrees));
                            if (distDeg <= (target.TypicalFovDegrees * 0.5))
                            {
                                anomalyType = CataloguePlateSolver.UseTurkishLanguage
                                    ? $"Süpernova Adayı ({target.Id})"
                                    : $"Supernova Candidate ({target.Id})";
                                nearEcliptic = false;
                                break;
                            }
                        }
                    }

                    float score = obj.Snr * obj.Confidence;
                    candidateList.Add((i, score, anomalyType, nearEcliptic));
                }
            }
        }

        // Strictly take at most maxAnomalies (1 or 2 max) highest-significance candidates
        var topCandidates = candidateList
            .OrderBy(c => c.MaybePlanet)
            .ThenByDescending(c => c.Score)
            .Take(maxAnomalies)
            .ToDictionary(c => c.Index, c => c.AnomalyType);

        var result = new List<AstrophotographyObject>(detections.Count);
        for (int i = 0; i < detections.Count; i++)
        {
            var obj = detections[i];
            if (topCandidates.TryGetValue(i, out var aType))
            {
                result.Add(obj with
                {
                    IsAnomaly = true,
                    AnomalyType = aType
                });
            }
            else
            {
                result.Add(obj);
            }
        }

        return result;
    }
}
