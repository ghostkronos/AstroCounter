namespace AstroCounter.UI.Pages;

using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AstroCounter.UI.ViewModels;

/// <summary>Shows an introduction: the part of the window it talks about stays bright, and a card beside it says what it is.</summary>
public partial class TourView : UserControl
{
    private const double Gap = 18, Edge = 20, Air = 8;
    private readonly DispatcherTimer _settle;
    private bool _isPlaced;

    public TourView()
    {
        InitializeComponent();
        // Panels may still be opening when a stop begins, so it is looked again where the part is.
        _settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            Place();
        };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is INotifyPropertyChanged old) old.PropertyChanged -= Vm_PropertyChanged;
            if (e.NewValue is INotifyPropertyChanged vm) vm.PropertyChanged += Vm_PropertyChanged;
        };
        SizeChanged += (_, _) => Place();
        Card.SizeChanged += (_, _) => Place();
        IsVisibleChanged += (_, _) =>
        {
            _isPlaced = false;
            if (!IsVisible) return;
            Place();
            Dispatcher.BeginInvoke(() => NextButton.Focus(), DispatcherPriority.Input);
        };
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.TourSpot) || Vm is not { IsTourShown: true }) return;
        Dispatcher.BeginInvoke(Place, DispatcherPriority.Loaded);
        _settle.Stop();
        _settle.Start();
    }

    private void Place()
    {
        double w = ActualWidth, h = ActualHeight, cw = Card.ActualWidth, ch = Card.ActualHeight;
        if (!IsVisible || w < 10 || h < 10 || ch < 10 || Vm is not { IsTourShown: true } vm) return;
        Around.Rect = new Rect(0, 0, w, h);
        var spot = Tour.Find(vm.TourSpot, this);
        Rect hole;
        Point card;
        var s = spot ?? Rect.Empty;
        if (!s.IsEmpty)
        {
            s.Inflate(Air, Air);
            // Empty when the part is scrolled out of the window, or still on its way into it.
            s.Intersect(new Rect(4, 4, w - 8, h - 8));
        }

        if (!s.IsEmpty)
        {
            hole = s;
            double y = Math.Clamp(s.Top + 4, Edge, Math.Max(Edge, h - ch - Edge)), x = Math.Clamp(s.Left, Edge, Math.Max(Edge, w - cw - Edge));
            card = s.Right + Gap + cw + Edge <= w ? new(s.Right + Gap, y)
                : s.Left - Gap - cw - Edge >= 0 ? new(s.Left - Gap - cw, y)
                : s.Bottom + Gap + ch + Edge <= h ? new(x, s.Bottom + Gap)
                : s.Top - Gap - ch - Edge >= 0 ? new(x, s.Top - Gap - ch)
                // As large as the window: the card lies on it, low and in the middle.
                : new(s.Left + ((s.Width - cw) / 2), Math.Max(Edge, s.Bottom - ch - 34));
        }
        else
        {
            card = new((w - cw) / 2, (h - ch) / 2);
            hole = new Rect(w / 2, h / 2, 0, 0);
        }

        int ms = _isPlaced && Motion.IsOn ? Motion.Slow : 0;
        _isPlaced = true;
        Hole.BeginAnimation(System.Windows.Media.RectangleGeometry.RectProperty, new RectAnimation(hole, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Motion.EaseBoth });
        Card.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(card.X, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Motion.EaseBoth });
        Card.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(card.Y, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Motion.EaseBoth });
    }
}
