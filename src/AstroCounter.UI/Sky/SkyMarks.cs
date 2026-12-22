namespace AstroCounter.UI.Sky;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;
using AstroCounter.Core.Models;

/// <summary>
/// Everything that is drawn over the sky and over photos: the same marks on the flat map, in the 3D view and on the
/// photo page. They keep the size of the screen at every zoom and stay out of the way of the picture: thin lines, few
/// names, and what else is known about an object opens in a small card when it is clicked.
/// </summary>
public sealed class SkyMarks : Grid
{
    private static readonly PropertyChangedCallback Redraw = (d, _) => ((SkyMarks)d).Refresh();

    public static readonly DependencyProperty LayersProperty = DependencyProperty.Register(nameof(Layers), typeof(SkyLayers), typeof(SkyMarks), new PropertyMetadata(SkyLayers.None, Redraw));
    public static readonly DependencyProperty ObjectsProperty = DependencyProperty.Register(nameof(Objects), typeof(IReadOnlyList<AstrophotographyObject>), typeof(SkyMarks), new PropertyMetadata(null, (d, _) => ((SkyMarks)d).PrepareSoon()));
    public static readonly DependencyProperty PanelsProperty = DependencyProperty.Register(nameof(Panels), typeof(IReadOnlyList<MosaicPanel>), typeof(SkyMarks), new PropertyMetadata(null, Redraw));
    public static readonly DependencyProperty WcsProperty = DependencyProperty.Register(nameof(Wcs), typeof(WcsMatrix), typeof(SkyMarks), new PropertyMetadata(null, (d, _) => ((SkyMarks)d).PrepareSoon()));
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(nameof(Target), typeof(CataloguePlateSolver.AstronomicalTarget), typeof(SkyMarks), new PropertyMetadata(null, Redraw));

    public SkyLayers Layers { get => (SkyLayers)GetValue(LayersProperty); set => SetValue(LayersProperty, value); }
    public IReadOnlyList<AstrophotographyObject>? Objects { get => (IReadOnlyList<AstrophotographyObject>?)GetValue(ObjectsProperty); set => SetValue(ObjectsProperty, value); }
    /// <summary>The photos of the map; null on the page of one photo.</summary>
    public IReadOnlyList<MosaicPanel>? Panels { get => (IReadOnlyList<MosaicPanel>?)GetValue(PanelsProperty); set => SetValue(PanelsProperty, value); }
    /// <summary>The place of the photo, for counted stars without one of their own.</summary>
    public WcsMatrix? Wcs { get => (WcsMatrix?)GetValue(WcsProperty); set => SetValue(WcsProperty, value); }
    /// <summary>An object the user looks for.</summary>
    public CataloguePlateSolver.AstronomicalTarget? Target { get => (CataloguePlateSolver.AstronomicalTarget?)GetValue(TargetProperty); set => SetValue(TargetProperty, value); }

    /// <summary>Areas to count, as shapes on the sky. Only the 3D view needs them here.</summary>
    public IReadOnlyList<(bool Exclude, SkyPoint[] Corners)> Areas { get; set { field = value; _drawing.InvalidateVisual(); } } = [];

    private readonly Drawing _drawing;
    private readonly SkyCard _card = new();
    private SkyView? _view;
    private CountedMark[] _counted = [];
    private Mark? _open, _pointed;
    private double _openScale;
    private Point _openAt;

    public SkyMarks()
    {
        _drawing = new Drawing(this) { IsHitTestVisible = false };
        Children.Add(_drawing);
        Children.Add(_card);
        ClipToBounds = true;
        // The catalogues take a moment to read; the marks appear when they are there.
        _ = ReadCataloguesAsync();
        IsVisibleChanged += (_, _) => Close();
    }

    private static readonly Task Reading = Task.Run(SkyCatalogue.Prepare);

    private async Task ReadCataloguesAsync()
    {
        await Reading;
        _drawing.InvalidateVisual();
    }

    /// <summary>What is seen now. Set with every step of a movement.</summary>
    public SkyView? View
    {
        get => _view;
        set
        {
            _view = value;
            _drawing.InvalidateVisual();
            FollowCard();
        }
    }

    /// <summary>After photos were moved, shown, hidden or selected.</summary>
    public void Refresh()
    {
        _drawing.ForgetPhotos();
        _drawing.InvalidateVisual();
    }

    // ---------------------------------------------------------------- pointing and clicking

    /// <summary>Opens the card of what is there. False when there is nothing to tell about, so that the click means the photo.</summary>
    public bool Click(Point at)
    {
        var hit = _drawing.At(at);
        if (hit is not { } mark || (_open is { } open && Equals(open.What, mark.What)))
        {
            Close();
            return hit != null;
        }

        var (title, lines) = Describe(mark.What);
        if (title.Length == 0) return false;
        _open = mark;
        _openScale = _view!.PixelsPerDegree;
        _openAt = new Point(mark.X, mark.Y);
        _card.Say(title, lines);
        Motion.SetShown(_card, true);
        UpdateLayout();
        FollowCard();
        _drawing.InvalidateVisual();
        return true;
    }

    /// <summary>The name of what is under the mouse shows. True when it can be clicked.</summary>
    public bool Point(Point at)
    {
        var hit = _drawing.At(at);
        if (!Equals(hit?.What, _pointed?.What))
        {
            _pointed = hit;
            _drawing.InvalidateVisual();
        }

        return hit != null;
    }

    public bool Close()
    {
        if (_open == null) return false;
        _open = null;
        Motion.SetShown(_card, false);
        _drawing.InvalidateVisual();
        return true;
    }

    /// <summary>The card stays with its object, and goes when the user moves on.</summary>
    private void FollowCard()
    {
        if (_open is not { } open || _view == null) return;
        float x = open.X, y = open.Y;
        bool seen = open.What is CountedMark counted ? _view.Place(counted, out x, out y) : open.At is { } at && _view.Place(at, out x, out y);
        bool left = (new Point(x, y) - _openAt).Length > 170 || _view.PixelsPerDegree < _openScale * 0.72;
        if (!seen || left || x < 0 || y < 0 || x > _view.Width || y > _view.Height)
        {
            Close();
            return;
        }

        double w = _card.ActualWidth, h = _card.ActualHeight;
        double left0 = x + 20 + w > _view.Width - 8 ? x - 20 - w : x + 20;
        _card.Margin = new Thickness(Math.Max(8, left0), Math.Clamp(y - 24, 8, Math.Max(8, _view.Height - h - 8)), 0, 0);
    }

    private (string Title, string[] Lines) Describe(object what)
    {
        bool tr = CataloguePlateSolver.UseTurkishLanguage;
        var culture = CultureInfo.GetCultureInfo(tr ? "tr-TR" : "en-GB");
        string N(double value, string format) => value.ToString(format, culture);
        string Bright(double magnitude) => tr
            ? $"Parlaklığı {N(magnitude, "0.0")}: {SkyCatalogue.HowToSee(magnitude, tr)}"
            : $"Magnitude {N(magnitude, "0.0")}: {SkyCatalogue.HowToSee(magnitude, tr)}";
        string Near(SkyPoint at)
        {
            var figure = ConstellationCatalog.Nearest(new CelestialCoordinates(at.Ra, at.Dec)).DisplayName;
            return tr ? $"{figure} takımyıldızının yakınında" : $"Near the constellation {figure}";
        }

        List<string> OfStar(in HipparcosStar star)
        {
            var lines = new List<string> { Bright(star.Mag) };
            double heat = Math.Round(SkyCatalogue.TemperatureOf(star.Bv) / 100) * 100;
            string colour = star.Bv switch
            {
                < 0.0f => tr ? "Mavi" : "Blue",
                < 0.35f => tr ? "Beyaz" : "White",
                < 0.8f => tr ? "Sarımsı beyaz, Güneş gibi" : "Yellowish white, like the Sun",
                < 1.3f => tr ? "Turuncu" : "Orange",
                _ => tr ? "Kırmızımsı" : "Reddish",
            };
            lines.Add(tr ? $"{colour}; yüzeyi yaklaşık {N(heat, "N0")} °C" : $"{colour}; its surface has about {N(heat, "N0")} °C");
            return lines;
        }

        switch (what)
        {
            case DeepSkyEntry d:
            {
                var lines = new List<string> { d.Name == d.Id ? SkyCatalogue.TypeName(d, tr) : $"{SkyCatalogue.TypeName(d, tr)}, {d.Id}" };
                if (!double.IsNaN(d.Magnitude)) lines.Add(Bright(d.Magnitude));
                if (d.Size >= 0.26) lines.Add(tr ? $"Gökyüzünde dolunayın {N(d.Size / 0.52, "0.#")} katı kadar geniş" : $"{N(d.Size / 0.52, "0.#")} times as wide in the sky as the full Moon");
                else if (d.Size > 0) lines.Add(tr ? $"Gökyüzünde {N(d.Size * 60, "0.#")} yay dakikası; dolunay 31" : $"{N(d.Size * 60, "0.#")} arcminutes wide; the full Moon has 31");
                lines.Add(Near(d.At));
                return (d.Name, [.. lines]);
            }
            case NamedStar named:
            {
                var lines = new List<string> { named.Designation.Length > 0 ? (tr ? $"Yıldız, {named.Designation}" : $"Star, {named.Designation}") : tr ? "Yıldız" : "Star" };
                if (SkyCatalogue.StarAt(named.At, 0.05) is { } star) lines.AddRange(OfStar(star));
                return (named.Name, [.. lines]);
            }
            case HipparcosStar star:
            {
                var at = new SkyPoint(star.RaDeg, star.DecDeg);
                if (SkyCatalogue.NameAt(at) is { } named) return Describe(named);
                var lines = OfStar(star);
                lines.Add(Near(at));
                return ($"HIP {star.HipId}", [.. lines]);
            }
            case ConstellationFigure figure:
                return (figure.Name, [tr ? "Takımyıldız" : "Constellation", tr ? "Çizgiler parlak yıldızlarını birleştirir." : "The lines join its bright stars."]);
            case CountedMark mark when Objects is { } objects && mark.Index < objects.Count:
            {
                var o = objects[mark.Index];
                string sure = tr ? $"%{o.Confidence * 100:0} eminlikle bulundu" : $"Found with {o.Confidence * 100:0}% certainty";
                if (o.IsAnomaly) return (o.AnomalyType ?? (tr ? "Bilinmeyen cisim" : "Unknown object"), [tr ? "Yıldız kataloğunda yok. Gezegen, uydu izi veya geçici bir cisim olabilir." : "Not in the star catalogue. It may be a planet, a satellite trail or something passing.", sure]);
                string title = tr ? "Sayılan yıldız" : "Counted star";
                if (mark.Degrees > 0 && SkyCatalogue.StarAt(SkyPoint.Of(mark.Direction), Math.Clamp(mark.Degrees, 0.01, 0.12)) is { } known)
                {
                    var (name, about) = Describe(known);
                    return (name, [.. about, sure]);
                }

                string how = mark.Tier switch { 0 => tr ? "Belirgin" : "Clear", 1 => tr ? "Orta" : "Medium", _ => tr ? "Sönük" : "Faint" };
                return (title, [how, sure]);
            }
            default:
                return ("", []);
        }
    }

    // ---------------------------------------------------------------- counted stars

    private int _preparing;

    /// <summary>Where the counted stars are is worked out once, for hundreds of thousands of them in the background.</summary>
    private async void PrepareSoon()
    {
        int number = ++_preparing;
        Close();
        if (Objects is not { Count: > 0 } objects)
        {
            _counted = [];
            _drawing.InvalidateVisual();
            return;
        }

        // Waits for the other bindings, which change together with this one.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
        if (number != _preparing) return;
        var wcs = Wcs;
        var scales = Panels?.Where(p => p is { IsSolved: true, Wcs: not null }).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Wcs!.PixelScaleArcsec / 3600);
        var made = objects.Count < 3000 ? Prepare(objects, wcs, scales) : await Task.Run(() => Prepare(objects, wcs, scales));
        if (number != _preparing) return;
        _counted = made;
        _drawing.InvalidateVisual();
    }

    private static CountedMark[] Prepare(IReadOnlyList<AstrophotographyObject> objects, WcsMatrix? wcs, Dictionary<string, double>? scales)
    {
        var marks = new CountedMark[objects.Count];
        double own = (wcs?.PixelScaleArcsec ?? 0) / 3600;
        Parallel.For(0, marks.Length, i =>
        {
            var o = objects[i];
            var box = o.PhotoFrameBox;
            float size = Math.Max(box.Width, box.Height);
            Vector3 direction = default;
            double scale = o.PanelId != null && scales != null && scales.TryGetValue(o.PanelId, out double s) ? s : own;
            if (o.RaDegrees is { } ra && o.DecDegrees is { } dec) direction = SkyPoint.DirectionOf(ra, dec);
            else if (wcs != null && scales == null)
            {
                var at = wcs.PixelToEquatorial(o.CenterX, o.CenterY);
                direction = SkyPoint.DirectionOf(at.RaDegrees, at.DecDegrees);
            }
            else scale = 0;

            // With no scale of its own the mark still has a place in the sky.
            marks[i] = new CountedMark(direction, o.CenterX, o.CenterY, size, direction == default ? 0 : (float)Math.Max(size * scale, 1e-4), (byte)Math.Min(2, (int)o.Tier), i);
        });
        return marks;
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>Something drawn that can be clicked.</summary>
    private readonly record struct Mark(float X, float Y, float Radius, SkyPoint? At, object What);

    private sealed class Drawing(SkyMarks owner) : FrameworkElement
    {
        private const int MostStars = 420, MostDeepSky = 90, MostCounted = 7000;

        private static readonly Color Star = Color.FromRgb(245, 243, 238), Haze = Color.FromRgb(185, 187, 192), Vega = Color.FromRgb(169, 196, 255),
            Arcturus = Color.FromRgb(243, 188, 116), Betelgeuse = Color.FromRgb(242, 143, 124), Oxygen = Color.FromRgb(134, 211, 180);

        private static readonly Brush[] StarColours = [Brush(Vega), Brush(Star), Brush(Color.FromRgb(255, 232, 196)), Brush(Arcturus), Brush(Betelgeuse)];
        private static readonly Pen[] StarRings = StarColours.Select(b => Line(((SolidColorBrush)b).Color, 1.1, 190)).ToArray();
        private static readonly Pen FigureLine = Line(Vega, 1.1, 120), GridLine = Line(Haze, 0.8, 52), DeepSkyLine = Line(Arcturus, 1.2, 210), WideLine = Line(Arcturus, 1.1, 120),
            ClusterLine = Dotted(Arcturus, 1.5, 220), ChosenLine = Line(Vega, 2, 240), TargetLine = Line(Star, 1.6, 235), OddLine = Line(Betelgeuse, 1.6, 235), PointedLine = Line(Star, 1.6, 255),
            KeepLine = Line(Oxygen, 1.8, 230), LeaveLine = Line(Betelgeuse, 1.8, 230);
        private static readonly Brush NameGround = Brush(Color.FromRgb(9, 9, 10), 190);
        private static readonly Brush KeepFill = Brush(Oxygen, 26), LeaveFill = Brush(Betelgeuse, 56);
        private static readonly uint[] CountedColours = [Solid(Oxygen), Solid(Vega), Solid(Haze)];

        private readonly List<Mark> _marks = new(600);
        private readonly List<Rect> _names = new(40);
        private readonly Dictionary<(string, NameStyle), (FormattedText Light, FormattedText Dark)> _texts = [];
        private readonly Dictionary<int, bool> _overPhoto = [];
        private readonly Dictionary<MosaicPanel, (WcsMatrix Wcs, SkyPoint[] Edge)> _edges = new(ReferenceEqualityComparer.Instance);
        private double _dpi = 1;
        private WriteableBitmap? _picture;
        private uint[] _pixels = [];
        private bool _isCrowded;

        private enum NameStyle { Star, DeepSky, Figure, Chosen, Pointed, Small }

        private static SolidColorBrush Brush(Color c, byte alpha = 255)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            brush.Freeze();
            return brush;
        }

        private static Pen Line(Color c, double width, byte alpha)
        {
            var pen = new Pen(Brush(c, alpha), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            pen.Freeze();
            return pen;
        }

        private static Pen Dotted(Color c, double width, byte alpha)
        {
            var pen = new Pen(Brush(c, alpha), width) { DashStyle = new DashStyle([0.1, 2.4], 0), DashCap = PenLineCap.Round };
            pen.Freeze();
            return pen;
        }

        private static uint Solid(Color c) => 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

        private static uint Faded(uint colour, float solid)
        {
            uint Part(int shift) => (uint)(((colour >> shift) & 255) * solid) << shift;
            return Part(24) | Part(16) | Part(8) | Part(0);
        }

        public void ForgetPhotos()
        {
            _overPhoto.Clear();
            _edges.Clear();
        }

        public Mark? At(Point p)
        {
            Mark? best = null;
            double nearest = 1;
            foreach (var m in _marks)
            {
                double d = Math.Sqrt(((m.X - p.X) * (m.X - p.X)) + ((m.Y - p.Y) * (m.Y - p.Y))) / Math.Max(9, m.Radius);
                if (d < nearest) (nearest, best) = (d, m);
            }

            return best;
        }

        protected override void OnRender(DrawingContext dc)
        {
            _marks.Clear();
            _names.Clear();
            _isCrowded = false;
            if (owner._view is not { Width: > 8, Height: > 8 } view || !Reading.IsCompletedSuccessfully) return;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (dpi != _dpi || _texts.Count > 500) _texts.Clear();
            _dpi = dpi;

            var layers = owner.Layers;
            dc.PushClip(new RectangleGeometry(view.Area));
            if (view.HasSky && layers.HasFlag(SkyLayers.Grid)) DrawGrid(dc, view);
            DrawAreas(dc, view);
            if (layers.HasFlag(SkyLayers.Counted)) DrawCounted(dc, view, layers.HasFlag(SkyLayers.Certainty));
            if (view.HasSky)
            {
                if (layers.HasFlag(SkyLayers.Constellations)) DrawFigures(dc, view);
                DrawChosen(dc, view);
                DrawTarget(dc, view);
                if ((layers & SkyLayers.DeepSky) != 0) DrawDeepSky(dc, view, layers);
                if (layers.HasFlag(SkyLayers.Stars)) DrawStars(dc, view, layers.HasFlag(SkyLayers.StarNames));
                if (layers.HasFlag(SkyLayers.ConstellationNames)) NameFigures(dc, view);
            }

            DrawOdd(dc, view);
            DrawPointed(dc, view);
            dc.Pop();
        }

        // ------------------------------------------------------------ names

        private (FormattedText Light, FormattedText Dark) TextOf(string text, NameStyle style)
        {
            if (_texts.TryGetValue((text, style), out var known)) return known;
            var (colour, size, weight, alpha) = style switch
            {
                NameStyle.Star => (Star, 12.0, FontWeights.Normal, (byte)225),
                NameStyle.DeepSky => (Color.FromRgb(250, 214, 164), 12.0, FontWeights.Normal, (byte)240),
                NameStyle.Figure => (Vega, 13.5, FontWeights.Light, (byte)205),
                NameStyle.Chosen => (Vega, 12.5, FontWeights.SemiBold, (byte)255),
                NameStyle.Small => (Haze, 10.5, FontWeights.Normal, (byte)230),
                _ => (Star, 12.5, FontWeights.SemiBold, (byte)255),
            };
            var family = (style == NameStyle.Figure ? TryFindResource("DisplayFont") : TryFindResource("TextFont")) as FontFamily ?? new FontFamily("Segoe UI");
            FormattedText Make(Brush brush) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal), size, brush, _dpi);
            return _texts[(text, style)] = (Make(Brush(colour, alpha)), Make(Brush(Color.FromRgb(9, 9, 10), 120)));
        }

        /// <summary>Writes a name if there is room for it. A thin dark edge instead of a box keeps it readable over a photo.</summary>
        private bool Write(DrawingContext dc, SkyView view, string text, NameStyle style, double x, double y, bool centred = false, bool always = false)
        {
            var (light, dark) = TextOf(text, style);
            var at = new Point(Math.Round(centred ? x - (light.Width / 2) : x), Math.Round(y - (light.Height / 2)));
            var place = new Rect(at.X - 3, at.Y, light.Width + 6, light.Height);
            if (!always)
            {
                var area = view.Area;
                if (place.Left < area.Left + 4 || place.Right > area.Right - 4 || place.Top < area.Top + 4 || place.Bottom > area.Bottom - 4) return false;
                foreach (var other in _names)
                {
                    if (other.IntersectsWith(place)) return false;
                }
            }

            _names.Add(place);
            if (_isCrowded && style != NameStyle.Small) dc.DrawRoundedRectangle(NameGround, null, place, 5, 5);
            foreach (var (dx, dy) in ((double, double)[])[(-1, 0), (1, 0), (0, -1), (0, 1), (1, 1), (-1, -1)]) dc.DrawText(dark, new Point(at.X + dx, at.Y + dy));
            dc.DrawText(light, at);
            return true;
        }

        private static bool IsIn(SkyView view, float x, float y, float margin) => x > -margin && y > -margin && x < view.Width + margin && y < view.Height + margin;

        // ------------------------------------------------------------ constellations and grid

        private static Vector3 Between(Vector3 a, Vector3 b, float t) => Vector3.Normalize(a + ((b - a) * t));

        /// <summary>Adds a line between two places, in pieces that follow the sky on this kind of map.</summary>
        private static void AddLine(StreamGeometryContext to, SkyView view, in SkyPoint a, in SkyPoint b, float gap)
        {
            int pieces = view.Pieces;
            bool open = false;
            float lastX = 0, lastY = 0;
            for (int i = 0; i <= pieces; i++)
            {
                var at = i == 0 ? a : i == pieces ? b : SkyPoint.Of(Between(a.Direction, b.Direction, (float)i / pieces));
                if (!view.Place(at, out float x, out float y))
                {
                    open = false;
                    continue;
                }

                bool jumps = open && (Math.Abs(x - lastX) > view.PixelsPerDegree * 90 || Math.Abs(x - lastX) + Math.Abs(y - lastY) > 30000);
                float endX = x, endY = y;
                if (i == pieces && open) (endX, endY) = Shortened(lastX, lastY, x, y, gap);
                if (open && !jumps) to.LineTo(new Point(endX, endY), true, true);
                else
                {
                    float startX = x, startY = y;
                    if (i == 0)
                    {
                        var next = pieces == 1 ? b : SkyPoint.Of(Between(a.Direction, b.Direction, 1f / pieces));
                        if (view.Place(next, out float nx, out float ny)) (startX, startY) = Shortened(nx, ny, x, y, gap);
                    }

                    to.BeginFigure(new Point(startX, startY), false, false);
                }

                (open, lastX, lastY) = (true, x, y);
            }
        }

        /// <summary>The end of a line, a little before the star it leads to.</summary>
        private static (float X, float Y) Shortened(float fromX, float fromY, float x, float y, float gap)
        {
            float dx = x - fromX, dy = y - fromY, length = MathF.Sqrt((dx * dx) + (dy * dy));
            return length <= gap * 2 ? (x, y) : (x - (dx / length * gap), y - (dy / length * gap));
        }

        private static void DrawFigures(DrawingContext dc, SkyView view)
        {
            var lines = new StreamGeometry();
            using (var to = lines.Open())
            {
                foreach (var figure in SkyCatalogue.Figures)
                {
                    // The widest figure reaches about 50 degrees from its middle.
                    if (!SeesNear(view, figure.Middle, 50)) continue;
                    foreach (var (from, end) in figure.Lines)
                    {
                        if (SeesNear(view, from.Direction, 12) || SeesNear(view, end.Direction, 12)) AddLine(to, view, from, end, 6);
                    }
                }
            }

            lines.Freeze();
            dc.DrawGeometry(null, FigureLine, lines);
        }

        private static bool SeesNear(SkyView view, Vector3 direction, double degrees)
        {
            if (view.Reach <= -1) return true;
            double reach = Math.Acos(Math.Clamp(view.Reach, -1f, 1f)) + (degrees * (Math.PI / 180));
            return reach >= Math.PI || Vector3.Dot(direction, view.Middle.Direction) >= Math.Cos(reach);
        }

        private void NameFigures(DrawingContext dc, SkyView view)
        {
            foreach (var figure in SkyCatalogue.Figures)
            {
                if (!view.Sees(figure.Middle, 0.05f)) continue;
                var at = SkyPoint.Of(figure.Middle);
                if (!view.Place(at, out float x, out float y) || !IsIn(view, x, y, 0)) continue;
                if (Write(dc, view, figure.Name, NameStyle.Figure, x, y, centred: true)) _marks.Add(new Mark(x, y, 16, at, figure));
            }
        }

        private static void DrawGrid(DrawingContext dc, SkyView view)
        {
            double step = 45;
            foreach (double s in (double[])[30, 15, 10, 5, 2, 1, 0.5, 0.25, 0.1])
            {
                if (s * view.PixelsPerDegree < 75) break;
                step = s;
            }

            double reach = view.Reach <= -1 ? 180 : Math.Acos(Math.Clamp(view.Reach, -1f, 1f)) * (180 / Math.PI);
            double low = Math.Max(-90, view.Middle.Dec - reach), high = Math.Min(90, view.Middle.Dec + reach);
            double widest = Math.Max(Math.Abs(low), Math.Abs(high)) > 88 ? 180 : Math.Min(180, reach / Math.Cos(Math.Max(Math.Abs(low), Math.Abs(high)) * (Math.PI / 180)));
            double raStep = step * Math.Max(1, Math.Round(1 / Math.Max(0.08, Math.Cos(view.Middle.Dec * (Math.PI / 180)))));
            if (360 % raStep != 0) raStep = raStep < 30 ? Math.Max(step, 15) : 45;
            if (raStep / 2 > widest) raStep = step;
            var lines = new StreamGeometry();
            using (var to = lines.Open())
            {
                double first = Math.Ceiling((view.Middle.Ra - widest) / raStep) * raStep, last = Math.Min(first + 359.9, view.Middle.Ra + widest);
                for (double ra = first; ra <= last; ra += raStep) Run(to, t => new SkyPoint(ra, low + ((high - low) * t)), Math.Clamp((int)((high - low) / step * 3), 6, 60));
                double from = view.Middle.Ra - widest;
                for (double dec = Math.Ceiling(low / step) * step; dec <= high; dec += step)
                {
                    if (Math.Abs(dec) < 89.99) Run(to, t => new SkyPoint(from + (2 * widest * t), dec), Math.Clamp((int)(2 * widest / raStep * 4), 10, 120));
                }
            }

            lines.Freeze();
            dc.DrawGeometry(null, GridLine, lines);

            void Run(StreamGeometryContext to, Func<double, SkyPoint> at, int parts)
            {
                bool open = false;
                float lastX = 0;
                for (int i = 0; i <= parts; i++)
                {
                    if (!view.Place(at((double)i / parts), out float x, out float y) || Math.Abs(x) + Math.Abs(y) > 40000)
                    {
                        open = false;
                        continue;
                    }

                    if (open && Math.Abs(x - lastX) < Math.Max(view.PixelsPerDegree * 90, 200)) to.LineTo(new Point(x, y), true, true);
                    else to.BeginFigure(new Point(x, y), false, false);
                    (open, lastX) = (true, x);
                }
            }
        }

        // ------------------------------------------------------------ stars and deep sky

        private void DrawStars(DrawingContext dc, SkyView view, bool names)
        {
            // Twice as close shows stars about one magnitude fainter; over a photo the photo itself has them.
            double faintest = Math.Clamp(4.4 + (0.95 * Math.Log2(Math.Max(view.PixelsPerDegree, 1) / 10)), 3.2, 10.5) - (view.IsPhoto ? 1.2 : 0);
            int most = view.IsPhoto ? 70 : MostStars, drawn = 0;
            var stars = SkyCatalogue.Stars;
            for (int i = 0; i < stars.Length && drawn < most; i++)
            {
                ref readonly var s = ref stars[i];
                if (s.Mag > faintest) break;
                var direction = new Vector3(s.X, s.Y, s.Z);
                if (!view.Sees(direction)) continue;
                var at = new SkyPoint(s.RaDeg, s.DecDeg, direction);
                if (!view.Place(at, out float x, out float y) || !IsIn(view, x, y, 4)) continue;
                drawn++;
                int colour = s.Bv switch { < 0.0f => 0, < 0.35f => 1, < 0.8f => 2, < 1.3f => 3, _ => 4 };
                double size = Math.Clamp((faintest + 0.9 - s.Mag) * 0.62, 0.8, 4.6);
                if (view.IsPhoto || IsOverPhoto(i, at)) dc.DrawEllipse(null, StarRings[colour], new Point(x, y), size + 4.5, size + 4.5);
                else dc.DrawEllipse(StarColours[colour], null, new Point(x, y), size, size);
                _marks.Add(new Mark(x, y, (float)Math.Max(9, size + 6), at, s));
            }

            if (!names) return;
            int written = 0;
            foreach (var star in SkyCatalogue.NamedStars)
            {
                if (written >= 9 || star.Magnitude > faintest + 0.5) break;
                if (!view.Sees(star.At.Direction) || !view.Place(star.At, out float x, out float y)) continue;
                if (Write(dc, view, star.Name, NameStyle.Star, x + 12, y)) written++;
            }
        }

        /// <summary>A star of the catalogue may not hide the same star in the photo.</summary>
        private bool IsOverPhoto(int star, in SkyPoint at)
        {
            if (_overPhoto.TryGetValue(star, out bool known)) return known;
            bool over = false;
            foreach (var p in owner.Panels ?? [])
            {
                if (p is not { IsVisible: true, IsSolved: true, Wcs: { } wcs }) continue;
                var middle = SkyPoint.DirectionOf(wcs.CenterCoordinates.RaDegrees, wcs.CenterCoordinates.DecDegrees);
                double reach = Math.Min(85, Math.Max(wcs.FovWidthDegrees, wcs.FovHeightDegrees));
                if (Vector3.Dot(middle, at.Direction) < Math.Cos(reach * (Math.PI / 180))) continue;
                if (!wcs.EquatorialToPixel(at.Ra, at.Dec, out double x, out double y) || x < 0 || y < 0 || x > p.Width || y > p.Height) continue;
                over = true;
                break;
            }

            return _overPhoto[star] = over;
        }

        private void DrawDeepSky(DrawingContext dc, SkyView view, SkyLayers layers)
        {
            int drawn = 0, written = 0;
            foreach (var d in SkyCatalogue.DeepSky)
            {
                if (drawn >= MostDeepSky) break;
                var layer = d.Kind switch { DeepSkyKind.Galaxy => SkyLayers.Galaxies, DeepSkyKind.Nebula => SkyLayers.Nebulae, _ => SkyLayers.Clusters };
                if ((layers & layer) == 0) continue;
                double wide = d.Size * view.PixelsPerDegree;
                // The many small ones only when one is close enough to make them out.
                if (!d.IsFamous && (view.PixelsPerDegree < 45 || wide < 9)) continue;
                if (!view.Sees(d.At.Direction, 0.005f) || !view.Place(d.At, out float x, out float y) || !IsIn(view, x, y, 20)) continue;
                drawn++;
                double r = Math.Clamp(wide / 2, 6, 2000);
                Draw(dc, d.Kind, x, y, r);
                _marks.Add(new Mark(x, y, (float)Math.Clamp(r, 10, 26), d.At, d));
                if (written >= 12) continue;
                double below = r > 60 ? 0 : r + 11;
                if (Write(dc, view, d.Name, NameStyle.DeepSky, x, y + below, centred: true)) written++;
            }
        }

        /// <summary>The signs of star atlases: an ellipse is a galaxy, a square a nebula, dots in a circle a cluster.</summary>
        private static void Draw(DrawingContext dc, DeepSkyKind kind, double x, double y, double r)
        {
            var at = new Point(x, y);
            if (kind == DeepSkyKind.Cluster) dc.DrawEllipse(null, ClusterLine, at, r, r);
            else if (r > 16) dc.DrawEllipse(null, WideLine, at, r, r);
            else if (kind == DeepSkyKind.Nebula) dc.DrawRoundedRectangle(null, DeepSkyLine, new Rect(x - r, y - r, r * 2, r * 2), 2.5, 2.5);
            else
            {
                dc.PushTransform(new RotateTransform(-28, x, y));
                dc.DrawEllipse(null, DeepSkyLine, at, r * 1.25, r * 0.62);
                dc.Pop();
            }
        }

        // ------------------------------------------------------------ what the user chose

        private SkyPoint[] EdgeOf(MosaicPanel p)
        {
            if (_edges.TryGetValue(p, out var known) && ReferenceEquals(known.Wcs, p.Wcs)) return known.Edge;
            const int side = 16;
            var edge = new SkyPoint[(side * 4) + 1];
            for (int i = 0; i < edge.Length; i++)
            {
                double t = (double)(i % side) / side;
                var (x, y) = (i / side % 4) switch { 0 => (t, 0.0), 1 => (1.0, t), 2 => (1 - t, 1.0), _ => (0.0, 1 - t) };
                edge[i] = new SkyPoint(p.Wcs!.PixelToEquatorial(x * p.Width, y * p.Height));
            }

            _edges[p] = (p.Wcs!, edge);
            return edge;
        }

        private void DrawChosen(DrawingContext dc, SkyView view)
        {
            foreach (var p in owner.Panels ?? [])
            {
                if (p is not { IsSelected: true, IsVisible: true, IsSolved: true, Wcs: not null, Width: > 0, Height: > 0 }) continue;
                var line = new StreamGeometry();
                Point? top = null;
                using (var to = line.Open())
                {
                    bool open = false;
                    float lastX = 0;
                    foreach (var at in EdgeOf(p))
                    {
                        if (!view.Place(at, out float x, out float y))
                        {
                            open = false;
                            continue;
                        }

                        if (open && Math.Abs(x - lastX) < Math.Max(view.PixelsPerDegree * 90, 200)) to.LineTo(new Point(x, y), true, true);
                        else to.BeginFigure(new Point(x, y), false, false);
                        (open, lastX) = (true, x);
                        if (IsIn(view, x, y, -30) && (top == null || y < top.Value.Y)) top = new Point(x, y);
                    }
                }

                line.Freeze();
                dc.DrawGeometry(null, ChosenLine, line);
                if (top is { } t) Write(dc, view, p.Name, NameStyle.Chosen, t.X, t.Y > 30 ? t.Y - 13 : t.Y + 15, centred: true);
            }
        }

        private void DrawTarget(DrawingContext dc, SkyView view)
        {
            if (owner.Target is not { } target) return;
            var at = new SkyPoint(target.Coordinates);
            if (!view.Sees(at.Direction, 0.005f) || !view.Place(at, out float x, out float y)) return;
            const double r = 20;
            foreach (double a in (double[])[45, 135, 225, 315])
            {
                double c = Math.Cos(a * (Math.PI / 180)), s = Math.Sin(a * (Math.PI / 180));
                dc.DrawLine(TargetLine, new Point(x + (c * r), y + (s * r)), new Point(x + (c * (r + 9)), y + (s * (r + 9))));
            }

            dc.DrawEllipse(null, TargetLine, new Point(x, y), r, r);
            string name = target.CommonName;
            int dash = name.LastIndexOf(" - ", StringComparison.Ordinal);
            Write(dc, view, dash > 0 ? name[..dash] : name, NameStyle.Pointed, x, y + r + 16, centred: true, always: true);
        }

        private void DrawPointed(DrawingContext dc, SkyView view)
        {
            if ((owner._open ?? owner._pointed) is not { } mark) return;
            float x = 0, y = 0;
            bool seen = mark.What is CountedMark counted ? view.Place(counted, out x, out y) : mark.At is { } at && view.Place(at, out x, out y);
            if (!seen) return;
            if (mark.What is not ConstellationFigure) dc.DrawEllipse(null, PointedLine, new Point(x, y), Math.Clamp(mark.Radius + 2, 8, 30), Math.Clamp(mark.Radius + 2, 8, 30));
            if (owner._open != null) return;
            string name = mark.What switch
            {
                DeepSkyEntry d => d.Name,
                HipparcosStar s => SkyCatalogue.NameAt(new SkyPoint(s.RaDeg, s.DecDeg))?.Name ?? "",
                _ => "",
            };
            if (name.Length > 0) Write(dc, view, name, NameStyle.Pointed, x, y - Math.Clamp(mark.Radius, 8, 30) - 14, centred: true, always: true);
        }

        private void DrawAreas(DrawingContext dc, SkyView view)
        {
            foreach (var (exclude, corners) in owner.Areas)
            {
                var shape = new StreamGeometry();
                bool whole = corners.Length > 2;
                using (var to = shape.Open())
                {
                    for (int i = 0; i < corners.Length && whole; i++)
                    {
                        whole = view.Place(corners[i], out float x, out float y);
                        if (!whole) break;
                        if (i == 0) to.BeginFigure(new Point(x, y), true, true);
                        else to.LineTo(new Point(x, y), true, false);
                    }
                }

                if (!whole) continue;
                shape.Freeze();
                dc.DrawGeometry(exclude ? LeaveFill : KeepFill, exclude ? LeaveLine : KeepLine, shape);
            }
        }

        // ------------------------------------------------------------ counted stars

        private void DrawOdd(DrawingContext dc, SkyView view)
        {
            if (owner.Objects is not { } objects) return;
            int drawn = 0;
            foreach (var mark in Odd(objects))
            {
                if (!view.Place(mark, out float x, out float y) || !IsIn(view, x, y, 10)) continue;
                if (++drawn > 60) return;
                const double r = 12;
                dc.DrawEllipse(null, OddLine, new Point(x, y), r, r);
                foreach (var (dx, dy) in ((double, double)[])[(1, 0), (-1, 0), (0, 1), (0, -1)]) dc.DrawLine(OddLine, new Point(x + (dx * (r + 3)), y + (dy * (r + 3))), new Point(x + (dx * (r + 8)), y + (dy * (r + 8))));
                _marks.Add(new Mark(x, y, 16, null, mark));
            }
        }

        private CountedMark[]? _oddOf;
        private CountedMark[] _odd = [];

        private CountedMark[] Odd(IReadOnlyList<AstrophotographyObject> objects)
        {
            var counted = owner._counted;
            if (ReferenceEquals(_oddOf, counted)) return _odd;
            _oddOf = counted;
            return _odd = counted.Where(m => m.Index < objects.Count && objects[m.Index].IsAnomaly).ToArray();
        }

        /// <summary>
        /// The squares are drawn into a picture by hand, because there can be thousands of them in every step of a
        /// movement. Where they would cover each other they get smaller, and some wait until one comes closer.
        /// </summary>
        private void DrawCounted(DrawingContext dc, SkyView view, bool certainty)
        {
            var marks = owner._counted;
            if (marks.Length == 0) return;
            var seen = ArrayPool<(float X, float Y, int Index)>.Shared.Rent(marks.Length);
            try
            {
                int count = 0;
                var area = view.Area;
                float left = (float)area.Left - 20, top = (float)area.Top - 20, right = (float)area.Right + 20, bottom = (float)area.Bottom + 20;
                for (int i = 0; i < marks.Length; i++)
                {
                    if (view.Place(marks[i], out float x, out float y) && x > left && y > top && x < right && y < bottom) seen[count++] = (x, y, i);
                }

                if (count == 0) return;
                // Always the same ones stay while the view moves.
                int every = 1;
                while (count / every > MostCounted) every *= 2;
                float room = (float)Math.Sqrt(Math.Max(1, area.Width * area.Height) / (count / every));
                float smallest = Math.Clamp(room * 0.42f, 4, 11), largest = Math.Clamp(room * 1.2f, smallest, 60);

                double scale = _dpi;
                int width = (int)Math.Ceiling(view.Width * scale), height = (int)Math.Ceiling(view.Height * scale);
                if (_pixels.Length != width * height) _pixels = new uint[width * height];
                else Array.Clear(_pixels);
                int thick = Math.Max(1, (int)Math.Round(1.25 * scale));
                // Where many stand close together the photo still has to show through.
                float solid = Math.Clamp(room / 24, 0.42f, 1);
                _isCrowded = count / every > 250;
                for (int tier = 2; tier >= 0; tier--)
                {
                    uint colour = Faded(CountedColours[tier], solid);
                    for (int k = 0; k < count; k++)
                    {
                        var (x, y, i) = seen[k];
                        ref readonly var mark = ref marks[i];
                        if (mark.Tier != tier || (every > 1 && ((i * 2654435761u) >> 16) % every != 0)) continue;
                        float size = Math.Clamp(view.SizeOf(mark), smallest, largest);
                        Square(width, height, (int)((x - (size / 2)) * scale), (int)((y - (size / 2)) * scale), Math.Max(3, (int)Math.Round(size * scale)), thick, colour);
                    }
                }

                if (_picture == null || _picture.PixelWidth != width || _picture.PixelHeight != height) _picture = new WriteableBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32, null);
                _picture.WritePixels(new Int32Rect(0, 0, width, height), _pixels, width * 4, 0);
                dc.DrawImage(_picture, new Rect(0, 0, width / scale, height / scale));

                if (count > 1200) return;
                bool writes = certainty && count <= 90 && owner.Objects != null;
                for (int k = 0; k < count; k++)
                {
                    var (x, y, i) = seen[k];
                    float size = Math.Clamp(view.SizeOf(marks[i]), smallest, largest);
                    _marks.Add(new Mark(x, y, size * 0.7f, null, marks[i]));
                    if (writes && i < owner.Objects!.Count) Write(dc, view, CataloguePlateSolver.UseTurkishLanguage ? $"%{owner.Objects[i].Confidence * 100:0}" : $"{owner.Objects[i].Confidence * 100:0}%", NameStyle.Small, x, y + (size / 2) + 8, centred: true);
                }
            }
            finally
            {
                ArrayPool<(float, float, int)>.Shared.Return(seen);
            }
        }

        private void Square(int width, int height, int x, int y, int size, int thick, uint colour)
        {
            thick = Math.Min(thick, Math.Max(1, size / 3));
            for (int t = 0; t < thick; t++)
            {
                Across(y + t);
                Across(y + size - 1 - t);
                Down(x + t);
                Down(x + size - 1 - t);
            }

            void Across(int row)
            {
                if ((uint)row >= (uint)height) return;
                int from = Math.Max(0, x), to = Math.Min(width, x + size);
                if (from < to) _pixels.AsSpan((row * width) + from, to - from).Fill(colour);
            }

            void Down(int column)
            {
                if ((uint)column >= (uint)width) return;
                for (int row = Math.Max(0, y), end = Math.Min(height, y + size); row < end; row++) _pixels[(row * width) + column] = colour;
            }
        }
    }
}

/// <summary>What is known about one object, next to it.</summary>
public sealed class SkyCard : Border
{
    private readonly StackPanel _lines = new();

    public SkyCard()
    {
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        MaxWidth = 290;
        Padding = new Thickness(16, 12, 16, 14);
        CornerRadius = new CornerRadius(12);
        Child = _lines;
        SetResourceReference(BackgroundProperty, "Raised");
        Motion.SetShown(this, false);
        // A click on the card is not one on the map behind it.
        MouseDown += (_, e) => e.Handled = true;
        MouseUp += (_, e) => e.Handled = true;
    }

    public void Say(string title, IEnumerable<string> lines)
    {
        _lines.Children.Clear();
        var name = new TextBlock { Text = title, FontSize = 16, TextWrapping = TextWrapping.Wrap };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Star");
        name.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        _lines.Children.Add(name);
        foreach (string line in lines)
        {
            var text = new TextBlock { Text = line, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Haze");
            _lines.Children.Add(text);
        }
    }
}
