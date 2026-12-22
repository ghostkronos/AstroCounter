namespace AstroCounter.Core.Library;

using System;

/// <summary>What is drawn over the sky and the photos.</summary>
[Flags]
public enum SkyLayers
{
    None = 0,
    Constellations = 1,
    ConstellationNames = 2,
    Grid = 4,
    Stars = 8,
    StarNames = 16,
    Galaxies = 32,
    Nebulae = 64,
    Clusters = 128,
    /// <summary>The counted stars, each in a square.</summary>
    Counted = 256,
    /// <summary>How sure the count is of each one.</summary>
    Certainty = 512,
    /// <summary>The counted stars show by themselves while the count is worked on.</summary>
    CountedOnCountTab = 1024,

    DeepSky = Galaxies | Nebulae | Clusters,
    Usual = Constellations | ConstellationNames | Stars | StarNames | DeepSky | CountedOnCountTab,
}
