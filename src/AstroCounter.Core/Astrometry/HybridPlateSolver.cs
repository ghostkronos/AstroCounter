namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AstroCounter.Core.Models;

public class HybridPlateSolver : IPlateSolver
{
    public string SolverName => "Hibrit Astrometri Motoru (ASTAP & Yıldız Üçgen RANSAC)";

    private readonly AstapPlateSolver _astapSolver = new();
    private readonly StarPatternPlateSolver _starPatternSolver = new();
    private readonly CataloguePlateSolver _catalogueSolver = new();

    /// <summary>Enables the dense full-field catalog lock (TPS) after a successful star-pattern solve.</summary>
    public bool EnableCatalogLock { get; set; } = true;

    public async Task<PlateSolvingResult> SolveAsync(
        string imagePath,
        int imageWidth,
        int imageHeight,
        IReadOnlyList<AstrophotographyObject>? detectedStars = null,
        CancellationToken cancellationToken = default,
        CelestialCoordinates? hintCoordinates = null)
    {
        // 1. Try ASTAP if locally installed
        if (AstapPlateSolver.FindAstapExecutable() != null)
        {
            var astapResult = await _astapSolver.SolveAsync(imagePath, imageWidth, imageHeight, detectedStars, cancellationToken, hintCoordinates);
            if (astapResult.IsSuccess)
            {
                return await ApplyCatalogLockAsync(astapResult, imagePath, detectedStars, cancellationToken);
            }
        }

        // 2. True Star-Position & Triangle-Geometry RANSAC Solver (works regardless of filename)
        var patternResult = await _starPatternSolver.SolveAsync(imagePath, imageWidth, imageHeight, detectedStars, cancellationToken, hintCoordinates);
        if (patternResult.IsSuccess)
        {
            return await ApplyCatalogLockAsync(patternResult, imagePath, detectedStars, cancellationToken);
        }

        // 3. File name clue. It is only a guess, so it never becomes a solution: no coordinates, no anomalies.
        var catResult = await _catalogueSolver.SolveAsync(imagePath, imageWidth, imageHeight, detectedStars, cancellationToken, hintCoordinates);
        if (catResult.EstimatedTarget is { } guess)
        {
            string reason = CataloguePlateSolver.UseTurkishLanguage
                ? $"Tahmini: dosya adına göre bu {guess} olabilir, ancak yıldız deseni doğrulamadı. Koordinat ve anomali üretilmedi."
                : $"Estimate: the file name suggests {guess}, but the star pattern did not confirm it. No coordinates or anomalies were produced.";
            return PlateSolvingResult.Failed(reason, catResult.SolvedTime, diagnosticReason: reason) with { EstimatedTarget = guess };
        }
        return catResult;
    }

    /// <summary>
    /// Locks the solution onto hundreds of catalog stars across the whole frame (lens distortion included),
    /// so every star in the photo sits exactly on its catalog position - in 2D and on the 3D celestial dome.
    /// </summary>
    private async Task<PlateSolvingResult> ApplyCatalogLockAsync(
        PlateSolvingResult result, string imagePath, IReadOnlyList<AstrophotographyObject>? detectedStars, CancellationToken ct)
    {
        if (!EnableCatalogLock || result.Wcs == null || string.IsNullOrWhiteSpace(imagePath))
        {
            return result;
        }

        var (refined, report) = await Task.Run(() =>
        {
            var w = CatalogLockRefiner.Refine(imagePath, result.Wcs, out var rep, ct);
            return (w, rep);
        }, ct);

        bool tr = CataloguePlateSolver.UseTurkishLanguage;
        var whole = await Task.Run(() => LockWholeFrame(imagePath, refined, result.Wcs, detectedStars, ct), ct);
        if (whole is { Pairs: 0 })
        {
            // The place is right, but every correction put the stars further off.
            return result;
        }

        if (whole is { } locked && locked.Pairs > (report?.MatchedStars ?? 0))
        {
            return result with
            {
                Wcs = locked.Wcs,
                MatchedStarCount = Math.Max(result.MatchedStarCount, locked.Pairs),
                Message = result.Message + (tr
                    ? $" Katalog kilidi: {locked.Pairs} yıldız tüm kareye oturtuldu (tipik sapma {locked.MedianError:F2} px)."
                    : $" Catalog lock: {locked.Pairs} stars locked across the frame (typical residual {locked.MedianError:F2} px)."),
            };
        }

        if (report == null || ReferenceEquals(refined, result.Wcs))
        {
            return result;
        }

        string lockMsg = tr
            ? $" Katalog kilidi: {report.MatchedStars} yıldız tüm kareye oturtuldu (sapma {report.RmsBeforePixels:F1} px → {report.RmsAfterPixels:F2} px, maks. lens düzeltmesi {report.MaxCorrectionPixels:F0} px)."
            : $" Catalog lock: {report.MatchedStars} stars locked across the frame (residual {report.RmsBeforePixels:F1} px → {report.RmsAfterPixels:F2} px, max lens correction {report.MaxCorrectionPixels:F0} px).";

        return result with
        {
            Wcs = refined,
            MatchedStarCount = Math.Max(result.MatchedStarCount, report.MatchedStars),
            Message = result.Message + lockMsg,
        };
    }

    /// <summary>
    /// Locks the photo from the refined and the plain solution. A wide lens may be a fisheye, whose corners no
    /// correction of a straight lens reaches, and a solution from a few stars may be too far off at the edge to start
    /// from; then the lens is learnt anew from the middle outwards. What agrees best with the stars from the middle to
    /// the corners wins. That may be the plain solution itself, returned with no pairs; null keeps the refined one.
    /// </summary>
    private static (WcsMatrix Wcs, int Pairs, double MedianError)? LockWholeFrame(
        string imagePath, WcsMatrix refined, WcsMatrix plain, IReadOnlyList<AstrophotographyObject>? detected, CancellationToken ct)
    {
        var stars = detected is { Count: >= WholeFrameLock.MinPairs } ? detected : WholeFrameLock.Detect(imagePath, plain.ImageWidth, plain.ImageHeight, ct);
        if (stars.Count < WholeFrameLock.MinPairs) return null;

        double half = Math.Sqrt(((double)plain.ImageWidth * plain.ImageWidth) + ((double)plain.ImageHeight * plain.ImageHeight)) / 2;
        bool wide = half * plain.PixelScaleArcsec / 3600.0 > WideLensDegrees;
        List<List<StarPatternPlateSolver.DetectedStar>>? bright = null;
        foreach (double loosen in new[] { 1.0, 3.0 })
        {
            var locks = new List<(WcsMatrix Wcs, int Pairs, double MedianError)>();
            foreach (bool bySize in new[] { false, true })
            {
                if ((WholeFrameLock.Refine(imagePath, refined, stars, ct, loosen, bySize)
                    ?? (ReferenceEquals(refined, plain) ? null : WholeFrameLock.Refine(imagePath, plain, stars, ct, loosen, bySize))) is not { } first) continue;
                locks.Add(first);
                break;
            }

            if (locks.Count == 0 || wide)
            {
                bright ??= StarPatternPlateSolver.ExtractCandidateStarSets(imagePath, plain.ImageWidth, plain.ImageHeight, null, 300);
                var middle = locks.Count > 0 ? locks[0].Wcs : plain;
                foreach (var projection in wide ? new[] { SkyProjection.Rectilinear, SkyProjection.Fisheye } : [SkyProjection.Rectilinear])
                {
                    var start = middle.WithProjection(projection);
                    foreach (var set in bright)
                    {
                        if (SkyPatternFinder.Grow(set.Select(s => (s.X, s.Y)).ToArray(), start) is not { } grown) continue;
                        if (WholeFrameLock.Refine(imagePath, grown, stars, ct, loosen) is not { } other) continue;
                        locks.Add(other);
                        break;
                    }
                }
            }

            if (locks.Count == 0) continue;

            // Most lenses are straight, so a fisheye has to be clearly better.
            double Agreement(WcsMatrix w) => WholeFrameLock.Agreement(w, stars, loosen) - (w.Projection == SkyProjection.Fisheye ? 0.02 : 0);
            var (best, agreement) = locks.Select(l => (l, Agreement(l.Wcs))).MaxBy(l => l.Item2);
            double before = Agreement(plain);
            if (agreement > before && (ReferenceEquals(refined, plain) || agreement > Agreement(refined))) return best;
            if (loosen > 1) return ReferenceEquals(refined, plain) || Agreement(refined) > before ? null : (plain, 0, 0);
        }

        return null;
    }

    /// <summary>From here to the corner, straight and fisheye lenses differ by more than a correction can take up.</summary>
    private const double WideLensDegrees = 30.0;
}
