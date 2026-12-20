namespace AstroCounter.Core.Processing;

using System;
using System.Collections.Generic;
using System.Linq;
using AstroCounter.Core.Models;

/// <summary>
/// Scientific Photometry and Deep Learning (YOLO) Fusion Engine.
/// Fuses high-sensitivity linear DAOStarFinder photometric extraction (for clear prominent stars)
/// with morphological deep learning (for subtle, borderline faint sources that resemble noise).
/// </summary>
public static class FusionDetectionEngine
{
    /// <summary>
    /// Fuses photometric detections with deep learning YOLO detections.
    /// Photometry reliably anchors prominent and definite stars.
    /// AI reliably detects faint, subtle, borderline objects that thresholding overlooks.
    /// Common detections receive a synergy confidence boost.
    /// </summary>
    public static List<AstrophotographyObject> FuseDetections(
        List<AstrophotographyObject> photometricStars,
        List<AstrophotographyObject>? yoloDetections,
        float matchDistancePx = 14f,
        bool isCompressedFormat = false)
    {
        if (yoloDetections == null || yoloDetections.Count == 0)
        {
            // Pure photometric fallback
            var standaloneList = new List<AstrophotographyObject>(photometricStars.Count);
            int sid = 1;
            foreach (var p in photometricStars)
            {
                standaloneList.Add(p with { Id = sid++ });
            }
            return standaloneList;
        }

        var matchedYoloIndices = new HashSet<int>();
        var fusedResults = new List<AstrophotographyObject>(photometricStars.Count + yoloDetections.Count);
        int id = 1;
        float matchDistSq = matchDistancePx * matchDistancePx;

        // Only boxes in the neighbouring cells can be close enough; comparing all with all took a second.
        var yoloGrid = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < yoloDetections.Count; i++)
        {
            var key = ((int)MathF.Floor(yoloDetections[i].CenterX / matchDistancePx), (int)MathF.Floor(yoloDetections[i].CenterY / matchDistancePx));
            if (!yoloGrid.TryGetValue(key, out var cell)) yoloGrid[key] = cell = new List<int>();
            cell.Add(i);
        }

        // Step 1: Photometry anchors prominent stars, corroborated by AI
        foreach (var photo in photometricStars)
        {
            int bestYoloIdx = -1;
            float bestDistSq = float.MaxValue;

            int cellX = (int)MathF.Floor(photo.CenterX / matchDistancePx), cellY = (int)MathF.Floor(photo.CenterY / matchDistancePx);
            for (int k = 0; k < 9; k++)
            {
                if (!yoloGrid.TryGetValue((cellX + (k % 3) - 1, cellY + (k / 3) - 1), out var cell)) continue;
                foreach (int i in cell)
                {
                    float dx = photo.CenterX - yoloDetections[i].CenterX;
                    float dy = photo.CenterY - yoloDetections[i].CenterY;
                    float distSq = (dx * dx) + (dy * dy);
                    if (distSq <= matchDistSq && (distSq < bestDistSq || (distSq == bestDistSq && i < bestYoloIdx)))
                    {
                        bestDistSq = distSq;
                        bestYoloIdx = i;
                    }
                }
            }

            if (bestYoloIdx >= 0)
            {
                // Corroborated by both Photometry and AI: High confidence genuine astronomical source
                matchedYoloIndices.Add(bestYoloIdx);
                var matchedYolo = yoloDetections[bestYoloIdx];

                // The measured signal decides the confidence. Agreement of the model is no extra light, and a
                // bonus for it used to move noise peaks up into the "medium" tier.
                float fusedConf = photo.Snr > 0f
                    ? photo.Confidence
                    : Math.Max(photo.Confidence, matchedYolo.Confidence);

                string finalClass = (matchedYolo.ClassName == "galaxy" || matchedYolo.ClassName == "nebula")
                    ? matchedYolo.ClassName
                    : photo.ClassName;

                fusedResults.Add(photo with
                {
                    Id = id++,
                    Confidence = fusedConf,
                    ClassName = finalClass,
                    Snr = photo.Snr > 0f ? photo.Snr : matchedYolo.Snr
                });
            }
            else
            {
                // Hot pixel / sensor noise rejection: if SNR < 2.5 sigma and AI did not corroborate, discard
                if (photo.Snr < 2.5f)
                {
                    continue;
                }

                // Definite photometric star (not matched by AI):
                // Photometry is authoritative on clear, prominent, definite stars
                fusedResults.Add(photo with { Id = id++ });
            }
        }

        // Grid of every photometric star (kept or not), to recognise a second AI box on the same star.
        var photoGrid = new Dictionary<(int, int), List<int>>();
        for (int p = 0; p < photometricStars.Count; p++)
        {
            var key = ((int)MathF.Floor(photometricStars[p].CenterX / matchDistancePx), (int)MathF.Floor(photometricStars[p].CenterY / matchDistancePx));
            if (!photoGrid.TryGetValue(key, out var cell)) photoGrid[key] = cell = new List<int>();
            cell.Add(p);
        }

        bool NearPhotometricStar(AstrophotographyObject box)
        {
            int gx = (int)MathF.Floor(box.CenterX / matchDistancePx);
            int gy = (int)MathF.Floor(box.CenterY / matchDistancePx);
            for (int ox = -1; ox <= 1; ox++)
            {
                for (int oy = -1; oy <= 1; oy++)
                {
                    if (!photoGrid.TryGetValue((gx + ox, gy + oy), out var cell)) continue;
                    foreach (int p in cell)
                    {
                        float dx = photometricStars[p].CenterX - box.CenterX;
                        float dy = photometricStars[p].CenterY - box.CenterY;
                        if ((dx * dx) + (dy * dy) <= matchDistSq) return true;
                    }
                }
            }

            return false;
        }

        // Step 2: Add AI-detected subtle / faint objects that Photometry missed
        // AI specializes in subtle, borderline faint sources that resemble noise
        for (int i = 0; i < yoloDetections.Count; i++)
        {
            if (matchedYoloIndices.Contains(i)) continue;

            var yolo = yoloDetections[i];

            // A halo box or a tile-seam duplicate sitting on a star photometry already has.
            if (NearPhotometricStar(yolo)) continue;

            // Measured, but too weak for photometry to call it a source: a "star" here is a guess, so it stays a
            // candidate. Galaxies and nebulae are wide and faint, which is what the model is for.
            if (yolo.Snr > 0f)
            {
                bool extended = yolo.ClassName is "galaxy" or "nebula";
                if (yolo.Snr < 2.8f || (isCompressedFormat && yolo.Confidence < 0.35f)) continue;
                float limit = extended ? ConfidenceClassifier.ConfidenceFromSnr(yolo.Snr) : 0.24f;
                fusedResults.Add(yolo with { Id = id++, Confidence = Math.Min(yolo.Confidence, limit) });
                continue;
            }

            if (isCompressedFormat)
            {
                // On lossy compressed formats (JPG/WebP), uncorroborated AI boxes on DCT ringing/blocking
                // must have genuine morphological confidence and photometric SNR above the compression floor.
                if (yolo.Confidence < 0.35f || (yolo.Snr > 0f && yolo.Snr < 2.8f))
                {
                    continue;
                }

                fusedResults.Add(yolo with
                {
                    Id = id++,
                    Snr = yolo.Snr > 0f ? yolo.Snr : 3.0f
                });
            }
            else
            {
                if (yolo.Snr > 0f && yolo.Snr < 1.8f && yolo.Confidence < 0.35f)
                {
                    continue;
                }

                // Lift plausible faint AI detections to the visible tier; YOLO runs down to 0.02, and those
                // near-zero scores are noise that must stay below any threshold the user picks.
                bool plausible = yolo.Confidence >= 0.15f && (yolo.Snr <= 0f || yolo.Snr >= 2.5f);
                float effectiveConf = plausible ? Math.Max(yolo.Confidence, 0.25f) : yolo.Confidence;
                fusedResults.Add(yolo with
                {
                    Id = id++,
                    Confidence = effectiveConf,
                    Snr = yolo.Snr > 0 ? yolo.Snr : 4.5f
                });
            }
        }

        return fusedResults.OrderByDescending(o => o.Confidence).ToList();
    }
}
