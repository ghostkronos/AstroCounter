namespace AstroCounter.Core.Processing;

using AstroCounter.Core.Models;

public record TierSummary(
    int TotalCount,
    int Tier1HighCount,
    int Tier2MediumCount,
    int Tier3LowCount,
    int NoiseCount,
    float AverageConfidence
);

/// <summary>
/// Provides classification and statistical binning logic for astronomical detection candidates.
/// </summary>
public static class ConfidenceClassifier
{
    public static TierSummary Summarize(IEnumerable<AstrophotographyObject> objects)
    {
        var list = objects.ToList();
        if (list.Count == 0)
        {
            return new TierSummary(0, 0, 0, 0, 0, 0f);
        }

        int tier1 = 0;
        int tier2 = 0;
        int tier3 = 0;
        int noise = 0;
        float sumConf = 0f;

        foreach (var obj in list)
        {
            sumConf += obj.Confidence;
            switch (obj.Tier)
            {
                case ConfidenceTier.Tier1_High:
                    tier1++;
                    break;
                case ConfidenceTier.Tier2_Medium:
                    tier2++;
                    break;
                case ConfidenceTier.Tier3_Low:
                    tier3++;
                    break;
                case ConfidenceTier.FilteredNoise:
                    noise++;
                    break;
            }
        }

        return new TierSummary(
            TotalCount: list.Count,
            Tier1HighCount: tier1,
            Tier2MediumCount: tier2,
            Tier3LowCount: tier3,
            NoiseCount: noise,
            AverageConfidence: sumConf / list.Count
        );
    }

    /// <summary>
    /// The one scale behind every confidence shown: a measured signal-to-noise ratio of 3 gives 0.25, 5 gives
    /// 0.50 and 10 gives 0.80, so the tier names (3-5, 5-10, above 10 sigma) state what was measured.
    /// </summary>
    public static float ConfidenceFromSnr(float snr)
    {
        if (!(snr > 0f)) return 0f;
        if (snr < 3f) return snr / 3f * 0.25f;
        if (snr < 5f) return 0.25f + ((snr - 3f) / 2f * 0.25f);
        if (snr < 10f) return 0.50f + ((snr - 5f) / 5f * 0.30f);
        return 1f - (2f / snr); // keeps rising, so brighter stars still rank higher
    }

    /// <summary>Inverse of <see cref="ConfidenceFromSnr"/>.</summary>
    public static float EstimateEquivalentSnrSigma(float confidence)
    {
        if (confidence <= 0f) return 0f;
        if (confidence < 0.25f) return confidence / 0.25f * 3f;
        if (confidence < 0.50f) return 3f + ((confidence - 0.25f) / 0.25f * 2f);
        if (confidence < 0.80f) return 5f + ((confidence - 0.50f) / 0.30f * 5f);
        return 2f / Math.Max(0.002f, 1f - confidence);
    }
}
