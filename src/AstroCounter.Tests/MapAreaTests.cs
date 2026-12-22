using AstroCounter.Core.Astrometry;
using Xunit;

namespace AstroCounter.Tests;

public class MapAreaTests
{
    private static MosaicPanel Panel(double ra, double dec, bool solved = true, double rotation = 0) => new(
        Guid.NewGuid().ToString("N"), "p", 1000, 600,
        solved ? new WcsMatrix(new CelestialCoordinates(ra, dec), 500, 300, 30, rotation, 1000, 600) : MosaicPanel.PlaceholderWcs(1000, 600));

    [Theory]
    [InlineData(83, -5, 0)]
    [InlineData(0.5, 40, 30)]
    [InlineData(200, 70, 75)]
    public void OnTheCurvedMap_CoversThePhoto_AndNotMuchMore(double ra, double dec, double rotation)
    {
        var photo = Panel(ra, dec, rotation: rotation);
        var sky = EquirectangularProjection.CreateForPanels([photo, Panel(ra + 25, dec - 20)])!;
        var area = MapArea.Of([photo], sky, null)!.Value;

        foreach (var (x, y) in new[] { (0, 0), (1000, 0), (1000, 600), (0, 600), (500, 300) })
        {
            var place = photo.Wcs!.PixelToEquatorial(x, y);
            sky.EquatorialToCanvas(place.RaDegrees, place.DecDegrees, out double mx, out double my);
            Assert.InRange(mx, area.X - 0.01, area.X + area.Width + 0.01);
            Assert.InRange(my, area.Y - 0.01, area.Y + area.Height + 0.01);
        }

        Assert.True(area.Width < sky.CanvasWidth && area.Height < sky.CanvasHeight);
    }

    [Fact]
    public void OnTheFlatMap_OfItsOwnPlane_IsThePhotoItself()
    {
        var photo = Panel(83, -5, rotation: 20);
        var area = MapArea.Of([photo], null, photo.Wcs)!.Value;
        Assert.Equal(0, area.X, 1);
        Assert.Equal(0, area.Y, 1);
        Assert.Equal(1000, area.Width, 1);
        Assert.Equal(600, area.Height, 1);
    }

    [Fact]
    public void SeveralPhotos_AreAllCovered_AndUnknownPlacesDoNotCount()
    {
        var (a, b) = (Panel(80, 0), Panel(95, 10));
        var sky = EquirectangularProjection.CreateForPanels([a, b])!;
        var (one, both) = (MapArea.Of([a], sky, null)!.Value, MapArea.Of([a, b, Panel(0, 0, solved: false)], sky, null)!.Value);
        Assert.True(both.Width > one.Width && both.Height > one.Height);
        Assert.Null(MapArea.Of([Panel(0, 0, solved: false)], sky, null));
        Assert.Null(MapArea.Of([], sky, null));
    }
}
