namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Generic;
using System.Linq;
using AstroCounter.Core.Models;

/// <summary>
/// Represents a single astrophotography photo tile within a celestial sky mosaic.
/// Encapsulates its image dimensions, WCS celestial astrometry solution, footprint, and rendering properties.
/// </summary>
/// <summary>
/// Bitmask flags identifying which rectangular edges of a mosaic panel intersect adjacent photo tiles.
/// Used for seam-only alpha blending so outer mosaic perimeters remain 100% solid and unfeathered.
/// </summary>
[Flags]
public enum EdgeOverlap
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
    All = Left | Top | Right | Bottom
}

/// <summary>How far the search for a photo's place in the sky has come.</summary>
public enum PlaceSearch
{
    NotStarted,
    Running,
    Finished
}

public class MosaicPanel : System.ComponentModel.INotifyPropertyChanged
{
    private double _opacity = 1.0;
    private bool _isVisible = true;
    private double _brightness = 0.0;
    private double _exposure = 1.0;
    private double _contrast = 1.0;
    private bool _isAutoBrightnessEnabled = false;
    private bool _useFeatheredBlending = true;
    private double _featherFraction = 0.12;
    private float _confidenceThreshold = 0.25f;
    private float _autoConfidenceThreshold = 0.25f;
    private bool _isAutoConfidenceEnabled = true;
    private bool _isSelected = false;
    private EdgeOverlap _overlappingEdges = EdgeOverlap.All;

    public const int PerimeterSampleCount = 256;
    private readonly bool[] _perimeterOverlapMask = new bool[PerimeterSampleCount];
    private readonly float[] _perimeterOverlapDepth = new float[PerimeterSampleCount];
    public bool[] PerimeterOverlapMask => _perimeterOverlapMask;
    public float[] PerimeterOverlapDepth => _perimeterOverlapDepth;
    public bool HasOverlappingPerimeter { get; set; }
    public long OverlapMaskHash { get; set; }

    /// <summary>
    /// Which borders of this photo tile intersect neighbor panels on the continuous canvas.
    /// Only intersecting edges receive feathered blending.
    /// </summary>
    public EdgeOverlap OverlappingEdges
    {
        get => _overlappingEdges;
        set
        {
            if (_overlappingEdges != value)
            {
                _overlappingEdges = value;
                OnPropertyChanged(nameof(OverlappingEdges));
            }
        }
    }

    public string Id { get; }
    public string Name { get; set; }
    public string? FilePath { get; set; }
    public int Width { get; }
    public int Height { get; }
    public WcsMatrix? Wcs { get; set; }
    public string? TargetName { get; set; }

    public bool IsLossyFormat
    {
        get
        {
            string ext = System.IO.Path.GetExtension(FilePath ?? string.Empty).ToLowerInvariant();
            return ext is ".jpg" or ".jpeg" or ".webp";
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged(nameof(IsSelected));
                OnPropertyChanged(nameof(CardBorderBrush));
                OnPropertyChanged(nameof(CardBackground));
                OnPropertyChanged(nameof(CardBorderThickness));
            }
        }
    }

    public string CardBorderBrush => _isSelected ? "#38BDF8" : "#23324B";
    public string CardBackground => _isSelected ? "#162A45" : "#131C2E";
    public double CardBorderThickness => _isSelected ? 1.8 : 1.0;

    public float ConfidenceThreshold
    {
        get => _confidenceThreshold;
        set
        {
            float clamped = (float)Math.Round(Math.Clamp(value, 0.01f, 0.99f), 2);
            if (Math.Abs(_confidenceThreshold - clamped) > 1e-4f)
            {
                _confidenceThreshold = clamped;
                OnPropertyChanged(nameof(ConfidenceThreshold));
                OnPropertyChanged(nameof(ConfidencePercentText));
            }
        }
    }

    public float AutoConfidenceThreshold
    {
        get => _autoConfidenceThreshold;
        set
        {
            float clamped = (float)Math.Round(Math.Clamp(value, 0.01f, 0.99f), 2);
            if (Math.Abs(_autoConfidenceThreshold - clamped) > 1e-4f)
            {
                _autoConfidenceThreshold = clamped;
                OnPropertyChanged(nameof(AutoConfidenceThreshold));
                if (_isAutoConfidenceEnabled)
                {
                    ConfidenceThreshold = clamped;
                }
            }
        }
    }

    public bool IsAutoConfidenceEnabled
    {
        get => _isAutoConfidenceEnabled;
        set
        {
            if (_isAutoConfidenceEnabled != value)
            {
                _isAutoConfidenceEnabled = value;
                OnPropertyChanged(nameof(IsAutoConfidenceEnabled));
                if (value)
                {
                    ConfidenceThreshold = _autoConfidenceThreshold;
                }
            }
        }
    }

    public string ConfidencePercentText => CataloguePlateSolver.UseTurkishLanguage
        ? $"%{(int)Math.Round(_confidenceThreshold * 100)}"
        : $"{(int)Math.Round(_confidenceThreshold * 100)}%";

    public double Exposure
    {
        get => _exposure;
        set
        {
            if (Math.Abs(_exposure - value) > 1e-4)
            {
                _exposure = value;
                OnPropertyChanged(nameof(Exposure));
            }
        }
    }

    public bool IsAutoBrightnessEnabled
    {
        get => _isAutoBrightnessEnabled;
        set
        {
            if (_isAutoBrightnessEnabled != value)
            {
                _isAutoBrightnessEnabled = value;
                OnPropertyChanged(nameof(IsAutoBrightnessEnabled));
            }
        }
    }

    /// <summary>
    /// Soft feathered alpha edge blending to eliminate hard seam boundaries between overlapping mosaic tiles.
    /// </summary>
    public bool UseFeatheredBlending
    {
        get => _useFeatheredBlending;
        set
        {
            if (_useFeatheredBlending != value)
            {
                _useFeatheredBlending = value;
                OnPropertyChanged(nameof(UseFeatheredBlending));
            }
        }
    }

    /// <summary>
    /// Feathering fraction along image borders (0.01 - 0.25, default 0.05).
    /// </summary>
    public double FeatherFraction
    {
        get => _featherFraction;
        set
        {
            double clamped = Math.Clamp(value, 0.01, 0.25);
            if (Math.Abs(_featherFraction - clamped) > 1e-4)
            {
                _featherFraction = clamped;
                OnPropertyChanged(nameof(FeatherFraction));
            }
        }
    }

    /// <summary>
    /// Cached in-memory image bitmap representation (e.g., WPF BitmapSource or byte buffer)
    /// allowing zero-IO rendering across 2D canvas and 3D celestial sphere.
    /// </summary>
    public object? CachedBitmap { get; set; }

    /// <summary>
    /// Cached SkiaSharp SKBitmap representation for fast CPU photometry and plate solving.
    /// </summary>
    public object? CachedSkiaBitmap { get; set; }

    /// <summary>
    /// Lightweight downscaled (max 2048px) unadjusted SKBitmap proxy retained in memory for responsive
    /// non-blocking live sky-tone harmonization and light-slider updates in 2D and 3D views.
    /// </summary>
    public object? DisplayBaseSkiaBitmap { get; set; }

    public double Opacity
    {
        get => _opacity;
        set
        {
            if (Math.Abs(_opacity - value) > 1e-4)
            {
                _opacity = value;
                OnPropertyChanged(nameof(Opacity));
            }
        }
    }

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible != value)
            {
                _isVisible = value;
                OnPropertyChanged(nameof(IsVisible));
            }
        }
    }

    public double Brightness
    {
        get => _brightness;
        set
        {
            if (Math.Abs(_brightness - value) > 1e-4)
            {
                _brightness = value;
                OnPropertyChanged(nameof(Brightness));
            }
        }
    }

    public double Contrast
    {
        get => _contrast;
        set
        {
            if (Math.Abs(_contrast - value) > 1e-4)
            {
                _contrast = value;
                OnPropertyChanged(nameof(Contrast));
            }
        }
    }

    /// <summary>
    /// Stand-in for a photo whose place is unknown, so that it can be laid out. Never a real position:
    /// <see cref="IsSolved"/> stays false with it.
    /// </summary>
    public static WcsMatrix PlaceholderWcs(int width, int height) =>
        new(new CelestialCoordinates(180.0, 30.0), width / 2.0, height / 2.0, 2.5, 0.0, width, height);

    public bool IsSolved => Wcs != null && (!string.IsNullOrWhiteSpace(TargetName) || Math.Abs(Wcs.CenterCoordinates.RaDegrees - 180.0) > 1e-3 || Math.Abs(Wcs.CenterCoordinates.DecDegrees - 30.0) > 1e-3);
    private PlaceSearch _placeSearch;
    public PlaceSearch PlaceSearch
    {
        get => _placeSearch;
        set
        {
            _placeSearch = value;
            OnPropertyChanged(nameof(PlaceSearch));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusBrush));
            OnPropertyChanged(nameof(CenterCoordinatesText));
        }
    }

    public string StatusText
    {
        get
        {
            bool tr = CataloguePlateSolver.UseTurkishLanguage;
            if (IsSolved) return !string.IsNullOrWhiteSpace(TargetName) ? $"✅ {TargetName}" : (tr ? "✅ Yeri bulundu" : "✅ Place found");
            if (_placeSearch == PlaceSearch.Running) return tr ? "Yeri aranıyor…" : "Finding its place…";
            if (_placeSearch == PlaceSearch.NotStarted) return tr ? "Yeri aranmadı" : "Place not searched yet";
            if (EstimatedTarget != null) return tr ? $"Tahmin: {EstimatedTarget}" : $"Guess: {EstimatedTarget}";
            return tr ? "Yeri bulunamadı" : "Place not found";
        }
    }

    public string StatusBrush => IsSolved ? "#34D399" : _placeSearch == PlaceSearch.Finished ? "#FBBF24" : "#94A3B8";

    /// <summary>"-" while the place is unknown: an unsolved photo only carries a placeholder position.</summary>
    public string CenterCoordinatesText => IsSolved ? $"{Wcs!.CenterCoordinates.FormatRa()}  {Wcs.CenterCoordinates.FormatDec()}" : "-";
    public string ResolutionText => $"{Width} × {Height} px";
    public string L_OpacityLabel => CataloguePlateSolver.UseTurkishLanguage ? "Opaklık:" : "Opacity:";

    public string FormatBadgeText
    {
        get
        {
            bool tr = CataloguePlateSolver.UseTurkishLanguage;
            string ext = System.IO.Path.GetExtension(FilePath ?? string.Empty).ToLowerInvariant();
            return ext switch
            {
                ".jpg" or ".jpeg" or ".webp" => tr ? "⚠️ JPEG Kayıplı" : "⚠️ Lossy JPEG",
                ".png" => tr ? "PNG Kayıpsız" : "Lossless PNG",
                ".tif" or ".tiff" => tr ? "TIFF Kayıpsız" : "Lossless TIFF",
                ".fits" or ".fit" or ".fts" => tr ? "FITS Bilimsel" : "Scientific FITS",
                ".cr2" or ".cr3" or ".nef" or ".arw" or ".dng" => tr ? "RAW Kayıpsız" : "Lossless RAW",
                _ => tr ? "Format Bilinmiyor" : "Unknown Format"
            };
        }
    }

    public string FormatBadgeTooltip
    {
        get
        {
            bool tr = CataloguePlateSolver.UseTurkishLanguage;
            string ext = System.IO.Path.GetExtension(FilePath ?? string.Empty).ToLowerInvariant();
            return ext switch
            {
                ".jpg" or ".jpeg" or ".webp" => tr
                    ? "JPEG sıkıştırma artefaktları içerir; otomatik güven eşiği gürültüyü önlemek için daha dikkatli (yüksek) seçilir."
                    : "Contains lossy JPEG compression artifacts; auto-confidence uses a stricter threshold to suppress block noise.",
                ".png" => tr ? "Kayıpsız 8/16-bit RGB format." : "Lossless 8/16-bit RGB format.",
                ".tif" or ".tiff" => tr
                    ? "Kayıpsız yüksek dinamik aralıklı astrofotografi formatı. Doğru fotometri için idealdir."
                    : "Lossless high-dynamic-range astrophotography format. Ideal for accurate photometry.",
                ".fits" or ".fit" or ".fts" => tr
                    ? "16/32-bit lineer bilimsel astronomik FITS veri formatı."
                    : "16/32-bit linear scientific astronomical FITS data format.",
                ".cr2" or ".cr3" or ".nef" or ".arw" or ".dng" => tr
                    ? "Kamera ham sensör verisi (RAW)."
                    : "Camera raw sensor data (RAW).",
                _ => tr ? "Görsel formatı." : "Image format."
            };
        }
    }

    public string FormatBadgeBackground
    {
        get
        {
            string ext = System.IO.Path.GetExtension(FilePath ?? string.Empty).ToLowerInvariant();
            return ext switch
            {
                ".jpg" or ".jpeg" => "#2D1B04",
                ".tif" or ".tiff" => "#064E3B",
                ".fits" or ".fit" or ".fts" => "#3B0764",
                ".cr2" or ".cr3" or ".nef" or ".arw" or ".dng" => "#1E1B4B",
                _ => "#1E293B"
            };
        }
    }

    public string FormatBadgeForeground
    {
        get
        {
            string ext = System.IO.Path.GetExtension(FilePath ?? string.Empty).ToLowerInvariant();
            return ext switch
            {
                ".jpg" or ".jpeg" => "#FBBF24",
                ".tif" or ".tiff" => "#34D399",
                ".fits" or ".fit" or ".fts" => "#C084FC",
                ".cr2" or ".cr3" or ".nef" or ".arw" or ".dng" => "#818CF8",
                _ => "#94A3B8"
            };
        }
    }

    public string FormatBadgeBorder
    {
        get
        {
            string ext = System.IO.Path.GetExtension(FilePath ?? string.Empty).ToLowerInvariant();
            return ext switch
            {
                ".jpg" or ".jpeg" => "#D97706",
                ".tif" or ".tiff" => "#059669",
                ".fits" or ".fit" or ".fts" => "#9333EA",
                ".cr2" or ".cr3" or ".nef" or ".arw" or ".dng" => "#6366F1",
                _ => "#475569"
            };
        }
    }

    /// <summary>
    /// Cached detected star centroids from photometric analysis, used for fast mosaic registration.
    /// </summary>
    public IReadOnlyList<AstrophotographyObject>? DetectedStars { get; set; }

    /// <summary>
    /// Full-resolution detections used for star counting. <see cref="DetectedStars"/> may come from the
    /// downscaled quick pass used during import and is only suitable for registration.
    /// </summary>
    public IReadOnlyList<AstrophotographyObject>? CountedStars { get; set; }

    /// <summary>Unconfirmed file-name guess for an unsolved photo. Shown to the user, never used as a position.</summary>
    public string? EstimatedTarget { get; set; }

    /// <summary>Engine settings and source file that produced <see cref="CountedStars"/>.</summary>
    public string? CountedStarsKey { get; set; }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    protected virtual void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
    }

    public void NotifyLocalizationChanged()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(FormatBadgeText));
        OnPropertyChanged(nameof(FormatBadgeTooltip));
        OnPropertyChanged(nameof(ConfidencePercentText));
        OnPropertyChanged(nameof(L_OpacityLabel));
    }

    public MosaicPanel(
        string id,
        string name,
        int width,
        int height,
        WcsMatrix? wcs = null,
        string? filePath = null,
        string? targetName = null)
    {
        Id = id ?? Guid.NewGuid().ToString("N");
        Name = name;
        Width = width;
        Height = height;
        Wcs = wcs;
        FilePath = filePath;
        TargetName = targetName;

        bool isLossy = IsLossyFormat;
        _autoConfidenceThreshold = isLossy ? 0.34f : 0.24f;
        _confidenceThreshold = _autoConfidenceThreshold;
    }

    /// <summary>
    /// Gets the 4 corners in celestial coordinates (RA, Dec) in order:
    /// Top-Left, Top-Right, Bottom-Right, Bottom-Left.
    /// </summary>
    public (CelestialCoordinates TopLeft, CelestialCoordinates TopRight, CelestialCoordinates BottomRight, CelestialCoordinates BottomLeft) GetFootprintCorners()
    {
        if (Wcs == null)
        {
            var fallback = new CelestialCoordinates(180, 30);
            return (fallback, fallback, fallback, fallback);
        }
        var tl = Wcs.PixelToEquatorial(0, 0);
        var tr = Wcs.PixelToEquatorial(Width, 0);
        var br = Wcs.PixelToEquatorial(Width, Height);
        var bl = Wcs.PixelToEquatorial(0, Height);
        return (tl, tr, br, bl);
    }

    /// <summary>
    /// Determines whether a celestial coordinate lies inside this panel's sensor field of view.
    /// </summary>
    public bool ContainsCoordinate(CelestialCoordinates coord)
    {
        if (Wcs == null || !Wcs.EquatorialToPixel(coord, out double x, out double y))
        {
            return false;
        }

        return x >= 0 && x <= Width && y >= 0 && y <= Height;
    }
}

/// <summary>
/// Manages a multi-panel celestial mosaic project, supporting automatic celestial bounding,
/// master unified WCS canvas generation, overlap detection, layer ordering, and multi-tile sky projection.
/// </summary>
public class MosaicProject
{
    private readonly List<MosaicPanel> _panels = new();
    private bool _useFeatheredBlending = true;

    public IReadOnlyList<MosaicPanel> Panels => _panels;
    public int Count => _panels.Count;

    /// <summary>
    /// Global toggle for feathered alpha edge blending across all overlapping mosaic panels.
    /// </summary>
    public bool UseFeatheredBlending
    {
        get => _useFeatheredBlending;
        set => _useFeatheredBlending = value;
    }

    public void AddPanel(MosaicPanel panel)
    {
        if (panel == null) throw new ArgumentNullException(nameof(panel));
        if (!_panels.Contains(panel))
        {
            _panels.Add(panel);
        }
    }

    /// <summary>Adds a panel at a layer position; positions past the end put it on top.</summary>
    public void InsertPanel(int index, MosaicPanel panel)
    {
        ArgumentNullException.ThrowIfNull(panel);
        if (!_panels.Contains(panel))
        {
            _panels.Insert(Math.Clamp(index, 0, _panels.Count), panel);
        }
    }

    public void AddOrUpdatePanel(MosaicPanel panel)
    {
        if (panel == null) throw new ArgumentNullException(nameof(panel));
        _panels.RemoveAll(p => (!string.IsNullOrEmpty(panel.FilePath) && string.Equals(p.FilePath, panel.FilePath, StringComparison.OrdinalIgnoreCase)) ||
                               p.Id == panel.Id);
        _panels.Add(panel);
    }

    public bool RemovePanel(MosaicPanel panel) => _panels.Remove(panel);

    public void Clear() => _panels.Clear();

    public int IndexOf(MosaicPanel panel) => _panels.IndexOf(panel);

    public int GetLayerIndex(MosaicPanel panel)
    {
        int idx = _panels.IndexOf(panel);
        return idx >= 0 ? idx + 1 : 0;
    }

    /// <summary>
    /// Moves the specified mosaic panel one position up towards the front (top layer).
    /// </summary>
    public bool MoveUp(MosaicPanel panel)
    {
        if (panel == null) return false;
        int idx = _panels.IndexOf(panel);
        if (idx < 0 || idx >= _panels.Count - 1) return false;

        _panels.RemoveAt(idx);
        _panels.Insert(idx + 1, panel);
        return true;
    }

    /// <summary>
    /// Moves the specified mosaic panel one position down towards the back (bottom layer).
    /// </summary>
    public bool MoveDown(MosaicPanel panel)
    {
        if (panel == null) return false;
        int idx = _panels.IndexOf(panel);
        if (idx <= 0) return false;

        _panels.RemoveAt(idx);
        _panels.Insert(idx - 1, panel);
        return true;
    }

    /// <summary>
    /// Updates the 256-point perimeter overlap mask for all visible panels by sampling 64 points
    /// per boundary edge in master canvas space. Only sub-segments intersecting neighbor panels
    /// receive soft feathered blending; outer borders exposed to open sky remain 100% crisp and unfeathered.
    /// </summary>
    public void UpdatePanelEdgeOverlaps(WcsMatrix? masterWcs = null)
    {
        if (_panels.Count <= 1)
        {
            for (int i = 0; i < _panels.Count; i++)
            {
                var p = _panels[i];
                Array.Clear(p.PerimeterOverlapMask, 0, MosaicPanel.PerimeterSampleCount);
                Array.Clear(p.PerimeterOverlapDepth, 0, MosaicPanel.PerimeterSampleCount);
                p.HasOverlappingPerimeter = false;
                p.OverlapMaskHash = 0;
                p.OverlappingEdges = EdgeOverlap.None;
            }
            return;
        }

        var effectiveMasterWcs = masterWcs ?? ComputeMasterWcs() ?? _panels.FirstOrDefault(p => p.Wcs != null)?.Wcs;

        int count = _panels.Count;
        var transforms = new (double M11, double M12, double M21, double M22, double OffsetX, double OffsetY)[count];
        var invTransforms = new (double InvM11, double InvM12, double InvM21, double InvM22, double OffsetX, double OffsetY, bool Valid)[count];

        for (int i = 0; i < count; i++)
        {
            var tr = GetPanelCanvasTransform(_panels[i], effectiveMasterWcs, i);
            transforms[i] = tr;

            double det = (tr.M11 * tr.M22) - (tr.M12 * tr.M21);
            if (Math.Abs(det) > 1e-9)
            {
                invTransforms[i] = (
                    tr.M22 / det,
                    -tr.M12 / det,
                    -tr.M21 / det,
                    tr.M11 / det,
                    tr.OffsetX,
                    tr.OffsetY,
                    true);
            }
        }

        const int samplesPerSide = MosaicPanel.PerimeterSampleCount / 4; // 64 samples per edge
        Span<double> interiorSamples = stackalloc double[] { 0.25, 0.50, 0.75 };

        for (int i = 0; i < count; i++)
        {
            var p = _panels[i];
            if (!p.IsVisible || p.Width <= 0 || p.Height <= 0)
            {
                Array.Clear(p.PerimeterOverlapMask, 0, MosaicPanel.PerimeterSampleCount);
                Array.Clear(p.PerimeterOverlapDepth, 0, MosaicPanel.PerimeterSampleCount);
                p.HasOverlappingPerimeter = false;
                p.OverlapMaskHash = 0;
                p.OverlappingEdges = EdgeOverlap.None;
                continue;
            }

            var tr = transforms[i];
            var mask = p.PerimeterOverlapMask;
            var depths = p.PerimeterOverlapDepth;
            bool anyOverlap = false;
            long hash = 17;

            // 1. Full 256-point perimeter contour mask generation against UNDERLYING panels (j < i)
            // Bottom-most panel (i == 0) remains 100% opaque so combined alpha never drops below 1.0 (zero dark seams).
            // Edge 0: Top Edge (y = 0, x from 0 to Width, inward normal = +Y) -> indices 0..63
            for (int s = 0; s < samplesPerSide; s++)
            {
                double t = (s + 0.5) / samplesPerSide;
                double lx = t * p.Width;
                double ly = 0;
                float depth = MeasureUnderlyingOverlapDepth(lx, ly, 0.0, p.Height, tr, i, invTransforms);
                bool isInside = depth > 0f;
                mask[s] = isInside;
                depths[s] = depth;
                if (isInside) anyOverlap = true;
                hash = unchecked((hash * 31) + (isInside ? (1 + (int)(depth * 100f)) : 0));
            }

            // Edge 1: Right Edge (x = Width, y from 0 to Height, inward normal = -X) -> indices 64..127
            for (int s = 0; s < samplesPerSide; s++)
            {
                int idx = samplesPerSide + s;
                double t = (s + 0.5) / samplesPerSide;
                double lx = p.Width;
                double ly = t * p.Height;
                float depth = MeasureUnderlyingOverlapDepth(lx, ly, -p.Width, 0.0, tr, i, invTransforms);
                bool isInside = depth > 0f;
                mask[idx] = isInside;
                depths[idx] = depth;
                if (isInside) anyOverlap = true;
                hash = unchecked((hash * 31) + (isInside ? (1 + (int)(depth * 100f)) : 0));
            }

            // Edge 2: Bottom Edge (y = Height, x from Width down to 0, inward normal = -Y) -> indices 128..191
            for (int s = 0; s < samplesPerSide; s++)
            {
                int idx = (2 * samplesPerSide) + s;
                double t = 1.0 - ((s + 0.5) / samplesPerSide);
                double lx = t * p.Width;
                double ly = p.Height;
                float depth = MeasureUnderlyingOverlapDepth(lx, ly, 0.0, -p.Height, tr, i, invTransforms);
                bool isInside = depth > 0f;
                mask[idx] = isInside;
                depths[idx] = depth;
                if (isInside) anyOverlap = true;
                hash = unchecked((hash * 31) + (isInside ? (1 + (int)(depth * 100f)) : 0));
            }

            // Edge 3: Left Edge (x = 0, y from Height down to 0, inward normal = +X) -> indices 192..255
            for (int s = 0; s < samplesPerSide; s++)
            {
                int idx = (3 * samplesPerSide) + s;
                double t = 1.0 - ((s + 0.5) / samplesPerSide);
                double lx = 0;
                double ly = t * p.Height;
                float depth = MeasureUnderlyingOverlapDepth(lx, ly, p.Width, 0.0, tr, i, invTransforms);
                bool isInside = depth > 0f;
                mask[idx] = isInside;
                depths[idx] = depth;
                if (isInside) anyOverlap = true;
                hash = unchecked((hash * 31) + (isInside ? (1 + (int)(depth * 100f)) : 0));
            }

            p.HasOverlappingPerimeter = anyOverlap;
            p.OverlapMaskHash = hash;

            // 2. 4-Edge rectilinear bitmask flags for UI status and cards
            EdgeOverlap overlap = EdgeOverlap.None;

            // Left Edge (x = 0, y in [0, Height])
            foreach (double t in interiorSamples)
            {
                double lx = 0;
                double ly = t * p.Height;
                double cx = (tr.M11 * lx) + (tr.M21 * ly) + tr.OffsetX;
                double cy = (tr.M12 * lx) + (tr.M22 * ly) + tr.OffsetY;
                if (IsPointInsideAnyOtherPanel(cx, cy, i, invTransforms))
                {
                    overlap |= EdgeOverlap.Left;
                    break;
                }
            }

            // Right Edge (x = Width, y in [0, Height])
            foreach (double t in interiorSamples)
            {
                double lx = p.Width;
                double ly = t * p.Height;
                double cx = (tr.M11 * lx) + (tr.M21 * ly) + tr.OffsetX;
                double cy = (tr.M12 * lx) + (tr.M22 * ly) + tr.OffsetY;
                if (IsPointInsideAnyOtherPanel(cx, cy, i, invTransforms))
                {
                    overlap |= EdgeOverlap.Right;
                    break;
                }
            }

            // Top Edge (y = 0, x in [0, Width])
            foreach (double t in interiorSamples)
            {
                double lx = t * p.Width;
                double ly = 0;
                double cx = (tr.M11 * lx) + (tr.M21 * ly) + tr.OffsetX;
                double cy = (tr.M12 * lx) + (tr.M22 * ly) + tr.OffsetY;
                if (IsPointInsideAnyOtherPanel(cx, cy, i, invTransforms))
                {
                    overlap |= EdgeOverlap.Top;
                    break;
                }
            }

            // Bottom Edge (y = Height, x in [0, Width])
            foreach (double t in interiorSamples)
            {
                double lx = t * p.Width;
                double ly = p.Height;
                double cx = (tr.M11 * lx) + (tr.M21 * ly) + tr.OffsetX;
                double cy = (tr.M12 * lx) + (tr.M22 * ly) + tr.OffsetY;
                if (IsPointInsideAnyOtherPanel(cx, cy, i, invTransforms))
                {
                    overlap |= EdgeOverlap.Bottom;
                    break;
                }
            }

            p.OverlappingEdges = overlap;
        }
    }

    private float MeasureUnderlyingOverlapDepth(
        double edgeLx, double edgeLy,
        double inwardVecX, double inwardVecY,
        (double M11, double M12, double M21, double M22, double OffsetX, double OffsetY) tr,
        int currentPanelIndex,
        (double InvM11, double InvM12, double InvM21, double InvM22, double OffsetX, double OffsetY, bool Valid)[] invTransforms)
    {
        double edgeCx = (tr.M11 * edgeLx) + (tr.M21 * edgeLy) + tr.OffsetX;
        double edgeCy = (tr.M12 * edgeLx) + (tr.M22 * edgeLy) + tr.OffsetY;

        if (!IsPointInsideAnyUnderlyingPanel(edgeCx, edgeCy, currentPanelIndex, invTransforms))
        {
            return 0f;
        }

        // Probe inward along the panel normal to find how deep the underlying panel extends
        float maxDepth = 0.02f;
        ReadOnlySpan<float> stepFractions = stackalloc float[] { 0.04f, 0.06f, 0.09f, 0.12f, 0.16f, 0.22f, 0.30f, 0.35f };
        foreach (float f in stepFractions)
        {
            double px = edgeLx + (inwardVecX * f);
            double py = edgeLy + (inwardVecY * f);
            double cx = (tr.M11 * px) + (tr.M21 * py) + tr.OffsetX;
            double cy = (tr.M12 * px) + (tr.M22 * py) + tr.OffsetY;
            if (IsPointInsideAnyUnderlyingPanel(cx, cy, currentPanelIndex, invTransforms))
            {
                maxDepth = f;
            }
            else
            {
                break;
            }
        }
        return maxDepth;
    }

    private bool IsPointInsideAnyUnderlyingPanel(
        double cx, double cy, int currentPanelIndex,
        (double InvM11, double InvM12, double InvM21, double InvM22, double OffsetX, double OffsetY, bool Valid)[] invTransforms)
    {
        for (int j = 0; j < currentPanelIndex; j++)
        {
            var other = _panels[j];
            if (!other.IsVisible || other.Width <= 0 || other.Height <= 0) continue;

            var inv = invTransforms[j];
            if (!inv.Valid) continue;

            double dx = cx - inv.OffsetX;
            double dy = cy - inv.OffsetY;
            double lx = (inv.InvM11 * dx) + (inv.InvM21 * dy);
            double ly = (inv.InvM12 * dx) + (inv.InvM22 * dy);

            // Require the point to be strictly inside the underlying panel's interior (1% inset)
            // so flush outer sky borders (e.g. top/bottom edges of side-by-side tiles) are never feathered.
            double insetX = other.Width * 0.01;
            double insetY = other.Height * 0.01;
            if (lx >= insetX && lx <= other.Width - insetX &&
                ly >= insetY && ly <= other.Height - insetY)
            {
                return true;
            }
        }
        return false;
    }

    private bool IsPointInsideAnyOtherPanel(
        double cx, double cy, int currentPanelIndex,
        (double InvM11, double InvM12, double InvM21, double InvM22, double OffsetX, double OffsetY, bool Valid)[] invTransforms)
    {
        for (int j = 0; j < _panels.Count; j++)
        {
            if (j == currentPanelIndex) continue;
            var other = _panels[j];
            if (!other.IsVisible || other.Width <= 0 || other.Height <= 0) continue;

            var inv = invTransforms[j];
            if (!inv.Valid) continue;

            double dx = cx - inv.OffsetX;
            double dy = cy - inv.OffsetY;
            double lx = (inv.InvM11 * dx) + (inv.InvM21 * dy);
            double ly = (inv.InvM12 * dx) + (inv.InvM22 * dy);

            // Require the point to be strictly inside the underlying panel's interior (1% inset)
            // so flush outer sky borders (e.g. top/bottom edges of side-by-side tiles) are never feathered.
            double insetX = other.Width * 0.01;
            double insetY = other.Height * 0.01;
            if (lx >= insetX && lx <= other.Width - insetX &&
                ly >= insetY && ly <= other.Height - insetY)
            {
                return true;
            }
        }
        return false;
    }

    public bool BringToFront(MosaicPanel panel)
    {
        if (panel == null) return false;
        int idx = _panels.IndexOf(panel);
        if (idx < 0 || idx == _panels.Count - 1) return false;

        _panels.RemoveAt(idx);
        _panels.Add(panel);
        return true;
    }

    /// <summary>
    /// Sends the specified mosaic panel to the very back (drawn first underneath).
    /// </summary>
    public bool SendToBack(MosaicPanel panel)
    {
        if (panel == null) return false;
        int idx = _panels.IndexOf(panel);
        if (idx <= 0) return false;

        _panels.RemoveAt(idx);
        _panels.Insert(0, panel);
        return true;
    }

    /// <summary>
    /// Moves a panel from an old index to a new target index.
    /// </summary>
    public bool Move(int oldIndex, int newIndex)
    {
        if (oldIndex < 0 || oldIndex >= _panels.Count ||
            newIndex < 0 || newIndex >= _panels.Count ||
            oldIndex == newIndex)
        {
            return false;
        }

        var panel = _panels[oldIndex];
        _panels.RemoveAt(oldIndex);
        _panels.Insert(newIndex, panel);
        return true;
    }

    public MosaicPanel? FindPanel(string? filePath, string? id = null)
    {
        return _panels.FirstOrDefault(p =>
            (!string.IsNullOrEmpty(filePath) && string.Equals(p.FilePath, filePath, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(id) && p.Id == id));
    }

    /// <summary>
    /// Celestial bounding box computed from all active panels.
    /// </summary>
    public record CelestialBounds(
        CelestialCoordinates Center,
        double AngularWidthDegrees,
        double AngularHeightDegrees,
        double MinRaDegrees,
        double MaxRaDegrees,
        double MinDecDegrees,
        double MaxDecDegrees);

    /// <summary>
    /// Computes the spherical celestial bounds encompassing all active mosaic panels.
    /// Uses 3D Cartesian vector averaging to avoid RA 0°/360° discontinuity.
    /// </summary>
    public CelestialBounds? ComputeBounds()
    {
        var activePanels = _panels.Where(p => p.IsVisible).ToList();
        if (activePanels.Count == 0) return null;

        // Prioritize solved panels with specific celestial targets over default (180, 30) fallback panels
        var solvedPanels = activePanels.Where(p => p.IsSolved).ToList();
        var panelsToUse = solvedPanels.Count > 0 ? solvedPanels : activePanels;

        var allCorners = new List<CelestialCoordinates>(panelsToUse.Count * 4);
        foreach (var p in panelsToUse)
        {
            var (tl, tr, br, bl) = p.GetFootprintCorners();
            allCorners.Add(tl);
            allCorners.Add(tr);
            allCorners.Add(br);
            allCorners.Add(bl);
        }

        // 3D vector centroid
        double sumX = 0, sumY = 0, sumZ = 0;
        double minDec = 90.0, maxDec = -90.0;

        foreach (var c in allCorners)
        {
            double raRad = c.RaRadians;
            double decRad = c.DecRadians;
            double cosDec = Math.Cos(decRad);

            sumX += cosDec * Math.Cos(raRad);
            sumY += cosDec * Math.Sin(raRad);
            sumZ += Math.Sin(decRad);

            if (c.DecDegrees < minDec) minDec = c.DecDegrees;
            if (c.DecDegrees > maxDec) maxDec = c.DecDegrees;
        }

        int n = allCorners.Count;
        sumX /= n; sumY /= n; sumZ /= n;
        double norm = Math.Sqrt((sumX * sumX) + (sumY * sumY) + (sumZ * sumZ));
        if (norm < 1e-9) norm = 1.0;

        double centerRaRad = Math.Atan2(sumY, sumX);
        double centerDecRad = Math.Asin(Math.Clamp(sumZ / norm, -1.0, 1.0));
        var center = CelestialCoordinates.FromRadians(centerRaRad, centerDecRad);

        // Calculate maximum angular distance from centroid to any corner
        double maxRadiusDeg = 0;
        foreach (var c in allCorners)
        {
            double distDeg = center.AngularDistanceTo(c);
            if (distDeg > maxRadiusDeg) maxRadiusDeg = distDeg;
        }

        double widthDeg = maxRadiusDeg * 2.0;
        double heightDeg = Math.Max(maxDec - minDec, maxRadiusDeg * 2.0);

        double minRa = (center.RaDegrees - maxRadiusDeg + 360.0) % 360.0;
        double maxRa = (center.RaDegrees + maxRadiusDeg) % 360.0;

        return new CelestialBounds(
            center,
            widthDeg,
            heightDeg,
            minRa,
            maxRa,
            minDec,
            maxDec);
    }

    /// <summary>
    /// Computes a unified master WCS matrix that spans all active panels on a single continuous canvas.
    /// Uses median angular resolution and automatically adapts pixel scale so ultra-wide or multi-target
    /// mosaics never overflow the 2D canvas or blow up wide-field panels relative to narrow-field panels.
    /// </summary>
    /// <summary>Extent of the 2D layout, including the cards of unsolved photos.</summary>
    public (double Width, double Height) ComputeCanvasExtent(WcsMatrix? masterWcs)
    {
        double width = masterWcs?.ImageWidth ?? 1.0;
        double height = masterWcs?.ImageHeight ?? 1.0;
        for (int i = 0; i < _panels.Count; i++)
        {
            var p = _panels[i];
            if (!p.IsVisible || (masterWcs != null && p.IsSolved)) continue;

            var tr = GetPanelCanvasTransform(p, masterWcs, i);
            width = Math.Max(width, tr.OffsetX + (p.Width * tr.M11) + 36.0);
            height = Math.Max(height, tr.OffsetY + (p.Height * tr.M22) + 36.0);
        }

        return (width, height);
    }

    public WcsMatrix? ComputeMasterWcs(double? targetPixelScaleArcsec = null, int marginPx = 80)
    {
        var bounds = ComputeBounds();
        if (bounds == null) return null;

        var activePanels = _panels.Where(p => p.IsVisible).ToList();
        if (activePanels.Count == 0) return null;

        double scale;
        if (targetPixelScaleArcsec.HasValue)
        {
            scale = targetPixelScaleArcsec.Value;
        }
        else
        {
            var solvedScales = activePanels
                .Where(p => p.Wcs != null && p.IsSolved)
                .Select(p => p.Wcs!.PixelScaleArcsec)
                .OrderBy(s => s)
                .ToList();

            if (solvedScales.Count == 0)
            {
                solvedScales = activePanels
                    .Where(p => p.Wcs != null)
                    .Select(p => p.Wcs!.PixelScaleArcsec)
                    .OrderBy(s => s)
                    .ToList();
            }

            if (solvedScales.Count == 0)
            {
                scale = 2.5;
            }
            else
            {
                // Use median scale so one narrow-field (1.5"/px) image doesn't force a 60"/px wide-field
                // image to be blown up 40x across the canvas.
                scale = solvedScales[solvedScales.Count / 2];
            }
        }
        scale = Math.Max(0.01, scale);

        // Project all active panel corners onto an unconstrained tangent projection at bounds.Center
        // to discover the exact bounding box (minX, maxX, minY, maxY) needed to house all panels.
        var refProjection = new WcsMatrix(bounds.Center, 0.0, 0.0, scale, 0.0, 1000, 1000);

        double minX = double.MaxValue, maxX = double.MinValue;
        double minY = double.MaxValue, maxY = double.MinValue;
        bool hasProjected = false;

        foreach (var p in activePanels)
        {
            if (p.Wcs != null && p.IsSolved)
            {
                var (tl, tr, br, bl) = p.GetFootprintCorners();
                CelestialCoordinates[] corners = [tl, tr, br, bl, p.Wcs.CenterCoordinates];
                foreach (var c in corners)
                {
                    if (refProjection.EquatorialToPixel(c, out double cx, out double cy))
                    {
                        minX = Math.Min(minX, cx);
                        maxX = Math.Max(maxX, cx);
                        minY = Math.Min(minY, cy);
                        maxY = Math.Max(maxY, cy);
                        hasProjected = true;
                    }
                }
            }
        }

        double spanX = hasProjected ? (maxX - minX) : (bounds.AngularWidthDegrees * 3600.0 / scale);
        double spanY = hasProjected ? (maxY - minY) : (bounds.AngularHeightDegrees * 3600.0 / scale);

        // Add generous margin around all panels so mosaic tiles never touch or cross the canvas boundary
        int effectiveMargin = Math.Max(marginPx, Math.Max(600, (int)(Math.Max(spanX, spanY) * 0.20)));

        const int maxCanvasDim = 16000;
        double minRequiredScaleW = (spanX * scale) / Math.Max(100, maxCanvasDim - (effectiveMargin * 2));
        double minRequiredScaleH = (spanY * scale) / Math.Max(100, maxCanvasDim - (effectiveMargin * 2));
        double minRequiredScale = Math.Max(minRequiredScaleW, minRequiredScaleH);

        if (!targetPixelScaleArcsec.HasValue && scale < minRequiredScale)
        {
            scale = minRequiredScale;
            refProjection = new WcsMatrix(bounds.Center, 0.0, 0.0, scale, 0.0, 1000, 1000);
            minX = double.MaxValue; maxX = double.MinValue;
            minY = double.MaxValue; maxY = double.MinValue;
            foreach (var p in activePanels)
            {
                if (p.Wcs != null && p.IsSolved)
                {
                    var (tl, tr, br, bl) = p.GetFootprintCorners();
                    CelestialCoordinates[] corners = [tl, tr, br, bl, p.Wcs.CenterCoordinates];
                    foreach (var c in corners)
                    {
                        if (refProjection.EquatorialToPixel(c, out double cx, out double cy))
                        {
                            minX = Math.Min(minX, cx);
                            maxX = Math.Max(maxX, cx);
                            minY = Math.Min(minY, cy);
                            maxY = Math.Max(maxY, cy);
                        }
                    }
                }
            }
            spanX = maxX - minX;
            spanY = maxY - minY;
            effectiveMargin = Math.Max(marginPx, Math.Max(400, (int)(Math.Max(spanX, spanY) * 0.12)));
        }

        int canvasW = (int)Math.Ceiling(spanX + (effectiveMargin * 2));
        int canvasH = (int)Math.Ceiling(spanY + (effectiveMargin * 2));

        // Reserve extra room on the right for fallback cards if any panels are genuinely unsolved
        int unsolvedCount = activePanels.Count(p => !p.IsSolved);
        if (unsolvedCount > 0)
        {
            canvasW += unsolvedCount <= 2 ? 800 : 1600;
        }

        canvasW = Math.Clamp(canvasW, 1200, 24000);
        canvasH = Math.Clamp(canvasH, 1200, 24000);

        double refPx = hasProjected ? (-minX + effectiveMargin) : (canvasW * 0.5);
        double refPy = hasProjected ? (-minY + effectiveMargin) : (canvasH * 0.5);

        return new WcsMatrix(
            bounds.Center,
            refPx,
            refPy,
            scale,
            rotationDegrees: 0.0, // North-Up for master mosaic
            canvasW,
            canvasH);
    }

    /// <summary>
    /// Computes the exact 2D affine matrix (M11, M12, M21, M22, OffsetX, OffsetY) that maps a panel's
    /// local sensor pixels [0..Width, 0..Height] onto the unified 2D Master WCS canvas.
    /// Uses spherical local tangent basis at the panel center with bounded visual scaling so panels
    /// from different lenses/telescopes never blow up one photo into a giant background containing another.
    /// </summary>
    public static (double M11, double M12, double M21, double M22, double OffsetX, double OffsetY)
        GetPanelCanvasTransform(MosaicPanel panel, WcsMatrix? masterWcs, int panelIndex = 0)
    {
        if (panel == null)
        {
            return (1.0, 0.0, 0.0, 1.0, 0.0, 0.0);
        }

        if (masterWcs != null && panel.Wcs != null && panel.IsSolved && panel.Width > 0 && panel.Height > 0)
        {
            double cx = panel.Width / 2.0;
            double cy = panel.Height / 2.0;

            // Use rigid linear+radial gnomonic basis vectors (without local TPS bumps at the center)
            var rigidPanelWcs = panel.Wcs.SplineWarp != null
                ? new WcsMatrix(
                    panel.Wcs.CenterCoordinates,
                    panel.Wcs.ReferencePixelX,
                    panel.Wcs.ReferencePixelY,
                    panel.Wcs.PixelScaleArcsec,
                    panel.Wcs.RotationDegrees,
                    panel.Wcs.ImageWidth,
                    panel.Wcs.ImageHeight,
                    panel.Wcs.RadialDistortionK1,
                    panel.Wcs.RadialDistortionK2,
                    splineWarp: null,
                    isFlippedHorizontally: panel.Wcs.IsFlippedHorizontally)
                : panel.Wcs;

            var centerSky = rigidPanelWcs.PixelToEquatorial(cx, cy);

            double delta = Math.Max(10.0, Math.Min(panel.Width, panel.Height) * 0.20);
            var rightSky = rigidPanelWcs.PixelToEquatorial(cx + delta, cy);
            var leftSky = rigidPanelWcs.PixelToEquatorial(cx - delta, cy);
            var downSky = rigidPanelWcs.PixelToEquatorial(cx, cy + delta);
            var upSky = rigidPanelWcs.PixelToEquatorial(cx, cy - delta);

            if (masterWcs.EquatorialToPixel(centerSky, out double xCenter, out double yCenter) &&
                masterWcs.EquatorialToPixel(rightSky, out double xr, out double yr) &&
                masterWcs.EquatorialToPixel(leftSky, out double xl, out double yl) &&
                masterWcs.EquatorialToPixel(downSky, out double xd, out double yd) &&
                masterWcs.EquatorialToPixel(upSky, out double xu, out double yu))
            {
                double ux = (xr - xl) / (2.0 * delta);
                double uy = (yr - yl) / (2.0 * delta);
                double vx = (xd - xu) / (2.0 * delta);
                double vy = (yd - yu) / (2.0 * delta);

                // Normalize local scale against gnomonic sec^2(c) blow-up at wide angles from master center.
                // Also clamp extreme scale ratios (e.g. mixing a 1.5"/px deep-sky image with a 65"/px wide-field
                // smartphone image) so one photo is never zoomed 40x to swallow the other photo on the 2D canvas!
                double rawScaleRatio = panel.Wcs.PixelScaleArcsec / Math.Max(0.01, masterWcs.PixelScaleArcsec);
                double maxAllowedWidth = Math.Max(panel.Width * 1.6, masterWcs.ImageWidth * 0.65);
                double minAllowedWidth = Math.Min(panel.Width * 0.35, masterWcs.ImageWidth * 0.18);
                double maxRatio = maxAllowedWidth / Math.Max(1.0, panel.Width);
                double minRatio = minAllowedWidth / Math.Max(1.0, panel.Width);
                double expectedScale = Math.Clamp(rawScaleRatio, Math.Min(minRatio, 0.35), Math.Max(maxRatio, 1.6));

                double lenU = Math.Sqrt((ux * ux) + (uy * uy));
                double lenV = Math.Sqrt((vx * vx) + (vy * vy));

                if (lenU > 1e-6 && lenV > 1e-6)
                {
                    ux = (ux / lenU) * expectedScale;
                    uy = (uy / lenU) * expectedScale;
                    vx = (vx / lenV) * expectedScale;
                    vy = (vy / lenV) * expectedScale;

                    double det = (ux * vy) - (uy * vx);
                    if (!double.IsNaN(det) && !double.IsInfinity(det) && Math.Abs(det) >= 1e-8 && Math.Abs(det) <= 1e8)
                    {
                        // Clamp center within the 2D canvas margin rather than rejecting solved panels to the fallback row
                        double marginX = Math.Max(panel.Width * expectedScale * 0.5, 200.0);
                        double marginY = Math.Max(panel.Height * expectedScale * 0.5, 200.0);
                        xCenter = Math.Clamp(xCenter, -marginX, masterWcs.ImageWidth + marginX);
                        yCenter = Math.Clamp(yCenter, -marginY, masterWcs.ImageHeight + marginY);

                        double offsetX = xCenter - (cx * ux) - (cy * vx);
                        double offsetY = yCenter - (cx * uy) - (cy * vy);
                        return (ux, uy, vx, vy, offsetX, offsetY);
                    }
                }
            }
        }

        // Nothing is solved, so there is no sky canvas: lay the photos out as a two-column grid from the origin.
        if (masterWcs == null)
        {
            const double gridCardWidth = 900.0;
            const double gridGap = 36.0;
            double gridScale = gridCardWidth / Math.Max(1.0, panel.Width);
            // Rows are sized for the tallest common case (portrait 2:3) only when the panel needs it.
            double rowHeight = Math.Max(gridCardWidth * 0.75, panel.Height * gridScale);
            return (gridScale, 0.0, 0.0, gridScale,
                gridGap + ((panelIndex % 2) * (gridCardWidth + gridGap)),
                gridGap + ((panelIndex / 2) * (rowHeight + gridGap)));
        }

        // Fallback for genuinely unsolved panels: scale to a neat compact card next to the master canvas
        // so unsolved panels never stretch the canvas 30,000 pixels to the right.
        double canvasW = masterWcs.ImageWidth;
        double canvasH = masterWcs.ImageHeight;
        double targetCardWidth = Math.Clamp(canvasW * 0.22, 320.0, 900.0);
        double cardScale = targetCardWidth / Math.Max(1.0, panel.Width);
        double cardH = panel.Height * cardScale;
        double gap = 36.0;

        int col = panelIndex % 2;
        int row = panelIndex / 2;
        double fallbackOx = canvasW + gap + (col * (targetCardWidth + gap));
        double fallbackOy = Math.Max(gap, (canvasH * 0.15) + (row * (cardH + gap)));

        return (cardScale, 0.0, 0.0, cardScale, fallbackOx, fallbackOy);
    }

    /// <summary>
    /// Maps a panel's 4 corners onto the master mosaic canvas pixel coordinates.
    /// </summary>
    public (System.Numerics.Vector2 TopLeft, System.Numerics.Vector2 TopRight, System.Numerics.Vector2 BottomRight, System.Numerics.Vector2 BottomLeft)?
        MapPanelToMasterCanvas(MosaicPanel panel, WcsMatrix masterWcs)
    {
        if (panel == null || masterWcs == null) return null;

        var (tl, tr, br, bl) = panel.GetFootprintCorners();

        if (!masterWcs.EquatorialToPixel(tl, out double x1, out double y1)) return null;
        if (!masterWcs.EquatorialToPixel(tr, out double x2, out double y2)) return null;
        if (!masterWcs.EquatorialToPixel(br, out double x3, out double y3)) return null;
        if (!masterWcs.EquatorialToPixel(bl, out double x4, out double y4)) return null;

        return (
            new System.Numerics.Vector2((float)x1, (float)y1),
            new System.Numerics.Vector2((float)x2, (float)y2),
            new System.Numerics.Vector2((float)x3, (float)y3),
            new System.Numerics.Vector2((float)x4, (float)y4));
    }

    /// <summary>
    /// Checks whether two panels overlap on the celestial sphere by testing corner and center containment.
    /// </summary>
    public bool CheckOverlap(MosaicPanel a, MosaicPanel b)
    {
        if (a == null || b == null || ReferenceEquals(a, b) || a.Wcs == null || b.Wcs == null) return false;

        // Check center of B in A
        if (a.ContainsCoordinate(b.Wcs.CenterCoordinates)) return true;
        // Check center of A in B
        if (b.ContainsCoordinate(a.Wcs.CenterCoordinates)) return true;

        // Check corners of B in A
        var (bTl, bTr, bBr, bBl) = b.GetFootprintCorners();
        if (a.ContainsCoordinate(bTl) || a.ContainsCoordinate(bTr) ||
            a.ContainsCoordinate(bBr) || a.ContainsCoordinate(bBl))
        {
            return true;
        }

        // Check corners of A in B
        var (aTl, aTr, aBr, aBl) = a.GetFootprintCorners();
        if (b.ContainsCoordinate(aTl) || b.ContainsCoordinate(aTr) ||
            b.ContainsCoordinate(aBr) || b.ContainsCoordinate(aBl))
        {
            return true;
        }

        return false;
    }
}
