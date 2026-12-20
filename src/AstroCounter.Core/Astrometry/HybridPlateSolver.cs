namespace AstroCounter.Core.Astrometry;

using System.Collections.Generic;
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
        var whole = await Task.Run(
            () => WholeFrameLock.Refine(imagePath, refined, detectedStars, ct) ?? WholeFrameLock.Refine(imagePath, result.Wcs, detectedStars, ct), ct);
        if (whole is { } locked && locked.Pairs > (report?.MatchedStars ?? 0))
        {
            return result with
            {
                Wcs = locked.Wcs,
                MatchedStarCount = System.Math.Max(result.MatchedStarCount, locked.Pairs),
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
            MatchedStarCount = System.Math.Max(result.MatchedStarCount, report.MatchedStars),
            Message = result.Message + lockMsg,
        };
    }
}
