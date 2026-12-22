namespace AstroCounter.Tests;

using System.Linq;
using AstroCounter.Core.Astrometry;
using Xunit;

public class SkyNameTests
{
    [Theory]
    [InlineData(305.55, 40.25, "Swan")]
    [InlineData(83.8, -1.0, "Orion")]
    [InlineData(12.0, 59.0, "Cassiopeia")]
    [InlineData(165.0, 56.0, "Great Bear")]
    public void Nearest_NamesTheConstellationAPhotoPointsAt(double ra, double dec, string name) =>
        Assert.Equal(name, ConstellationCatalog.Nearest(new CelestialCoordinates(ra, dec)).ConstellationName);

    [Fact]
    public void Capitals_NeverLeaveASmallLetter() =>
        Assert.DoesNotContain(ConstellationCatalog.Lines, l => l.DisplayNameInCapitals.Any(char.IsLower));
}
