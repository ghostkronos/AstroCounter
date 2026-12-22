namespace AstroCounter.UI;

using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AstroCounter.UI.ViewModels;

/// <summary>Where something that appears comes from.</summary>
public enum Entrance { Fade, Below, Left, Right }

/// <summary>
/// Lets things appear, disappear and change without a jump. Whoever switched animations off in Windows sees the end
/// state at once.
/// </summary>
public static class Motion
{
    public const int Fast = 130, Base = 240, Slow = 420;

    public static IEasingFunction Ease { get; } = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });
    public static IEasingFunction EaseBoth { get; } = Frozen(new CubicEase { EasingMode = EasingMode.EaseInOut });
    public static bool IsOn => SystemParameters.ClientAreaAnimation;

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    /// <summary>Moves a number from where it is now, so that a change of mind in the middle does not jump either.</summary>
    public static void To(IAnimatable target, DependencyProperty property, double value, int ms, Action? done = null, IEasingFunction? ease = null)
    {
        var animation = new DoubleAnimation(value, TimeSpan.FromMilliseconds(IsOn ? ms : 0)) { EasingFunction = ease ?? Ease };
        if (done != null) animation.Completed += (_, _) => done();
        target.BeginAnimation(property, animation);
    }

    // ---------------------------------------------------------------- shown or not

    public static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(bool?), typeof(Motion), new PropertyMetadata(null, OnShownChanged));
    public static bool? GetShown(DependencyObject d) => (bool?)d.GetValue(ShownProperty);
    public static void SetShown(DependencyObject d, bool? value) => d.SetValue(ShownProperty, value);

    public static readonly DependencyProperty FromProperty = DependencyProperty.RegisterAttached("From", typeof(Entrance), typeof(Motion), new PropertyMetadata(Entrance.Fade));
    public static Entrance GetFrom(DependencyObject d) => (Entrance)d.GetValue(FromProperty);
    public static void SetFrom(DependencyObject d, Entrance value) => d.SetValue(FromProperty, value);

    /// <summary>Hidden instead of collapsed while it is not shown, so that it keeps its size and position.</summary>
    public static readonly DependencyProperty KeepsSpaceProperty = DependencyProperty.RegisterAttached("KeepsSpace", typeof(bool), typeof(Motion), new PropertyMetadata(false));
    public static bool GetKeepsSpace(DependencyObject d) => (bool)d.GetValue(KeepsSpaceProperty);
    public static void SetKeepsSpace(DependencyObject d, bool value) => d.SetValue(KeepsSpaceProperty, value);

    private static readonly DependencyProperty TakesClicksProperty = DependencyProperty.RegisterAttached("TakesClicks", typeof(bool?), typeof(Motion), new PropertyMetadata(null));

    /// <summary>Whether a change on this element would be seen at all.</summary>
    internal static bool IsSeen(FrameworkElement e) =>
        IsOn && e.IsLoaded && (VisualTreeHelper.GetParent(e) is not UIElement parent || parent.IsVisible);

    private static void OnShownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        bool show = e.NewValue is true;
        var gone = GetKeepsSpace(d) ? Visibility.Hidden : Visibility.Collapsed;
        if (element.GetValue(TakesClicksProperty) is null) element.SetValue(TakesClicksProperty, element.IsHitTestVisible);
        bool takesClicks = element.GetValue(TakesClicksProperty) is true;
        // The fade below takes the place of the one between two texts, which then never reports its end.
        if (element is TextBlock text && (bool)text.GetValue(IsSwappingProperty))
        {
            text.SetValue(IsSwappingProperty, false);
            text.Text = GetText(text) ?? "";
        }

        if (e.OldValue == null || !IsSeen(element))
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            if (element.RenderTransform is TranslateTransform { IsFrozen: false } at)
            {
                at.BeginAnimation(TranslateTransform.XProperty, null);
                at.BeginAnimation(TranslateTransform.YProperty, null);
                (at.X, at.Y) = (0, 0);
            }

            element.IsHitTestVisible = takesClicks;
            element.Visibility = show ? Visibility.Visible : gone;
            return;
        }

        var (x, y) = GetFrom(d) switch
        {
            Entrance.Below => (0.0, 14.0),
            Entrance.Left => (-24.0, 0.0),
            Entrance.Right => (24.0, 0.0),
            _ => (0.0, 0.0),
        };
        var move = element.RenderTransform as TranslateTransform;
        if ((x != 0 || y != 0) && (move == null || move.IsFrozen) && (element.RenderTransform == null || element.RenderTransform.Value.IsIdentity))
        {
            element.RenderTransform = move = new TranslateTransform();
        }

        if (show)
        {
            if (element.Visibility != Visibility.Visible)
            {
                element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.Zero));
                move?.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, TimeSpan.Zero));
                move?.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, TimeSpan.Zero));
            }

            element.IsHitTestVisible = takesClicks;
            element.Visibility = Visibility.Visible;
            To(element, UIElement.OpacityProperty, 1, Base);
            if (move != null)
            {
                To(move, TranslateTransform.XProperty, 0, Base + 60);
                To(move, TranslateTransform.YProperty, 0, Base + 60);
            }
        }
        else
        {
            element.IsHitTestVisible = false;
            To(element, UIElement.OpacityProperty, 0, Fast, () =>
            {
                if (GetShown(element) == false) element.Visibility = gone;
            });
            if (move == null) return;
            To(move, TranslateTransform.XProperty, x / 2, Fast);
            To(move, TranslateTransform.YProperty, y / 2, Fast);
        }
    }

    // ---------------------------------------------------------------- texts and numbers that change

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Motion), new PropertyMetadata("", OnTextChanged));
    public static string GetText(DependencyObject d) => (string)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string value) => d.SetValue(TextProperty, value);

    private static readonly DependencyProperty IsSwappingProperty = DependencyProperty.RegisterAttached("IsSwapping", typeof(bool), typeof(Motion), new PropertyMetadata(false));

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        string now = e.NewValue as string ?? "", before = e.OldValue as string ?? "";
        if ((bool)block.GetValue(IsSwappingProperty)) return; // the newest text is taken when the old one is gone
        // A counting number inside the sentence only ticks on.
        // One that is just fading away is left to it, or it would come back.
        if (!IsSeen(block) || !block.IsVisible || GetShown(block) == false || WithoutDigits(now) == WithoutDigits(before))
        {
            block.Text = now;
            return;
        }

        block.SetValue(IsSwappingProperty, true);
        To(block, UIElement.OpacityProperty, 0, block.Text.Length == 0 ? 0 : 90, () =>
        {
            block.SetValue(IsSwappingProperty, false);
            block.Text = GetText(block) ?? "";
            To(block, UIElement.OpacityProperty, 1, Base);
        });
    }

    private static string WithoutDigits(string text) => string.Concat(text.Where(c => !char.IsDigit(c) && c is not (',' or '.' or ' ' or ' ')));

    /// <summary>A number that counts up or down to its new value; not a number shows a dash.</summary>
    public static readonly DependencyProperty NumberProperty = DependencyProperty.RegisterAttached("Number", typeof(double), typeof(Motion), new PropertyMetadata(-1.0, OnNumberChanged));
    public static double GetNumber(DependencyObject d) => (double)d.GetValue(NumberProperty);
    public static void SetNumber(DependencyObject d, double value) => d.SetValue(NumberProperty, value);

    private static readonly DependencyProperty RollingProperty = DependencyProperty.RegisterAttached("Rolling", typeof(double), typeof(Motion),
        new PropertyMetadata(0.0, (d, e) => ((TextBlock)d).Text = Math.Round((double)e.NewValue).ToString("N0", AstroCounter.Core.Models.Numbers.Culture)));

    private static void OnNumberChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        double now = (double)e.NewValue;
        if (double.IsNaN(now))
        {
            // Back to the start, so that the same number as before is seen as a change too.
            block.BeginAnimation(RollingProperty, null);
            block.ClearValue(RollingProperty);
            block.Text = "–";
            return;
        }

        if (!IsSeen(block) || !block.IsVisible)
        {
            block.BeginAnimation(RollingProperty, null);
            block.SetValue(RollingProperty, now);
            block.Text = now.ToString("N0", AstroCounter.Core.Models.Numbers.Culture);
            return;
        }

        if (double.IsNaN((double)e.OldValue)) block.Text = 0.ToString("N0", AstroCounter.Core.Models.Numbers.Culture);
        To(block, RollingProperty, now, 700);
    }

    /// <summary>The value of a progress bar, which glides instead of stepping.</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.RegisterAttached("Value", typeof(double), typeof(Motion),
        new PropertyMetadata(0.0, (d, e) =>
        {
            if (d is not RangeBase bar) return;
            if (IsSeen(bar) && bar.IsVisible) To(bar, RangeBase.ValueProperty, (double)e.NewValue, Slow);
            else
            {
                bar.BeginAnimation(RangeBase.ValueProperty, null);
                bar.Value = (double)e.NewValue;
            }
        }));
    public static double GetValue(DependencyObject d) => (double)d.GetValue(ValueProperty);
    public static void SetValue(DependencyObject d, double value) => d.SetValue(ValueProperty, value);

    // ---------------------------------------------------------------- pictures

    // The cards of the photos are made anew at every change; only a photo that had no picture before fades in.
    private static readonly ConditionalWeakTable<object, object> HadPicture = new();

    /// <summary>Fills a border with a picture, cut to its rounded shape.</summary>
    public static readonly DependencyProperty PictureProperty = DependencyProperty.RegisterAttached("Picture", typeof(ImageSource), typeof(Motion), new PropertyMetadata(null, OnPictureChanged));
    public static ImageSource? GetPicture(DependencyObject d) => (ImageSource?)d.GetValue(PictureProperty);
    public static void SetPicture(DependencyObject d, ImageSource? value) => d.SetValue(PictureProperty, value);

    private static void OnPictureChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border) return;
        if (e.NewValue is not ImageSource picture)
        {
            border.Background = null;
            return;
        }

        var brush = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        border.Background = brush;
        object? key = (border.DataContext as PhotoCard)?.Photo ?? border.DataContext;
        if (key == null || HadPicture.TryGetValue(key, out _) || !IsOn) return;
        HadPicture.Add(key, key);
        brush.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Slow)) { EasingFunction = Ease });
    }

    /// <summary>The picture of an image; the first one fades in, later ones (while a slider is moved) replace it at once.</summary>
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached("Source", typeof(ImageSource), typeof(Motion),
        new PropertyMetadata(null, (d, e) =>
        {
            if (d is not Image image) return;
            image.Source = (ImageSource?)e.NewValue;
            if (e.OldValue == null && e.NewValue != null && IsOn)
            {
                image.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Slow)) { EasingFunction = Ease });
            }
        }));
    public static ImageSource? GetSource(DependencyObject d) => (ImageSource?)d.GetValue(SourceProperty);
    public static void SetSource(DependencyObject d, ImageSource? value) => d.SetValue(SourceProperty, value);
}
