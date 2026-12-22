namespace AstroCounter.UI;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;
using AstroCounter.Core.Models;
using AstroCounter.UI.Sky;

/// <summary>
/// The sky in 3D, seen from inside as one sees it outdoors, with the photos where they belong. The marks over it are
/// those of the flat map (<see cref="SkyMarks"/>).
/// </summary>
public sealed class CelestialSphereControl : Grid
{
    private static readonly PropertyChangedCallback PhotosChanged = (d, _) => ((CelestialSphereControl)d).OnPhotosChanged();
    private static readonly PropertyChangedCallback LookChanged = (d, _) => ((CelestialSphereControl)d).RebuildSoon();
    private static readonly PropertyChangedCallback AreasChanged = (d, _) => ((CelestialSphereControl)d).ShowAreas();

    public static readonly DependencyProperty CurrentWcsProperty = DependencyProperty.Register(nameof(CurrentWcs), typeof(WcsMatrix), typeof(CelestialSphereControl), new PropertyMetadata(null, PhotosChanged));
    public static readonly DependencyProperty MosaicPanelsProperty = DependencyProperty.Register(nameof(MosaicPanels), typeof(IReadOnlyList<MosaicPanel>), typeof(CelestialSphereControl), new PropertyMetadata(null, PhotosChanged));
    public static readonly DependencyProperty ActiveFilePathProperty = DependencyProperty.Register(nameof(ActiveFilePath), typeof(string), typeof(CelestialSphereControl), new PropertyMetadata(null, PhotosChanged));
    public static readonly DependencyProperty ActiveImageBitmapProperty = DependencyProperty.Register(nameof(ActiveImageBitmap), typeof(BitmapSource), typeof(CelestialSphereControl), new PropertyMetadata(null, LookChanged));
    public static readonly DependencyProperty MosaicTextureRevisionProperty = DependencyProperty.Register(nameof(MosaicTextureRevision), typeof(int), typeof(CelestialSphereControl), new PropertyMetadata(0, LookChanged));
    public static readonly DependencyProperty PhotoOpacityProperty = DependencyProperty.Register(nameof(PhotoOpacity), typeof(double), typeof(CelestialSphereControl), new PropertyMetadata(1.0, LookChanged));
    public static readonly DependencyProperty UseFeatheredBlendingProperty = DependencyProperty.Register(nameof(UseFeatheredBlending), typeof(bool), typeof(CelestialSphereControl), new PropertyMetadata(true, LookChanged));
    public static readonly DependencyProperty RegionsProperty = DependencyProperty.Register(nameof(Regions), typeof(IReadOnlyList<SelectionRegion>), typeof(CelestialSphereControl), new PropertyMetadata(null, AreasChanged));
    public static readonly DependencyProperty MapProjectionProperty = DependencyProperty.Register(nameof(MapProjection), typeof(EquirectangularProjection), typeof(CelestialSphereControl), new PropertyMetadata(null, AreasChanged));

    public WcsMatrix? CurrentWcs { get => (WcsMatrix?)GetValue(CurrentWcsProperty); set => SetValue(CurrentWcsProperty, value); }
    public IReadOnlyList<MosaicPanel>? MosaicPanels { get => (IReadOnlyList<MosaicPanel>?)GetValue(MosaicPanelsProperty); set => SetValue(MosaicPanelsProperty, value); }
    public string? ActiveFilePath { get => (string?)GetValue(ActiveFilePathProperty); set => SetValue(ActiveFilePathProperty, value); }
    public BitmapSource? ActiveImageBitmap { get => (BitmapSource?)GetValue(ActiveImageBitmapProperty); set => SetValue(ActiveImageBitmapProperty, value); }
    public int MosaicTextureRevision { get => (int)GetValue(MosaicTextureRevisionProperty); set => SetValue(MosaicTextureRevisionProperty, value); }
    public double PhotoOpacity { get => (double)GetValue(PhotoOpacityProperty); set => SetValue(PhotoOpacityProperty, value); }
    public bool UseFeatheredBlending { get => (bool)GetValue(UseFeatheredBlendingProperty); set => SetValue(UseFeatheredBlendingProperty, value); }
    public IReadOnlyList<SelectionRegion>? Regions { get => (IReadOnlyList<SelectionRegion>?)GetValue(RegionsProperty); set => SetValue(RegionsProperty, value); }
    /// <summary>The flat map, on whose pixels the areas are drawn.</summary>
    public EquirectangularProjection? MapProjection { get => (EquirectangularProjection?)GetValue(MapProjectionProperty); set => SetValue(MapProjectionProperty, value); }

    /// <summary>The user turned the sky or came closer: right ascension, declination and width in degrees.</summary>
    public event Action<double, double, double>? CameraMoved;
    /// <summary>The view is another one now, whoever changed it: right ascension and declination of its middle.</summary>
    public event Action<double, double>? ViewChanged;
    public event Action<MosaicPanel?>? PanelDoubleClicked;
    /// <summary>A click that did not turn the sky; null beside the photos.</summary>
    public event Action<MosaicPanel?>? PanelClicked;
    public event Action<MosaicPanel>? PanelRightClicked;

    private readonly Viewport3D _viewport;
    private readonly PerspectiveCamera _lens = new() { NearPlaneDistance = 1, FarPlaneDistance = 300 };
    private readonly Model3DGroup _photos = new();
    private readonly TextBlock _place, _placeShade;
    private readonly Grid _placeLine;
    private readonly Button _back;
    private readonly Glide _glide = new();
    private SkyCamera _camera = new(310, 45, 50), _goal;
    private bool _userMoved, _isDragging, _isClick, _centred;
    private Point _lastMouse, _pressedAt;

    /// <summary>What is drawn over the sky; its layers are set from outside.</summary>
    public SkyMarks Marks { get; } = new();
    public SkyCamera Camera => _camera;

    public CelestialSphereControl()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Background = new SolidColorBrush(Color.FromRgb(9, 9, 10));
        ClipToBounds = true;

        // White light from everywhere leaves the photos as they are.
        _photos.Children.Add(new AmbientLight(Colors.White));
        _viewport = new Viewport3D { Camera = _lens, IsHitTestVisible = false };
        _viewport.Children.Add(new ModelVisual3D { Content = _photos });
        Children.Add(_viewport);
        Children.Add(Marks);

        // Where one looks, in one quiet line that hides nothing.
        TextBlock Line(double shift, string colour)
        {
            var text = new TextBlock { FontSize = 13, RenderTransform = new TranslateTransform(shift, shift) };
            text.SetResourceReference(TextBlock.ForegroundProperty, colour);
            return text;
        }

        (_placeShade, _place) = (Line(1, "Well"), Line(0, "Haze"));
        _placeLine = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(18, 0, 0, 14), Background = Brushes.Transparent, Children = { _placeShade, _place } };
        Children.Add(_placeLine);

        _back = new Button { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 16) };
        _back.SetResourceReference(StyleProperty, "ModernButtonStyle");
        _back.Click += (_, _) =>
        {
            _userMoved = false;
            CenterOnActivePhoto();
        };
        Motion.SetFrom(_back, Entrance.Below);
        Motion.SetShown(_back, false);
        Children.Add(_back);

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _unreadable.Clear();
                RebuildPhotoMeshes();
                // Coming back from another page keeps the view; only switching to the dome centers it.
                if (!_centred) CenterOnActivePhoto();
                _centred = true;
            }
            else if (Visibility != Visibility.Visible)
            {
                _centred = false;
            }
        };

        RefreshLocalization();
    }

    // ---------------------------------------------------------------- looking around

    private SkyCamera Goal => _glide.IsRunning ? _goal : _camera;

    /// <summary>Turns the view by a part of what is seen: positive looks further right and up.</summary>
    public void LookAround(double right, double up)
    {
        _userMoved = true;
        double width = Math.Max(ActualWidth, 100);
        GlideTo(Goal.Dragged(-right * width, up * width, width), 220, tells: true);
    }

    /// <summary>A factor below 1 comes closer.</summary>
    public void Zoom(double factor)
    {
        _userMoved = true;
        var goal = Goal;
        GlideTo(goal with { Fov = Math.Clamp(goal.Fov * factor, SkyCamera.MinFov, SkyCamera.MaxFov) }, 220, tells: true);
    }

    private void GlideTo(SkyCamera goal, int ms, bool tells = false)
    {
        _goal = goal;
        var from = _camera;
        // the shorter way round
        double turn = ((((goal.Ra - from.Ra) % 360.0) + 540.0) % 360.0) - 180.0, roll = ((((goal.Roll - from.Roll) % 360.0) + 540.0) % 360.0) - 180.0;
        _glide.Start(t =>
        {
            _camera = new SkyCamera((from.Ra + (turn * t) + 360.0) % 360.0, from.Dec + ((goal.Dec - from.Dec) * t), from.Fov * Math.Pow(goal.Fov / from.Fov, t), from.Roll + (roll * t));
            ShowView();
            if (tells) CameraMoved?.Invoke(_camera.Ra, _camera.Dec, _camera.Fov);
        }, IsVisible ? ms : 0);
    }

    /// <summary>Looks somewhere at once.</summary>
    /// <param name="raDeg">Right ascension in degrees.</param>
    /// <param name="decDeg">Declination in degrees.</param>
    /// <param name="fovDeg">How wide the view is, in degrees.</param>
    /// <param name="roll">How far the sky is turned clockwise; null leaves it as it is.</param>
    /// <param name="ms">How long to glide there.</param>
    public void SetCamera(double raDeg, double decDeg, double fovDeg, double? roll = null, int ms = 0)
    {
        var goal = new SkyCamera(((raDeg % 360.0) + 360.0) % 360.0, Math.Clamp(decDeg, -89.0, 89.0), Math.Clamp(fovDeg, SkyCamera.MinFov, SkyCamera.MaxFov), roll ?? Goal.Roll);
        _glide.Stop();
        GlideTo(goal, ms);
    }

    /// <summary>Turns the sky on the screen, clockwise in degrees.</summary>
    public void Turn(double roll)
    {
        double turn = ((((roll - Goal.Roll) % 360.0) + 540.0) % 360.0) - 180.0;
        if (Math.Abs(turn) > 0.05) GlideTo(Goal with { Roll = roll }, 200);
    }

    public void CenterOnActivePhoto()
    {
        // An unsolved photo only has a placeholder position; there is nothing to look at.
        var places = (MosaicPanels ?? []).Where(p => p is { IsVisible: true, IsSolved: true, Wcs: not null }).ToList();
        var chosen = places.Where(p => p.IsSelected).ToList();
        if (chosen.Count > 0) places = chosen;
        var fields = places.Select(p => p.Wcs!).ToList();
        if (fields.Count == 0 && MosaicPanels is not { Count: > 1 } && CurrentWcs != null) fields.Add(CurrentWcs);
        if (fields.Count == 0) return;

        var middle = SkyPoint.Of(fields.Aggregate(System.Numerics.Vector3.Zero, (sum, w) => sum + new SkyPoint(w.CenterCoordinates).Direction));
        double span = fields.Max(w => (Math.Max(w.FovWidthDegrees, w.FovHeightDegrees) / 2)
            + new CelestialCoordinates(middle.Ra, middle.Dec).AngularDistanceTo(w.CenterCoordinates)) * 2;
        GlideTo(_camera with { Ra = middle.Ra, Dec = Math.Clamp(middle.Dec, -89, 89), Fov = Math.Clamp(span * 1.6, 1.5, 95) }, 700);
    }

    private void ShowView()
    {
        var (look, _, up) = _camera.Axes;
        _lens.LookDirection = new Vector3D(look.X, look.Y, look.Z);
        _lens.UpDirection = new Vector3D(up.X, up.Y, up.Z);
        _lens.FieldOfView = _camera.Fov;
        if (ActualWidth < 8 || ActualHeight < 8) return;
        Marks.View = new DomeView(_camera, ActualWidth, ActualHeight);

        ViewChanged?.Invoke(_camera.Ra, _camera.Dec);
        var at = new CelestialCoordinates(_camera.Ra, _camera.Dec);
        string wide = _camera.Fov < 10 ? $"{_camera.Fov:0.#}°" : $"{_camera.Fov:0}°";
        _place.Text = _placeShade.Text = CataloguePlateSolver.UseTurkishLanguage ? $"{ConstellationCatalog.Around(at)}, {wide} genişlik" : $"{ConstellationCatalog.Around(at)}, {wide} wide";
        _placeLine.ToolTip = $"RA {at.FormatRa()}, Dec {at.FormatDec()}";
        Motion.SetShown(_back, _userMoved && IsAwayFromPhotos());
    }

    /// <summary>No photo is in view any more, though there are some.</summary>
    private bool IsAwayFromPhotos()
    {
        var here = new CelestialCoordinates(_camera.Ra, _camera.Dec);
        bool any = false;
        foreach (var p in MosaicPanels ?? [])
        {
            if (p is not { IsVisible: true, IsSolved: true, Wcs: { } w }) continue;
            any = true;
            if (here.AngularDistanceTo(w.CenterCoordinates) < (_camera.Fov + Math.Max(w.FovWidthDegrees, w.FovHeightDegrees)) / 2) return false;
        }

        return any;
    }

    public void RefreshLocalization()
    {
        bool tr = CataloguePlateSolver.UseTurkishLanguage;
        _back.Content = tr ? "Fotoğraflara dön" : "Back to the photos";
        Marks.Close();
        ShowView();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        ShowView();
    }

    // ---------------------------------------------------------------- photos

    private void OnPhotosChanged()
    {
        RebuildSoon();
        ShowAreas();
        if (!_userMoved) CenterOnActivePhoto();
    }

    private void ShowAreas()
    {
        SkyPoint? ToSky(System.Numerics.Vector2 p)
        {
            if (MapProjection is { } map)
            {
                map.CanvasToEquatorial(p.X, p.Y, out double ra, out double dec);
                return new SkyPoint(ra, dec);
            }

            return CurrentWcs is { } wcs ? new SkyPoint(wcs.PixelToEquatorial(p.X, p.Y)) : null;
        }

        Marks.Areas = (Regions ?? []).Select(r => (r.Kind == RegionKind.Exclude, r.Points.Select(p => ToSky(p)).OfType<SkyPoint>().ToArray())).ToList();
    }

    private readonly HashSet<string> _reading = new(StringComparer.OrdinalIgnoreCase);
    // Files that could not be read, or were not yet there; tried again when the dome is opened anew.
    private readonly HashSet<string> _unreadable = new(StringComparer.OrdinalIgnoreCase);
    private bool _rebuildsSoon;

    /// <summary>One rebuild for all changes that come together.</summary>
    internal void RebuildSoon()
    {
        if (_rebuildsSoon || !IsVisible) return;
        _rebuildsSoon = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            _rebuildsSoon = false;
            RebuildPhotoMeshes();
        });
    }

    /// <summary>The picture of a photo. One that is not in memory is read in the background and appears when it is there.</summary>
    private BitmapSource? PictureOf(MosaicPanel panel)
    {
        if (DetectionOverlay.PeekPanelBitmap(panel) is { } ready) return ready;
        if (panel.FilePath is { Length: > 0 } path && !_unreadable.Contains(path) && _reading.Add(path)) _ = ReadPictureAsync(path);
        return null;
    }

    private async Task ReadPictureAsync(string path)
    {
        BitmapSource? picture = null;
        await _readers.WaitAsync();
        try
        {
            picture = await Task.Run(() => System.IO.File.Exists(path) ? DetectionOverlay.ReadPanelBitmap(path) : null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"{path}: {ex.Message}");
        }
        finally
        {
            _readers.Release();
            _reading.Remove(path);
        }

        if (picture == null)
        {
            _unreadable.Add(path);
            return;
        }

        DetectionOverlay.CachePanelBitmap(path, picture);
        RebuildSoon();
    }

    private readonly System.Threading.SemaphoreSlim _readers = new(3);
    private readonly Dictionary<string, BitmapSource> _lastPictures = [];

    /// <summary>Until the soft edges are made, the photo looks as it did last.</summary>
    private BitmapSource? WithSoftEdges(MosaicPanel panel, BitmapSource picture)
    {
        var (ready, key, make) = DetectionOverlay.FindFeathered(panel, picture);
        if (ready != null) return ready;
        if (make != null && _reading.Add(key)) _ = MakeSoftEdgesAsync(key, make);
        return _lastPictures.GetValueOrDefault(panel.Id);
    }

    private async Task MakeSoftEdgesAsync(string key, Func<BitmapSource> make)
    {
        await _readers.WaitAsync();
        try
        {
            DetectionOverlay.KeepFeathered(key, await Task.Run(make));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Soft edges: {ex.Message}");
            return; // stays noted, so that it is not tried without end
        }
        finally
        {
            _readers.Release();
        }

        _reading.Remove(key);
        RebuildSoon();
    }

    private const int MeshParts = 32;
    private readonly Dictionary<WcsMatrix, (int Width, int Height, Vector3D[] Points)> _directions = new(ReferenceEqualityComparer.Instance);
    private static readonly PointCollection MeshTexture = MakeMeshTexture();
    private static readonly Int32Collection MeshTriangles = MakeMeshTriangles();

    private static PointCollection MakeMeshTexture()
    {
        var points = new PointCollection((MeshParts + 1) * (MeshParts + 1));
        for (int j = 0; j <= MeshParts; j++)
        {
            for (int i = 0; i <= MeshParts; i++) points.Add(new Point((double)i / MeshParts, (double)j / MeshParts));
        }

        points.Freeze();
        return points;
    }

    /// <summary>The triangles face inwards, to where the viewer stands.</summary>
    private static Int32Collection MakeMeshTriangles()
    {
        var corners = new Int32Collection(MeshParts * MeshParts * 6);
        for (int j = 0; j < MeshParts; j++)
        {
            for (int i = 0; i < MeshParts; i++)
            {
                int p0 = (j * (MeshParts + 1)) + i, p1 = p0 + 1, p2 = p0 + MeshParts + 1, p3 = p2 + 1;
                foreach (int corner in (int[])[p0, p1, p3, p0, p3, p2]) corners.Add(corner);
            }
        }

        corners.Freeze();
        return corners;
    }

    /// <summary>Where the points of a photo lie on the sky, with its lens distortion. Worked out once for each place.</summary>
    private Vector3D[] DirectionsOf(MosaicPanel panel)
    {
        var wcs = panel.Wcs!;
        if (_directions.TryGetValue(wcs, out var known) && known.Width == panel.Width && known.Height == panel.Height) return known.Points;
        var points = new Vector3D[(MeshParts + 1) * (MeshParts + 1)];
        for (int n = 0; n < points.Length; n++)
        {
            var sky = wcs.PixelToEquatorial((double)(n % (MeshParts + 1)) / MeshParts * panel.Width, (double)(n / (MeshParts + 1)) / MeshParts * panel.Height);
            double cosDec = Math.Cos(sky.DecRadians);
            points[n] = new Vector3D(cosDec * Math.Cos(sky.RaRadians), cosDec * Math.Sin(sky.RaRadians), Math.Sin(sky.DecRadians));
        }

        _directions[wcs] = (panel.Width, panel.Height, points);
        return points;
    }

    // Made once for each picture; a scaled one would otherwise be worked out anew each time it is used.
    private static readonly ConditionalWeakTable<BitmapSource, BitmapSource> Smaller = [];

    private static BitmapSource Bounded(BitmapSource picture)
    {
        const int most = 2048;
        if (picture.PixelWidth <= most && picture.PixelHeight <= most) return picture;
        return Smaller.GetValue(picture, static p =>
        {
            double scale = (double)most / Math.Max(p.PixelWidth, p.PixelHeight);
            var made = new WriteableBitmap(new TransformedBitmap(p, new ScaleTransform(scale, scale)));
            made.Freeze();
            return made;
        });
    }

    /// <summary>Puts the photos on the sky. While it is not in view this waits until it is.</summary>
    public void RebuildPhotoMeshes()
    {
        if (!IsVisible) return;
        while (_photos.Children.Count > 1) _photos.Children.RemoveAt(_photos.Children.Count - 1);

        var panels = new List<MosaicPanel>(MosaicPanels ?? []);
        if (panels.Count == 0 && CurrentWcs is { ImageWidth: > 0, ImageHeight: > 0 } wcs)
        {
            panels.Add(new MosaicPanel("active", "", wcs.ImageWidth, wcs.ImageHeight, wcs, ActiveFilePath) { CachedBitmap = ActiveImageBitmap });
        }

        foreach (var gone in _directions.Keys.Except(panels.Select(p => p.Wcs)).ToList()) _directions.Remove(gone!);
        foreach (string gone in _lastPictures.Keys.Except(panels.Select(p => p.Id)).ToList()) _lastPictures.Remove(gone);

        double opacity = Math.Clamp(PhotoOpacity, 0.05, 1.0);
        // Those in front stand a little closer. From the middle of the sky that cannot be seen.
        double step = Math.Min(0.4, 40.0 / Math.Max(1, panels.Count));
        for (int i = 0; i < panels.Count; i++)
        {
            var p = panels[i];
            if (p is not { IsVisible: true, IsSolved: true, Wcs: not null, Width: > 0, Height: > 0 }) continue;
            var picture = PictureOf(p);
            if (picture != null && UseFeatheredBlending) picture = WithSoftEdges(p, picture);
            if (picture != null) _lastPictures[p.Id] = picture;
            if (picture == null && (p.Id == "active" || string.Equals(p.FilePath, ActiveFilePath, StringComparison.OrdinalIgnoreCase))) picture = ActiveImageBitmap;
            if (picture == null) continue;

            double radius = 98.0 - (i * step);
            var directions = DirectionsOf(p);
            var positions = new Point3DCollection(directions.Length);
            foreach (var direction in directions) positions.Add((Point3D)(direction * radius));
            var mesh = new MeshGeometry3D { Positions = positions, TextureCoordinates = MeshTexture, TriangleIndices = MeshTriangles };
            mesh.Freeze();
            var brush = new ImageBrush(Bounded(picture)) { Stretch = Stretch.Fill, Opacity = opacity * p.Opacity };
            brush.Freeze();
            var material = new DiffuseMaterial(brush);
            material.Freeze();
            // The back shows when a photo was mirrored.
            _photos.Children.Add(new GeometryModel3D(mesh, material) { BackMaterial = material });
        }

        Marks.Refresh();
    }

    /// <summary>
    /// The top photo under a point of the screen. It looks the point up in each photo rather than comparing
    /// outlines, because a wide photo can have corners behind the viewer and curved edges.
    /// </summary>
    private MosaicPanel? PhotoAt(Point at)
    {
        var sky = _camera.At(at.X, at.Y, ActualWidth, ActualHeight);
        for (int i = (MosaicPanels?.Count ?? 0) - 1; i >= 0; i--)
        {
            var p = MosaicPanels![i];
            if (p is not { IsVisible: true, IsSolved: true, Wcs: { } wcs, Opacity: >= 0.06 }) continue;
            if (!wcs.EquatorialToPixel(sky.Ra, sky.Dec, out double x, out double y) || x < 0 || x > p.Width || y < 0 || y > p.Height) continue;
            // The conversion can also answer for the opposite side of the sky.
            if (System.Numerics.Vector3.Dot(new SkyPoint(wcs.PixelToEquatorial(x, y)).Direction, sky.Direction) >= 0.96f) return p;
        }

        return null;
    }

    // ---------------------------------------------------------------- mouse

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Handled) return;
        Focus();
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            PanelDoubleClicked?.Invoke(PhotoAt(e.GetPosition(this)));
            e.Handled = true;
            return;
        }

        _glide.Stop();
        (_isDragging, _isClick) = (true, true);
        _lastMouse = _pressedAt = e.GetPosition(this);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var at = e.GetPosition(this);
        if (!_isDragging)
        {
            Cursor = Marks.Point(at) ? Cursors.Hand : Cursors.Arrow;
            return;
        }

        if (_isClick && (at - _pressedAt).Length < 4) return;
        (_isClick, _userMoved) = (false, true);
        Cursor = Cursors.SizeAll;
        _camera = _camera.Dragged(at.X - _lastMouse.X, at.Y - _lastMouse.Y, Math.Max(ActualWidth, 100));
        _lastMouse = at;
        ShowView();
        CameraMoved?.Invoke(_camera.Ra, _camera.Dec, _camera.Fov);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Handled) return;
        var at = e.GetPosition(this);
        if (_isDragging && e.ChangedButton == MouseButton.Left)
        {
            _isDragging = false;
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
            if (_isClick && !Marks.Click(at)) PanelClicked?.Invoke(PhotoAt(at));
            _isClick = false;
        }
        else if (e.ChangedButton == MouseButton.Right && PhotoAt(at) is { } pointed)
        {
            PanelRightClicked?.Invoke(pointed);
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _isDragging = false;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Zoom(e.Delta > 0 ? 0.85 : 1.18);
        e.Handled = true;
    }
}
