namespace AstroCounter.Tests;

using System.Collections.Generic;
using System.Linq;
using AstroCounter.Core.Models;
using AstroCounter.Core.Processing;
using Xunit;

public class AutoConfidenceTests
{
    private static List<AstrophotographyObject> WithSnr(params (int Count, float Snr)[] groups)
        => groups.SelectMany(g => Enumerable.Range(0, g.Count).Select(i =>
            new AstrophotographyObject(i + 1, new BoundingBox(i * 10, 10, 6, 6), ConfidenceClassifier.ConfidenceFromSnr(g.Snr), Snr: g.Snr))).ToList();

    [Fact]
    public void ComputeOptimalThreshold_NoiseUnknown_AsksForAClearSignal()
    {
        Assert.Equal(0.56f, AutoConfidenceCalculator.ComputeOptimalThreshold(new List<AstrophotographyObject>(), isCompressedFormat: false), 2);
        Assert.Equal(0.56f, AutoConfidenceCalculator.ComputeOptimalThreshold(WithSnr((50, 8f)), isCompressedFormat: true), 2);
    }

    [Fact]
    public void ComputeOptimalThreshold_CleanPicture_GoesDownToTheFaintestStars()
    {
        float threshold = AutoConfidenceCalculator.ComputeOptimalThreshold(WithSnr((40, 3.5f), (20, 8f)), false, new float[] { 2.6f, 2.7f });
        Assert.InRange(threshold, 0.25f, 0.31f);
    }

    [Fact]
    public void ComputeOptimalThreshold_StopsWhereNoiseBegins()
    {
        var noise = Enumerable.Range(0, 60).Select(i => 3f + (i * 0.02f)).ToArray(); // up to 4.2
        float threshold = AutoConfidenceCalculator.ComputeOptimalThreshold(WithSnr((60, 3.5f), (100, 8f)), false, noise);
        Assert.InRange(ConfidenceClassifier.EstimateEquivalentSnrSigma(threshold), 4.1f, 4.4f);
    }

    [Fact]
    public void ComputeOptimalThreshold_CompressedJpeg_AdaptsToHigherThreshold()
    {
        // Simulate noisy compressed JPEG: heavy noise surge below 3.5 sigma
        var objects = new List<AstrophotographyObject>();
        int id = 1;

        // Heavy noise surge (JPG block artifacts)
        for (int i = 0; i < 80; i++)
        {
            objects.Add(new AstrophotographyObject(id++, new BoundingBox(i * 5, 10, 3, 3), 0.15f, Snr: 1.5f + (i % 5 * 0.3f)));
        }

        // Some bright stars
        for (int i = 0; i < 15; i++)
        {
            objects.Add(new AstrophotographyObject(id++, new BoundingBox(i * 20, 100, 10, 10), 0.85f, Snr: 7.0f + i));
        }

        float optimalThreshold = AutoConfidenceCalculator.ComputeOptimalThreshold(objects, isCompressedFormat: true);

        // Should adapt to higher threshold to reject JPEG compression noise (> 0.25)
        Assert.True(optimalThreshold >= 0.25f, $"Expected threshold >= 0.25 for noisy JPEG, but got {optimalThreshold}");
    }
}

