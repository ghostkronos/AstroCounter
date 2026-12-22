namespace AstroCounter.UI.Sky;

using System;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using AstroCounter.Core.Astrometry;

/// <summary>A counted star, ready to be drawn in any view.</summary>
/// <param name="Direction">Where it is in the sky; zero when the place of its photo is unknown.</param>
/// <param name="X">Where it is on the flat map or in the photo, in their pixels.</param>
/// <param name="Y">Where it is on the flat map or in the photo, in their pixels.</param>
/// <param name="Pixels">Its size in those pixels.</param>
/// <param name="Degrees">Its size in the sky, or 0.</param>
/// <param name="Tier">0 is clear, 1 medium, everything above faint.</param>
/// <param name="Index">Its number in the list it comes from.</param>
public readonly record struct CountedMark(Vector3 Direction, float X, float Y, float Pixels, float Degrees, byte Tier, int Index);

/// <summary>Where the places of the sky stand on the screen at one moment. The same marks are drawn through each kind of it.</summary>
public abstract class SkyView
{
    protected SkyView(double width, double height) => (Width, Height) = (width, height);

    public double Width { get; }
    public double Height { get; }

    /// <summary>False when it is not known which part of the sky this is.</summary>
    public virtual bool HasSky => true;

    /// <summary>The middle, and the cosine of the angle to what is farthest from it and still in view.</summary>
    public SkyPoint Middle { get; protected init; }
    public float Reach { get; protected init; } = -1;
    public double PixelsPerDegree { get; protected init; } = 1;

    /// <summary>In how many pieces a line between two stars is drawn.</summary>
    public virtual int Pieces => 1;

    /// <summary>The part of the screen where the marks belong.</summary>
    public virtual Rect Area => new(0, 0, Width, Height);

    /// <summary>A photo fills the whole view.</summary>
    public virtual bool IsPhoto => false;

    public abstract bool Place(in SkyPoint at, out float x, out float y);
    public abstract bool Place(in CountedMark mark, out float x, out float y);
    public abstract float SizeOf(in CountedMark mark);

    public bool Sees(Vector3 direction, float margin = 0) => Vector3.Dot(direction, Middle.Direction) >= Reach - margin;

    /// <summary>How the pixels of a picture lie on the screen, taken from any transformation without perspective.</summary>
    public static Matrix MatrixOf(Func<Point, Point> transform)
    {
        Point o = transform(new Point(0, 0)), x = transform(new Point(1000, 0)), y = transform(new Point(0, 1000));
        return new Matrix((x.X - o.X) / 1000, (x.Y - o.Y) / 1000, (y.X - o.X) / 1000, (y.Y - o.Y) / 1000, o.X, o.Y);
    }

    protected static float CosineTo(SkyPoint middle, ReadOnlySpan<SkyPoint> edge)
    {
        float reach = 1;
        foreach (var p in edge) reach = Math.Min(reach, Vector3.Dot(middle.Direction, p.Direction));
        return reach;
    }
}

/// <summary>The sky seen from inside.</summary>
public sealed class DomeView : SkyView
{
    private readonly SkyProjector _projector;

    public DomeView(SkyCamera camera, double width, double height) : base(width, height)
    {
        _projector = new SkyProjector(camera, width, height);
        Middle = new SkyPoint(camera.Ra, camera.Dec);
        Reach = Vector3.Dot(Middle.Direction, camera.At(0, 0, width, height).Direction);
        PixelsPerDegree = camera.Focal(width) * (Math.PI / 180);
    }

    public override bool Place(in SkyPoint at, out float x, out float y) => _projector.Place(at.Direction, out x, out y);

    public override bool Place(in CountedMark mark, out float x, out float y)
    {
        if (mark.Degrees > 0) return _projector.Place(mark.Direction, out x, out y);
        x = y = 0;
        return false;
    }

    public override float SizeOf(in CountedMark mark) => (float)(mark.Degrees * PixelsPerDegree);
}

/// <summary>The flat map.</summary>
public sealed class FlatView : SkyView
{
    private readonly EquirectangularProjection _map;
    private readonly float _m11, _m12, _m21, _m22, _dx, _dy;

    public FlatView(EquirectangularProjection map, Matrix toScreen, double width, double height) : base(width, height)
    {
        _map = map;
        (_m11, _m12, _m21, _m22, _dx, _dy) = ((float)toScreen.M11, (float)toScreen.M12, (float)toScreen.M21, (float)toScreen.M22, (float)toScreen.OffsetX, (float)toScreen.OffsetY);
        double zoom = Math.Sqrt(Math.Abs(toScreen.Determinant));
        PixelsPerDegree = map.PixelsPerDegreeY * zoom;
        toScreen.Invert();
        SkyPoint At(double x, double y)
        {
            var p = toScreen.Transform(new Point(x, y));
            map.CanvasToEquatorial(p.X, p.Y, out double ra, out double dec);
            return new SkyPoint(ra, dec);
        }

        Middle = At(width / 2, height / 2);
        // Seen from far away the map goes once around the sky, and the edges say nothing any more.
        if (Math.Max(width, height) / PixelsPerDegree < 120)
        {
            Reach = CosineTo(Middle, [At(0, 0), At(width, 0), At(width, height), At(0, height), At(width / 2, 0), At(width / 2, height), At(0, height / 2), At(width, height / 2)]) - 0.01f;
        }
    }

    public override int Pieces => 5;

    public override bool Place(in SkyPoint at, out float x, out float y)
    {
        _map.EquatorialToCanvas(at.Ra, at.Dec, out double cx, out double cy);
        ToScreen((float)cx, (float)cy, out x, out y);
        return true;
    }

    public override bool Place(in CountedMark mark, out float x, out float y)
    {
        ToScreen(mark.X, mark.Y, out x, out y);
        return true;
    }

    private void ToScreen(float cx, float cy, out float x, out float y)
    {
        x = (cx * _m11) + (cy * _m21) + _dx;
        y = (cx * _m12) + (cy * _m22) + _dy;
    }

    public override float SizeOf(in CountedMark mark) => (float)(mark.Degrees * PixelsPerDegree);
}

/// <summary>One photo as it was taken, or a map without a known place.</summary>
public sealed class PhotoView : SkyView
{
    private readonly WcsMatrix? _place;
    private readonly Matrix _toScreen;
    private readonly double _zoom, _photoWidth, _photoHeight;

    public PhotoView(WcsMatrix? place, double photoWidth, double photoHeight, Matrix toScreen, double width, double height) : base(width, height)
    {
        (_place, _toScreen, _photoWidth, _photoHeight) = (place, toScreen, photoWidth, photoHeight);
        _zoom = Math.Sqrt(Math.Abs(toScreen.Determinant));
        var corners = new Rect(0, 0, photoWidth, photoHeight);
        corners.Transform(toScreen);
        corners.Intersect(new Rect(0, 0, width, height));
        Area = corners;
        if (place == null) return;
        PixelsPerDegree = 3600 / place.PixelScaleArcsec * _zoom;
        SkyPoint At(double x, double y) => new(place.PixelToEquatorial(x * photoWidth, y * photoHeight));
        Middle = At(0.5, 0.5);
        Reach = CosineTo(Middle, [At(0, 0), At(1, 0), At(1, 1), At(0, 1)]) - 0.002f;
    }

    public override bool HasSky => _place != null;
    public override bool IsPhoto => true;
    public override Rect Area { get; }

    /// <summary>The lens bends the lines, and beyond the edges nothing is known about it.</summary>
    public override int Pieces => 12;

    public override bool Place(in SkyPoint at, out float x, out float y)
    {
        x = y = 0;
        if (_place == null || !Sees(at.Direction, 0.02f) || !_place.EquatorialToPixel(at.Ra, at.Dec, out double px, out double py)) return false;
        if (px < -0.05 * _photoWidth || py < -0.05 * _photoHeight || px > 1.05 * _photoWidth || py > 1.05 * _photoHeight) return false;
        var p = _toScreen.Transform(new Point(px, py));
        (x, y) = ((float)p.X, (float)p.Y);
        return true;
    }

    public override bool Place(in CountedMark mark, out float x, out float y)
    {
        var p = _toScreen.Transform(new Point(mark.X, mark.Y));
        (x, y) = ((float)p.X, (float)p.Y);
        return true;
    }

    public override float SizeOf(in CountedMark mark) => (float)(mark.Pixels * _zoom);
}
