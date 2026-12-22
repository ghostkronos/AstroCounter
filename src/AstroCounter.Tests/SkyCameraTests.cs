namespace AstroCounter.Tests;

using System;
using System.Linq;
using System.Numerics;
using AstroCounter.Core.Astrometry;
using Xunit;

public class SkyCameraTests
{
    private static (double X, double Y) See(SkyCamera camera, double ra, double dec)
    {
        Assert.True(new SkyProjector(camera, 1000, 800).Place(SkyPoint.DirectionOf(ra, dec), out float x, out float y));
        return (x, y);
    }

    [Theory]
    [InlineData(10, 20)]
    [InlineData(200, -50)]
    [InlineData(359, 70)]
    public void EastIsLeftAndNorthIsUp_AsInTheRealSky(double ra, double dec)
    {
        var camera = new SkyCamera(ra, dec, 40);
        var (x, y) = See(camera, ra, dec);
        Assert.Equal(500, x, 2);
        Assert.Equal(400, y, 2);
        Assert.True(See(camera, ra + 3, dec).X < 490);
        Assert.True(See(camera, ra, dec + 3).Y < 390);
    }

    [Fact]
    public void Roll_TurnsTheSkyClockwise()
    {
        var (x, y) = See(new SkyCamera(50, 10, 40, Roll: 90), 50, 14);
        Assert.True(x > 550, "north points to the right");
        Assert.Equal(400, y, 1);
        Assert.True(See(new SkyCamera(50, 10, 40, Roll: 180), 50, 14).Y > 450);
    }

    [Fact]
    public void At_IsTheReverseOfPlace()
    {
        var camera = new SkyCamera(120, 65, 60, Roll: 33);
        foreach (var (px, py) in new[] { (30.0, 40.0), (900.0, 700.0), (500.0, 100.0) })
        {
            var sky = camera.At(px, py, 1000, 800);
            var (x, y) = See(camera, sky.Ra, sky.Dec);
            Assert.Equal(px, x, 1);
            Assert.Equal(py, y, 1);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(140)]
    public void Dragging_KeepsTheSkyUnderTheMouse(double roll)
    {
        var camera = new SkyCamera(300, 40, 20, roll);
        var held = camera.At(500, 400, 1000, 800);
        var after = camera.Dragged(60, -45, 1000);
        var (x, y) = See(after, held.Ra, held.Dec);
        Assert.InRange(x, 550, 570);
        Assert.InRange(y, 345, 365);
    }

    [Fact]
    public void Catalogue_KnowsTheFamousOnesOnce()
    {
        var andromeda = Assert.Single(SkyCatalogue.DeepSky, d => d.Id == "M 31");
        Assert.Equal(DeepSkyKind.Galaxy, andromeda.Kind);
        Assert.Equal("Andromeda Gökadası", andromeda.NameTr);
        Assert.InRange(andromeda.Size, 1.5, 4);
        Assert.Equal(DeepSkyKind.Nebula, SkyCatalogue.DeepSky.Single(d => d.Id == "NGC 7000").Kind);
        Assert.Equal("Vega", SkyCatalogue.NamedStars.Single(s => s.Designation == "Alpha Lyrae").NameTr);
        Assert.Equal(88, SkyCatalogue.Figures.Count);
        Assert.InRange(SkyCatalogue.TemperatureOf(0.0), 9000, 11000);
        Assert.True(SkyCatalogue.StarAt(new SkyPoint(279.2347, 38.7837), 0.05) is { Mag: < 0.2f });
        Assert.All(SkyCatalogue.DeepSky, d => Assert.True(Math.Abs(d.At.Direction.Length() - 1) < 1e-4f && d.Name.Length > 0));
        Assert.True(Vector3.Dot(SkyCatalogue.NamedStars[0].At.Direction, SkyPoint.Of(SkyCatalogue.NamedStars[0].At.Direction).Direction) > 0.99999f);
    }
}
