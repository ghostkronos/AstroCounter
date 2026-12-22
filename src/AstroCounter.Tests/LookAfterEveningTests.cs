namespace AstroCounter.Tests;

using AstroCounter.Core.Processing;
using Xunit;

public class LookAfterEveningTests
{
    private static double Shown(PhotoLook look, double sky) => ImagePreprocessor.DisplayTone(sky, look.Brightness, look.Exposure, look.Contrast);

    [Fact]
    public void BrightSkyDarkenedByHand_IsNotDarkenedTwice()
    {
        // The settings of a real photo that was black on the map.
        var look = MosaicSkyHarmonizer.LookAfterEvening(new PhotoLook(-90, 0.956, 0.881, Vignette: 30), 195, 14);
        Assert.InRange(Shown(look, 14), 13, 15);
        Assert.Equal(30, look.Vignette);
    }

    [Fact]
    public void DarkeningBeyondTheEvenedSky_StillWorks()
    {
        var look = MosaicSkyHarmonizer.LookAfterEvening(new PhotoLook(-55), 60, 14);
        Assert.InRange(Shown(look, 14), 4.5, 6);
    }

    [Fact]
    public void Brightening_AndPhotosThatWereNotEvened_StayAsSet()
    {
        var brighter = new PhotoLook(20, 1.5, 1.0);
        Assert.Equal(brighter, MosaicSkyHarmonizer.LookAfterEvening(brighter, 195, 14));
        var darker = new PhotoLook(-90);
        Assert.Equal(darker, MosaicSkyHarmonizer.LookAfterEvening(darker, 14, 14));
    }
}
