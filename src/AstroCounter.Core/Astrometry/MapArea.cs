namespace AstroCounter.Core.Astrometry;

/// <summary>A part of the flat map, in canvas pixels.</summary>
public readonly record struct MapArea(double X, double Y, double Width, double Height)
{
    public double CenterX => X + (Width / 2.0);
    public double CenterY => Y + (Height / 2.0);

    /// <summary>The part of the map that the photos cover; null when none of them has a known place.</summary>
    /// <param name="panels">The photos.</param>
    /// <param name="sky">The projection of the map, if it has one.</param>
    /// <param name="canvas">Otherwise the photo whose plane the map is drawn on.</param>
    public static MapArea? Of(IEnumerable<MosaicPanel> panels, EquirectangularProjection? sky, WcsMatrix? canvas)
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (var panel in panels)
        {
            if (!panel.IsSolved || panel.Wcs is not { } wcs) continue;
            var middle = wcs.CenterCoordinates;
            if (!Project(middle, sky, canvas, out double cx, out double cy)) continue;
            Include(cx, cy);

            // On a curved map the edges reach further than the corners.
            for (int i = 0; i <= 4; i++)
            {
                double x = panel.Width * i / 4.0, y = panel.Height * i / 4.0;
                foreach (var (px, py) in new[] { (x, 0.0), (x, (double)panel.Height), (0.0, y), ((double)panel.Width, y) })
                {
                    if (!Project(wcs.PixelToEquatorial(px, py), sky, canvas, out double mx, out double my)) continue;
                    // A photo across the seam of the map continues at the other side; that part does not count.
                    if (sky != null && Math.Abs(mx - cx) > sky.CanvasWidth / 2.0) continue;
                    Include(mx, my);
                }
            }
        }

        return left > right ? null : new MapArea(left, top, right - left, bottom - top);

        void Include(double x, double y)
        {
            left = Math.Min(left, x);
            right = Math.Max(right, x);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
        }
    }

    private static bool Project(CelestialCoordinates place, EquirectangularProjection? sky, WcsMatrix? canvas, out double x, out double y)
    {
        if (sky != null)
        {
            sky.EquatorialToCanvas(place.RaDegrees, place.DecDegrees, out x, out y);
            return true;
        }

        x = y = 0;
        return canvas != null && canvas.EquatorialToPixel(place, out x, out y);
    }
}
