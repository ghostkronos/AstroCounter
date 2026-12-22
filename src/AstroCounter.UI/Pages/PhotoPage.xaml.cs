namespace AstroCounter.UI.Pages;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AstroCounter.UI.ViewModels;

/// <summary>One photo with the steps that can be done with it. Here: moving the picture and drawing areas on it.</summary>
public partial class PhotoPage : UserControl
{
    private const double MaxZoom = 16.0;

    private PhotoViewModel? _vm;
    private object? _fittedItem;
    private bool _isFitted = true;
    private double _zoom = 1.0;
    private Point _offset;
    private readonly Glide _glide = new();
    private double _zoomGoal;
    private Point? _panFrom, _rectangleFrom;
    private Point _pressedAt;
    private bool _hasMoved;
    // Held for a moment without moving, the photo shows its original; it can still be moved meanwhile.
    private readonly System.Windows.Threading.DispatcherTimer _peek = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly List<Vector2> _corners = [];

    public PhotoPage()
    {
        InitializeComponent();
        _peek.Tick += (_, _) =>
        {
            _peek.Stop();
            if (_vm != null) _vm.IsPeeking = true;
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not PhotoViewModel vm || vm == _vm) return;
            _vm = vm;
            vm.PropertyChanged += Vm_PropertyChanged;
            vm.CenterRequested += CenterOn;
            FitButton.Content = vm.App.L_FitButton;
        };
    }

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            FitButton.Content = _vm!.App.L_FitButton;
            Marks.Close();
            Marks.Refresh();
            ShowMarks();
            if (!ReferenceEquals(_fittedItem, _vm.Item))
            {
                _fittedItem = _vm.Item;
                CancelDrawing();
                // Another photo: it fades in where it belongs, without flying there.
                Fit(glides: false);
                if (Motion.IsOn) Viewer.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Motion.Slow)) { EasingFunction = Motion.Ease });
            }
        }
        else if (e.PropertyName == nameof(PhotoViewModel.Wcs))
        {
            ShowMarks();
        }
        else if (e.PropertyName == nameof(PhotoViewModel.Tool))
        {
            CancelDrawing();
            Viewer.Cursor = _vm!.IsPanTool ? Cursors.Arrow : Cursors.Cross;
        }
    }

    // ---------------------------------------------------------------- zoom and position

    private double FitZoom => _vm is { Width: > 0, Height: > 0 } && Viewer.ActualWidth > 0 && Viewer.ActualHeight > 0
        ? Math.Min(Viewer.ActualWidth / _vm.Width, Viewer.ActualHeight / _vm.Height) * 0.96 : 0;

    private void Fit(bool glides)
    {
        _isFitted = true;
        if (FitZoom is not (var zoom and > 0)) return;
        var middle = new Point(_vm!.Width / 2.0, _vm.Height / 2.0);
        if (glides) GlideTo(zoom, middle, Middle);
        else
        {
            _glide.Stop();
            Show(zoom, new Point(Middle.X - (middle.X * zoom), Middle.Y - (middle.Y * zoom)));
        }
    }

    private Point Middle => new(Viewer.ActualWidth / 2, Viewer.ActualHeight / 2);

    /// <summary>Moves until this pixel of the photo stands at this place of the viewer.</summary>
    private void GlideTo(double zoom, Point pixel, Point at)
    {
        double fromZoom = _zoom;
        var from = new Point((pixel.X * _zoom) + _offset.X, (pixel.Y * _zoom) + _offset.Y);
        _zoomGoal = zoom;
        _glide.Start(t =>
        {
            double z = fromZoom * Math.Pow(zoom / fromZoom, t);
            var p = from + ((at - from) * t);
            Show(z, new Point(p.X - (pixel.X * z), p.Y - (pixel.Y * z)));
        });
    }

    private void Show(double zoom, Point offset)
    {
        _zoom = zoom;
        // The photo cannot be moved out of sight.
        double w = _vm!.Width * zoom, h = _vm.Height * zoom;
        _offset = new Point(
            Math.Clamp(offset.X, Math.Min(0, 80 - w), Math.Max(0, Viewer.ActualWidth - 80)),
            Math.Clamp(offset.Y, Math.Min(0, 80 - h), Math.Max(0, Viewer.ActualHeight - 80)));
        View.Matrix = new Matrix(zoom, 0, 0, zoom, _offset.X, _offset.Y);
        Overlay.Zoom = zoom;
        ShowMarks();
    }

    private void ShowMarks()
    {
        if (_vm is { Width: > 0, Height: > 0 } && Viewer.ActualWidth > 8 && Viewer.ActualHeight > 8 && View.Matrix.HasInverse)
        {
            Marks.View = new Sky.PhotoView(_vm.Wcs, _vm.Width, _vm.Height, View.Matrix, Viewer.ActualWidth, Viewer.ActualHeight);
        }
    }

    private void ZoomAt(double zoom, Point at)
    {
        if (FitZoom is not (var fit and > 0)) return;
        zoom = Math.Clamp(zoom, Math.Min(fit, 1) * 0.5, MaxZoom);
        _isFitted = false;
        GlideTo(zoom, ToPhoto(at), at);
    }

    private Point ToPhoto(Point p) => new((p.X - _offset.X) / _zoom, (p.Y - _offset.Y) / _zoom);

    private Point Clamped(Point p)
    {
        p = ToPhoto(p);
        return new Point(Math.Clamp(p.X, 0, _vm!.Width), Math.Clamp(p.Y, 0, _vm.Height));
    }

    private void CenterOn(Point pixel)
    {
        _isFitted = false;
        GlideTo(_zoom, pixel, Middle);
    }

    private void Viewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_vm == null) return;
        if (_isFitted) Fit(glides: false);
        else if (!_glide.IsRunning) Show(_zoom, _offset);
    }

    private void Viewer_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        ZoomAt((_glide.IsRunning ? _zoomGoal : _zoom) * (e.Delta > 0 ? 1.18 : 1 / 1.18), e.GetPosition(Viewer));
        e.Handled = true;
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => Fit(glides: true);
    private void FullSize_Click(object sender, RoutedEventArgs e) => ZoomAt(1, Middle);

    /// <summary>A list inside the side panel would swallow the wheel; the panel scrolls instead.</summary>
    private void Inner_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        ((UIElement)((FrameworkElement)sender).Parent).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }

    // ---------------------------------------------------------------- moving and drawing

    private void Viewer_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not { HasPhoto: true } vm || e.OriginalSource != Viewer) return;
        var at = e.GetPosition(Viewer);
        e.Handled = true;
        _glide.Stop();
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && (vm.IsPanTool || Keyboard.Modifiers == ModifierKeys.Alt)))
        {
            _panFrom = _pressedAt = at;
            Viewer.CaptureMouse();
            if (e.ChangedButton == MouseButton.Left) _peek.Start();
        }
        else if (vm.IsRectangleTool && e.ChangedButton == MouseButton.Left)
        {
            _rectangleFrom = Clamped(at);
            Viewer.CaptureMouse();
        }
        else if (vm.IsPolygonTool && e.ChangedButton is MouseButton.Left or MouseButton.Right)
        {
            if (e.ChangedButton == MouseButton.Right || e.ClickCount > 1) FinishPolygon();
            else
            {
                var p = Clamped(at);
                _corners.Add(new Vector2((float)p.X, (float)p.Y));
                PreviewPolygon(p);
            }
        }
    }

    private void Viewer_MouseMove(object sender, MouseEventArgs e)
    {
        if (_vm == null) return;
        var at = e.GetPosition(Viewer);
        if (_panFrom is { } from)
        {
            // A hand is never quite still.
            if (!_hasMoved && (at - _pressedAt).Length < 5) return;
            if (!_hasMoved && !_vm.IsPeeking) _peek.Stop();
            _hasMoved = true;
            _isFitted = false;
            _panFrom = at;
            Show(_zoom, _offset + (at - from));
        }
        else if (_rectangleFrom is { } corner) Overlay.SetPreview(Rectangle(corner, Clamped(at)), null, _vm.RegionKind, isRectangle: true);
        else if (_corners.Count > 0) PreviewPolygon(Clamped(at));
        else if (_vm.IsPanTool) Viewer.Cursor = Marks.Point(at) ? Cursors.Hand : Cursors.Arrow;
    }

    private void Viewer_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_rectangleFrom is { } corner && e.ChangedButton == MouseButton.Left)
        {
            var end = Clamped(e.GetPosition(Viewer));
            _rectangleFrom = null;
            Overlay.ClearPreview();
            if (Math.Abs(end.X - corner.X) >= 3 && Math.Abs(end.Y - corner.Y) >= 3) _vm!.AddRegion(Rectangle(corner, end));
        }

        bool isClick = _panFrom != null && !_hasMoved && _vm is { IsPeeking: false } && e.ChangedButton == MouseButton.Left;
        EndPress();
        Viewer.ReleaseMouseCapture();
        if (isClick) Marks.Click(e.GetPosition(Viewer));
    }

    private void Viewer_LostMouseCapture(object sender, MouseEventArgs e)
    {
        EndPress();
        if (_rectangleFrom != null) CancelDrawing();
    }

    private void EndPress()
    {
        _panFrom = null;
        _hasMoved = false;
        _peek.Stop();
        if (_vm != null) _vm.IsPeeking = false;
    }

    private static Vector2[] Rectangle(Point a, Point b)
    {
        float x0 = (float)Math.Min(a.X, b.X), x1 = (float)Math.Max(a.X, b.X), y0 = (float)Math.Min(a.Y, b.Y), y1 = (float)Math.Max(a.Y, b.Y);
        return [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];
    }

    private void PreviewPolygon(Point cursor) =>
        Overlay.SetPreview(_corners.ToArray(), new Vector2((float)cursor.X, (float)cursor.Y), _vm!.RegionKind, isRectangle: false);

    private void FinishPolygon()
    {
        var corners = _corners.ToArray();
        CancelDrawing();
        _vm!.AddRegion(corners);
    }

    private void CancelDrawing()
    {
        _corners.Clear();
        _rectangleFrom = null;
        Overlay.ClearPreview();
    }

    /// <summary>Esc gives up the drawing, then the drawing tool, then goes back; Enter closes a shape.</summary>
    public bool HandleKey(Key key)
    {
        if (_vm == null) return false;
        if (key == Key.Enter && _corners.Count >= 3)
        {
            FinishPolygon();
            return true;
        }

        if (key != Key.Escape) return false;
        if (Marks.Close()) return true;
        if (_corners.Count > 0 || _rectangleFrom != null) CancelDrawing();
        else if (!_vm.IsPanTool) _vm.Tool = ScanTool.Pan;
        else _vm.BackCommand.Execute(null);
        return true;
    }
}
