namespace AstroCounter.Core.Library;

using System.Numerics;
using AstroCounter.Core.Astrometry;

/// <summary>The short introductions to the pages. Those that were seen do not open by themselves again.</summary>
[Flags]
public enum Tours { None = 0, Start = 1, Photos = 2, Sky = 4, Photo = 8, Combine = 16, Logbook = 32, All = 63 }

/// <summary>What the user has photographed so far.</summary>
/// <param name="Located">Photos whose place in the sky is known.</param>
/// <param name="Stacks">Photos made of several frames.</param>
/// <param name="Frames">The frames in them.</param>
/// <param name="Stars">Stars on the map, each counted once.</param>
/// <param name="Constellations">Figures of which at least half was photographed.</param>
/// <param name="Messier">Numbers of the Messier objects in the photos.</param>
/// <param name="SkyShare">The part of the whole sky that was photographed, from 0 to 1.</param>
/// <param name="HasNorth">Something north of the celestial equator was photographed.</param>
/// <param name="HasSouth">Something south of it was photographed.</param>
public sealed record SkyFacts(int Located, int Stacks, int Frames, int Stars, int Constellations, IReadOnlySet<int> Messier, double SkyShare, bool HasNorth, bool HasSouth)
{
    public static SkyFacts None { get; } = new(0, 0, 0, 0, 0, new HashSet<int>(), 0, false, false);

    /// <summary>
    /// All 110. Three are not among the marked objects: 40 is a double star, 73 four stars that only look like a group,
    /// and 102 is mostly taken to be the galaxy NGC 5866.
    /// </summary>
    internal static IReadOnlyList<(int Number, SkyPoint At)> Messiers => LazyMessiers.Value;
    private static readonly Lazy<IReadOnlyList<(int, SkyPoint)>> LazyMessiers = new(() =>
        [.. SkyCatalogue.DeepSky.Select(d => (MessierNumber(d.Id), d.At)).Where(m => m.Item1 > 0),
            (40, new SkyPoint(185.552, 58.083)), (73, new SkyPoint(314.725, -12.633)), (102, new SkyPoint(226.623, 55.763))]);

    /// <summary>Slow with many photos; for a background thread.</summary>
    public static SkyFacts From(IReadOnlyList<WcsMatrix> places, int stacks, int frames, int stars)
    {
        var areas = places.Select(w => (Wcs: w, Middle: new SkyPoint(w.PixelToEquatorial(w.ImageWidth / 2.0, w.ImageHeight / 2.0)).Direction, Reach: Reach(w))).ToList();
        bool IsPhotographed(SkyPoint p)
        {
            foreach (var (wcs, middle, reach) in areas)
            {
                if (Vector3.Dot(middle, p.Direction) >= reach && wcs.EquatorialToPixel(p.Ra, p.Dec, out double x, out double y) && x >= 0 && y >= 0 && x < wcs.ImageWidth && y < wcs.ImageHeight) return true;
            }

            return false;
        }

        if (areas.Count == 0) return None with { Stacks = stacks, Frames = frames, Stars = stars };
        int figures = SkyCatalogue.Figures.Count(f => f.Lines.Count(l => IsPhotographed(l.From) && IsPhotographed(l.To)) * 2 >= f.Lines.Count);
        var messier = Messiers.Where(m => IsPhotographed(m.At)).Select(m => m.Number).ToHashSet();

        // Points spread evenly over the sphere: the share of those in photos is the share of the sky.
        const int points = 10_000;
        int seen = 0;
        bool north = false, south = false;
        for (int i = 0; i < points; i++)
        {
            double dec = Math.Asin(1 - ((2 * i) + 1.0) / points) * (180 / Math.PI), ra = i * 137.50776405 % 360;
            if (!IsPhotographed(new SkyPoint(ra, dec))) continue;
            seen++;
            if (dec > 0) north = true;
            else south = true;
        }

        // A photo through a telescope may lie between the points.
        foreach (var (_, middle, _) in areas) (north, south) = (north || middle.Z > 0, south || middle.Z < 0);
        double least = areas.Max(a => a.Wcs.FovWidthDegrees * a.Wcs.FovHeightDegrees) / 41_253;
        return new SkyFacts(places.Count, stacks, frames, stars, figures, messier, Math.Min(1, Math.Max((double)seen / points, seen == 0 ? least : 0)), north, south);
    }

    /// <summary>The cosine of the angle from the middle within which the whole photo lies.</summary>
    private static float Reach(WcsMatrix w)
    {
        double half = Math.Sqrt((w.FovWidthDegrees * w.FovWidthDegrees) + (w.FovHeightDegrees * w.FovHeightDegrees)) * 0.65;
        return half >= 90 ? -1 : (float)Math.Cos(half * (Math.PI / 180));
    }

    public static int MessierNumber(string id) => id.StartsWith("M ", StringComparison.Ordinal) && int.TryParse(id.AsSpan(2), out int n) ? n : 0;
}

public enum MilestoneGroup { Stars, Constellations, DeepSky, Sky, Craft }

/// <summary>Something to reach. The words for it belong to the app.</summary>
/// <param name="Id">Written to disk; never to be changed.</param>
/// <param name="Group">Where it is listed.</param>
/// <param name="Goal">From this number on it is reached.</param>
/// <param name="Reached">How far the user is; null when it is reached by doing something once.</param>
public sealed record Milestone(string Id, MilestoneGroup Group, double Goal, Func<SkyFacts, double>? Reached);

/// <summary>What can be reached, and what was. Once reached, it stays, also when photos are removed later.</summary>
public static class Logbook
{
    public const string Stellarium = "stellarium", Shared = "shared", Catcher = "catcher", Curious = "curious";
    /// <summary>So many meteors have to be caught in one round.</summary>
    public const int CatchGoal = 10;

    public static IReadOnlyList<Milestone> All { get; } =
    [
        new("firstLight", MilestoneGroup.Sky, 1, f => f.Located),
        new("bothHalves", MilestoneGroup.Sky, 2, f => (f.HasNorth ? 1 : 0) + (f.HasSouth ? 1 : 0)),
        new("sky1", MilestoneGroup.Sky, 0.01, f => f.SkyShare),
        new("sky10", MilestoneGroup.Sky, 0.10, f => f.SkyShare),
        new("sky50", MilestoneGroup.Sky, 0.50, f => f.SkyShare),
        new("ulughBeg", MilestoneGroup.Stars, 1_018, f => f.Stars),
        new("flamsteed", MilestoneGroup.Stars, 2_935, f => f.Stars),
        new("nakedEye", MilestoneGroup.Stars, 9_096, f => f.Stars),
        new("hipparcos", MilestoneGroup.Stars, 118_218, f => f.Stars),
        new("draper", MilestoneGroup.Stars, 225_300, f => f.Stars),
        new("figures3", MilestoneGroup.Constellations, 3, f => f.Constellations),
        new("figures12", MilestoneGroup.Constellations, 12, f => f.Constellations),
        new("figures44", MilestoneGroup.Constellations, 44, f => f.Constellations),
        new("figures88", MilestoneGroup.Constellations, 88, f => f.Constellations),
        new("andromeda", MilestoneGroup.DeepSky, 1, f => f.Messier.Contains(31) ? 1 : 0),
        new("orion", MilestoneGroup.DeepSky, 1, f => f.Messier.Contains(42) ? 1 : 0),
        new("pleiades", MilestoneGroup.DeepSky, 1, f => f.Messier.Contains(45) ? 1 : 0),
        new("messier10", MilestoneGroup.DeepSky, 10, f => f.Messier.Count),
        new("messier50", MilestoneGroup.DeepSky, 50, f => f.Messier.Count),
        new("messier110", MilestoneGroup.DeepSky, 110, f => f.Messier.Count),
        new("firstStack", MilestoneGroup.Craft, 1, f => f.Stacks),
        new("frames100", MilestoneGroup.Craft, 100, f => f.Frames),
        new(Stellarium, MilestoneGroup.Craft, 1, null),
        new(Shared, MilestoneGroup.Craft, 1, null),
        new(Catcher, MilestoneGroup.Craft, 1, null),
        new(Curious, MilestoneGroup.Craft, 1, null),
    ];

    /// <summary>Reads what was written to disk; what this version does not know is kept.</summary>
    public static HashSet<string> Parse(string? saved) => [.. (saved ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)];
    public static string Write(IEnumerable<string> earned) => string.Join(',', earned.Order(StringComparer.Ordinal));

    /// <summary>What these facts reach and was not reached before.</summary>
    public static IReadOnlyList<Milestone> NewlyReached(SkyFacts facts, IReadOnlySet<string> earned) =>
        All.Where(m => !earned.Contains(m.Id) && m.Reached != null && m.Reached(facts) >= m.Goal).ToList();
}
