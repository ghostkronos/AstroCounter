namespace AstroCounter.UI;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AstroCounter.Core.Library;
using AstroCounter.UI.ViewModels;

public partial class MainWindow : Window
{
    private const double MinZoom = 0.02;
    private const double MaxZoom = 16.0;
    private const double InfiniteCanvasMargin = 25000.0;

    private Point _lastDragPoint;
    private Point _panStart;
    private bool _isPanning;
    /// <summary>The pressed button has not moved the map so far, so letting go selects a photo.</summary>
    private bool _isClick;
    private double _currentZoom = 1.0;
    private readonly Glide _glide = new();
    private double _zoomGoal = 1.0;
    private (Point Pixel, Point At) _placeGoal;
    private bool _isUpdatingZoomOrRotation;
    private Point _lastCenterPixel;
    private string? _lastFittedImagePath;
    private Size _lastFittedCanvasSize;
    private bool _lastFittedWasEquirectangular;

    private Point? _rectStart;
    private bool _isDrawingRect;
    private readonly List<Vector2> _polygonPoints = new();

    // Drag-and-drop photo layer reordering state
    private Point _photoCardDragStart;
    private AstroCounter.Core.Astrometry.MosaicPanel? _draggedPhotoPanel;

    // Dragging photos that are not on the map yet from their list onto it
    private const string PhotosFormat = "AstroPhotos";
    private Point _addCardDragStart;
    private PhotoCard? _pressedAddCard;

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OfferOverlay_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (OfferOverlay.IsVisible) OfferOverlay.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    public MainWindow()
    {
        InitializeComponent();

        PreviewKeyDown += Window_PreviewKeyDown;
        PreviewTextInput += (_, e) => { if (e.OriginalSource is not TextBox) Vm?.OnTyped(e.Text); };
        Closed += (s, e) =>
        {
            PhotoPage.Stacking.Stop();
            Vm?.Dispose();
            if (!App.IsWindowsEnding) Vm?.InstallUpdateAtEnd();
        };

        if (Vm != null)
        {
            Vm.PropertyChanged += Vm_PropertyChanged;
            Vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.IsMenuNarrow)) Motion.To(Menu, WidthProperty, Vm.IsMenuNarrow ? 64 : 208, Motion.IsSeen(Menu) ? Motion.Base : 0, ease: Motion.EaseBoth); };
            Vm.RequestCenterOnPixel += CenterOnPixel;
            Vm.RequestShowArea += ShowArea;
            Vm.RequestSetVisiblePixelsHeight += SetVisiblePixelsHeightFromStellarium;
            Vm.RequestSetSkyRoll += roll => Dispatcher.Invoke(() => SphereControl.Turn(roll));
            Vm.RequestSet3DCamera += (ra, dec, fov) => Dispatcher.Invoke(() => SphereControl.SetCamera(ra, dec, fov));
            Vm.RequestScrollToMosaicPanel += ScrollToMosaicPanel;
            Vm.RequestInvalidateOverlay += () =>
            {
                if (Dispatcher.CheckAccess())
                {
                    RedrawMap();
                }
                else
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        RedrawMap();
                    }));
                }
            };
        }

        SphereControl.SizeChanged += (_, e) => { if (Vm != null && e.NewSize.Width > 8 && e.NewSize.Height > 8) Vm.SphereShape = e.NewSize.Height / e.NewSize.Width; };
        SphereControl.CameraMoved += (ra, dec, fov) => Vm?.OnSphereCameraMoved(ra, dec, fov);
        SphereControl.ViewChanged += (ra, dec) => Vm?.OnSphereViewChanged(ra, dec);
        SphereControl.PanelDoubleClicked += panel =>
        {
            OpenOrSelect(panel);
        };
        SphereControl.PanelClicked += SelectOnMap;
        SphereControl.PanelRightClicked += panel => PhotoMenu.Open(SphereControl, panel);

        BindMarks(Sky.SkyMarks.LayersProperty, nameof(MainViewModel.ShownLayers));
        BindMarks(Sky.SkyMarks.ObjectsProperty, nameof(MainViewModel.VisibleObjects));
        BindMarks(Sky.SkyMarks.PanelsProperty, nameof(MainViewModel.MosaicPanels));
        BindMarks(Sky.SkyMarks.WcsProperty, nameof(MainViewModel.CurrentWcs));
        BindMarks(Sky.SkyMarks.TargetProperty, nameof(MainViewModel.SelectedCatalogueTarget));
        void BindMarks(DependencyProperty property, string path) => SphereControl.Marks.SetBinding(property, new System.Windows.Data.Binding("DataContext." + path) { Source = this });

        ApplyToolCursor();
        Loaded += (_, _) => _ = Vm?.OpenLibraryAsync(AstroCounter.Core.Library.LibraryStore.DefaultFolder);
        Loaded += (_, _) => _ = Vm?.BeginUpdatesAsync();
    }

    private void RedrawMap()
    {
        Overlay.InvalidateVisual();
        FlatMarks.Refresh();
        SphereControl.RebuildSoon();
    }

    /// <summary>The marks stand still on the screen, so they are told how the map lies under them.</summary>
    private void ShowFlatMarks()
    {
        double w = ViewerScrollViewer.ActualWidth, h = ViewerScrollViewer.ActualHeight;
        if (Vm is not { Is2DViewActive: true } vm || w < 8 || h < 8 || !Overlay.IsDescendantOf(ViewerScrollViewer)) return;
        var map = Sky.SkyView.MatrixOf(p => Overlay.TranslatePoint(p, ViewerScrollViewer));
        if (!map.HasInverse) return;
        FlatMarks.View = vm.ActiveEquirectangularProjection is { } sky ? new Sky.FlatView(sky, map, w, h) : new Sky.PhotoView(null, vm.CanvasWidth, vm.CanvasHeight, map, w, h);
    }

    /// <summary>The frame of the window is as dark as the app. Older versions of Windows leave it as it is.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint window = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        int dark = 1, ground = 0x1A1817, words = 0xC0BBB9; // colours are written as blue, green, red
        _ = DwmSetWindowAttribute(window, 20, ref dark, sizeof(int));
        _ = DwmSetWindowAttribute(window, 35, ref ground, sizeof(int));
        _ = DwmSetWindowAttribute(window, 36, ref words, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    /// <summary>A double click opens the photo; with Ctrl or Shift it selects several, and beside the photos it clears that.</summary>
    private void OpenOrSelect(AstroCounter.Core.Astrometry.MosaicPanel? panel)
    {
        if (panel == null) Vm?.ClearPanelSelection();
        else if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) Vm?.SelectAndHighlightPanel(panel, openDrawer: true, toggleMultiSelect: true);
        else Vm?.OpenPhoto(panel);
    }

    /// <summary>A single click selects a photo, with Ctrl or Shift several, and beside the photos none.</summary>
    private void SelectOnMap(AstroCounter.Core.Astrometry.MosaicPanel? panel)
    {
        bool several = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        if (panel != null) Vm?.SelectAndHighlightPanel(panel, toggleMultiSelect: several);
        else if (!several) Vm?.ClearPanelSelection();
    }

    /// <summary>Brings a part of the map into view, with some sky around it; null shows the whole map.</summary>
    private void ShowArea(AstroCounter.Core.Astrometry.MapArea? area) => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (area is not { Width: > 1, Height: > 1 } a)
        {
            FitToView();
            return;
        }

        double viewW = ViewerScrollViewer.ViewportWidth > 0 ? ViewerScrollViewer.ViewportWidth : ViewerScrollViewer.ActualWidth;
        double viewH = ViewerScrollViewer.ViewportHeight > 0 ? ViewerScrollViewer.ViewportHeight : ViewerScrollViewer.ActualHeight;
        if (viewW > 0 && viewH > 0) GlideTo(Math.Min(1.5, Math.Min(viewW / a.Width, viewH / a.Height) * 0.6), new Point(a.CenterX, a.CenterY), Middle, Motion.Slow);
    }), DispatcherPriority.Loaded);

    private void ScrollToMosaicPanel(AstroCounter.Core.Astrometry.MosaicPanel panel)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                MosaicCardsItemsControl.UpdateLayout();
                var container = MosaicCardsItemsControl.ItemContainerGenerator.ContainerFromItem(panel) as FrameworkElement;
                container?.BringIntoView();
            }
            catch { }
        }), DispatcherPriority.Loaded);
    }

    private void SetVisiblePixelsHeightFromStellarium(double targetVisiblePixelsHeight)
    {
        Dispatcher.Invoke(() =>
        {
            if (Vm?.ImageBitmap == null || targetVisiblePixelsHeight <= 1.0) return;
            double viewH = ViewerScrollViewer.ViewportHeight > 0 ? ViewerScrollViewer.ViewportHeight : ViewerScrollViewer.ActualHeight;
            if (viewH <= 10.0) return;

            double targetZoom = Math.Clamp(viewH / targetVisiblePixelsHeight, MinZoom, MaxZoom);
            if (Math.Abs(targetZoom - _currentZoom) / Math.Max(0.01, _currentZoom) < 0.01) return;

            Point keepCenter = _lastCenterPixel;
            _glide.Stop();
            _isUpdatingZoomOrRotation = true;
            try
            {
                SetZoom(targetZoom, updateViewport: false);
                ViewerScrollViewer.UpdateLayout();
                if (keepCenter.X != 0 || keepCenter.Y != 0)
                {
                    double viewW = ViewerScrollViewer.ViewportWidth > 0 ? ViewerScrollViewer.ViewportWidth : ViewerScrollViewer.ActualWidth;
                    Point targetInViewer = Overlay.TranslatePoint(keepCenter, ViewerScrollViewer);
                    ViewerScrollViewer.ScrollToHorizontalOffset(ViewerScrollViewer.HorizontalOffset + (targetInViewer.X - (viewW / 2.0)));
                    ViewerScrollViewer.ScrollToVerticalOffset(ViewerScrollViewer.VerticalOffset + (targetInViewer.Y - (viewH / 2.0)));
                }
            }
            finally
            {
                _isUpdatingZoomOrRotation = false;
            }
            UpdateViewport(notifyStellarium: false);
        });
    }

    private void CenterOnPixel(double px, double py)
    {
        Dispatcher.Invoke(() =>
        {
            if (Vm == null || (Vm.ImageBitmap == null && Vm.MosaicProject.Count == 0)) return;
            _glide.Stop();
            _isUpdatingZoomOrRotation = true;
            try
            {
                ViewerScrollViewer.UpdateLayout();
                double viewW = ViewerScrollViewer.ViewportWidth > 0 ? ViewerScrollViewer.ViewportWidth : ViewerScrollViewer.ActualWidth;
                double viewH = ViewerScrollViewer.ViewportHeight > 0 ? ViewerScrollViewer.ViewportHeight : ViewerScrollViewer.ActualHeight;
                Point targetInViewer = Overlay.TranslatePoint(new Point(px, py), ViewerScrollViewer);
                double deltaX = targetInViewer.X - (viewW / 2.0);
                double deltaY = targetInViewer.Y - (viewH / 2.0);
                ViewerScrollViewer.ScrollToHorizontalOffset(ViewerScrollViewer.HorizontalOffset + deltaX);
                ViewerScrollViewer.ScrollToVerticalOffset(ViewerScrollViewer.VerticalOffset + deltaY);
                _lastCenterPixel = new Point(px, py);
            }
            finally
            {
                _isUpdatingZoomOrRotation = false;
            }
            UpdateViewport(notifyStellarium: false);
        });
    }

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => Vm_PropertyChanged(sender, e)));
            return;
        }
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            SphereControl.RefreshLocalization();
            FlatMarks.Close();
            FlatMarks.Refresh();
            return;
        }
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.ImageBitmap):
                CancelDrawing();
                if (Vm != null && (Vm.ImageBitmap != null || Vm.MosaicProject.Count > 0))
                {
                    CanvasContainer.Margin = new Thickness(InfiniteCanvasMargin);
                    _lastCenterPixel = new Point(Vm.CanvasWidth / 2.0, Vm.CanvasHeight / 2.0);
                }
                else
                {
                    CanvasContainer.Margin = new Thickness(0);
                    _lastFittedImagePath = null;
                    _lastFittedCanvasSize = default;
                    _lastFittedWasEquirectangular = false;
                }
                // Preserve zoom & pan when adjusting display sliders on the same image; fit only on genuinely new file load.
                // On an unchanged map another path only means another photo was selected, so the view stays there too.
                bool sameMap = Vm is { MosaicProject.Count: > 1 }
                    && _lastFittedCanvasSize == new Size(Vm.CanvasWidth, Vm.CanvasHeight);
                if (sameMap) _lastFittedImagePath = Vm!.SelectedImagePath;
                if (Vm != null && !sameMap && !string.Equals(_lastFittedImagePath, Vm.SelectedImagePath, StringComparison.OrdinalIgnoreCase))
                {
                    _lastFittedImagePath = Vm.SelectedImagePath;
                    _lastFittedCanvasSize = new Size(Vm.CanvasWidth, Vm.CanvasHeight);
                    _lastFittedWasEquirectangular = Vm.ActiveEquirectangularProjection != null;
                    Dispatcher.BeginInvoke(new Action(ShowNewMap), DispatcherPriority.Loaded);
                }
                else
                {
                    Dispatcher.BeginInvoke(new Action(() => Overlay.InvalidateVisual()), DispatcherPriority.Render);
                }
                break;
            case nameof(MainViewModel.ImageRotationAngle):
                if (Vm?.ImageBitmap != null)
                {
                    Point keepCenter = _lastCenterPixel;
                    Dispatcher.BeginInvoke(new Action(() => CenterOnPixel(keepCenter.X, keepCenter.Y)), DispatcherPriority.Loaded);
                }
                break;
            case nameof(MainViewModel.Is2DViewActive):
                if (Vm != null && Vm.Is2DViewActive)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        FitToView();
                        Overlay.InvalidateVisual();
                    }), DispatcherPriority.Loaded);
                }
                break;
            case nameof(MainViewModel.CanvasWidth):
            case nameof(MainViewModel.CanvasHeight):
            case nameof(MainViewModel.ActiveEquirectangularProjection):
                if (Vm != null)
                {
                    CanvasContainer.Margin = (Vm.ImageBitmap != null || Vm.MosaicProject.Count > 0)
                        ? new Thickness(InfiniteCanvasMargin)
                        : new Thickness(0);
                }
                if (Vm != null && Vm.Is2DViewActive)
                {
                    bool isEq = Vm.ActiveEquirectangularProjection != null;
                    bool dimsChanged = Math.Abs(Vm.CanvasWidth - _lastFittedCanvasSize.Width) > 2.0
                                    || Math.Abs(Vm.CanvasHeight - _lastFittedCanvasSize.Height) > 2.0
                                    || isEq != _lastFittedWasEquirectangular;
                    if (dimsChanged)
                    {
                        _lastFittedCanvasSize = new Size(Vm.CanvasWidth, Vm.CanvasHeight);
                        _lastFittedWasEquirectangular = isEq;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            ShowNewMap();
                            Overlay.InvalidateVisual();
                        }), DispatcherPriority.Loaded);
                    }
                    else
                    {
                        Dispatcher.BeginInvoke(new Action(() => Overlay.InvalidateVisual()), DispatcherPriority.Render);
                    }
                }
                break;
            case nameof(MainViewModel.MosaicPanels):
            case nameof(MainViewModel.MosaicCompositeBitmap):
                if (Vm != null && Vm.Is2DViewActive)
                {
                    Dispatcher.BeginInvoke(new Action(() => Overlay.InvalidateVisual()), DispatcherPriority.Render);
                }
                break;
            case nameof(MainViewModel.Tool):
                CancelDrawing();
                ApplyToolCursor();
                break;
        }
    }

    private void ApplyToolCursor()
    {
        ViewerScrollViewer.Cursor = Vm?.Tool == ScanTool.Pan || Vm == null ? Cursors.Arrow : Cursors.Cross;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) || (e.Data.GetDataPresent(PhotosFormat) && Vm is { IsSkyPage: true }))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(PhotosFormat) is PhotoItem[] photos)
        {
            if (Vm is { IsSkyPage: true }) Vm.AddToMap(photos);
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files != null && Array.Find(files, f => f.EndsWith(AstroCounter.Core.Library.MapFile.Extension, StringComparison.OrdinalIgnoreCase)) is { } map)
            {
                _ = Vm?.OpenMapFileAsync(map);
                return;
            }

            if (files is { Length: > 0 } && Vm is { IsPhotoPage: true, Photo.IsCombineStep: true })
            {
                // Here they can only be frames; the list looks into folders itself.
                PhotoPage.Stacking.Add(files);
            }
            else if (files != null && files.Length > 0)
            {
                static bool IsSupportedImage(string path)
                {
                    string x = Path.GetExtension(path).ToLowerInvariant();
                    return x is ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff" or ".bmp" or ".fits" or ".fit" or ".fts" or ".dng";
                }

                var validFiles = new List<string>();
                foreach (var entry in files)
                {
                    if (Directory.Exists(entry))
                    {
                        try
                        {
                            validFiles.AddRange(Directory.EnumerateFiles(entry, "*.*", SearchOption.TopDirectoryOnly)
                                .Where(IsSupportedImage)
                                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
                        }
                        catch { }
                    }
                    else if (File.Exists(entry) && IsSupportedImage(entry))
                    {
                        validFiles.Add(entry);
                    }
                }

                validFiles = validFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                if (validFiles.Count > 0)
                {
                    if (DataContext is MainViewModel vm)
                    {
                        // On the photo list and the map the place says what is wanted; elsewhere it is asked.
                        _ = vm.OfferPhotosAsync(validFiles, askWhatToDo: vm.IsStartPage || vm.IsLearnPage || vm.IsPhotoPage);
                    }
                }
                else
                {
                    bool tr = AstroCounter.Core.Astrometry.CataloguePlateSolver.UseTurkishLanguage;
                    MessageBox.Show(
                        tr
                            ? "Lütfen geçerli bir görsel dosyası sürükleyin (PNG, JPG, TIFF, BMP, FITS)."
                            : "Please drop a valid image file (PNG, JPG, TIFF, BMP, FITS).",
                        tr ? "Desteklenmeyen Dosya" : "Unsupported File",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
        }
    }

    // ---------------------------------------------------------------- zoom / pan

    private void SetZoom(double zoom, bool updateViewport = true)
    {
        _currentZoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        CanvasScale.ScaleX = _currentZoom;
        CanvasScale.ScaleY = _currentZoom;
        ZoomPercentText.Text = $"{(int)Math.Round(_currentZoom * 100)}%";
        Overlay.Zoom = _currentZoom;
        if (updateViewport)
        {
            UpdateViewport(notifyStellarium: false);
        }
    }

    private Point Middle => new(
        (ViewerScrollViewer.ViewportWidth > 0 ? ViewerScrollViewer.ViewportWidth : ViewerScrollViewer.ActualWidth) / 2.0,
        (ViewerScrollViewer.ViewportHeight > 0 ? ViewerScrollViewer.ViewportHeight : ViewerScrollViewer.ActualHeight) / 2.0);

    /// <summary>Moves until this pixel of the map stands at this place of the viewer.</summary>
    private void GlideTo(double zoom, Point pixel, Point at, int ms = 220, bool notifyStellarium = false)
    {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        _zoomGoal = zoom;
        _placeGoal = (pixel, at);
        double fromZoom = _currentZoom;
        ViewerScrollViewer.UpdateLayout();
        Point from = Overlay.TranslatePoint(pixel, ViewerScrollViewer);
        _glide.Start(Step, ViewerScrollViewer.IsVisible ? ms : 0);

        void Step(double t)
        {
            Point p = from + ((at - from) * t);
            _isUpdatingZoomOrRotation = true;
            try
            {
                if (Math.Abs(zoom - _currentZoom) > 1e-9) SetZoom(fromZoom * Math.Pow(zoom / fromZoom, t), updateViewport: false);
                ViewerScrollViewer.UpdateLayout();
                Point now = Overlay.TranslatePoint(pixel, ViewerScrollViewer);
                ViewerScrollViewer.ScrollToHorizontalOffset(ViewerScrollViewer.HorizontalOffset + now.X - p.X);
                ViewerScrollViewer.ScrollToVerticalOffset(ViewerScrollViewer.VerticalOffset + now.Y - p.Y);
                ViewerScrollViewer.UpdateLayout();
            }
            finally
            {
                _isUpdatingZoomOrRotation = false;
            }

            UpdateViewport(notifyStellarium && t >= 1);
        }
    }

    /// <summary>A map that was put together anew fades in where it fits, because nothing on it is where it was.</summary>
    private void ShowNewMap()
    {
        FitToView();
        if (Motion.IsOn) ImageSurface.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Motion.Slow)) { EasingFunction = Motion.Ease });
    }

    private void UpdateViewport(bool notifyStellarium = false)
    {
        if (_isUpdatingZoomOrRotation) return;

        double z = _currentZoom;
        double viewW = ViewerScrollViewer.ViewportWidth > 0 ? ViewerScrollViewer.ViewportWidth : ViewerScrollViewer.ActualWidth;
        double viewH = ViewerScrollViewer.ViewportHeight > 0 ? ViewerScrollViewer.ViewportHeight : ViewerScrollViewer.ActualHeight;

        double maxW = Vm != null && Vm.CanvasWidth > 10 ? Vm.CanvasWidth : (Vm?.ImageWidth ?? 0);
        double maxH = Vm != null && Vm.CanvasHeight > 10 ? Vm.CanvasHeight : (Vm?.ImageHeight ?? 0);

        if (Vm != null && maxW > 0 && maxH > 0 && viewW > 0 && viewH > 0)
        {
            Point viewCenter = new(viewW / 2.0, viewH / 2.0);
            Point centerInImage = ViewerScrollViewer.TranslatePoint(viewCenter, Overlay);
            double centerPxX = centerInImage.X;
            double centerPxY = centerInImage.Y;
            _lastCenterPixel = new Point(centerPxX, centerPxY);

            double visibleW = viewW / z;
            double visibleH = viewH / z;
            double diag = Math.Sqrt((visibleW * visibleW) + (visibleH * visibleH));
            Overlay.Viewport = new Rect(
                centerPxX - (diag / 2.0),
                centerPxY - (diag / 2.0),
                diag,
                diag);

            Vm.OnFlatMapMoved(centerPxX, centerPxY);
            Vm.OnViewportMoved(centerPxX, centerPxY, visibleH, notifyStellarium);
        }

        ShowFlatMarks();
    }

    private void FitToView(bool glides = false)
    {
        var vm = Vm;
        if (vm == null) return;
        bool useCanvas = vm.MosaicProject.Count > 1 || vm.ActiveEquirectangularProjection != null;
        double targetW = useCanvas && vm.CanvasWidth > 10 ? vm.CanvasWidth : vm.ImageWidth;
        double targetH = useCanvas && vm.CanvasHeight > 10 ? vm.CanvasHeight : vm.ImageHeight;
        if (targetW <= 0 || targetH <= 0) return;

        double viewW = ViewerScrollViewer.ViewportWidth > 0 ? ViewerScrollViewer.ViewportWidth : ViewerScrollViewer.ActualWidth;
        double viewH = ViewerScrollViewer.ViewportHeight > 0 ? ViewerScrollViewer.ViewportHeight : ViewerScrollViewer.ActualHeight;
        if (viewW <= 0 || viewH <= 0) return;

        double zoom = Math.Min(viewW / targetW, viewH / targetH) * 0.92;
        if (glides)
        {
            GlideTo(zoom, new Point(targetW / 2.0, targetH / 2.0), Middle, Motion.Slow, notifyStellarium: true);
            return;
        }

        _glide.Stop();
        _lastCenterPixel = new Point(targetW / 2.0, targetH / 2.0);
        SetZoom(zoom, updateViewport: false);
        CenterOnPixel(_lastCenterPixel.X, _lastCenterPixel.Y);
        UpdateViewport(notifyStellarium: false);
    }

    private void ViewerScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isUpdatingZoomOrRotation) return;
        UpdateViewport(notifyStellarium: _isPanning);
    }

    private void ScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Vm?.ImageBitmap == null && (Vm?.MosaicProject == null || Vm.MosaicProject.Count == 0)) return;

        double zoomFactor = e.Delta > 0 ? 1.18 : 1.0 / 1.18;
        // Several clicks of the wheel add up while the first one is still gliding.
        double newZoom = Math.Clamp((_glide.IsRunning ? _zoomGoal : _currentZoom) * zoomFactor, MinZoom, MaxZoom);
        if (Math.Abs(newZoom - _currentZoom) > 1e-6) GlideTo(newZoom, e.GetPosition(Overlay), e.GetPosition(ViewerScrollViewer));
        e.Handled = true;
    }

    // ---------------------------------------------------------------- mouse: pan and region drawing

    private Point ClampToImage(Point p) =>
        new(Math.Clamp(p.X, 0, Overlay.ActualWidth), Math.Clamp(p.Y, 0, Overlay.ActualHeight));

    private void ScrollViewer_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var vm = Vm;
        if (vm?.ImageBitmap == null && (vm?.MosaicProject == null || vm.MosaicProject.Count == 0)) return;

        // From here on the arrow keys move the map.
        ViewerScrollViewer.Focus();
        bool overImage = Overlay.IsMouseOver;

        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && vm.Tool == ScanTool.Pan)
        {
            OpenOrSelect(Overlay.HitTestPanelAtCanvasPoint(e.GetPosition(Overlay)));
            e.Handled = true;
            return;
        }

        bool leftPan = e.ChangedButton == MouseButton.Left &&
                       (vm.Tool == ScanTool.Pan || Keyboard.Modifiers == ModifierKeys.Alt);

        if (e.ChangedButton == MouseButton.Middle || leftPan)
        {
            _glide.Stop();
            _lastDragPoint = e.GetPosition(ViewerScrollViewer);
            _panStart = _lastDragPoint;
            _isClick = e.ChangedButton == MouseButton.Left && vm.Tool == ScanTool.Pan && Keyboard.Modifiers != ModifierKeys.Alt;
            _isPanning = true;
            ViewerScrollViewer.Cursor = Cursors.SizeAll;
            ViewerScrollViewer.CaptureMouse();
            e.Handled = true;
            return;
        }

        if (!overImage) return;

        if (vm.Tool == ScanTool.Rectangle && e.ChangedButton == MouseButton.Left)
        {
            _rectStart = ClampToImage(e.GetPosition(Overlay));
            _isDrawingRect = true;
            Overlay.CaptureMouse();
            UpdateRectanglePreview(_rectStart.Value);
            e.Handled = true;
        }
        else if (vm.Tool == ScanTool.Polygon)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                Point p = ClampToImage(e.GetPosition(Overlay));

                if (e.ClickCount >= 2)
                {
                    if (_polygonPoints.Count >= 3) FinishPolygon();
                }
                else if (_polygonPoints.Count >= 3 && Distance(_polygonPoints[0], p) < 10.0 / _currentZoom)
                {
                    FinishPolygon();
                }
                else
                {
                    _polygonPoints.Add(new Vector2((float)p.X, (float)p.Y));
                    UpdatePolygonPreview(p);
                }
                e.Handled = true;
            }
            else if (e.ChangedButton == MouseButton.Right)
            {
                if (_polygonPoints.Count >= 3) FinishPolygon();
                else CancelDrawing();
                e.Handled = true;
            }
        }
    }

    private void ScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning && Vm?.Tool == ScanTool.Pan) ViewerScrollViewer.Cursor = FlatMarks.Point(e.GetPosition(ViewerScrollViewer)) ? Cursors.Hand : Cursors.Arrow;

        if (_isPanning)
        {
            var currentPoint = e.GetPosition(ViewerScrollViewer);
            if (_isClick && (currentPoint - _panStart).Length < 4) return;
            _isClick = false;
            var delta = _lastDragPoint - currentPoint;

            ViewerScrollViewer.ScrollToHorizontalOffset(ViewerScrollViewer.HorizontalOffset + delta.X);
            ViewerScrollViewer.ScrollToVerticalOffset(ViewerScrollViewer.VerticalOffset + delta.Y);

            _lastDragPoint = currentPoint;
        }
        else if (_isDrawingRect)
        {
            UpdateRectanglePreview(ClampToImage(e.GetPosition(Overlay)));
        }
        else if (Vm?.Tool == ScanTool.Polygon && _polygonPoints.Count > 0)
        {
            UpdatePolygonPreview(ClampToImage(e.GetPosition(Overlay)));
        }
    }

    private void ScrollViewer_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanning)
        {
            _isPanning = false;
            ApplyToolCursor();
            ViewerScrollViewer.ReleaseMouseCapture();
            if (_isClick && !FlatMarks.Click(e.GetPosition(ViewerScrollViewer))) SelectOnMap(Overlay.HitTestPanelAtCanvasPoint(e.GetPosition(Overlay)));
            _isClick = false;
            return;
        }

        if (e.ChangedButton == MouseButton.Right && Vm?.Tool == ScanTool.Pan
            && Overlay.HitTestPanelAtCanvasPoint(e.GetPosition(Overlay)) is { } pointed)
        {
            PhotoMenu.Open(ViewerScrollViewer, pointed);
            e.Handled = true;
            return;
        }

        if (_isDrawingRect && e.ChangedButton == MouseButton.Left && _rectStart.HasValue)
        {
            Point end = ClampToImage(e.GetPosition(Overlay));
            Point start = _rectStart.Value;

            Overlay.ReleaseMouseCapture();
            _isDrawingRect = false;
            _rectStart = null;
            Overlay.ClearPreview();

            double x0 = Math.Min(start.X, end.X);
            double y0 = Math.Min(start.Y, end.Y);
            double x1 = Math.Max(start.X, end.X);
            double y1 = Math.Max(start.Y, end.Y);

            if (x1 - x0 >= 3 && y1 - y0 >= 3)
            {
                Vm?.AddRegion(new[]
                {
                    new Vector2((float)x0, (float)y0),
                    new Vector2((float)x1, (float)y0),
                    new Vector2((float)x1, (float)y1),
                    new Vector2((float)x0, (float)y1)
                });
            }
            e.Handled = true;
        }
    }

    private void UpdateRectanglePreview(Point current)
    {
        if (!_rectStart.HasValue || Vm == null) return;

        Point s = _rectStart.Value;
        var corners = new[]
        {
            new Vector2((float)s.X, (float)s.Y),
            new Vector2((float)current.X, (float)s.Y),
            new Vector2((float)current.X, (float)current.Y),
            new Vector2((float)s.X, (float)current.Y)
        };
        Overlay.SetPreview(corners, null, Vm.CurrentRegionKind, isRectangle: true);
    }

    private void UpdatePolygonPreview(Point cursor)
    {
        if (Vm == null) return;

        Overlay.SetPreview(_polygonPoints.ToArray(), new Vector2((float)cursor.X, (float)cursor.Y), Vm.CurrentRegionKind, isRectangle: false);
    }

    private void FinishPolygon()
    {
        if (_polygonPoints.Count >= 3)
        {
            Vm?.AddRegion(_polygonPoints.ToArray());
        }
        _polygonPoints.Clear();
        Overlay.ClearPreview();
    }

    private void CancelDrawing()
    {
        _polygonPoints.Clear();
        _rectStart = null;
        if (_isDrawingRect)
        {
            _isDrawingRect = false;
            Overlay.ReleaseMouseCapture();
        }
        Overlay.ClearPreview();
    }

    private static double Distance(Vector2 a, Point b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is { IsAskingAboutPhotos: true })
        {
            // The question is answered first; its own buttons still get the keys.
            if (e.Key == Key.Escape)
            {
                Vm.OfferCancelCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        if (Vm is { IsExporting: true }) return;

        if (Vm is { IsPlaying: true })
        {
            if (e.Key == Key.Escape) Vm.StopPlayingCommand.Execute(null);
            e.Handled = e.Key != Key.Enter && e.Key != Key.Space;
            return;
        }

        if (Vm is { IsTourShown: true })
        {
            var command = e.Key switch
            {
                Key.Escape => Vm.TourSkipCommand,
                Key.Right => Vm.TourNextCommand,
                Key.Left => Vm.TourBackCommand,
                _ => null,
            };
            if (command?.CanExecute(null) == true) command.Execute(null);
            // The buttons of the card keep their keys; nothing behind it moves.
            e.Handled = e.Key is not (Key.Tab or Key.Enter or Key.Space or Key.LeftShift or Key.RightShift or Key.System);
            return;
        }

        if (Vm is { IsPhotoPage: true } && PhotoPage.HandleKey(e.Key))
        {
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelDrawing();
            if (FlatMarks.Close() | SphereControl.Marks.Close())
            {
                e.Handled = true;
                return;
            }

            if (Vm is { IsPhotosPage: true } or { IsSkyPage: true }) Vm.ClearPanelSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && Vm is { IsSkyPage: true } && e.OriginalSource is not TextBox)
        {
            // Never more than off the map: what removes a photo from the library says so.
            if (Vm.TakeSelectedOffCommand.CanExecute(null)) Vm.TakeSelectedOffCommand.Execute(null);
            e.Handled = true;
        }
        else if (Vm is { IsSkyPage: true } && MoveMap(e))
        {
            e.Handled = true;
        }
        else if (e.Key == Key.F1)
        {
            if (Vm != null)
            {
                Vm.Page = AppPage.Learn;
                e.Handled = true;
            }
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is >= Key.D1 and <= Key.D5)
        {
            if (Vm != null)
            {
                Vm.Page = (e.Key - Key.D1) switch { 0 => AppPage.Start, 1 => AppPage.Photos, 2 => AppPage.Sky, 3 when Vm.HasLogbook => AppPage.Logbook, _ => AppPage.Learn };
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Enter && _polygonPoints.Count >= 3)
        {
            FinishPolygon();
            e.Handled = true;
        }
        else if (e.Key == Key.B && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (Vm is { IsSkyPage: true })
            {
                Vm.ToggleSkyPanelCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Vm?.ToggleMenuCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.O && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (Vm != null && Vm.AddPhotosCommand.CanExecute(null))
            {
                Vm.AddPhotosCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.E && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (Vm is { IsSkyPage: true })
            {
                Vm.OpenSkyTab(SkyTab.Export);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && e.OriginalSource is not TextBox)
        {
            if (Vm != null && Vm.UndoRemovalCommand.CanExecute(null))
            {
                Vm.UndoRemovalCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.F11)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            e.Handled = true;
        }
    }

    /// <summary>Arrows look around, + and - zoom, 0 shows everything. Lists, sliders and text boxes keep their own keys.</summary>
    private bool MoveMap(KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox or ComboBox or ComboBoxItem || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return false;
        bool flat = Vm!.Is2DViewActive;
        bool onMap = e.OriginalSource is Window or ScrollViewer or CelestialSphereControl;
        var (right, up) = e.Key switch
        {
            Key.Left => (-0.15, 0.0),
            Key.Right => (0.15, 0.0),
            Key.Up => (0.0, 0.15),
            Key.Down => (0.0, -0.15),
            _ => (0.0, 0.0)
        };
        if (right != 0 || up != 0)
        {
            if (!onMap) return false;
            if (flat)
            {
                Point middle = Middle;
                // Keys pressed quickly one after another add up: what is left of the last way is walked too.
                System.Windows.Vector rest = _glide.IsRunning ? Overlay.TranslatePoint(_placeGoal.Pixel, ViewerScrollViewer) - _placeGoal.At : default;
                var goal = new Point(middle.X * (1 + (2 * right)), middle.Y * (1 - (2 * up))) + rest;
                GlideTo(_glide.IsRunning ? _zoomGoal : _currentZoom, ViewerScrollViewer.TranslatePoint(goal, Overlay), middle);
            }
            else
            {
                SphereControl.LookAround(right, up);
            }

            return true;
        }

        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                ZoomBy(1.18);
                return true;
            case Key.OemMinus or Key.Subtract:
                ZoomBy(1.0 / 1.18);
                return true;
            case Key.D0 or Key.NumPad0:
                if (flat) FitZoom_Click(this, e);
                else SphereControl.CenterOnActivePhoto();
                return true;
            default:
                return false;
        }

        void ZoomBy(double factor)
        {
            if (!flat)
            {
                SphereControl.Zoom(1.0 / factor);
                return;
            }

            GlideTo((_glide.IsRunning ? _zoomGoal : _currentZoom) * factor, _lastCenterPixel, Middle, notifyStellarium: true);
        }
    }

    private void ResetZoom_Click(object sender, RoutedEventArgs e)
    {
        GlideTo(1.0, _lastCenterPixel, Middle, Motion.Slow, notifyStellarium: true);
    }

    private void FitZoom_Click(object sender, RoutedEventArgs e)
    {
        FitToView(glides: true);
    }

    // ---------------------------------------------------------------- messages over the page

    private void Notice_Loaded(object sender, RoutedEventArgs e)
    {
        // Screen readers are told; the focus stays where the user is working.
        if (sender is Border { Child: DockPanel row } && row.Children.OfType<StackPanel>().FirstOrDefault()?.Children[0] is TextBlock text)
        {
            System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(text)
                ?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        }
    }

    private void Notice_Held(object sender, MouseEventArgs e) => Hold(sender);
    private void Notice_FocusChanged(object sender, DependencyPropertyChangedEventArgs e) => Hold(sender);
    private static void Hold(object sender)
    {
        if (sender is Border { DataContext: Notice notice } border) notice.IsHeld = border.IsMouseOver || border.IsKeyboardFocusWithin;
    }

    // ---------------------------------------------------------------- photos from their list onto the map

    private void AddCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressedAddCard = (sender as Border)?.Tag as PhotoCard;
        _addCardDragStart = e.GetPosition(null);
        (sender as Border)?.CaptureMouse();
        e.Handled = true;
    }

    private void AddCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressedAddCard is not { } card || sender is not Border border || Vm is not { } vm) return;
        var moved = e.GetPosition(null) - _addCardDragStart;
        if (Math.Abs(moved.X) <= SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) <= SystemParameters.MinimumVerticalDragDistance) return;

        _pressedAddCard = null;
        border.ReleaseMouseCapture();
        var photos = vm.DraggedWith(card.Photo).ToArray();
        if (photos.Length == 0) return;
        vm.IsDraggingPhotos = true;
        try
        {
            DragDrop.DoDragDrop(border, new DataObject(PhotosFormat, photos), DragDropEffects.Copy);
        }
        finally
        {
            vm.IsDraggingPhotos = false;
        }
    }

    private void AddCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        (sender as Border)?.ReleaseMouseCapture();
        if (_pressedAddCard is { } card) Vm?.SelectPhoto(card.Photo, several: (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0);
        _pressedAddCard = null;
        e.Handled = true;
    }

    /// <summary>Back on the list means: not after all.</summary>
    private void AddList_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(PhotosFormat)) return;
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void AddList_Drop(object sender, DragEventArgs e) => e.Handled = e.Data.GetDataPresent(PhotosFormat);

    // ---------------------------------------------------------------- drag-and-drop photo layer reordering

    private void PhotoCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            var cur = dep;
            while (cur != null && cur != sender)
            {
                if (cur is Slider || cur is System.Windows.Controls.Primitives.Thumb || cur is CheckBox)
                {
                    _draggedPhotoPanel = null;
                    return;
                }
                cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);
            }
        }

        if (sender is Border border && border.Tag is AstroCounter.Core.Astrometry.MosaicPanel panel)
        {
            _photoCardDragStart = e.GetPosition(null);
            _draggedPhotoPanel = panel;
        }
    }

    private void PhotoCard_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && _draggedPhotoPanel != null && sender is Border border)
        {
            Point curPos = e.GetPosition(null);
            System.Windows.Vector diff = _photoCardDragStart - curPos;
            if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                var panelToDrag = _draggedPhotoPanel;
                _draggedPhotoPanel = null;
                DragDrop.DoDragDrop(border, new DataObject("AstroMosaicPanel", panelToDrag), DragDropEffects.Move);
            }
        }
    }

    private void PhotoCard_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("AstroMosaicPanel"))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void PhotoCard_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("AstroMosaicPanel") &&
            e.Data.GetData("AstroMosaicPanel") is AstroCounter.Core.Astrometry.MosaicPanel sourcePanel &&
            sender is Border targetBorder &&
            targetBorder.Tag is AstroCounter.Core.Astrometry.MosaicPanel targetPanel)
        {
            if (!ReferenceEquals(sourcePanel, targetPanel))
            {
                Vm?.MoveMosaicPanelTo(sourcePanel, targetPanel);
            }
            e.Handled = true;
        }
    }
}