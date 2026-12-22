namespace AstroCounter.UI;

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

/// <summary>Marks the chosen one of the radio buttons in it; the mark slides from the old choice to the new one.</summary>
public sealed class Rail : Decorator
{
    public static readonly DependencyProperty MarkProperty = DependencyProperty.Register(
        nameof(Mark), typeof(Brush), typeof(Rail), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(Rail), new FrameworkPropertyMetadata(7.0, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty PlaceProperty = DependencyProperty.Register(
        "Place", typeof(Rect), typeof(Rail), new FrameworkPropertyMetadata(Rect.Empty, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty StrengthProperty = DependencyProperty.Register(
        "Strength", typeof(double), typeof(Rail), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private ToggleButton? _chosen;
    private Rect _place = Rect.Empty;

    public Rail()
    {
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => Follow()), handledEventsToo: true);
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, _) => Dispatcher.BeginInvoke(Follow)), handledEventsToo: true);
        Loaded += (_, _) => LayoutUpdated += OnLayoutUpdated;
        Unloaded += (_, _) => LayoutUpdated -= OnLayoutUpdated;
    }

    public Brush? Mark { get => (Brush?)GetValue(MarkProperty); set => SetValue(MarkProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (IsVisible) Follow();
    }

    private void Follow()
    {
        ToggleButton? chosen = null;
        foreach (var button in Buttons(this))
        {
            if (button.IsChecked != true || !button.IsVisible || button.ActualWidth <= 0) continue;
            chosen = button;
            break;
        }

        if (chosen == null)
        {
            if (_chosen != null) Motion.To(this, StrengthProperty, 0, Motion.Fast);
            _chosen = null;
            return;
        }

        var place = chosen.TransformToAncestor(this).TransformBounds(new Rect(chosen.RenderSize));
        bool same = chosen == _chosen;
        if (same && Close(place, _place)) return;
        bool slides = !same && _chosen != null && Motion.IsSeen(this);
        if (!same) Motion.To(this, StrengthProperty, 1, _place.IsEmpty ? 0 : Motion.Base);
        (_chosen, _place) = (chosen, place);
        if (slides)
        {
            BeginAnimation(PlaceProperty, new RectAnimation(place, TimeSpan.FromMilliseconds(Motion.Base + 40)) { EasingFunction = Motion.EaseBoth });
        }
        else
        {
            BeginAnimation(PlaceProperty, null);
            SetValue(PlaceProperty, place);
        }
    }

    private static bool Close(Rect a, Rect b) =>
        !b.IsEmpty && Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Width - b.Width) + Math.Abs(a.Height - b.Height) < 0.5;

    private static IEnumerable<ToggleButton> Buttons(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is RadioButton button) yield return button;
            else
            {
                foreach (var inner in Buttons(child)) yield return inner;
            }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var place = (Rect)GetValue(PlaceProperty);
        double strength = (double)GetValue(StrengthProperty);
        if (place.IsEmpty || strength <= 0) return;
        dc.PushOpacity(strength);
        dc.DrawRoundedRectangle(Mark, null, place, Radius, Radius);
        dc.Pop();
    }
}
