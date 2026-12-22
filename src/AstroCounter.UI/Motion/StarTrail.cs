namespace AstroCounter.UI;

using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

/// <summary>
/// Stars that turn around the pole and draw longer trails the further the work is, like a long exposure. It is drawn
/// by a thread of its own, so it keeps turning while the rest of the window is too busy to be drawn.
/// </summary>
public sealed class StarTrail : FrameworkElement
{
    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(
        nameof(Percent), typeof(double), typeof(StarTrail), new PropertyMetadata(-1.0, (d, _) => ((StarTrail)d).Tell()));

    private readonly HostVisual _host = new();
    private Drawing? _drawing;

    public StarTrail()
    {
        IsHitTestVisible = false;
        AddVisualChild(_host);
        IsVisibleChanged += (_, _) => Switch();
        Loaded += (_, _) => Switch();
        Unloaded += (_, _) => Stop();
        SizeChanged += (_, _) => Tell();
    }

    /// <summary>How much is done; below zero when that is not known.</summary>
    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _host;

    private void Switch()
    {
        if (!IsVisible || !IsLoaded)
        {
            Stop();
            return;
        }

        if (_drawing != null) return;
        _drawing = new Drawing(_host, Motion.IsOn);
        Tell();
    }

    private void Stop()
    {
        _drawing?.Stop();
        _drawing = null;
    }

    private void Tell() => _drawing?.Set(Percent, Math.Min(ActualWidth, ActualHeight));

    private sealed class Drawing
    {
        // Distance from the pole, where the star stands, how fast its trail grows, its colour and its size.
        private static readonly (double Distance, double Angle, double Growth, Color Color, double Width)[] Stars =
        [
            (0.17, 210, 0.90, Color.FromRgb(0xF5, 0xF3, 0xEE), 2.0),
            (0.33, 20, 1.00, Color.FromRgb(0xA9, 0xC4, 0xFF), 2.4),
            (0.48, 135, 0.82, Color.FromRgb(0xF5, 0xF3, 0xEE), 1.6),
            (0.62, 290, 0.95, Color.FromRgb(0xF3, 0xBC, 0x74), 2.0),
            (0.77, 75, 0.86, Color.FromRgb(0xA9, 0xC4, 0xFF), 1.6),
            (0.92, 185, 1.00, Color.FromRgb(0xF5, 0xF3, 0xEE), 2.4),
        ];

        private static readonly Lazy<Dispatcher> Painter = new(StartThread);
        private readonly DateTime _start = DateTime.UtcNow;
        private readonly bool _turns;
        private DispatcherTimer? _timer;
        private VisualTarget? _target;
        private DrawingVisual? _visual;
        private double _wanted = -1, _shown, _size;
        private volatile bool _stopped;

        public Drawing(HostVisual host, bool turns)
        {
            _turns = turns;
            Painter.Value.BeginInvoke(() =>
            {
                if (_stopped) return;
                _target = new VisualTarget(host) { RootVisual = _visual = new DrawingVisual() };
                _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Draw(), Painter.Value);
            });
        }

        private static Dispatcher StartThread()
        {
            using var ready = new ManualResetEventSlim();
            Dispatcher? dispatcher = null;
            var thread = new Thread(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true, Name = "Star trails", Priority = ThreadPriority.AboveNormal };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            return dispatcher!;
        }

        public void Set(double percent, double size) => Painter.Value.BeginInvoke(() => (_wanted, _size) = (percent, size));

        public void Stop()
        {
            _stopped = true;
            Painter.Value.BeginInvoke(() =>
            {
                _timer?.Stop();
                _target?.Dispose();
            });
        }

        private void Draw()
        {
            if (_size <= 0) return;
            double seconds = (DateTime.UtcNow - _start).TotalSeconds;
            // Without a number the trails slowly breathe.
            double goal = _wanted >= 0 ? Math.Clamp(_wanted / 100.0, 0, 1) : 0.32 + (0.14 * Math.Sin(seconds * 1.6));
            _shown += (goal - _shown) * 0.06;
            double turn = _turns ? seconds * 46.0 : 0, middle = _size / 2, scale = Math.Max(0.7, _size / 90.0);
            using var dc = _visual!.RenderOpen();
            foreach (var (distance, angle, growth, color, width) in Stars)
            {
                double r = (middle - (2 * scale)) * distance, sweep = 6 + (332 * _shown * growth);
                Trail(dc, middle, r, turn + angle, sweep, color, width * scale);
            }

            dc.DrawEllipse(new SolidColorBrush(Stars[0].Color), null, new Point(middle, middle), 1.4 * scale, 1.4 * scale);
        }

        /// <summary>The bright star with its trail behind it, fading towards the end.</summary>
        private static void Trail(DrawingContext dc, double middle, double r, double head, double sweep, Color color, double width)
        {
            const int parts = 14;
            for (int i = 0; i < parts; i++)
            {
                double from = head - (sweep * i / parts), to = head - (sweep * (i + 1) / parts);
                var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Pow(1.0 - ((i + 0.0) / parts), 1.3)), color.R, color.G, color.B)), width)
                {
                    StartLineCap = i == 0 ? PenLineCap.Round : PenLineCap.Flat,
                    EndLineCap = PenLineCap.Flat,
                };
                var arc = new StreamGeometry();
                using (var g = arc.Open())
                {
                    g.BeginFigure(At(from), false, false);
                    g.ArcTo(At(to), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, false);
                }

                dc.DrawGeometry(null, pen, arc);
            }

            Point At(double degrees)
            {
                double a = degrees * Math.PI / 180.0;
                return new Point(middle + (r * Math.Cos(a)), middle + (r * Math.Sin(a)));
            }
        }
    }
}
