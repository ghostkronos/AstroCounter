namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

/// <summary>
/// Looks for the place of a photo in the whole sky, for any lens from fisheye to short telephoto.
///
/// Photo stars are first turned into directions as a lens of some focal length would have seen them, so patterns are
/// compared on the sphere, where the bending of a wide lens is already undone. A pattern is four neighbouring stars:
/// the two outer ones set a frame, the other two give four numbers that depend on neither size nor turn. Each match
/// proposes a place, which is checked near the pattern first and then further and further out, so the bending that is
/// left is learnt on the way. What is found here is only a proposal; <see cref="PlaceEvidence"/> decides.
/// </summary>
internal static class SkyPatternFinder
{
    /// <summary>A lens to try: half the picture diagonal in units of the focal length, and its projection.</summary>
    private readonly record struct Lens(SkyProjection Projection, double HalfDiagonal)
    {
        /// <summary>Angle from the centre to the corner.</summary>
        public double Corner => AngleAt(HalfDiagonal);

        /// <summary>Angle off the centre of a point this many focal lengths away from it.</summary>
        public double AngleAt(double r) => Projection == SkyProjection.Fisheye ? r : Math.Atan(r);
    }

    private readonly record struct Pattern(int A, int B, float C1, float C2, float D1, float D2);

    private readonly record struct Proposal(WcsMatrix Wcs, double Score);

    /// <summary>Half diagonal of a 35 mm frame in millimetres.</summary>
    private const double HalfFrame = 21.63;

    private const float CodeTolerance = 0.018f;
    private const int Proven = 40;

    // Steps of 1.25 in focal length; a pattern may be off by a little more than half a step. Common lenses first.
    private static readonly Lens[] Lenses =
    [
        .. new[] { 25.5, 32, 20.5, 40, 16.4, 50, 13.1, 63, 78, 98, 122, 153, 191 }.Select(mm => new Lens(SkyProjection.Rectilinear, HalfFrame / mm)),
        .. new[] { 15.0, 19, 24, 12 }.Select(mm => new Lens(SkyProjection.Fisheye, HalfFrame / mm)),
    ];

    private static readonly Lazy<(Vector3[] Position, float[] Magnitude)> Sky = new(() =>
    {
        var stars = HipparcosCatalog.AllStars.ToArray().Where(s => s.Mag <= 8.5f).OrderBy(s => s.Mag).ToArray();
        return (stars.Select(s => new Vector3(s.X, s.Y, s.Z)).ToArray(), stars.Select(s => s.Mag).ToArray());
    });

    private static readonly ConcurrentDictionary<int, Lazy<PatternIndex>> Indexes = new();

    /// <summary>
    /// Returns the first place that <paramref name="isProven"/> accepts, or null. The stars must be sorted from bright
    /// to faint.
    /// </summary>
    public static WcsMatrix? Find(
        IReadOnlyList<StarPatternPlateSolver.DetectedStar> stars, int width, int height, Func<WcsMatrix, bool> isProven, CancellationToken ct)
    {
        if (stars.Count < 8) return null;
        var photo = stars.Select(s => (s.X, s.Y)).ToArray();
        var rest = new List<Proposal>();
        foreach (var lens in Lenses)
        {
            var found = new[] { false, true }.SelectMany(mirrored => Propose(photo, width, height, lens, mirrored, ct))
                .OrderByDescending(p => p.Score).ToList();
            ct.ThrowIfCancellationRequested();

            // The right place mostly stands out at once. The others wait until every lens had its turn.
            if (FirstProven(found.Take(3)) is { } standsOut) return standsOut;
            rest.AddRange(found.Skip(3).Take(Proven));
        }

        return FirstProven(rest.OrderByDescending(p => p.Score).Take(Proven));

        WcsMatrix? FirstProven(IEnumerable<Proposal> proposals) => proposals.ToArray().AsParallel().AsOrdered().WithCancellation(ct)
            .Select(p => Grow(photo, p.Wcs) is { } grown && isProven(grown) ? grown : null)
            .FirstOrDefault(w => w != null);
    }

    private static List<Proposal> Propose((double X, double Y)[] photo, int width, int height, Lens lens, bool mirrored, CancellationToken ct)
    {
        double half = Math.Sqrt(((double)width * width) + ((double)height * height)) / 2;
        double focal = half / lens.HalfDiagonal;
        float side = mirrored ? 1f : -1f;
        Vector3 See(double x, double y, double f)
        {
            double dx = (x - (width / 2.0)) / f, dy = (y - (height / 2.0)) / f, r = Math.Sqrt((dx * dx) + (dy * dy));
            if (r < 1e-9) return Vector3.UnitZ;
            var (sin, cos) = Math.SinCos(lens.AngleAt(r));
            return new Vector3((float)(side * dx / r * sin), (float)(-dy / r * sin), (float)cos);
        }

        // Circles all over the photo, of the same size as those that the index was built from.
        double radius = Math.Min(0.4 * lens.Corner, 0.42);
        var index = Indexes.GetOrAdd((int)Math.Round(radius * 1e5), _ => new Lazy<PatternIndex>(() => new PatternIndex(radius))).Value;
        var seen = photo.Take(150).Select(p => See(p.X, p.Y, focal)).ToArray();
        var patterns = new HashSet<(int, int, int, int)>();
        double step = 0.35 * radius * focal;
        int nx = Math.Clamp((int)(width / step), 3, 14), ny = Math.Clamp((int)(height / step), 3, 14);
        float inside = (float)Math.Cos(radius);
        for (int j = 0; j < ny; j++)
        {
            for (int i = 0; i < nx; i++)
            {
                var centre = See(width * (i + 0.5) / nx, height * (j + 0.5) / ny, focal);
                var near = Enumerable.Range(0, seen.Length).Where(k => Vector3.Dot(seen[k], centre) >= inside).Take(PatternIndex.PerCircle).ToArray();
                foreach (var four in PatternIndex.Fours(near)) patterns.Add(four);
            }
        }

        double frame = 0.92 * lens.Corner * lens.Corner * 2;
        var sky = index.StarsFor(frame);
        var bright = photo.Take(40).ToArray();
        List<Proposal> Best((int, int, int, int)[] some)
        {
            var best = new List<Proposal>();
            var turned = new Vector3[bright.Length];
            foreach (var four in some)
            {
                ct.ThrowIfCancellationRequested();
                if (PatternIndex.Describe(seen, four) is not { } p) continue;
                foreach (var q in index.Alike(p))
                {
                    Vector3 a = Sky.Value.Position[q.A], b = Sky.Value.Position[q.B];
                    double ratio = Angle(seen[p.A], seen[p.B]) / Angle(a, b);
                    if (ratio is < 0.80 or > 1.25) continue;

                    double f = focal * ratio;
                    Vector3 ca = See(photo[p.A].X, photo[p.A].Y, f), cb = See(photo[p.B].X, photo[p.B].Y, f);
                    var (m0, u0, w0) = Axes(ca, cb);
                    var (m1, u1, w1) = Axes(a, b);
                    Vector3 Turn(Vector3 v) => (Vector3.Dot(v, m0) * m1) + (Vector3.Dot(v, u0) * u1) + (Vector3.Dot(v, w0) * w1);

                    // Far from the pattern the lens may still bend, so stars may be further off there, and count for less.
                    double score = 0;
                    for (int k = 0; k < bright.Length; k++)
                    {
                        turned[k] = Turn(See(bright[k].X, bright[k].Y, f));
                        double away = Angle(turned[k], m1);
                        double reach = (0.006 * lens.Corner * 2) + (0.03 * away);
                        double chance = Math.Min(1.0, sky.Density * Math.PI * reach * reach);
                        double off = sky.Nearest(turned[k], reach);
                        if (off <= reach) score += Math.Log(1.0 / Math.Max(1e-4, chance));
                        else score -= 0.3;
                    }

                    if (best.Count >= 60 && score <= best[^1].Score) continue;
                    var centre = Turn(Vector3.UnitZ);
                    var north = Turn(Vector3.UnitY);
                    int at = best.FindIndex(o => o.Score < score);
                    best.Insert(at < 0 ? best.Count : at, new Proposal(ToWcs(centre, north, f, width, height, lens.Projection, mirrored), score));
                    if (best.Count > 60) best.RemoveAt(60);
                }
            }

            return best;
        }

        var best = patterns.Chunk(Math.Max(8, (patterns.Count / (Environment.ProcessorCount * 2)) + 1)).ToArray()
            .AsParallel().AsOrdered().WithCancellation(ct).Select(Best).SelectMany(l => l).OrderByDescending(p => p.Score).Take(60).ToList();

        // One place is mostly proposed by many patterns.
        var different = new List<Proposal>();
        foreach (var p in best)
        {
            if (!different.Any(o => o.Wcs.CenterCoordinates.AngularDistanceTo(p.Wcs.CenterCoordinates) < lens.Corner * 4
                && Math.Abs((o.Wcs.PixelScaleArcsec / p.Wcs.PixelScaleArcsec) - 1) < 0.03)) different.Add(p);
        }

        return different;
    }

    private static WcsMatrix ToWcs(Vector3 centre, Vector3 up, double focal, int width, int height, SkyProjection projection, bool mirrored)
    {
        double ra = Math.Atan2(centre.Y, centre.X), dec = Math.Asin(Math.Clamp(centre.Z, -1f, 1f));
        var east = new Vector3((float)-Math.Sin(ra), (float)Math.Cos(ra), 0);
        var north = Vector3.Cross(centre, east);

        // The top of the photo points to the west of north by the roll angle, and to the east in a mirrored photo.
        double roll = Math.Atan2(-Vector3.Dot(up, east), Vector3.Dot(up, north)) * 180.0 / Math.PI;
        if (mirrored) roll = -roll;
        return new WcsMatrix(
            CelestialCoordinates.FromRadians(ra, dec), width / 2.0, height / 2.0, 3600.0 * 180.0 / Math.PI / focal, ((roll % 360) + 360) % 360,
            width, height, isFlippedHorizontally: mirrored, projection: projection);
    }

    /// <summary>
    /// Pairs the photo with the sky around the middle first, then ever further out, with a lens model that is refitted
    /// at every step. Null when it does not take hold.
    /// </summary>
    internal static WcsMatrix? Grow((double X, double Y)[] photo, WcsMatrix ideal)
    {
        int w = ideal.ImageWidth, h = ideal.ImageHeight;
        double half = Math.Sqrt(((double)w * w) + ((double)h * h)) / 2;
        var stars = photo.Take(150).ToArray();
        double radius = Math.Min(100.0, half * ideal.PixelScaleArcsec / 3600.0 * 1.1);
        var sky = new List<(double X, double Y)>();
        var (position, _) = Sky.Value;
        var c = ideal.CenterCoordinates;
        var centre = new Vector3((float)(Math.Cos(c.DecRadians) * Math.Cos(c.RaRadians)), (float)(Math.Cos(c.DecRadians) * Math.Sin(c.RaRadians)), (float)Math.Sin(c.DecRadians));
        float edge = (float)Math.Cos(radius * Math.PI / 180);
        for (int i = 0; i < position.Length && sky.Count < stars.Length * 1.5; i++)
        {
            var v = position[i];
            if (Vector3.Dot(v, centre) < edge) continue;
            var at = CelestialCoordinates.FromRadians(Math.Atan2(v.Y, v.X), Math.Asin(Math.Clamp(v.Z, -1f, 1f)));
            if (ideal.EquatorialToPixel(at, out double x, out double y) && x > -0.15 * w && y > -0.15 * h && x < 1.15 * w && y < 1.15 * h) sky.Add((x, y));
        }

        if (sky.Count < 8) return null;
        double Out((double X, double Y) p) => Math.Sqrt(Math.Pow(p.X - (w / 2.0), 2) + Math.Pow(p.Y - (h / 2.0), 2)) / half;
        double[] Terms((double X, double Y) p, int order) => WholeFrameLock.Powers((p.X - (w / 2.0)) / half, (p.Y - (h / 2.0)) / half, order);
        (double[] X, double[] Y, int Order)? model = null;
        (double X, double Y) Predict((double X, double Y) p)
        {
            if (model is not { } m) return p;
            var t = Terms(p, m.Order);
            return (WholeFrameLock.Dot(m.X, t), WholeFrameLock.Dot(m.Y, t));
        }

        foreach (var (limit, reach) in new[] { (0.45, 0.04), (0.45, 0.02), (0.6, 0.025), (0.6, 0.012), (0.8, 0.025), (0.8, 0.012), (1.1, 0.025), (1.1, 0.012), (1.1, 0.006) })
        {
            var from = sky.Where(p => Out(p) < limit + 0.1).ToArray();
            var to = stars.Where(p => Out(p) < limit).ToArray();
            var pairs = WholeFrameLock.Match(from.Select(Predict).ToArray(), to, reach * half);
            if (pairs.Count < 5)
            {
                if (limit < 1) continue;
                break;
            }

            for (int pass = 0; pass < 3; pass++)
            {
                int order = pairs.Count >= 30 ? 3 : pairs.Count >= 15 ? 2 : 1;
                if (WholeFrameLock.Fit(pairs.Select(p => (Terms(from[p.C], order), to[p.S].X, to[p.S].Y)).ToList()) is not { } fit) return null;
                model = (fit.X, fit.Y, order);
                var off = pairs.Select(p => { var q = Predict(from[p.C]); return Math.Sqrt(Math.Pow(q.X - to[p.S].X, 2) + Math.Pow(q.Y - to[p.S].Y, 2)); }).ToArray();
                double usual = off.Order().ElementAt(off.Length / 2);
                var kept = pairs.Where((_, i) => off[i] <= Math.Max(0.001 * half, 3 * usual)).ToList();
                if (kept.Count == pairs.Count || kept.Count < 5) break;
                pairs = kept;
            }
        }

        return model is { } done ? WholeFrameLock.ToWcs(ideal.IdealPlane(), done.X, done.Y, done.Order) : null;
    }

    private static double Angle(Vector3 a, Vector3 b) => 2 * Math.Asin(Math.Min(1.0, (a - b).Length() / 2));

    /// <summary>Axes made of two directions: the middle, along the pair, and across it.</summary>
    private static (Vector3 M, Vector3 U, Vector3 W) Axes(Vector3 a, Vector3 b)
    {
        var m = Vector3.Normalize(a + b);
        var u = Vector3.Normalize(b - a);
        return (m, u, Vector3.Cross(m, u));
    }

    /// <summary>All patterns of the sky whose stars fit into a circle of one size.</summary>
    private sealed class PatternIndex
    {
        /// <summary>Patterns are made of the brightest stars of every circle.</summary>
        public const int PerCircle = 9;

        private const int Across = 21, Up = 37;
        private const float Bin = 0.05f, Lowest = -0.9f;
        private readonly Pattern[] _patterns;
        private readonly int[] _start;
        private readonly int[] _stars;
        private readonly ConcurrentDictionary<int, Lazy<StarGrid>> _grids = new();

        public PatternIndex(double radius)
        {
            var all = Sky.Value.Position;

            // A close pair is one star in the photo.
            var apart = new StarGrid(radius * 0.06);
            var stars = new List<int>();
            int needed = Math.Min(all.Length, (int)(90 * 4 / (radius * radius)));
            for (int i = 0; i < all.Length && stars.Count < needed; i++)
            {
                if (apart.Nearest(all[i], radius * 0.05) <= radius * 0.05) continue;
                apart.Add(all[i], i);
                stars.Add(i);
            }

            _stars = stars.ToArray();
            var grid = new StarGrid(radius);
            foreach (int i in _stars) grid.Add(all[i], i);

            // Circles spread evenly over the sphere.
            int circles = (int)(4 * Math.PI / (0.45 * radius * radius));
            var found = new ConcurrentBag<List<(int, int, int, int)>>();
            System.Threading.Tasks.Parallel.For(0, circles, n =>
            {
                double z = 1 - ((2 * n + 1.0) / circles), r = Math.Sqrt(1 - (z * z)), turn = n * 2.399963229728653;
                var centre = new Vector3((float)(r * Math.Cos(turn)), (float)(r * Math.Sin(turn)), (float)z);
                found.Add(Fours(grid.Within(centre, radius).Order().Take(PerCircle).ToArray()).ToList());
            });

            var patterns = found.SelectMany(f => f).Distinct().Select(f => Describe(all, f)).Where(p => p != null).Select(p => p!.Value).ToArray();
            var keys = patterns.Select(p => Key(p.C1, p.C2, p.D1, p.D2)).ToArray();
            Array.Sort(keys, patterns);
            _patterns = patterns;
            _start = new int[(Across * Up * Across * Up) + 1];
            foreach (int k in keys) _start[k + 1]++;
            for (int i = 1; i < _start.Length; i++) _start[i] += _start[i - 1];
        }

        public static IEnumerable<(int, int, int, int)> Fours(int[] s)
        {
            for (int a = 0; a < s.Length; a++)
                for (int b = a + 1; b < s.Length; b++)
                    for (int c = b + 1; c < s.Length; c++)
                        for (int d = c + 1; d < s.Length; d++) yield return (s[a], s[b], s[c], s[d]);
        }

        /// <summary>The pattern of four stars, always the same way round; null when they are too close together.</summary>
        public static Pattern? Describe(Vector3[] at, (int, int, int, int) four)
        {
            Span<int> s = [four.Item1, four.Item2, four.Item3, four.Item4];
            int a = 0, b = 1;
            float widest = 0;
            for (int i = 0; i < 4; i++)
            {
                for (int j = i + 1; j < 4; j++)
                {
                    float d = Vector3.DistanceSquared(at[s[i]], at[s[j]]);
                    if (d > widest) (widest, a, b) = (d, i, j);
                }
            }

            int c = -1, e = -1;
            for (int i = 0; i < 4; i++)
            {
                if (i == a || i == b) continue;
                if (c < 0) c = i; else e = i;
            }

            var (m, u, w) = Axes(at[s[a]], at[s[b]]);
            float reach = Vector3.Dot(at[s[b]], u) / Vector3.Dot(at[s[b]], m);
            if (reach < 1e-4f) return null;
            (float X, float Y) Place(Vector3 v)
            {
                float z = Vector3.Dot(v, m) * 2 * reach;
                return ((Vector3.Dot(v, u) / z) + 0.5f, Vector3.Dot(v, w) / z);
            }

            var pc = Place(at[s[c]]);
            var pd = Place(at[s[e]]);
            int first = s[a], last = s[b];
            if (pc.X + pd.X > 1)
            {
                (first, last) = (last, first);
                pc = (1 - pc.X, -pc.Y);
                pd = (1 - pd.X, -pd.Y);
            }

            if (pc.X > pd.X) (pc, pd) = (pd, pc);
            return new Pattern(first, last, pc.X, pc.Y, pd.X, pd.Y);
        }

        public List<Pattern> Alike(Pattern p)
        {
            var result = new List<Pattern>();
            void Search(Pattern q)
            {
                for (int i = X(q.C1 - CodeTolerance); i <= X(q.C1 + CodeTolerance); i++)
                    for (int j = Y(q.C2 - CodeTolerance); j <= Y(q.C2 + CodeTolerance); j++)
                        for (int k = X(q.D1 - CodeTolerance); k <= X(q.D1 + CodeTolerance); k++)
                            for (int l = Y(q.D2 - CodeTolerance); l <= Y(q.D2 + CodeTolerance); l++)
                            {
                                int key = (((((i * Up) + j) * Across) + k) * Up) + l;
                                for (int n = _start[key]; n < _start[key + 1]; n++)
                                {
                                    ref readonly var o = ref _patterns[n];
                                    if (Math.Abs(o.C1 - q.C1) < CodeTolerance && Math.Abs(o.C2 - q.C2) < CodeTolerance
                                        && Math.Abs(o.D1 - q.D1) < CodeTolerance && Math.Abs(o.D2 - q.D2) < CodeTolerance)
                                    {
                                        result.Add(q.A == p.A ? o : o with { A = o.B, B = o.A });
                                    }
                                }
                            }
            }

            // Near the middle, a small error can swap the order of the stars.
            Search(p);
            var other = new Pattern(p.A, p.B, p.D1, p.D2, p.C1, p.C2);
            if (p.D1 - p.C1 < 2 * CodeTolerance) Search(other);
            if (p.C1 + p.D1 > 1 - (2 * CodeTolerance)) Search(new Pattern(p.B, p.A, 1 - p.D1, -p.D2, 1 - p.C1, -p.C2));
            return result;
        }

        /// <summary>As many bright stars as a photo of this size (in square radians) needs to be checked.</summary>
        public StarGrid StarsFor(double frame) => _grids.GetOrAdd((int)(frame * 1e6), _ => new Lazy<StarGrid>(() =>
        {
            int count = Math.Min(_stars.Length, (int)(65 * 4 * Math.PI / frame));
            var grid = new StarGrid(Math.Sqrt(frame) * 0.04);
            foreach (int i in _stars.Take(count)) grid.Add(Sky.Value.Position[i], i);
            return grid;
        })).Value;

        private static int X(float v) => Math.Clamp((int)(v / Bin), 0, Across - 1);

        private static int Y(float v) => Math.Clamp((int)((v - Lowest) / Bin), 0, Up - 1);

        private static int Key(float c1, float c2, float d1, float d2) => (((((X(c1) * Up) + Y(c2)) * Across) + X(d1)) * Up) + Y(d2);
    }

    /// <summary>Stars sorted into cubes, to find those near a direction.</summary>
    private sealed class StarGrid(double cell)
    {
        private readonly float _cell = (float)Math.Max(0.004, cell);
        private readonly Dictionary<(int, int, int), List<(Vector3 At, int Id)>> _cubes = [];
        private int _count;

        public double Density => _count / (4 * Math.PI);

        private int Of(float v) => (int)MathF.Floor(v / _cell);

        public void Add(Vector3 at, int id)
        {
            var key = (Of(at.X), Of(at.Y), Of(at.Z));
            if (!_cubes.TryGetValue(key, out var list)) _cubes[key] = list = [];
            list.Add((at, id));
            _count++;
        }

        /// <summary>Angle to the nearest star, or more than <paramref name="reach"/> when there is none.</summary>
        public double Nearest(Vector3 v, double reach)
        {
            float r = (float)reach, best = float.MaxValue;
            for (int x = Of(v.X - r); x <= Of(v.X + r); x++)
                for (int y = Of(v.Y - r); y <= Of(v.Y + r); y++)
                    for (int z = Of(v.Z - r); z <= Of(v.Z + r); z++)
                    {
                        if (!_cubes.TryGetValue((x, y, z), out var list)) continue;
                        foreach (var (at, _) in list) best = Math.Min(best, Vector3.DistanceSquared(at, v));
                    }

            return best == float.MaxValue ? double.MaxValue : Math.Sqrt(best);
        }

        public IEnumerable<int> Within(Vector3 v, double reach)
        {
            float r = (float)(2 * Math.Sin(reach / 2));
            for (int x = Of(v.X - r); x <= Of(v.X + r); x++)
                for (int y = Of(v.Y - r); y <= Of(v.Y + r); y++)
                    for (int z = Of(v.Z - r); z <= Of(v.Z + r); z++)
                    {
                        if (!_cubes.TryGetValue((x, y, z), out var list)) continue;
                        foreach (var (at, id) in list)
                        {
                            if (Vector3.DistanceSquared(at, v) <= r * r) yield return id;
                        }
                    }
        }
    }
}
