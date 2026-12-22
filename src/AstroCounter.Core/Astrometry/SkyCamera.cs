namespace AstroCounter.Core.Astrometry;

using System;
using System.Numerics;

/// <summary>A place on the sky, as angles in degrees and as the direction it lies in.</summary>
public readonly record struct SkyPoint(double Ra, double Dec, Vector3 Direction)
{
    public SkyPoint(double ra, double dec) : this(ra, dec, DirectionOf(ra, dec)) { }
    public SkyPoint(CelestialCoordinates at) : this(at.RaDegrees, at.DecDegrees) { }

    public static Vector3 DirectionOf(double ra, double dec)
    {
        double r = ra * (Math.PI / 180), d = dec * (Math.PI / 180), cos = Math.Cos(d);
        return new((float)(cos * Math.Cos(r)), (float)(cos * Math.Sin(r)), (float)Math.Sin(d));
    }

    public static SkyPoint Of(Vector3 direction)
    {
        var v = Vector3.Normalize(direction);
        double ra = Math.Atan2(v.Y, v.X) * (180 / Math.PI);
        return new(ra < 0 ? ra + 360 : ra, Math.Asin(Math.Clamp(v.Z, -1f, 1f)) * (180 / Math.PI), v);
    }
}

/// <summary>
/// Looks at the sky from inside, as one does outdoors: with north up, east is on the left. The axes are those of the
/// equatorial system, so nothing has to be turned around for the 3D view.
/// </summary>
/// <param name="Ra">Where the middle of the view is, in degrees.</param>
/// <param name="Dec">Where the middle of the view is, in degrees.</param>
/// <param name="Fov">How wide the view is, in degrees.</param>
/// <param name="Roll">How far the sky is turned clockwise on the screen, in degrees. 0 has north up.</param>
public readonly record struct SkyCamera(double Ra, double Dec, double Fov, double Roll = 0)
{
    public const double MinFov = 0.5, MaxFov = 110;

    /// <summary>The angle along another side of a view: how high a view is that is this wide, or the other way round.</summary>
    public static double Across(double angle, double side, double other) => Math.Atan(Math.Tan(angle * (Math.PI / 360)) * other / side) * (360 / Math.PI);

    /// <summary>The directions ahead, to the right and up on the screen.</summary>
    public (Vector3 Look, Vector3 Right, Vector3 Up) Axes
    {
        get
        {
            double r = Ra * (Math.PI / 180), d = Dec * (Math.PI / 180), a = Roll * (Math.PI / 180);
            var look = SkyPoint.DirectionOf(Ra, Dec);
            var north = new Vector3((float)(-Math.Sin(d) * Math.Cos(r)), (float)(-Math.Sin(d) * Math.Sin(r)), (float)Math.Cos(d));
            var west = new Vector3((float)Math.Sin(r), (float)-Math.Cos(r), 0);
            var (cos, sin) = ((float)Math.Cos(a), (float)Math.Sin(a));
            return (look, (west * cos) + (north * sin), (north * cos) - (west * sin));
        }
    }

    /// <summary>Pixels per unit of tangent for a view this wide.</summary>
    public double Focal(double width) => width / 2 / Math.Tan(Fov * (Math.PI / 360));

    /// <summary>The direction seen at a point of a view of this size.</summary>
    public SkyPoint At(double x, double y, double width, double height)
    {
        var (look, right, up) = Axes;
        double focal = Focal(width);
        return SkyPoint.Of(look + (right * (float)((x - (width / 2)) / focal)) + (up * (float)(((height / 2) - y) / focal)));
    }

    /// <summary>The camera after the sky was dragged by some pixels: what was under the mouse stays under it.</summary>
    public SkyCamera Dragged(double dx, double dy, double width)
    {
        var (look, right, up) = Axes;
        double focal = Focal(width);
        var middle = SkyPoint.Of(look - (right * (float)(dx / focal)) + (up * (float)(dy / focal)));
        return this with { Ra = middle.Ra, Dec = Math.Clamp(middle.Dec, -89, 89) };
    }
}

/// <summary>Quick conversion of many places to the points of one view.</summary>
public readonly struct SkyProjector
{
    private readonly Vector3 _look, _right, _up;
    private readonly float _focal, _halfWidth, _halfHeight;

    public SkyProjector(SkyCamera camera, double width, double height)
    {
        (_look, _right, _up) = camera.Axes;
        (_focal, _halfWidth, _halfHeight) = ((float)camera.Focal(width), (float)(width / 2), (float)(height / 2));
    }

    /// <summary>False behind the viewer and far beside the view, where the picture of the sky runs away.</summary>
    public bool Place(Vector3 direction, out float x, out float y)
    {
        float ahead = Vector3.Dot(direction, _look);
        if (ahead < 0.08f)
        {
            x = y = 0;
            return false;
        }

        float scale = _focal / ahead;
        x = _halfWidth + (Vector3.Dot(direction, _right) * scale);
        y = _halfHeight - (Vector3.Dot(direction, _up) * scale);
        return true;
    }
}
