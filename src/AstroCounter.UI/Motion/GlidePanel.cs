namespace AstroCounter.UI;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AstroCounter.UI.ViewModels;

/// <summary>
/// A grid of equally wide items, or a simple column. New items fade in, removed ones fade out and the others glide to
/// their new places, also when the list was made anew.
/// </summary>
public sealed class GlidePanel : Panel
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth), typeof(double), typeof(GlidePanel), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(GlidePanel), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(GlidePanel), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GrowsUpProperty = DependencyProperty.Register(
        nameof(GrowsUp), typeof(bool), typeof(GlidePanel), new PropertyMetadata(false));

    private readonly Dictionary<object, Rect> _places = [];
    // Which item a container showed when it was last laid out.
    private readonly Dictionary<UIElement, object> _keys = [];
    private readonly Dictionary<object, UIElement> _removed = [];
    private readonly List<(Brush Picture, Rect Place)> _leaving = [];
    private double _width;

    /// <summary>As many columns as fit with this width; without it there is one.</summary>
    public double MinItemWidth { get => (double)GetValue(MinItemWidthProperty); set => SetValue(MinItemWidthProperty, value); }
    /// <summary>A fixed number of columns.</summary>
    public int Columns { get => (int)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

    /// <summary>Its lower edge stays where it is when it gets taller.</summary>
    public bool GrowsUp { get => (bool)GetValue(GrowsUpProperty); set => SetValue(GrowsUpProperty, value); }

    private static object KeyOf(UIElement child) =>
        child is FrameworkElement { DataContext: { } item } ? (item as PhotoCard)?.Photo ?? item : child;

    private (int Columns, double ItemWidth) Split(double width)
    {
        int columns = Columns > 0 ? Columns : MinItemWidth > 0 ? Math.Max(1, (int)((width + Gap) / (MinItemWidth + Gap))) : 1;
        return (columns, Math.Max(0, (width - (Gap * (columns - 1))) / columns));
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 1000 : available.Width;
        bool fits = double.IsInfinity(available.Width) || HorizontalAlignment != HorizontalAlignment.Stretch;
        var (columns, itemWidth) = Split(width);
        double height = 0, widest = 0;
        foreach (var row in InternalChildren.Cast<UIElement>().Chunk(columns))
        {
            foreach (var child in row)
            {
                child.Measure(new Size(itemWidth, double.PositiveInfinity));
                widest = Math.Max(widest, child.DesiredSize.Width);
            }

            height += row.Max(c => c.DesiredSize.Height) + (height > 0 ? Gap : 0);
        }

        return new Size(fits && columns == 1 ? widest : width, height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        var (columns, itemWidth) = Split(size.Width);
        // While the window or a panel beside it changes its size, the items simply follow.
        bool moves = _width > 0 && Math.Abs(_width - size.Width) < 0.5 && Motion.IsSeen(this);
        _width = size.Width;
        // Places are remembered from the edge that stays.
        double edge = GrowsUp ? size.Height : 0;
        var before = _places.ToDictionary(p => p.Key, p => Rect.Offset(p.Value, 0, edge));
        _places.Clear();
        double y = 0;
        foreach (var row in InternalChildren.Cast<UIElement>().Chunk(columns))
        {
            double height = row.Max(c => c.DesiredSize.Height);
            for (int i = 0; i < row.Length; i++)
            {
                var place = new Rect(i * (itemWidth + Gap), y, itemWidth, height);
                row[i].Arrange(place);
                object key = KeyOf(row[i]);
                _places[key] = Rect.Offset(place, 0, -edge);
                _keys[row[i]] = key;
                if (moves) Move(row[i], before.TryGetValue(key, out var old) ? old : null, place);
            }

            y += height + Gap;
        }

        foreach (var (key, element) in _removed)
        {
            if (!moves || _places.ContainsKey(key) || !before.TryGetValue(key, out var place)) continue;
            var picture = new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            place.Offset(0, -edge);
            var ghost = (picture, place);
            _leaving.Add(ghost);
            Motion.To(picture, Brush.OpacityProperty, 0, Motion.Base, () =>
            {
                _leaving.Remove(ghost);
                InvalidateVisual();
            });
            InvalidateVisual();
        }

        _removed.Clear();
        return size;
    }

    private static void Move(UIElement child, Rect? from, Rect to)
    {
        if (from is not { } old)
        {
            child.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Motion.Slow)) { EasingFunction = Motion.Ease });
            Glide(child, 0, 12);
        }
        else if (Math.Abs(old.X - to.X) > 0.5 || Math.Abs(old.Y - to.Y) > 0.5)
        {
            Glide(child, old.X - to.X, old.Y - to.Y);
        }
    }

    private static void Glide(UIElement child, double x, double y)
    {
        // Whatever is left of an unfinished move is added, so that nothing jumps back.
        if (child.RenderTransform is TranslateTransform { IsFrozen: false } running) (x, y) = (x + running.X, y + running.Y);
        var move = new TranslateTransform();
        child.RenderTransform = move;
        var time = TimeSpan.FromMilliseconds(Motion.Base + 80);
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, 0, time) { EasingFunction = Motion.Ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, 0, time) { EasingFunction = Motion.Ease });
    }

    protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
    {
        base.OnVisualChildrenChanged(visualAdded, visualRemoved);
        if (visualRemoved is not UIElement gone) return;
        // By now the item is already taken from the container.
        if (_keys.Remove(gone, out var key)) _removed[key] = gone;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        foreach (var (picture, place) in _leaving) dc.DrawRectangle(picture, null, GrowsUp ? Rect.Offset(place, 0, ActualHeight) : place);
    }
}
