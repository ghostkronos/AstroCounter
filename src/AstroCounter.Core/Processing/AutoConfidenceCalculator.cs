namespace AstroCounter.Core.Processing;

using System;
using System.Collections.Generic;
using System.Linq;
using AstroCounter.Core.Models;

/// <summary>
/// Picks the sensitivity for a picture: the faintest limit at which nearly everything counted is a real star.
/// </summary>
public static class AutoConfidenceCalculator
{
    /// <summary>Share of the count that may be noise at the automatic setting.</summary>
    public const float TargetFalseShare = 0.02f;

    /// <summary>With no usable noise measurement: noise peaks above this are practically absent.</summary>
    private const float FallbackSnr = 6.0f;

    /// <param name="noisePeakSnrs">Peaks found in the negative picture, or null when that was not measured.</param>
    public static float ComputeOptimalThreshold(
        IReadOnlyList<AstrophotographyObject> objects,
        bool isCompressedFormat,
        IReadOnlyList<float>? noisePeakSnrs = null)
    {
        if (noisePeakSnrs == null || objects == null || objects.Count == 0)
        {
            return ToThreshold(FallbackSnr);
        }

        var found = objects.Select(o => o.Snr).OrderByDescending(s => s).ToArray();
        var noise = noisePeakSnrs.OrderByDescending(s => s).ToArray();

        // From bright to faint: keep going while the noise stays a small share of the count.
        float best = 20f;
        bool any = false;
        int f = 0, n = 0;
        for (float snr = 20f; snr >= 3.0f; snr -= 0.1f)
        {
            while (f < found.Length && found[f] >= snr) f++;
            while (n < noise.Length && noise[n] >= snr) n++;

            // One noise peak is allowed: a picture with few stars would otherwise never get past it.
            if (n > Math.Max(1f, f * TargetFalseShare)) break;
            best = snr;
            any = true;
        }

        return ToThreshold(any ? best : 20f);
    }

    /// <summary>How many of the objects at or above <paramref name="minConfidence"/> are expected to be noise.</summary>
    public static int EstimateFalseCount(IReadOnlyList<float> noisePeakSnrs, float minConfidence)
    {
        float snr = ConfidenceClassifier.EstimateEquivalentSnrSigma(minConfidence);
        return noisePeakSnrs.Count(s => s >= snr);
    }

    private static float ToThreshold(float snr)
        => MathF.Ceiling(ConfidenceClassifier.ConfidenceFromSnr(snr) * 100f) / 100f;
}
