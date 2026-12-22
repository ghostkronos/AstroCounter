namespace AstroCounter.UI;

using System;
using System.Diagnostics;
using System.Windows.Media;

/// <summary>Moves the view of a photo or of the sky step by step to where it should be.</summary>
public sealed class Glide
{
    private readonly Stopwatch _time = new();
    private Action<double>? _step;
    private double _duration;

    public bool IsRunning => _step != null;

    /// <summary>Calls the step for every picture with how far it is, from just above 0 to exactly 1.</summary>
    public void Start(Action<double> step, int ms = 220)
    {
        Stop();
        if (!Motion.IsOn || ms <= 0)
        {
            step(1);
            return;
        }

        (_step, _duration) = (step, ms);
        _time.Restart();
        CompositionTarget.Rendering += OnRendering;
    }

    /// <summary>Stays where it is now, for example because the user takes hold of the picture.</summary>
    public void Stop()
    {
        if (_step == null) return;
        CompositionTarget.Rendering -= OnRendering;
        _step = null;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        double t = Math.Min(1, _time.Elapsed.TotalMilliseconds / _duration);
        var step = _step!;
        if (t >= 1) Stop();
        step(Motion.Ease.Ease(t));
    }
}
