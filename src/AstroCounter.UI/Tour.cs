namespace AstroCounter.UI;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

/// <summary>Names the parts of the window that the introductions point at.</summary>
public static class Tour
{
    private static readonly Dictionary<string, List<WeakReference<FrameworkElement>>> Spots = [];

    public static readonly DependencyProperty SpotProperty = DependencyProperty.RegisterAttached("Spot", typeof(string), typeof(Tour), new PropertyMetadata("", OnSpotChanged));
    public static string GetSpot(DependencyObject d) => (string)d.GetValue(SpotProperty);
    public static void SetSpot(DependencyObject d, string value) => d.SetValue(SpotProperty, value);

    private static void OnSpotChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.NewValue is not string { Length: > 0 } name) return;
        if (!Spots.TryGetValue(name, out var list)) Spots[name] = list = [];
        list.Add(new(element));
    }

    /// <summary>Where a part is, seen from another element; null when it is not in view.</summary>
    public static Rect? Find(string name, FrameworkElement from)
    {
        if (name.Length == 0 || !Spots.TryGetValue(name, out var list) || Window.GetWindow(from) is not { } window) return null;
        list.RemoveAll(r => !r.TryGetTarget(out _));
        var part = list.Select(r => r.TryGetTarget(out var e) ? e : null).FirstOrDefault(e => e is { IsVisible: true, ActualWidth: > 1, ActualHeight: > 1 } && Window.GetWindow(e) == window);
        return part == null ? null : new Rect(part.TranslatePoint(default, from), new Size(part.ActualWidth, part.ActualHeight));
    }
}
