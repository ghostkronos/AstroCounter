namespace AstroCounter.Tests;

using AstroCounter.Core.Library;
using SkiaSharp;

public sealed class FrameSeriesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("frames").FullName;
    private static readonly DateTime Start = new(2026, 8, 12, 22, 0, 0, DateTimeKind.Utc);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Picture(string name, double minute, int width = 60)
    {
        string path = Path.Combine(_folder, name);
        using (var bitmap = new SKBitmap(width, 40))
        using (var stream = File.Create(path))
        {
            bitmap.Encode(stream, SKEncodedImageFormat.Png, 100);
        }

        File.SetLastWriteTimeUtc(path, Start.AddMinutes(minute));
        return path;
    }

    private List<string> Series(int count) => Enumerable.Range(0, count).Select(i => Picture($"{i}.png", i)).ToList();

    [Fact]
    public void EquallyLargePicturesTakenInARow_LookLikeOneSeries() => Assert.True(FrameSeries.LooksLikeOne(Series(6)));

    [Fact]
    public void FewFiles_AreNot() => Assert.False(FrameSeries.LooksLikeOne(Series(FrameSeries.MinFrames - 1)));

    [Fact]
    public void ALongPause_AnotherSize_AnotherType_OrAMissingFile_IsNot()
    {
        var series = Series(6);
        Assert.False(FrameSeries.LooksLikeOne([.. series, Picture("later.png", 60)]));
        Assert.False(FrameSeries.LooksLikeOne([.. series, Picture("wide.png", 6, width: 80)]));
        Assert.False(FrameSeries.LooksLikeOne([.. series, Picture("other.jpg", 6)]));
        Assert.False(FrameSeries.LooksLikeOne([.. series, Path.Combine(_folder, "gone.png")]));
    }

    [Fact]
    public void FilesWithoutAReadableHeader_GoByTypeAndTime()
    {
        var raw = Enumerable.Range(0, 5).Select(i =>
        {
            string path = Path.Combine(_folder, $"{i}.fits");
            File.WriteAllText(path, "SIMPLE");
            File.SetLastWriteTimeUtc(path, Start.AddMinutes(i));
            return path;
        }).ToList();
        Assert.True(FrameSeries.LooksLikeOne(raw));
    }

    [Fact]
    public void Thumbnail_IsSmall_KeepsTheShape_AndDoesNotLoseStars()
    {
        using var sky = new SKBitmap(2400, 1200);
        sky.Erase(SKColors.Black);
        // Between the pixels that plain skipping would pick.
        for (int y = 601; y < 604; y++)
        for (int x = 1201; x < 1204; x++) sky.SetPixel(x, y, SKColors.White);

        using var small = SKBitmap.Decode(Thumbnail.Make(sky));
        Assert.Equal((480, 240), (small.Width, small.Height));
        Assert.Contains(small.Pixels, p => p.Red > 40);
    }

    [Fact]
    public void Thumbnail_DoesNotEnlargeSmallPictures()
    {
        using var picture = new SKBitmap(100, 50);
        using var small = SKBitmap.Decode(Thumbnail.Make(picture));
        Assert.Equal(100, small.Width);
    }
}
