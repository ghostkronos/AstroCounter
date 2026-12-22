namespace AstroCounter.Tests;

using AstroCounter.Core.Processing;
using SkiaSharp;
using Xunit;

public class DarkPhotoTests
{
    private static SKBitmap Sky(byte level, bool blackBorder = false)
    {
        var picture = new SKBitmap(200, 200, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(picture);
        canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { Color = new SKColor(level, level, level) };
        canvas.DrawRect(blackBorder ? new SKRect(60, 60, 140, 140) : new SKRect(0, 0, 200, 200), paint);
        return picture;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void VeryDarkPhoto_IsBrightened(byte level)
    {
        using var sky = Sky(level);
        Assert.InRange(DarkPhoto.SuggestExposure(sky), 1.2, 3.0);
    }

    [Theory]
    [InlineData(12, false)]
    [InlineData(60, false)]
    [InlineData(30, true)]
    public void OrdinaryPhoto_IsLeftAlone(byte level, bool blackBorder)
    {
        using var sky = Sky(level, blackBorder);
        Assert.Equal(1.0, DarkPhoto.SuggestExposure(sky));
    }
}
