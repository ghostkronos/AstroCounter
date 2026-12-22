using AstroCounter.Core.Processing;
namespace AstroCounter.UI;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Models;

/// <summary>
/// A non-clipping container Grid that disables WPF's automatic layout slot clipping,
/// allowing 2D astrophotography mosaic tiles, constellation lines, and reference stars
/// to render seamlessly across the entire infinite viewport without being cropped by a bounding box.
/// </summary>
public class InfiniteCanvasPanel : System.Windows.Controls.Grid
{
    public InfiniteCanvasPanel()
    {
        ClipToBounds = false;
    }

    protected override Geometry? GetLayoutClip(Size layoutSlotSize) => null;
}

/// <summary>
/// The picture of the flat map, the areas to count and the one being drawn. The marks over them are drawn by
/// <see cref="Sky.SkyMarks"/>, so this one stays as it is while the map moves.
/// </summary>
public sealed class DetectionOverlay : FrameworkElement
{
    public DetectionOverlay()
    {
        ClipToBounds = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.LowQuality);
    }

    protected override Geometry? GetLayoutClip(Size layoutSlotSize) => null;

    public static readonly DependencyProperty RegionsProperty = DependencyProperty.Register(
        nameof(Regions), typeof(IReadOnlyList<SelectionRegion>), typeof(DetectionOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MosaicPanelsProperty = DependencyProperty.Register(
        nameof(MosaicPanels), typeof(IReadOnlyList<MosaicPanel>), typeof(DetectionOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WcsProperty = DependencyProperty.Register(
        nameof(Wcs), typeof(WcsMatrix), typeof(DetectionOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MosaicEquirectangularProjectionProperty = DependencyProperty.Register(
        nameof(MosaicEquirectangularProjection), typeof(EquirectangularProjection), typeof(DetectionOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public EquirectangularProjection? MosaicEquirectangularProjection
    {
        get => (EquirectangularProjection?)GetValue(MosaicEquirectangularProjectionProperty);
        set => SetValue(MosaicEquirectangularProjectionProperty, value);
    }

    public static readonly DependencyProperty MosaicCompositeBitmapProperty = DependencyProperty.Register(
        nameof(MosaicCompositeBitmap), typeof(System.Windows.Media.Imaging.BitmapSource), typeof(DetectionOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public System.Windows.Media.Imaging.BitmapSource? MosaicCompositeBitmap
    {
        get => (System.Windows.Media.Imaging.BitmapSource?)GetValue(MosaicCompositeBitmapProperty);
        set => SetValue(MosaicCompositeBitmapProperty, value);
    }

    public static readonly DependencyProperty CompositeOpacityProperty = DependencyProperty.Register(
        nameof(CompositeOpacity), typeof(double), typeof(DetectionOverlay),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double CompositeOpacity
    {
        get => (double)GetValue(CompositeOpacityProperty);
        set => SetValue(CompositeOpacityProperty, value);
    }


    private static readonly Brush LabelBackground = MakeBrush(23, 24, 26, 215);
    private static readonly Brush ExcludeFill = MakeBrush(220, 38, 38, 80);
    private static readonly Brush IncludeFill = MakeBrush(16, 185, 129, 28);
    private static readonly Color ExcludeColor = Color.FromRgb(248, 113, 113);
    private static readonly Color IncludeColor = Color.FromRgb(52, 211, 153);

    private double _zoom = 1.0;
    private Rect _viewport = Rect.Empty;

    private static readonly Brush EquirectangularSkyBrush = CreateEquirectangularSkyBrush();

    private static Brush CreateEquirectangularSkyBrush()
    {
        var brush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new GradientStop(Color.FromRgb(9, 9, 10), 0.0),
                new GradientStop(Color.FromRgb(16, 17, 20), 0.5),
                new GradientStop(Color.FromRgb(9, 9, 10), 1.0)
            },
            new Point(0.5, 0.0),
            new Point(0.5, 1.0));
        brush.Freeze();
        return brush;
    }
    private IReadOnlyList<Vector2>? _previewPoints;
    private Vector2? _previewCursor;
    private RegionKind _previewKind = RegionKind.Exclude;
    private bool _previewIsRectangle;

    public IReadOnlyList<SelectionRegion>? Regions
    {
        get => (IReadOnlyList<SelectionRegion>?)GetValue(RegionsProperty);
        set => SetValue(RegionsProperty, value);
    }

    public IReadOnlyList<MosaicPanel>? MosaicPanels
    {
        get => (IReadOnlyList<MosaicPanel>?)GetValue(MosaicPanelsProperty);
        set => SetValue(MosaicPanelsProperty, value);
    }

    public WcsMatrix? Wcs
    {
        get => (WcsMatrix?)GetValue(WcsProperty);
        set => SetValue(WcsProperty, value);
    }

    /// <summary>Only what keeps its thickness on the screen has to be drawn again when the picture gets larger.</summary>
    private bool HasLinesOfScreenWidth => Regions is { Count: > 0 } || _previewPoints != null || MosaicPanels?.Any(p => p.IsSelected || !p.IsSolved) == true;

    /// <summary>Current zoom factor of the surrounding scale transform.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            if (Math.Abs(_zoom - value) < 1e-9) return;
            _zoom = value;
            if (HasLinesOfScreenWidth) InvalidateVisual();
        }
    }

    /// <summary>Visible part of the image in image pixel coordinates (used for culling).</summary>
    public Rect Viewport
    {
        get => _viewport;
        set
        {
            if (_viewport == value) return;
            _viewport = value;
            if (MosaicEquirectangularProjection == null && MosaicPanels is { Count: > 1 }) InvalidateVisual();
        }
    }

    public void SetPreview(IReadOnlyList<Vector2>? points, Vector2? cursor, RegionKind kind, bool isRectangle)
    {
        _previewPoints = points;
        _previewCursor = cursor;
        _previewKind = kind;
        _previewIsRectangle = isRectangle;
        InvalidateVisual();
    }

    public void ClearPreview() => SetPreview(null, null, _previewKind, false);

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double height = ActualHeight;

        var eqProj = MosaicEquirectangularProjection;
        // Transparent fill in raw single-photo mode; deep night-sky celestial gradient in equirectangular mode.
        dc.DrawRectangle(eqProj != null ? EquirectangularSkyBrush : Brushes.Transparent, null, new Rect(0, 0, width, height));

        double inv = 1.0 / Math.Max(_zoom, 0.20);

        // Layer 0: Background Photo Mosaic Panels (Equirectangular Composite or Legacy Flat Affine)
        if (eqProj != null || (MosaicPanels != null && MosaicPanels.Count > 0))
        {
            DrawMosaicPanels(dc, inv, width, height);
        }

        // Layer 5: Regions (Scan Polygons)
        DrawRegions(dc, inv);

        // Layer 8: Drawing Tool Preview
        DrawPreview(dc, inv);
    }

    private void DrawRegions(DrawingContext dc, double inv)
    {
        var regions = Regions;
        if (regions == null) return;

        foreach (var region in regions)
        {
            bool exclude = region.Kind == RegionKind.Exclude;
            var pen = new Pen(new SolidColorBrush(exclude ? ExcludeColor : IncludeColor), 2.0 * inv);
            pen.Freeze();

            dc.DrawGeometry(exclude ? ExcludeFill : IncludeFill, pen, BuildPolygon(region.Points, closed: true));
        }
    }

    private void DrawPreview(DrawingContext dc, double inv)
    {
        var points = _previewPoints;
        if (points == null || points.Count == 0) return;

        bool exclude = _previewKind == RegionKind.Exclude;
        var color = exclude ? ExcludeColor : IncludeColor;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, 2.0 * inv) { DashStyle = DashStyles.Dash };
        pen.Freeze();

        if (_previewIsRectangle && points.Count >= 3)
        {
            dc.DrawGeometry(exclude ? ExcludeFill : IncludeFill, pen, BuildPolygon(points, closed: true));
            return;
        }

        var chain = new List<Vector2>(points);
        if (_previewCursor.HasValue) chain.Add(_previewCursor.Value);

        if (chain.Count >= 2)
        {
            dc.DrawGeometry(null, pen, BuildPolygon(chain, closed: false));
        }

        for (int i = 0; i < points.Count; i++)
        {
            double radius = (i == 0 ? 6.0 : 4.0) * inv;
            dc.DrawEllipse(brush, null, new Point(points[i].X, points[i].Y), radius, radius);
        }
    }

    private static StreamGeometry BuildPolygon(IReadOnlyList<Vector2> points, bool closed)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, points[0].Y), isFilled: closed, isClosed: closed);
            for (int i = 1; i < points.Count; i++)
            {
                ctx.LineTo(new Point(points[i].X, points[i].Y), isStroked: true, isSmoothJoin: false);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private static readonly Dictionary<string, System.Windows.Media.Imaging.BitmapSource> _panelBitmapCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, System.Windows.Media.Imaging.BitmapSource> _featheredBitmapCache = new(StringComparer.OrdinalIgnoreCase);

    public static void CachePanelBitmap(string? path, System.Windows.Media.Imaging.BitmapSource? bmp)
    {
        if (!string.IsNullOrEmpty(path) && bmp != null)
        {
            _panelBitmapCache[path] = bmp;
            PurgeFeatheredCacheForPath(path);
        }
    }

    public static void ClearPanelCache()
    {
        _panelBitmapCache.Clear();
        _featheredBitmapCache.Clear();
    }

    public static void InvalidatePanelCache(string? path)
    {
        if (!string.IsNullOrEmpty(path))
        {
            _panelBitmapCache.Remove(path);
            PurgeFeatheredCacheForPath(path);
        }
    }

    private static void PurgeFeatheredCacheForPath(string path)
    {
        string prefix = path + "_";
        var keysToRemove = new List<string>();
        foreach (string k in _featheredBitmapCache.Keys)
        {
            if (k.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                keysToRemove.Add(k);
            }
        }
        foreach (string k in keysToRemove)
        {
            _featheredBitmapCache.Remove(k);
        }
    }

    /// <summary>
    /// Hit-tests which mosaic panel (from top-most to bottom-most layer) contains the given 2D canvas coordinate.
    /// </summary>
    public MosaicPanel? HitTestPanelAtCanvasPoint(Point canvasPt)
    {
        var panels = MosaicPanels;
        var eqProj = MosaicEquirectangularProjection;
        if (panels == null || panels.Count == 0) return null;

        if (eqProj != null)
        {
            eqProj.CanvasToEquatorial(canvasPt.X, canvasPt.Y, out double raDeg, out double decDeg);
            var sky = new CelestialCoordinates(raDeg, decDeg);
            double decRad = sky.DecRadians;
            double raRad = sky.RaRadians;
            double sx = Math.Cos(decRad) * Math.Cos(raRad);
            double sy = Math.Cos(decRad) * Math.Sin(raRad);
            double sz = Math.Sin(decRad);

            for (int pIndex = panels.Count - 1; pIndex >= 0; pIndex--)
            {
                var p = panels[pIndex];
                if (!p.IsVisible || p.Opacity < 0.06 || !p.IsSolved || p.Wcs == null || p.Width <= 0 || p.Height <= 0) continue;

                if (p.Wcs.EquatorialToPixel(sky, out double lx, out double ly) &&
                    lx >= 0 && lx <= p.Width && ly >= 0 && ly <= p.Height)
                {
                    var rt = p.Wcs.PixelToEquatorial(lx, ly);
                    double dot = (sx * Math.Cos(rt.DecRadians) * Math.Cos(rt.RaRadians))
                               + (sy * Math.Cos(rt.DecRadians) * Math.Sin(rt.RaRadians))
                               + (sz * Math.Sin(rt.DecRadians));
                    if (dot >= 0.96)
                    {
                        return p;
                    }
                }
            }
            return null;
        }

        var wcs = Wcs;
        if (panels.Count == 1)
        {
            var p0 = panels[0];
            if (p0.IsVisible && canvasPt.X >= 0 && canvasPt.X <= p0.Width && canvasPt.Y >= 0 && canvasPt.Y <= p0.Height)
            {
                return p0;
            }
            return null;
        }

        for (int pIndex = panels.Count - 1; pIndex >= 0; pIndex--)
        {
            var p = panels[pIndex];
            if (!p.IsVisible || p.Width <= 0 || p.Height <= 0) continue;

            var tr = MosaicProject.GetPanelCanvasTransform(p, wcs, pIndex);
            var matrix = new Matrix(tr.M11, tr.M12, tr.M21, tr.M22, tr.OffsetX, tr.OffsetY);
            if (!matrix.HasInverse) continue;
            matrix.Invert();

            Point localPt = matrix.Transform(canvasPt);
            if (localPt.X >= 0 && localPt.X <= p.Width && localPt.Y >= 0 && localPt.Y <= p.Height)
            {
                return p;
            }
        }

        return null;
    }

    public static System.Windows.Media.Imaging.BitmapSource? GetPanelBitmap(MosaicPanel? panel)
    {
        if (panel == null) return null;
        if (panel.CachedBitmap is System.Windows.Media.Imaging.BitmapSource bs) return bs;
        if (!string.IsNullOrEmpty(panel.FilePath))
        {
            var loaded = GetOrLoadPanelBitmap(panel.FilePath);
            if (loaded != null)
            {
                if (panel.CachedBitmap is SkiaSharp.SKBitmap sk)
                {
                    panel.CachedSkiaBitmap ??= sk;
                }
                panel.CachedBitmap = loaded;
                return loaded;
            }
        }
        return null;
    }

    public static System.Windows.Media.Imaging.BitmapSource? GetOrLoadPanelBitmap(string? path)
    {
        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
            return null;

        if (_panelBitmapCache.TryGetValue(path, out var cached))
            return cached;

        if (ReadPanelBitmap(path) is not { } read) return null;
        _panelBitmapCache[path] = read;
        return read;
    }

    /// <summary>The picture of a photo as far as it is in memory. Null means that it has to be read first.</summary>
    public static System.Windows.Media.Imaging.BitmapSource? PeekPanelBitmap(MosaicPanel panel) =>
        panel.CachedBitmap as System.Windows.Media.Imaging.BitmapSource
        ?? (!string.IsNullOrEmpty(panel.FilePath) && _panelBitmapCache.TryGetValue(panel.FilePath, out var cached) ? cached : null);

    /// <summary>Reads the picture of a photo, bounded in size. It touches no cache and may run in the background.</summary>
    public static System.Windows.Media.Imaging.BitmapSource? ReadPanelBitmap(string path)
    {
        try
        {
            // Windows would show only the small embedded preview of a DNG, at the wrong size.
            if (path.EndsWith(".dng", StringComparison.OrdinalIgnoreCase)
                || AstroCounter.Core.Processing.PictureOrientation.Of(path) != SkiaSharp.SKEncodedOrigin.TopLeft)
            {
                throw new NotSupportedException();
            }

            string fullPath = System.IO.Path.GetFullPath(path);
            var uri = new Uri(fullPath, UriKind.Absolute);
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = uri;
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 2048;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            try
            {
                using var skBitmap = AstroCounter.Core.Processing.ImagePreprocessor.LoadImage(path);
                using var converted = skBitmap.ColorType == SkiaSharp.SKColorType.Bgra8888
                    ? skBitmap.Copy()
                    : skBitmap.Copy(SkiaSharp.SKColorType.Bgra8888);

                var wb = new System.Windows.Media.Imaging.WriteableBitmap(
                    converted.Width,
                    converted.Height,
                    96, 96,
                    System.Windows.Media.PixelFormats.Bgra32,
                    null);

                wb.WritePixels(
                    new Int32Rect(0, 0, converted.Width, converted.Height),
                    converted.GetPixels(),
                    converted.ByteCount,
                    converted.RowBytes);

                wb.Freeze();
                return wb;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Returns a panel bitmap with soft feathered alpha borders to eliminate hard seams and Z-buffer artifacts
    /// when blending multiple mosaic panels together on the celestial sphere or 2D mosaic preview.
    /// </summary>
    public static System.Windows.Media.Imaging.BitmapSource? GetOrLoadFeatheredPanelBitmap(
        string? path,
        System.Windows.Media.Imaging.BitmapSource? fallback = null,
        double featherFraction = 0.12,
        EdgeOverlap edges = EdgeOverlap.All,
        bool[]? perimeterMask = null,
        long maskHash = 0,
        float[]? perimeterDepth = null)
    {
        var baseBmp = fallback ?? GetOrLoadPanelBitmap(path);
        if (baseBmp == null) return null;

        if (perimeterMask != null)
        {
            bool anyTrue = false;
            for (int i = 0; i < perimeterMask.Length; i++)
            {
                if (perimeterMask[i]) { anyTrue = true; break; }
            }
            if (!anyTrue) return baseBmp; // 100% solid outer borders
        }
        else if (edges == EdgeOverlap.None)
        {
            return baseBmp;
        }

        double fraction = Math.Clamp(featherFraction, 0.02, 0.35);
        string key = FeatherKey(path, baseBmp, featherFraction, edges, maskHash);
        if (_featheredBitmapCache.TryGetValue(key, out var cached))
            return cached;

        return KeepFeathered(key, CreateFeatheredBitmap(baseBmp, fraction, edges, perimeterMask, perimeterDepth));
    }

    private static string FeatherKey(string? path, System.Windows.Media.Imaging.BitmapSource picture, double featherFraction, EdgeOverlap edges, long maskHash)
    {
        double fraction = Math.Clamp(featherFraction, 0.02, 0.35);
        long hash = maskHash != 0 ? maskHash : (long)edges;
        return !string.IsNullOrEmpty(path)
            ? $"{path}_{picture.GetHashCode()}_{fraction:F3}_{hash}"
            : $"{picture.GetHashCode()}_{fraction:F3}_{hash}";
    }

    /// <summary>
    /// The picture with soft edges if it is there or needs none. Otherwise what makes it, to be run in the background;
    /// its result goes to <see cref="KeepFeathered"/>.
    /// </summary>
    public static (System.Windows.Media.Imaging.BitmapSource? Ready, string Key, Func<System.Windows.Media.Imaging.BitmapSource>? Make) FindFeathered(
        MosaicPanel p, System.Windows.Media.Imaging.BitmapSource picture)
    {
        if (!Array.Exists(p.PerimeterOverlapMask, inside => inside)) return (picture, "", null);
        string key = FeatherKey(p.FilePath, picture, p.FeatherFraction, p.OverlappingEdges, p.OverlapMaskHash);
        if (_featheredBitmapCache.TryGetValue(key, out var cached)) return (cached, key, null);
        double fraction = Math.Clamp(p.FeatherFraction, 0.02, 0.35);
        // The panel's own arrays are written again when the photos change.
        var (edges, mask, depth) = (p.OverlappingEdges, (bool[])p.PerimeterOverlapMask.Clone(), (float[])p.PerimeterOverlapDepth.Clone());
        return (null, key, () => CreateFeatheredBitmap(picture, fraction, edges, mask, depth));
    }

    public static System.Windows.Media.Imaging.BitmapSource KeepFeathered(string key, System.Windows.Media.Imaging.BitmapSource feathered)
    {
        if (_featheredBitmapCache.Count > 64)
        {
            _featheredBitmapCache.Clear();
        }
        _featheredBitmapCache[key] = feathered;
        return feathered;
    }

    public static System.Windows.Media.Imaging.BitmapSource CreateFeatheredBitmap(
        System.Windows.Media.Imaging.BitmapSource src,
        double featherFraction = 0.12,
        EdgeOverlap edges = EdgeOverlap.All,
        bool[]? perimeterMask = null,
        float[]? perimeterDepth = null)
    {
        if (src == null) return null!;

        bool hasMask = perimeterMask != null && perimeterMask.Length >= 256;
        if (hasMask)
        {
            bool anyTrue = false;
            for (int i = 0; i < 256; i++)
            {
                if (perimeterMask![i]) { anyTrue = true; break; }
            }
            if (!anyTrue) return src; // 100% solid outer borders
        }
        else if (edges == EdgeOverlap.None)
        {
            return src;
        }

        int width = src.PixelWidth;
        int height = src.PixelHeight;
        if (width <= 0 || height <= 0) return src;

        // Downsample oversized panels before feathering: 2048px is ideal for seamless display and avoids 100MB+ LOH footprint
        System.Windows.Media.Imaging.BitmapSource effectiveSrc = src;
        if (width > 2048 || height > 2048)
        {
            double scale = 2048.0 / Math.Max(width, height);
            var scaled = new System.Windows.Media.Imaging.TransformedBitmap(src, new ScaleTransform(scale, scale));
            scaled.Freeze();
            effectiveSrc = scaled;
            width = effectiveSrc.PixelWidth;
            height = effectiveSrc.PixelHeight;
            if (width <= 0 || height <= 0) return src;
        }

        var pbgraBmp = new System.Windows.Media.Imaging.FormatConvertedBitmap(effectiveSrc, PixelFormats.Pbgra32, null, 0);

        int stride = width * 4;
        int byteCount = stride * height;
        byte[] pixels = ArrayPool<byte>.Shared.Rent(byteCount);

        double fraction = Math.Clamp(featherFraction, 0.02, 0.35);
        int marginX = Math.Max(12, (int)(width * fraction));
        int marginY = Math.Max(12, (int)(height * fraction));

        float[] fadeX = ArrayPool<float>.Shared.Rent(marginX);
        float[] fadeY = ArrayPool<float>.Shared.Rent(marginY);

        float[]? overlapWeights = null;
        float[]? overlapDepths = null;
        if (hasMask)
        {
            overlapWeights = ArrayPool<float>.Shared.Rent(256);
            overlapDepths = ArrayPool<float>.Shared.Rent(256);
            bool hasDepth = perimeterDepth != null && perimeterDepth.Length >= 256;

            for (int k = 0; k < 256; k++)
            {
                int kM2 = (k + 254) % 256;
                int kM1 = (k + 255) % 256;
                int kP1 = (k + 1) % 256;
                int kP2 = (k + 2) % 256;

                overlapWeights[k] = (perimeterMask![kM2] ? 0.10f : 0f) +
                                    (perimeterMask[kM1] ? 0.20f : 0f) +
                                    (perimeterMask[k] ? 0.40f : 0f) +
                                    (perimeterMask[kP1] ? 0.20f : 0f) +
                                    (perimeterMask[kP2] ? 0.10f : 0f);

                if (hasDepth)
                {
                    float dMax = 0f;
                    int[] neighbors = { kM1, k, kP1 };
                    foreach (int nk in neighbors)
                    {
                        if (perimeterMask[nk] && perimeterDepth![nk] > 0f)
                        {
                            float clamped = Math.Clamp(perimeterDepth[nk] * 0.85f, 0.02f, (float)fraction);
                            if (dMax == 0f || clamped < dMax) dMax = clamped;
                        }
                    }
                    overlapDepths[k] = dMax > 0f ? dMax : (float)fraction;
                }
                else
                {
                    overlapDepths[k] = (float)fraction;
                }
            }
        }

        try
        {
            pbgraBmp.CopyPixels(pixels, stride, 0);

            for (int i = 0; i < marginX; i++)
            {
                fadeX[i] = (float)(0.5 - 0.5 * Math.Cos(Math.PI * i / marginX));
            }

            for (int j = 0; j < marginY; j++)
            {
                fadeY[j] = (float)(0.5 - 0.5 * Math.Cos(Math.PI * j / marginY));
            }

            static float SampleEdgeFactor(int distPx, int edgeStartIdx, float edgeCoordNorm, int maxDimPx, float[] weights, float[] depths)
            {
                float pos = Math.Clamp(edgeCoordNorm * 63.0f, 0f, 63.0f);
                int k0 = (int)pos;
                int k1 = Math.Min(63, k0 + 1);
                float t = pos - k0;

                float w = weights[edgeStartIdx + k0] * (1f - t) + weights[edgeStartIdx + k1] * t;
                if (w <= 0.001f) return 1.0f;

                float d = depths[edgeStartIdx + k0] * (1f - t) + depths[edgeStartIdx + k1] * t;
                float effMargin = Math.Max(8.0f, maxDimPx * d);
                if (distPx >= effMargin) return 1.0f;

                float norm = distPx / effMargin;
                float alphaFeather = (float)(0.5 - 0.5 * Math.Cos(Math.PI * norm));
                return 1.0f - (w * (1.0f - alphaFeather));
            }

            float invWidth = 1.0f / Math.Max(1, width - 1);
            float invHeight = 1.0f / Math.Max(1, height - 1);

            for (int y = 0; y < height; y++)
            {
                int distTop = y;
                int distBottom = height - 1 - y;
                int rowOffset = y * stride;
                float vTop = y * invHeight;
                float vBot = (height - 1 - y) * invHeight;

                for (int x = 0; x < width; x++)
                {
                    int distLeft = x;
                    int distRight = width - 1 - x;

                    if (distTop >= marginY && distBottom >= marginY && distLeft >= marginX && distRight >= marginX)
                    {
                        continue; // Center interior core: 100% opaque
                    }

                    float factor;

                    if (hasMask && overlapWeights != null && overlapDepths != null)
                    {
                        // Smooth C1-continuous separable 256-point perimeter blending (zero diagonal corner cuts or banding)
                        float fTop = distTop < marginY
                            ? SampleEdgeFactor(distTop, 0, x * invWidth, height, overlapWeights, overlapDepths)
                            : 1.0f;
                        float fRight = distRight < marginX
                            ? SampleEdgeFactor(distRight, 64, vTop, width, overlapWeights, overlapDepths)
                            : 1.0f;
                        float fBottom = distBottom < marginY
                            ? SampleEdgeFactor(distBottom, 128, (width - 1 - x) * invWidth, height, overlapWeights, overlapDepths)
                            : 1.0f;
                        float fLeft = distLeft < marginX
                            ? SampleEdgeFactor(distLeft, 192, vBot, width, overlapWeights, overlapDepths)
                            : 1.0f;

                        factor = fTop * fRight * fBottom * fLeft;
                    }
                    else
                    {
                        // Fallback 4-edge rectilinear feathering
                        float alphaY = 1.0f;
                        if (edges.HasFlag(EdgeOverlap.Top) && distTop < marginY)
                            alphaY = fadeY[distTop];
                        else if (edges.HasFlag(EdgeOverlap.Bottom) && distBottom < marginY)
                            alphaY = fadeY[distBottom];

                        float alphaX = 1.0f;
                        if (edges.HasFlag(EdgeOverlap.Left) && distLeft < marginX)
                            alphaX = fadeX[distLeft];
                        else if (edges.HasFlag(EdgeOverlap.Right) && distRight < marginX)
                            alphaX = fadeX[distRight];

                        factor = alphaX * alphaY;
                    }

                    if (factor < 0.999f)
                    {
                        int idx = rowOffset + (x * 4);
                        pixels[idx + 0] = (byte)Math.Clamp((int)(pixels[idx + 0] * factor), 0, 255);
                        pixels[idx + 1] = (byte)Math.Clamp((int)(pixels[idx + 1] * factor), 0, 255);
                        pixels[idx + 2] = (byte)Math.Clamp((int)(pixels[idx + 2] * factor), 0, 255);
                        pixels[idx + 3] = (byte)Math.Clamp((int)(pixels[idx + 3] * factor), 0, 255);
                    }
                }
            }

            var writeable = new System.Windows.Media.Imaging.WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            writeable.WritePixels(new Int32Rect(0, 0, width, height), pixels, stride, 0);
            writeable.Freeze();
            return writeable;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
            ArrayPool<float>.Shared.Return(fadeX);
            ArrayPool<float>.Shared.Return(fadeY);
            if (overlapWeights != null)
            {
                ArrayPool<float>.Shared.Return(overlapWeights);
            }
            if (overlapDepths != null)
            {
                ArrayPool<float>.Shared.Return(overlapDepths);
            }
        }
    }

    private void DrawMosaicPanels(DrawingContext dc, double inv, double width, double height)
    {
        var eqProj = MosaicEquirectangularProjection;
        var compositeBmp = MosaicCompositeBitmap;
        var panels = MosaicPanels;

        var selectedBorderPen = new Pen(MakeBrush(169, 196, 255, 250), 2.8 * inv);
        selectedBorderPen.Freeze();
        var unsolvedBorderPen = new Pen(MakeBrush(251, 191, 36, 200), 1.8 * inv)
        {
            DashStyle = new DashStyle(new double[] { 5, 3 }, 0)
        };
        unsolvedBorderPen.Freeze();

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        double labelFontSize = Math.Clamp(11.0 * inv, 10.0, 24.0);

        if (eqProj != null)
        {
            if (compositeBmp != null)
            {
                dc.PushOpacity(Math.Clamp(CompositeOpacity, 0.05, 1.0));
                dc.DrawImage(compositeBmp, new Rect(0, 0, width, height));
                dc.Pop();
            }

            if (panels != null && panels.Count > 0)
            {
                bool trLang = CataloguePlateSolver.UseTurkishLanguage;
                int unsolvedRibbonIndex = 0;

                for (int pIndex = 0; pIndex < panels.Count; pIndex++)
                {
                    var p = panels[pIndex];
                    if (!p.IsVisible || p.Width <= 0 || p.Height <= 0) continue;

                    if (!p.IsSolved && panels.Count > 1)
                    {
                        // Surface unsolved warning neatly in bottom corner without obstructing sky dome
                        string badge = trLang
                            ? $"{p.Name}: gökyüzündeki yeri bilinmiyor"
                            : $"{p.Name}: its place in the sky is not known";
                        var ft = new FormattedText(badge, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                            typeface, labelFontSize, MakeBrush(251, 191, 36, 255), dpi);
                        double bx = 14.0 * inv;
                        double by = height - ((unsolvedRibbonIndex + 1) * (ft.Height + (12.0 * inv))) - (10.0 * inv);
                        var bgRect = new Rect(bx - (4.0 * inv), by - (2.0 * inv), ft.Width + (8.0 * inv), ft.Height + (4.0 * inv));
                        dc.DrawRoundedRectangle(LabelBackground, unsolvedBorderPen, bgRect, 4.0 * inv, 4.0 * inv);
                        dc.DrawText(ft, new Point(bx, by));
                        unsolvedRibbonIndex++;
                    }
                }
            }
            return;
        }

        var wcs = Wcs;
        if (panels == null || panels.Count == 0) return;

        Rect view = _viewport.IsEmpty ? new Rect(0, 0, width, height) : _viewport;
        view.Inflate(100 * inv, 100 * inv);

        for (int pIndex = 0; pIndex < panels.Count; pIndex++)
        {
            var p = panels[pIndex];
            if (!p.IsVisible || p.Width <= 0 || p.Height <= 0) continue;

            // Single-photo mode already renders the image via AstroImage, so only draw outline if selected
            bool isSingleMode = panels.Count == 1;

            var tr = MosaicProject.GetPanelCanvasTransform(p, wcs, pIndex);
            Matrix matrix = isSingleMode && !p.IsSolved
                ? Matrix.Identity
                : new Matrix(tr.M11, tr.M12, tr.M21, tr.M22, tr.OffsetX, tr.OffsetY);

            // Compute exact 4 corners from affine mapping so outline and image align 1:1
            var pt1 = matrix.Transform(new Point(0, 0));
            var pt2 = matrix.Transform(new Point(p.Width, 0));
            var pt3 = matrix.Transform(new Point(p.Width, p.Height));
            var pt4 = matrix.Transform(new Point(0, p.Height));

            // Viewport Frustum Culling: Calculate panel AABB
            double minX = Math.Min(Math.Min(pt1.X, pt2.X), Math.Min(pt3.X, pt4.X));
            double maxX = Math.Max(Math.Max(pt1.X, pt2.X), Math.Max(pt3.X, pt4.X));
            double minY = Math.Min(Math.Min(pt1.Y, pt2.Y), Math.Min(pt3.Y, pt4.Y));
            double maxY = Math.Max(Math.Max(pt1.Y, pt2.Y), Math.Max(pt3.Y, pt4.Y));
            var panelAabb = new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));

            bool isSelectedPanel = p.IsSelected;
            bool isVisibleInView = view.IntersectsWith(panelAabb);

            // Skip rendering panel image if outside viewport (unless selected)
            if (!isSingleMode && (isVisibleInView || isSelectedPanel))
            {
                // Soft edges need photos whose places are known, and those are in the map picture.
                var bmp = GetPanelBitmap(p);
                if (bmp != null)
                {
                    dc.PushTransform(new MatrixTransform(matrix));
                    dc.PushOpacity(Math.Clamp(p.Opacity, 0.05, 1.0));
                    dc.DrawImage(bmp, new Rect(0, 0, p.Width, p.Height));
                    dc.Pop(); // opacity
                    dc.Pop(); // transform
                }
            }

            // Only draw outline border when the photo is explicitly selected (or unsolved warning in mosaic)
            if ((isSelectedPanel || (!isSingleMode && !p.IsSolved)) && (isVisibleInView || isSelectedPanel))
            {
                Pen panelPen = isSelectedPanel ? selectedBorderPen : unsolvedBorderPen;
                var streamGeom = new StreamGeometry();
                using (var ctx = streamGeom.Open())
                {
                    ctx.BeginFigure(pt1, isFilled: false, isClosed: true);
                    ctx.LineTo(pt2, isStroked: true, isSmoothJoin: false);
                    ctx.LineTo(pt3, isStroked: true, isSmoothJoin: false);
                    ctx.LineTo(pt4, isStroked: true, isSmoothJoin: false);
                }
                streamGeom.Freeze();
                dc.DrawGeometry(null, panelPen, streamGeom);
            }

            // Show badge when selected or when unsolved in multi-panel mode
            if ((isSelectedPanel || (!isSingleMode && !p.IsSolved)) && (isVisibleInView || isSelectedPanel))
            {
                bool trLang = CataloguePlateSolver.UseTurkishLanguage;
                string badge = p.IsSolved
                    ? p.Name
                    : (trLang
                        ? $"{p.Name}: gökyüzündeki yeri bilinmiyor"
                        : $"{p.Name}: its place in the sky is not known");
                var badgeBrush = p.IsSolved ? MakeBrush(169, 196, 255, 255) : MakeBrush(251, 191, 36, 255);
                var ft = new FormattedText(badge, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    typeface, labelFontSize, badgeBrush, dpi);

                var bgRect = new Rect(pt1.X + (4.0 * inv), pt1.Y + (4.0 * inv), ft.Width + (8.0 * inv), ft.Height + (4.0 * inv));
                dc.DrawRoundedRectangle(LabelBackground, null, bgRect, 3.0 * inv, 3.0 * inv);
                dc.DrawText(ft, new Point(pt1.X + (8.0 * inv), pt1.Y + (6.0 * inv)));
            }
        }
    }

    private static SolidColorBrush MakeBrush(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

}

