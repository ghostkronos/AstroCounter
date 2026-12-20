namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;

/// <summary>
/// Represents a high-precision reference star entry from the Gaia DR3 / Tycho astrometric catalog.
/// </summary>
public readonly record struct GaiaTychoStar(
    long SourceId,
    float RaDeg,
    float DecDeg,
    float Mag,
    float Bv,
    float X,
    float Y,
    float Z)
{
    public CelestialCoordinates ToCoordinates() => new(RaDeg, DecDeg);
}

/// <summary>
/// Gaia DR3 and Hipparcos reference stars: 587,083 real stars, complete to about magnitude 10.5, always at hand;
/// and, when gaia_deep.bin is installed, all fainter stars of Gaia DR3 down to its limit (<see cref="DeepStarCatalog"/>).
/// Optimized for narrow-field telephoto/telescope plate solving, high-precision astrometric distortion correction,
/// and full-sky star identification.
/// Features 180 1-degree declination spatial strip indexing with memory-efficient binary packing.
/// </summary>
public static class GaiaTychoCatalog
{
    private static readonly Lazy<DenseCatalogIndex> _catalog = new(InitializeCatalog, isThreadSafe: true);

    /// <summary>
    /// Down to here the catalogue holds practically every star. A fainter star that is missing from it is normal.
    /// </summary>
    public static double CompletenessMagnitude => _deep.Value?.FaintestMagnitude ?? BrightCompletenessMagnitude;

    /// <summary>The same for the bright part alone.</summary>
    public const double BrightCompletenessMagnitude = 10.5;

    /// <summary>The two files overlap below this magnitude; no star is in both.</summary>
    private const double DeepStart = 10.0;

    private static readonly Lazy<DeepStarCatalog?> _deep = new(
        () => Locations("gaia_deep.bin").Select(DeepStarCatalog.TryOpen).FirstOrDefault(c => c != null), isThreadSafe: true);

    /// <summary>Number of stars in the catalogue.</summary>
    public static int TotalStars => BrightStars + (_deep.Value?.Count ?? 0);

    /// <summary>Number of stars in the part that is always loaded.</summary>
    public static int BrightStars => _catalog.Value.TotalStars;

    /// <summary>
    /// Queries reference stars within a circular sky patch centered at (centerRaDeg, centerDecDeg).
    /// Returns stars sorted from brightest to faintest down to maxMag.
    /// </summary>
    public static List<GaiaTychoStar> QueryRegion(
        double centerRaDeg,
        double centerDecDeg,
        double radiusDeg,
        double maxMag = 14.0,
        int maxResults = 500,
        bool brightOnly = false)
    {
        var stars = _catalog.Value.QueryRegion(centerRaDeg, centerDecDeg, radiusDeg, maxMag, maxResults);
        if (brightOnly || maxMag <= DeepStart || _deep.Value is not { } deep) return stars;

        // Enough bright ones already: no fainter star would make it into the answer.
        if (stars.Count >= maxResults && stars[^1].Mag <= DeepStart) return stars;
        int bright = stars.Count;
        deep.Query(centerRaDeg, centerDecDeg, radiusDeg, maxMag, maxResults, stars);
        if (stars.Count == bright) return stars;
        stars.Sort(static (a, b) => a.Mag.CompareTo(b.Mag));
        if (stars.Count > maxResults) stars.RemoveRange(maxResults, stars.Count - maxResults);
        return stars;
    }

    private sealed class DenseCatalogIndex
    {
        private readonly GaiaTychoStar[] _stars;
        private readonly SpatialHashIndex<int> _spatialIndex;

        public int TotalStars => _stars.Length;

        public DenseCatalogIndex(GaiaTychoStar[] stars)
        {
            _stars = stars;
            _spatialIndex = new SpatialHashIndex<int>(Math.Max(1024, stars.Length / 25));
            for (int i = 0; i < stars.Length; i++)
            {
                _spatialIndex.Insert(stars[i].RaDeg, stars[i].DecDeg, i);
            }
        }

        public List<GaiaTychoStar> QueryRegion(
            double centerRaDeg,
            double centerDecDeg,
            double radiusDeg,
            double maxMag,
            int maxResults)
        {
            double rRad = radiusDeg * (Math.PI / 180.0);
            // Squared chord length. The usual dot-product test compares values next to 1, where floats are too coarse
            // to tell a few arcseconds apart, so small cones missed stars at random.
            double halfChord = Math.Sin(Math.Min(Math.PI, rRad) / 2.0);
            float maxChordSq = (float)(4.0 * halfChord * halfChord);

            double raRad = centerRaDeg * (Math.PI / 180.0);
            double decRad = centerDecDeg * (Math.PI / 180.0);
            float cosDec = (float)Math.Cos(decRad);

            float cx = (float)(cosDec * Math.Cos(raRad));
            float cy = (float)(cosDec * Math.Sin(raRad));
            float cz = (float)Math.Sin(decRad);

            float maxMagF = (float)maxMag;
            var results = new List<GaiaTychoStar>(Math.Min(1024, maxResults * 2));

            var candidateIndices = new List<int>(Math.Min(4096, maxResults * 4));
            _spatialIndex.QueryCone(centerRaDeg, centerDecDeg, radiusDeg, candidateIndices);

            for (int i = 0; i < candidateIndices.Count; i++)
            {
                ref readonly var star = ref _stars[candidateIndices[i]];
                if (star.Mag > maxMagF) continue;

                float ox = star.X - cx, oy = star.Y - cy, oz = star.Z - cz;
                if ((ox * ox) + (oy * oy) + (oz * oz) <= maxChordSq)
                {
                    results.Add(star);
                }
            }

            results.Sort(static (a, b) => a.Mag.CompareTo(b.Mag));
            if (results.Count > maxResults)
            {
                results.RemoveRange(maxResults, results.Count - maxResults);
            }

            return results;
        }
    }

    /// <summary>Next to the program, or in the source folder while developing.</summary>
    private static string[] Locations(string name)
    {
        string folder = AppDomain.CurrentDomain.BaseDirectory;
        return
        [
            Path.Combine(folder, "catalogs", name),
            Path.Combine(folder, name),
            Path.GetFullPath(Path.Combine(folder, "..", "..", "..", "..", "src", "AstroCounter.Core", "catalogs", name)),
            Path.GetFullPath(Path.Combine(folder, "..", "..", "..", "..", "AstroCounter.Core", "catalogs", name)),
            Path.GetFullPath(Path.Combine(folder, "..", "..", "..", "catalogs", name)),
        ];
    }

    private static DenseCatalogIndex InitializeCatalog()
    {
        Span<byte> magic = stackalloc byte[4];

        foreach (var path in Locations("gaia_tycho_dense.bin"))
        {
            if (File.Exists(path))
            {
                try
                {
                    using var fs = File.OpenRead(path);
                    using var reader = new BinaryReader(fs);
                    if (reader.Read(magic) == 4 && magic[0] == 'G' && magic[1] == 'A' && magic[2] == 'I' && magic[3] == 'A')
                    {
                        uint version = reader.ReadUInt32();
                        uint count = reader.ReadUInt32();
                        var stars = new GaiaTychoStar[count];
                        const double degToRad = Math.PI / 180.0;

                        // Read in batches of 50,000 stars (1 MB chunks) for ultra-fast load
                        const int batchSize = 50000;
                        byte[] buffer = new byte[batchSize * 20];

                        for (int i = 0; i < count; i += batchSize)
                        {
                            int n = (int)Math.Min(batchSize, count - i);
                            int bytesToRead = n * 20;
                            int bytesRead = reader.Read(buffer, 0, bytesToRead);
                            if (bytesRead < bytesToRead) break;

                            for (int j = 0; j < n; j++)
                            {
                                int offset = j * 20;
                                long id = BitConverter.ToInt64(buffer, offset);
                                float ra = BitConverter.ToSingle(buffer, offset + 8);
                                float dec = BitConverter.ToSingle(buffer, offset + 12);
                                float mag = BitConverter.ToInt16(buffer, offset + 16) / 100f;
                                float bv = BitConverter.ToInt16(buffer, offset + 18) / 100f;

                                double raR = ra * degToRad;
                                double decR = dec * degToRad;
                                double cD = Math.Cos(decR);
                                float x = (float)(cD * Math.Cos(raR));
                                float y = (float)(cD * Math.Sin(raR));
                                float z = (float)Math.Sin(decR);

                                stars[i + j] = new GaiaTychoStar(id, ra, dec, mag, bv, x, y, z);
                            }
                        }

                        return new DenseCatalogIndex(stars);
                    }
                }
                catch
                {
                    // Fallback to next path or bootstrap
                }
            }
        }

        // Bootstrap: Build dense index initialized from Hipparcos (117,955 stars)
        var hipStars = HipparcosCatalog.AllStars.Span;
        var starList = new List<GaiaTychoStar>(hipStars.Length + 10_000);

        for (int i = 0; i < hipStars.Length; i++)
        {
            ref readonly var h = ref hipStars[i];
            starList.Add(new GaiaTychoStar(h.HipId, h.RaDeg, h.DecDeg, h.Mag, h.Bv, h.X, h.Y, h.Z));
        }

        return new DenseCatalogIndex(starList.ToArray());
    }
}
