namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

public enum DeepSkyKind { Galaxy, Nebula, Cluster }

/// <summary>A galaxy, nebula or cluster to be marked on the sky.</summary>
/// <param name="Id">Short name: M 31, NGC 7000.</param>
/// <param name="NameEn">Its own name without the number; the number again when it has none.</param>
/// <param name="NameTr">The same in Turkish.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Type">The type in the OpenNGC catalogue.</param>
/// <param name="At">Where it is.</param>
/// <param name="Magnitude">NaN when it is not known.</param>
/// <param name="Size">The longer side in degrees; 0 when it is not known.</param>
/// <param name="IsFamous">One of the objects people look for.</param>
public sealed record DeepSkyEntry(string Id, string NameEn, string NameTr, DeepSkyKind Kind, string Type, SkyPoint At, double Magnitude, double Size, bool IsFamous)
{
    public string Name => CataloguePlateSolver.UseTurkishLanguage ? NameTr : NameEn;
}

/// <summary>A star with a name of its own.</summary>
public sealed record NamedStar(string NameEn, string NameTr, string Designation, SkyPoint At, double Magnitude)
{
    public string Name => CataloguePlateSolver.UseTurkishLanguage ? NameTr : NameEn;
}

/// <summary>The figure of one constellation.</summary>
public sealed record ConstellationFigure(string NameEn, string NameTr, IReadOnlyList<(SkyPoint From, SkyPoint To)> Lines, Vector3 Middle)
{
    public string Name => CataloguePlateSolver.UseTurkishLanguage ? NameTr : NameEn;
}

/// <summary>
/// The catalogues in the order they are drawn in, the most important first, with everything that would otherwise be
/// worked out anew for each picture. Made once, in the background when <see cref="Prepare"/> is called early.
/// </summary>
public static class SkyCatalogue
{
    private static readonly Lazy<HipparcosStar[]> LazyStars = new(() => HipparcosCatalog.AllStars.ToArray().Where(s => s.Mag <= 10.5f).OrderBy(s => s.Mag).ToArray());
    private static readonly Lazy<IReadOnlyList<DeepSkyEntry>> LazyDeepSky = new(MakeDeepSky);
    private static readonly Lazy<IReadOnlyList<NamedStar>> LazyNamed = new(MakeNamedStars);
    private static readonly Lazy<IReadOnlyList<ConstellationFigure>> LazyFigures = new(() => ConstellationCatalog.Lines.GroupBy(l => l.ConstellationName).Select(g =>
    {
        var lines = g.Select(l => (From: new SkyPoint(l.Start), To: new SkyPoint(l.End))).ToList();
        var middle = lines.Aggregate(Vector3.Zero, (sum, l) => sum + l.From.Direction + l.To.Direction);
        return new ConstellationFigure(g.Key, g.First().ConstellationNameTr, lines, Vector3.Normalize(middle));
    }).ToList());

    /// <summary>The brightest first.</summary>
    public static HipparcosStar[] Stars => LazyStars.Value;
    public static IReadOnlyList<DeepSkyEntry> DeepSky => LazyDeepSky.Value;
    public static IReadOnlyList<NamedStar> NamedStars => LazyNamed.Value;
    public static IReadOnlyList<ConstellationFigure> Figures => LazyFigures.Value;

    public static void Prepare()
    {
        _ = Stars;
        _ = DeepSky;
        _ = NamedStars;
        _ = Figures;
    }

    /// <summary>The star of the catalogue at this place, within <paramref name="reach"/> degrees.</summary>
    public static HipparcosStar? StarAt(SkyPoint at, double reach)
    {
        HipparcosStar? best = null;
        float near = (float)(2 * Math.Sin(reach * (Math.PI / 360)));
        near *= near;
        foreach (var s in Stars)
        {
            float d = Vector3.DistanceSquared(at.Direction, new Vector3(s.X, s.Y, s.Z));
            if (d < near) (near, best) = (d, s);
        }

        return best;
    }

    public static NamedStar? NameAt(SkyPoint at) =>
        NamedStars.Where(n => Vector3.Dot(n.At.Direction, at.Direction) > 0.9999985f).MaxBy(n => Vector3.Dot(n.At.Direction, at.Direction));

    /// <summary>The temperature of the surface from the colour, in degrees Celsius (Ballesteros 2012).</summary>
    public static double TemperatureOf(double bv) => (4600 * ((1 / ((0.92 * bv) + 1.7)) + (1 / ((0.92 * bv) + 0.62)))) - 273;

    /// <summary>How one gets to see something this bright.</summary>
    public static string HowToSee(double magnitude, bool turkish) => magnitude switch
    {
        <= 1.5 => turkish ? "şehirden bile gözle görülür" : "visible even from a city",
        <= 4.5 => turkish ? "çıplak gözle görülür" : "visible to the naked eye",
        <= 6 => turkish ? "karanlık bir yerde gözle görülür" : "visible to the eye from a dark place",
        <= 9 => turkish ? "dürbünle görülür" : "needs binoculars",
        _ => turkish ? "teleskopla görülür" : "needs a telescope",
    };

    public static string TypeName(DeepSkyEntry d, bool tr) => d.Type switch
    {
        "G" => tr ? "Galaksi" : "Galaxy",
        "OCl" => tr ? "Açık yıldız kümesi" : "Open star cluster",
        "GCl" => tr ? "Küresel yıldız kümesi" : "Globular star cluster",
        "Cl+N" => tr ? "Bulutsulu yıldız kümesi" : "Star cluster with a nebula",
        "PN" => tr ? "Gezegenimsi bulutsu" : "Planetary nebula",
        "HII" or "EmN" => tr ? "Işıyan bulutsu" : "Glowing nebula",
        "RfN" => tr ? "Yansıma bulutsusu" : "Reflection nebula",
        "SNR" => tr ? "Süpernova kalıntısı" : "Remains of a supernova",
        _ => d.Kind switch
        {
            DeepSkyKind.Galaxy => tr ? "Galaksi" : "Galaxy",
            DeepSkyKind.Nebula => tr ? "Bulutsu" : "Nebula",
            _ => tr ? "Yıldız kümesi" : "Star cluster",
        },
    };

    private static DeepSkyKind? KindOf(string type) => type switch
    {
        "G" or "GPair" or "GTrpl" or "GGroup" => DeepSkyKind.Galaxy,
        "OCl" or "GCl" or "*Ass" => DeepSkyKind.Cluster,
        "Cl+N" or "PN" or "HII" or "Neb" or "EmN" or "RfN" or "SNR" => DeepSkyKind.Nebula,
        _ => null,
    };

    private static DeepSkyKind? KindOf(CataloguePlateSolver.AstronomicalTarget t)
    {
        bool Says(string word) => t.NameEn.Contains(word, StringComparison.OrdinalIgnoreCase);
        if (Says("Nebula")) return DeepSkyKind.Nebula;
        if (Says("Galaxy") || Says("Markarian")) return DeepSkyKind.Galaxy;
        return Says("Cluster") || Says("Globular") ? DeepSkyKind.Cluster : null;
    }

    /// <summary>"Andromeda Galaxy - M31" without the number.</summary>
    private static string OwnName(string name)
    {
        int dash = name.LastIndexOf(" - ", StringComparison.Ordinal);
        return dash > 0 ? name[..dash] : name;
    }

    /// <summary>NGC0869 becomes NGC 869, M031 becomes M 31.</summary>
    internal static string Tidy(string id)
    {
        int digits = id.AsSpan().IndexOfAnyInRange('0', '9');
        if (digits <= 0) return id;
        string number = id[digits..].TrimStart('0');
        return $"{id[..digits].Trim()} {(number.Length == 0 ? "0" : number)}";
    }

    private static IReadOnlyList<DeepSkyEntry> MakeDeepSky()
    {
        var all = OpenNgcCatalog.AllObjects.ToArray();
        var numbers = new Dictionary<string, OpenNgcObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in all.Where(o => o.ObjectType != "Dup"))
        {
            numbers.TryAdd(Tidy(o.Name), o);
            if (o.MessierName.Length > 0) numbers.TryAdd(Tidy(o.MessierName), o);
        }

        var list = new List<DeepSkyEntry>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in CataloguePlateSolver.KnownCatalogues)
        {
            if (KindOf(t) is not { } kind) continue;
            string id = Tidy(t.Id);
            bool found = numbers.TryGetValue(id, out var o);
            if (found) taken.Add(o.Name);
            list.Add(new DeepSkyEntry(id, OwnName(t.NameEn), OwnName(t.NameTr), kind, found && KindOf(o.ObjectType) == kind ? o.ObjectType : "", new SkyPoint(t.Coordinates),
                found && o.VMag < 90 ? o.VMag : double.NaN, found && o.MajorAxisArcmin > 0 ? o.MajorAxisArcmin / 60.0 : 0, IsFamous: true));
        }

        var others = new List<DeepSkyEntry>();
        foreach (var o in all)
        {
            if (taken.Contains(o.Name) || KindOf(o.ObjectType) is not { } kind) continue;
            string id = Tidy(o.MessierName.Length > 0 ? o.MessierName : o.Name);
            string name = o.CommonName.Length > 0 ? o.CommonName.Split(',')[0] : id;
            others.Add(new DeepSkyEntry(id, name, name, kind, o.ObjectType, new SkyPoint(o.RaDeg, o.DecDeg), o.VMag < 90 ? o.VMag : double.NaN, o.MajorAxisArcmin / 60.0, IsFamous: o.MessierName.Length > 0));
        }

        list.AddRange(others.OrderByDescending(d => d.IsFamous).ThenBy(d => double.IsNaN(d.Magnitude) ? 14 - Math.Min(6, d.Size * 8) : d.Magnitude));
        return list;
    }

    private static IReadOnlyList<NamedStar> MakeNamedStars() => CataloguePlateSolver.KnownCatalogues.Where(t => KindOf(t) == null).Select(t =>
    {
        string tr = OwnName(t.NameTr);
        foreach (string ending in (string[])[" Örten Çift Yıldızı", " Çift Yıldızı", " Yıldızı"])
        {
            if (tr.EndsWith(ending, StringComparison.Ordinal)) tr = tr[..^ending.Length];
        }

        string designation = t.NameEn.Contains(" - ", StringComparison.Ordinal) ? t.NameEn[(t.NameEn.LastIndexOf(" - ", StringComparison.Ordinal) + 3)..] : "";
        var at = new SkyPoint(t.Coordinates);
        return new NamedStar(OwnName(t.NameEn), tr, designation, at, StarAt(at, 0.05)?.Mag ?? 3);
    }).OrderBy(s => s.Magnitude).ToList();
}
