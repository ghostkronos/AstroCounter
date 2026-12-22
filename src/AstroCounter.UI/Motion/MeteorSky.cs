namespace AstroCounter.UI;

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

/// <summary>
/// A quiet sky with a shooting star now and then, to be caught with a click while something takes its time. The more
/// are caught in a round, the more often they come. It stands still when it is not seen or animations are off.
/// </summary>
public sealed class MeteorSky : FrameworkElement
{
    public static readonly DependencyProperty CaughtCommandProperty = DependencyProperty.Register(nameof(CaughtCommand), typeof(ICommand), typeof(MeteorSky));
    public static readonly DependencyProperty IsShowerProperty = DependencyProperty.Register(nameof(IsShower), typeof(bool), typeof(MeteorSky));

    private sealed class Meteor
    {
        public Point Start;
        public Vector Speed;
        public double Age, Life, Length;
        public Point Head => Start + (Speed * Age);
    }

    // A hand is slower than a meteor, so a click nearby counts too.
    private const double Reach = 46;
    private static readonly Color Light = Color.FromRgb(0xF5, 0xF3, 0xEE), Blue = Color.FromRgb(0xA9, 0xC4, 0xFF);
    private static readonly Pen[] Tail = MakeTail();
    private static readonly Brush[] StarBrushes = MakeStars();

    private readonly DrawingVisual _stars = new(), _moving = new();
    private readonly List<Meteor> _meteors = [];
    private readonly List<(Point At, double Age)> _sparks = [];
    private readonly Random _random = new();
    private TimeSpan _last;
    private double _untilNext = 1.2;
    private int _caught;
    private bool _isRunning;

    public MeteorSky()
    {
        AddVisualChild(_stars);
        AddVisualChild(_moving);
        ClipToBounds = true;
        IsVisibleChanged += (_, _) => Switch();
        Loaded += (_, _) => Switch();
        Unloaded += (_, _) => Stop();
        SizeChanged += (_, _) => DrawStars();
    }

    /// <summary>Told how many were caught in this round.</summary>
    public ICommand? CaughtCommand { get => (ICommand?)GetValue(CaughtCommandProperty); set => SetValue(CaughtCommandProperty, value); }
    /// <summary>Many more of them.</summary>
    public bool IsShower { get => (bool)GetValue(IsShowerProperty); set => SetValue(IsShowerProperty, value); }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? _stars : _moving;
    // Clicks between the meteors belong to it as well.
    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    private void Switch()
    {
        if (!IsVisible || !IsLoaded)
        {
            Stop();
            return;
        }

        if (_isRunning || !Motion.IsOn) return;
        _isRunning = true;
        _caught = 0;
        _last = TimeSpan.Zero;
        _untilNext = 1.2;
        CaughtCommand?.Execute(0);
        CompositionTarget.Rendering += Step;
    }

    private void Stop()
    {
        if (!_isRunning) return;
        _isRunning = false;
        CompositionTarget.Rendering -= Step;
        _meteors.Clear();
        _sparks.Clear();
        using var _ = _moving.RenderOpen();
    }

    private void Step(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _last) return;
        // After a pause of the window it goes on where it was.
        double seconds = _last == TimeSpan.Zero ? 0 : Math.Min(0.05, (now - _last).TotalSeconds);
        _last = now;
        if ((_untilNext -= seconds) <= 0 && ActualWidth > 100)
        {
            Launch();
            double most = IsShower ? 0.7 : Math.Max(0.8, 2.6 - (_caught * 0.12));
            _untilNext = most * (0.45 + (_random.NextDouble() * 0.55));
        }

        foreach (var m in _meteors) m.Age += seconds;
        _meteors.RemoveAll(m => m.Age > m.Life);
        for (int i = _sparks.Count - 1; i >= 0; i--)
        {
            _sparks[i] = (_sparks[i].At, _sparks[i].Age + seconds);
            if (_sparks[i].Age > 0.55) _sparks.RemoveAt(i);
        }

        Draw();
    }

    private void Launch()
    {
        double w = ActualWidth, h = ActualHeight, angle = (18 + (_random.NextDouble() * 30)) * (Math.PI / 180);
        int side = _random.Next(2) == 0 ? 1 : -1;
        double speed = Math.Max(w, 700) * (0.30 + (_random.NextDouble() * 0.22));
        var start = new Point(side > 0 ? _random.NextDouble() * w * 0.6 : w - (_random.NextDouble() * w * 0.6), _random.NextDouble() * h * 0.45);
        _meteors.Add(new Meteor { Start = start, Speed = new Vector(Math.Cos(angle) * side, Math.Sin(angle)) * speed, Life = 1.1 + (_random.NextDouble() * 0.6), Length = 90 + (_random.NextDouble() * 90) });
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var at = e.GetPosition(this);
        if (Catch(at)) e.Handled = true;
    }

    internal bool Catch(Point at)
    {
        int found = _meteors.FindIndex(m => (m.Head - at).Length < Reach || (m.Head - (m.Speed / m.Speed.Length * 40) - at).Length < Reach);
        if (found < 0) return false;
        _sparks.Add((_meteors[found].Head, 0));
        _meteors.RemoveAt(found);
        CaughtCommand?.Execute(++_caught);
        return true;
    }

    private void Draw()
    {
        using var to = _moving.RenderOpen();
        foreach (var m in _meteors)
        {
            // It flares up and dies away.
            double strength = Math.Min(1, Math.Min(m.Age / 0.15, (m.Life - m.Age) / 0.4)), length = Math.Min(m.Length, m.Age * m.Speed.Length);
            var back = m.Speed / m.Speed.Length * -length;
            to.PushOpacity(strength);
            for (int i = 0; i < Tail.Length; i++) to.DrawLine(Tail[i], m.Head + (back * i / Tail.Length), m.Head + (back * (i + 1) / Tail.Length));
            to.DrawEllipse(StarBrushes[^1], null, m.Head, 1.9, 1.9);
            to.Pop();
        }

        foreach (var (at, age) in _sparks)
        {
            double t = age / 0.55;
            to.PushOpacity(1 - t);
            for (int i = 0; i < 8; i++)
            {
                var ray = new Vector(Math.Cos(i * Math.PI / 4), Math.Sin(i * Math.PI / 4));
                to.DrawLine(Tail[0], at + (ray * (6 + (t * 20))), at + (ray * (10 + (t * 28))));
            }

            to.Pop();
        }
    }

    private void DrawStars()
    {
        // The same sky each time.
        var random = new Random(88);
        using var to = _stars.RenderOpen();
        int count = (int)Math.Min(260, ActualWidth * ActualHeight / 5200);
        for (int i = 0; i < count; i++)
        {
            double size = 0.5 + (Math.Pow(random.NextDouble(), 4) * 1.1);
            to.DrawEllipse(StarBrushes[random.Next(StarBrushes.Length - 1)], null, new Point(random.NextDouble() * ActualWidth, random.NextDouble() * ActualHeight), size, size);
        }
    }

    private static Pen[] MakeTail()
    {
        var pens = new Pen[14];
        for (int i = 0; i < pens.Length; i++)
        {
            double left = 1 - ((double)i / pens.Length);
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(235 * left * left), i < 4 ? Light.R : Blue.R, i < 4 ? Light.G : Blue.G, i < 4 ? Light.B : Blue.B)), 0.7 + (1.5 * left));
            pen.Freeze();
            pens[i] = pen;
        }

        return pens;
    }

    private static Brush[] MakeStars()
    {
        var brushes = new Brush[5];
        for (int i = 0; i < brushes.Length; i++)
        {
            var c = i % 2 == 0 ? Light : Blue;
            brushes[i] = new SolidColorBrush(Color.FromArgb(i == brushes.Length - 1 ? (byte)255 : (byte)(48 + (i * 32)), c.R, c.G, c.B));
            brushes[i].Freeze();
        }

        return brushes;
    }
}
