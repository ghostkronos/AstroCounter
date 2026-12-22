namespace AstroCounter.Tests;

using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Inference;
using AstroCounter.Core.Library;
using AstroCounter.Core.Models;
using AstroCounter.Core.Stacking;
using SkiaSharp;

/// <summary>What was worked out once is there at the next start, exactly, and never passed off as current when it is not.</summary>
public sealed class KeptResultsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "astro-kept-" + Guid.NewGuid().ToString("N"));
    private static readonly FileStamp Stamp = new(123, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));

    public KeptResultsTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string At(params string[] parts) => Path.Combine([_folder, .. parts]);

    private static WcsMatrix Sky(double ra = 10) => new(new CelestialCoordinates(ra, 20), 500, 400, 5, 0, 1000, 800);

    private static MosaicPanel Panel(string id, string? file = null, WcsMatrix? wcs = null) =>
        new(id, id, 1000, 800, wcs ?? Sky(), file ?? Path.Combine(Path.GetTempPath(), id + ".png"), "Ülker");

    private static List<AstrophotographyObject> Stars(int count = 3, float shift = 0) => Enumerable.Range(1, count)
        .Select(i => new AstrophotographyObject(i, new BoundingBox((i * 1.1f) + shift, i * 2.3f, 3.3f, 4.4f), 0.1f * (i % 9), i % 2 == 0 ? "star" : "bright_star",
            1.5f, 2.5f, i == 1 ? float.PositiveInfinity : i * 1.7f, i == 2, i == 2 ? "Uydu" : null, i == 3 ? 12.3456789 : null, i == 3 ? -45.6 : null, i == 3 ? "a" : null))
        .ToList();

    private static PhotoLibrary LibraryOf(params MosaicPanel[] panels)
    {
        var library = new PhotoLibrary(new MosaicProject());
        foreach (var p in panels) library.Add(p);
        return library;
    }

    private static SavedLibrary Capture(PhotoLibrary library) => SavedLibrary.Capture(library, new SavedSettings());

    private string DrawPhoto(string name, int stars, int width = 400, int height = 300)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(12, 12, 14));
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            for (int i = 0; i < stars; i++) canvas.DrawCircle(30 + (i * 37 % (width - 60)), 30 + (i * 53 % (height - 60)), 2.5f, paint);
        }

        string path = At(name);
        using var file = File.Create(path);
        bitmap.Encode(file, SKEncodedImageFormat.Png, 100);
        return path;
    }

    // ---------------------------------------------------------------- the count of a photo

    [Fact]
    public void Count_ComesBackExactly_WithTheNoiseItWasMeasuredAgainst()
    {
        var stars = Stars(500);
        using (var store = new LibraryStore(_folder)) store.Save(Capture(LibraryOf(Panel("a"))), [new("a", "key", Stamp, stars) { Noise = [1.5f, 2.25f] }]);

        using var again = new LibraryStore(_folder);
        var count = again.LoadCount("a", Stamp)!;
        Assert.Equal(stars, count.Stars);
        Assert.Equal([1.5f, 2.25f], count.Noise!);
        Assert.True(again.HasCount(count));
        Assert.False(again.HasCount(count with { Key = "other" }));
        Assert.False(again.HasCount(count with { Stamp = Stamp with { Length = 5 } }));
    }

    [Fact]
    public void CountOfAnEarlierVersion_IsReadAsItIs_AndWrittenAnewWithTheNextSave()
    {
        var stars = Stars();
        string old = At("counts", "a.json.gz");
        Directory.CreateDirectory(At("counts"));
        using (var zip = new GZipStream(File.Create(old), CompressionLevel.Fastest))
        {
            JsonSerializer.Serialize(zip, new { Key = "Hybrid|0.020|a.png", Stamp, Stars = stars, Detector = "a build of long ago" },
                new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals });
        }

        using (var store = new LibraryStore(_folder))
        {
            Assert.Null(store.LoadCount("a", Stamp with { Length = 1 }));
            var count = store.LoadCount("a", Stamp)!;
            Assert.Equal("Hybrid|0.020|a.png", count.Key);
            Assert.Equal(stars.Select(s => (s.Box, s.Confidence, s.Snr)), count.Stars.Select(s => (s.Box, s.Confidence, s.Snr)));
            Assert.Null(count.Noise);
            Assert.False(store.HasCount(count));
            store.Save(Capture(LibraryOf(Panel("a"))), [count]);
        }

        Assert.False(File.Exists(old));
        using var again = new LibraryStore(_folder);
        Assert.Equal(3, again.LoadCount("a", Stamp)!.Stars.Count);
    }

    [Fact]
    public void KeysOfTheFirstVersion_AreStillCurrent()
    {
        var config = new TilingConfig(MinConfidence: 0.02f);
        Assert.Equal("HybridFusion|0.020|x.png", MosaicStarCounter.CountKey(DetectionEngineMode.HybridFusion, config, "x.png"));
        Assert.Equal("HybridFusion#2|0.020|x.DNG", MosaicStarCounter.CountKey(DetectionEngineMode.HybridFusion, config, "x.DNG"));
        Assert.NotEqual(MosaicStarCounter.CountKey(DetectionEngineMode.HybridFusion, config, "x.png"),
            MosaicStarCounter.CountKey(DetectionEngineMode.HybridFusion, config, "x.png", "my.onnx"));
    }

    [Theory]
    [InlineData(20)]
    [InlineData(200)]
    [InlineData(-1)]
    public void DamagedCount_IsNotShown(int at)
    {
        using (var store = new LibraryStore(_folder)) store.Save(Capture(LibraryOf(Panel("a"))), [new("a", "key", Stamp, Stars(50))]);
        string file = At("counts", "a.stars");
        byte[] bytes = File.ReadAllBytes(file);
        if (at < 0) bytes = bytes[..(bytes.Length / 2)];
        else bytes[at] ^= 1;
        File.WriteAllBytes(file, bytes);

        using var again = new LibraryStore(_folder);
        Assert.Null(again.LoadCount("a", Stamp));
    }

    // ---------------------------------------------------------------- the map

    [Fact]
    public void MapResults_AreKept_ReplacedByNewOnes_AndGoWithTheirPhotos()
    {
        var stars = Stars(40);
        var pixels = Enumerable.Range(0, 5 * 4 * 4).Select(i => (byte)i).ToArray();
        var library = LibraryOf(Panel("a"), Panel("b"));
        using (var store = new LibraryStore(_folder))
        {
            store.Save(Capture(library), []);
            store.KeepMapCount("old", new([], 1, 0, TimeSpan.Zero));
            store.KeepMapCount("k", new(stars, 60, 20, TimeSpan.FromSeconds(3)));
            store.KeepMapPicture("p", new(5, 4, pixels));
        }

        using var again = new LibraryStore(_folder);
        var count = again.LoadMapCount("k")!;
        Assert.Equal((60, 20, TimeSpan.FromSeconds(3)), (count.Found, count.Repeated, count.Elapsed));
        Assert.Equal(stars, count.Stars);
        Assert.Null(again.LoadMapCount("old"));
        Assert.NotNull(again.LoadMapCount("k"));
        var picture = again.LoadMapPicture("p")!;
        Assert.Equal((5, 4), (picture.Width, picture.Height));
        Assert.Equal(pixels, picture.Pixels);
        Assert.Null(again.LoadMapPicture("k"));
        Assert.Equal(2, Directory.GetFiles(At("map")).Length);

        library.Remove([library.Photos[0]]);
        again.Save(Capture(library), []);
        Assert.False(File.Exists(At("map", "stars.bin")));
        Assert.True(File.Exists(At("map", "picture.bin")));
        library.Clear();
        again.Save(Capture(library), []);
        Assert.Empty(Directory.GetFiles(At("map")));
    }

    [Fact]
    public void DamagedOrMissingMapResults_AreMadeAgain()
    {
        using (var store = new LibraryStore(_folder)) store.KeepMapPicture("p", new(1, 1, [1, 2, 3, 4]));
        byte[] bytes = File.ReadAllBytes(At("map", "picture.bin"));
        bytes[^40] ^= 1;
        File.WriteAllBytes(At("map", "picture.bin"), bytes);

        using var again = new LibraryStore(_folder);
        Assert.Null(again.LoadMapPicture("p"));
        Assert.Null(again.LoadMapCount("k"));
        again.KeepMapPicture("p", new(1, 1, [1, 2, 3, 4]));
        Assert.NotNull(again.LoadMapPicture("p"));
    }

    [Fact]
    public void SecondWindow_KeepsNothing()
    {
        using var first = new LibraryStore(_folder);
        using var second = new LibraryStore(_folder);
        second.KeepMapPicture("p", new(1, 1, [1, 2, 3, 4]));
        Assert.Empty(Directory.GetFiles(At("map")));
    }

    [Fact]
    public void MapCountKey_ChangesWithEverythingTheMapCountDependsOn()
    {
        var a = Panel("a");
        var b = Panel("b", wcs: Sky(11));
        MosaicPanel[] map = [a, b];
        Assert.Null(MapKey.ForCount(map, Sky(), null));
        a.CountedStars = Stars();
        Assert.Null(MapKey.ForCount(map, Sky(), null));
        b.CountedStars = Stars(5);
        string key = MapKey.ForCount(map, Sky(), null)!;

        // Read again from disk, it is the same map.
        a.CountedStars = Stars();
        a.Wcs = Sky();
        a.Brightness = 40;
        Assert.Equal(key, MapKey.ForCount(map, Sky(), null));

        var keys = new List<string?> { key, MapKey.ForCount([b, a], Sky(), null), MapKey.ForCount([a], Sky(), null), MapKey.ForCount(map, Sky(12), null) };
        a.CountedStars = Stars(shift: 0.001f);
        keys.Add(MapKey.ForCount(map, Sky(), null));
        a.CountedStars = Stars();
        a.Wcs = Sky(10.0001);
        keys.Add(MapKey.ForCount(map, Sky(), null));
        a.Wcs = Sky();
        b.IsVisible = false;
        keys.Add(MapKey.ForCount(map, Sky(), null));
        Assert.DoesNotContain(null, keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void MapPictureKey_ChangesWithLightPlaceAndFile_AndNeedsAKnownFile()
    {
        var a = Panel("a");
        var projection = EquirectangularProjection.CreateForPanels([a], a.Wcs, targetMaxDim: 1000);
        string? Key(FileStamp? stamp, bool harmonize = true, bool soft = true) => MapKey.ForPicture([(a, stamp)], projection, harmonize, soft);
        string key = Key(Stamp)!;
        Assert.Equal(key, Key(Stamp with { }));
        Assert.Null(Key(null));

        var keys = new List<string?> { key, Key(Stamp with { Length = 9 }), Key(Stamp, harmonize: false), Key(Stamp, soft: false) };
        a.Exposure += 0.1;
        keys.Add(Key(Stamp));
        a.Opacity = 0.5;
        keys.Add(Key(Stamp));
        a.Wcs = Sky(10.0001);
        keys.Add(Key(Stamp));
        Assert.DoesNotContain(null, keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    // ---------------------------------------------------------------- counting again only when asked

    [Fact]
    public async Task OutdatedCount_StaysUntilTheUserCountsAgain_AndIsThenReplaced()
    {
        var a = Panel("a", DrawPhoto("a.png", 12), new WcsMatrix(new CelestialCoordinates(10, 20), 200, 150, 5, 0, 400, 300));
        var map = new MosaicProject();
        map.AddPanel(a);
        var old = Stars(5);
        (a.CountedStars, a.CountedStarsKey) = (old, "another way");
        var config = new TilingConfig(MinConfidence: 0.05f);

        var shown = await MosaicStarCounter.CountMosaicStarsAsync(map, config, reuse: CountReuse.All);
        Assert.Same(old, a.CountedStars);
        Assert.Equal("another way", a.CountedStarsKey);
        Assert.Equal(5, shown.RawDetectionsCount);

        await MosaicStarCounter.CountMosaicStarsAsync(map, config, reuse: CountReuse.Current);
        var fresh = a.CountedStars!;
        Assert.NotSame(old, fresh);
        Assert.Equal(12, fresh.Count(s => s.Confidence > 0.5f));
        Assert.Equal(MosaicStarCounter.CountKey(null, config, a.FilePath), a.CountedStarsKey);

        await MosaicStarCounter.CountMosaicStarsAsync(map, config, reuse: CountReuse.Current);
        Assert.Same(fresh, a.CountedStars);
        await MosaicStarCounter.CountMosaicStarsAsync(map, config, reuse: CountReuse.None);
        Assert.NotSame(fresh, a.CountedStars);
        Assert.Equal(fresh.Count, a.CountedStars!.Count);
    }

    // ---------------------------------------------------------------- the state of a photo

    [Fact]
    public void PlaceThatWasNotFound_StaysNotFound()
    {
        var library = LibraryOf(new MosaicPanel("a", "a", 1000, 800, MosaicPanel.PlaceholderWcs(1000, 800), "a.png", null) { PlaceSearch = PlaceSearch.Finished });
        using (var store = new LibraryStore(_folder)) store.Save(Capture(library), []);
        using var again = new LibraryStore(_folder);
        var panel = again.Load().Library!.Photos.Single().CreatePhoto().Panel;
        Assert.False(panel.IsSolved);
        Assert.Equal(PlaceSearch.Finished, panel.PlaceSearch);
    }

    [Fact]
    public void ChangedFile_IsStillNoticedAfterAnotherStart()
    {
        string file = DrawPhoto("a.png", 3);
        var library = LibraryOf(Panel("a", file));
        var before = library.Photos[0].Stamp;
        library.MarkChanged(library.Photos[0], isChanged: true);
        DrawPhoto("a.png", 9);
        using (var store = new LibraryStore(_folder)) store.Save(Capture(library), []);
        using var again = new LibraryStore(_folder);
        var photo = again.Load().Library!.Photos.Single().CreatePhoto();
        Assert.Equal(before, photo.Stamp);
        Assert.NotEqual(FileStamp.Of(file), photo.Stamp);
        Assert.True(photo.Panel.IsSolved);
    }

    [Fact]
    public void MarkChanged_TellsTheAppOnlyOnce()
    {
        var library = LibraryOf(Panel("a"));
        int told = 0;
        library.Changed += () => told++;
        library.MarkChanged(library.Photos[0], true, hasOtherSize: true);
        library.MarkChanged(library.Photos[0], true, hasOtherSize: true);
        Assert.Equal(1, told);
        Assert.True(library.Photos[0] is { IsChanged: true, HasOtherSize: true });
    }

    [Fact]
    public void FoundPhoto_KeepsItsCount_UnlessTheFileIsAnotherOne()
    {
        string first = DrawPhoto("a.png", 3), moved = At("moved.png"), other = DrawPhoto("other.png", 30, 500);
        File.Copy(first, moved);
        File.SetLastWriteTimeUtc(moved, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var library = LibraryOf(Panel("a", first), Panel("b", first + "2"));
        foreach (var p in library.Photos)
        {
            p.Panel.CountedStars = Stars();
            p.Panel.CountedStarsKey = "Hybrid|0.020|" + p.FilePath;
            p.Stamp = FileStamp.Of(first);
            library.MarkMissing(p);
        }

        var (a, b) = (library.Photos[0], library.Photos[1]);
        library.MarkFound(a, moved);
        library.MarkFound(b, other);
        Assert.Equal("Hybrid|0.020|" + moved, a.Panel.CountedStarsKey);
        Assert.Equal(FileStamp.Of(moved), a.Stamp);
        Assert.Equal(FileStamp.Of(first), b.Stamp);
        Assert.NotEqual(FileStamp.Of(other), b.Stamp);
    }

    [Fact]
    public void MovedKey_ChangesOnlyTheFile()
    {
        Assert.Null(MosaicStarCounter.MovedKey(null, "a", "b"));
        Assert.Equal("m|0.020|b", MosaicStarCounter.MovedKey("m|0.020|a", "a", "b"));
        Assert.Equal("m|0.020|other", MosaicStarCounter.MovedKey("m|0.020|other", "a", "b"));
    }

    // ---------------------------------------------------------------- the frames of a stack

    [Fact]
    public void Frames_TellWhatBecameOfEachFile()
    {
        StackedFrame[] result =
        [
            new("1.dng", null, 50, 0.1),
            new("2.dng", "x", 50, 0) { Reason = FrameProblem.Blurred },
            new("lid.dng", null, 0, 0, IsDark: true),
        ];
        Assert.Equal(
        [
            new("1.dng", FrameUse.Combined), new("2.dng", FrameUse.LeftOut, FrameProblem.Blurred), new("lid.dng", FrameUse.Dark), new("f.dng", FrameUse.Flat),
        ], SourceFrame.From(result, new StackRecipe([], ["f.dng"])));

        // Chosen dark frames take the place of the ones among the photos.
        Assert.Equal(
        [
            new("1.dng", FrameUse.Combined), new("2.dng", FrameUse.LeftOut, FrameProblem.Blurred), new("lid.dng", FrameUse.LeftOut), new("d.dng", FrameUse.Dark),
        ], SourceFrame.From(result, new StackRecipe(["d.dng"], [])));
    }

    [Fact]
    public void Frames_AreSaved_AlsoOfFilesThatAreGone()
    {
        var library = LibraryOf(Panel("a"), Panel("b"));
        SourceFrame[] frames = [new(At("gone.dng"), FrameUse.Combined), new("2.dng", FrameUse.LeftOut, FrameProblem.NoMatch), new("d.dng", FrameUse.Dark)];
        library.Photos[0].SetSourceFrames([At("gone.dng"), "2.dng"], new StackRecipe(["d.dng"], []), frames);
        using (var store = new LibraryStore(_folder)) store.Save(Capture(library), []);

        using var again = new LibraryStore(_folder);
        var photos = again.Load().Library!.Photos.Select(p => p.CreatePhoto()).ToList();
        Assert.Equal(frames, photos[0].Frames!);
        Assert.True(photos[0].IsStack);
        Assert.Null(photos[1].Frames);
        Assert.False(photos[1].IsStack);

        var first = Capture(library);
        Assert.True(Capture(library).SameAs(first));
        library.Photos[0].SetSourceFrames(["1.dng"], null, [.. frames.Skip(1)]);
        Assert.False(Capture(library).SameAs(first));
    }

    [Fact]
    public void LibraryFromBeforeFramesWereNoted_Opens_AndSaysThatItIsUnknown()
    {
        var library = LibraryOf(Panel("a"));
        library.Photos[0].SetSourceFrames(["1.dng", "2.dng"], new StackRecipe([], []));
        using (var store = new LibraryStore(_folder)) store.Save(Capture(library), []);
        var json = JsonNode.Parse(File.ReadAllText(At("library.json")))!;
        Assert.True(json["Photos"]![0]!.AsObject().Remove("Frames"));
        File.WriteAllText(At("library.json"), json.ToJsonString());

        using var again = new LibraryStore(_folder);
        var (state, saved) = again.Load();
        Assert.Equal(LibraryLoadState.Loaded, state);
        var photo = saved!.Photos.Single().CreatePhoto();
        Assert.Null(photo.Frames);
        Assert.Equal(["1.dng", "2.dng"], photo.SourceFrames);
    }
}
