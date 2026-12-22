namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Generic;

/// <summary>
/// Where the points of one photo fall on a flat map of several photos, such as an exported picture.
/// A photo whose place is known follows the sky point by point, lens correction included, so that a star two photos
/// share is drawn once. Any other photo is a flat card (<see cref="MosaicProject.GetPanelCanvasTransform"/>).
/// </summary>
public sealed class PanelPlacement
{
    private readonly WcsMatrix? _photo;
    private readonly WcsMatrix? _canvas;
    private readonly int _width;
    private readonly int _height;
    private readonly (double M11, double M12, double M21, double M22, double OffsetX, double OffsetY) _card;
    private readonly double _cardArea;
    private readonly double _sameSkyCos;

    public PanelPlacement(MosaicPanel panel, WcsMatrix? canvas, int panelIndex)
    {
        _width = panel.Width;
        _height = panel.Height;
        if (canvas != null && panel.Wcs != null && panel.IsSolved && _width > 0 && _height > 0 &&
            canvas.EquatorialToPixel(panel.Wcs.PixelToEquatorial(_width / 2.0, _height / 2.0), out _, out _))
        {
            _photo = panel.Wcs;
            _canvas = canvas;
            // A strong lens correction can fold a far part of the sky back into the photo; such a point does not return to itself.
            _sameSkyCos = Math.Cos(Math.Max(5.0, 40.0 * panel.Wcs.PixelScaleArcsec) / 3600.0 * Math.PI / 180.0);
        }
        else
        {
            _card = MosaicProject.GetPanelCanvasTransform(panel, canvas, panelIndex);
            _cardArea = (_card.M11 * _card.M22) - (_card.M12 * _card.M21);
        }

        Scale = MeasureScale();
        MinX = MinY = double.PositiveInfinity;
        MaxX = MaxY = double.NegativeInfinity;
        foreach (var (x, y) in Outline(16))
        {
            MinX = Math.Min(MinX, x);
            MaxX = Math.Max(MaxX, x);
            MinY = Math.Min(MinY, y);
            MaxY = Math.Max(MaxY, y);
        }
    }

    public bool FollowsSky => _photo != null;

    /// <summary>Canvas pixels per photo pixel in the middle of the photo.</summary>
    public double Scale { get; }

    /// <summary>The box around the photo on the canvas. Empty (Min above Max) when no edge of the photo is on it.</summary>
    public double MinX { get; }
    public double MinY { get; }
    public double MaxX { get; }
    public double MaxY { get; }

    /// <summary>False when that part of the sky cannot be shown on the canvas.</summary>
    public bool ToCanvas(double photoX, double photoY, out double x, out double y)
    {
        if (_photo != null) return _canvas!.EquatorialToPixel(_photo.PixelToEquatorial(photoX, photoY), out x, out y);

        x = (photoX * _card.M11) + (photoY * _card.M21) + _card.OffsetX;
        y = (photoX * _card.M12) + (photoY * _card.M22) + _card.OffsetY;
        return true;
    }

    /// <summary>The photo pixel at a canvas point; it may lie outside the photo. False when the photo does not reach there.</summary>
    public bool ToPhoto(double x, double y, out double photoX, out double photoY)
    {
        if (_photo != null)
        {
            var sky = _canvas!.PixelToEquatorial(x, y);
            return _photo.EquatorialToPixel(sky, out photoX, out photoY) && SamePlace(sky, _photo.PixelToEquatorial(photoX, photoY));
        }

        photoX = photoY = 0;
        if (Math.Abs(_cardArea) < 1e-12) return false;
        double dx = x - _card.OffsetX, dy = y - _card.OffsetY;
        photoX = ((dx * _card.M22) - (dy * _card.M21)) / _cardArea;
        photoY = ((dy * _card.M11) - (dx * _card.M12)) / _cardArea;
        return true;
    }

    /// <summary>Whether a canvas point is on the photo, at least <paramref name="inset"/> (a share of its size) from its edge.</summary>
    public bool Covers(double x, double y, double inset) =>
        x >= MinX && x <= MaxX && y >= MinY && y <= MaxY && ToPhoto(x, y, out double px, out double py) &&
        px >= _width * inset && px <= _width * (1 - inset) && py >= _height * inset && py <= _height * (1 - inset);

    /// <summary>The edge of the photo on the canvas, which is curved for a wide photo.</summary>
    public IEnumerable<(double X, double Y)> Outline(int pointsPerSide)
    {
        for (int side = 0; side < 4; side++)
        {
            for (int i = 0; i < pointsPerSide; i++)
            {
                double t = i / (double)pointsPerSide;
                var (px, py) = side switch
                {
                    0 => (t * _width, 0.0),
                    1 => (_width, t * _height),
                    2 => ((1 - t) * _width, _height),
                    _ => (0.0, (1 - t) * _height),
                };
                if (ToCanvas(px, py, out double x, out double y) && double.IsFinite(x) && double.IsFinite(y)) yield return (x, y);
            }
        }
    }

    private double MeasureScale()
    {
        double cx = _width / 2.0, cy = _height / 2.0, step = Math.Max(1.0, Math.Min(_width, _height) * 0.05);
        if (!ToCanvas(cx - step, cy, out double x1, out double y1) || !ToCanvas(cx + step, cy, out double x2, out double y2) ||
            !ToCanvas(cx, cy - step, out double x3, out double y3) || !ToCanvas(cx, cy + step, out double x4, out double y4))
        {
            return 1.0;
        }

        return Math.Sqrt(Math.Abs(((x2 - x1) * (y4 - y3)) - ((x4 - x3) * (y2 - y1)))) / (2 * step);
    }

    private bool SamePlace(CelestialCoordinates a, CelestialCoordinates b) =>
        (Math.Sin(a.DecRadians) * Math.Sin(b.DecRadians)) +
        (Math.Cos(a.DecRadians) * Math.Cos(b.DecRadians) * Math.Cos(a.RaRadians - b.RaRadians)) >= _sameSkyCos;
}
