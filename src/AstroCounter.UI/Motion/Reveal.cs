namespace AstroCounter.UI;

using System;
using System.Windows;
using System.Windows.Controls;

/// <summary>Makes room for its content step by step, so that what lies beside or below it glides away instead of jumping.</summary>
public sealed class Reveal : Decorator
{
    public static readonly DependencyProperty OpenProperty = DependencyProperty.Register(
        nameof(Open), typeof(bool?), typeof(Reveal), new PropertyMetadata(null, (d, e) => ((Reveal)d).OnOpenChanged(e.OldValue == null)));
    public static readonly DependencyProperty AxisProperty = DependencyProperty.Register(
        nameof(Axis), typeof(Orientation), typeof(Reveal), new FrameworkPropertyMetadata(Orientation.Vertical, FrameworkPropertyMetadataOptions.AffectsMeasure));
    private static readonly DependencyProperty ShareProperty = DependencyProperty.Register(
        "Share", typeof(double), typeof(Reveal), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((Reveal)d).OnShareChanged()));

    public Reveal() => ClipToBounds = true;

    public bool? Open { get => (bool?)GetValue(OpenProperty); set => SetValue(OpenProperty, value); }
    public Orientation Axis { get => (Orientation)GetValue(AxisProperty); set => SetValue(AxisProperty, value); }
    private double Share => (double)GetValue(ShareProperty);

    public override UIElement? Child
    {
        get => base.Child;
        set
        {
            base.Child = value;
            OnShareChanged();
        }
    }

    private void OnOpenChanged(bool isFirst)
    {
        double share = Open == true ? 1 : 0;
        if (isFirst || !Motion.IsSeen(this))
        {
            BeginAnimation(ShareProperty, null);
            SetValue(ShareProperty, share);
            OnShareChanged();
        }
        else
        {
            Motion.To(this, ShareProperty, share, Open == true ? Motion.Base + 40 : Motion.Base - 40, ease: Motion.EaseBoth);
        }
    }

    private void OnShareChanged()
    {
        // Nothing in it can be reached with the keyboard while it is closed.
        Visibility = Share > 0 ? Visibility.Visible : Visibility.Collapsed;
        IsHitTestVisible = Open == true;
        // The content comes in a little after the room for it.
        if (Child != null) Child.Opacity = Math.Clamp((Share - 0.25) / 0.75, 0, 1);
        // A clip would cut the ring of the focused button at its edge.
        ClipToBounds = Share < 1;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child == null) return default;
        Child.Measure(constraint);
        var full = Child.DesiredSize;
        return Axis == Orientation.Vertical ? new Size(full.Width, full.Height * Share) : new Size(full.Width * Share, full.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (Child == null) return size;
        var full = Child.DesiredSize;
        Child.Arrange(new Rect(0, 0, Share < 1 ? Math.Max(size.Width, full.Width) : size.Width, Share < 1 ? Math.Max(size.Height, full.Height) : size.Height));
        return size;
    }
}
