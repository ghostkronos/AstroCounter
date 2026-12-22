namespace AstroCounter.Tests;

using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Inference;
using AstroCounter.Core.Library;
using AstroCounter.Core.Models;

public sealed class LibraryStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "astro-library-" + Guid.NewGuid().ToString("N"));
    private string LibraryFile => Path.Combine(_folder, "library.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static MosaicPanel Panel(string id, WcsMatrix? wcs = null) =>
        new(id, id, 1000, 800, wcs ?? MosaicPanel.PlaceholderWcs(1000, 800), Path.Combine(Path.GetTempPath(), id + ".png"), wcs == null ? null : "Ülker");

    private static WcsMatrix WcsWithLens()
    {
        var points = new List<ThinPlateSplineWarp.ControlPoint>();
        for (int y = 50; y < 800; y += 140)
        for (int x = 50; x < 1000; x += 180)
        {
            points.Add(new(x, y, x + (3.1 * Math.Sin(x / 170.0)), y + (2.3 * Math.Cos(y / 130.0))));
        }

        return new WcsMatrix(new CelestialCoordinates(56.75, 24.1166), 512.3, 399.1, 11.7, 33.3, 1000, 800, 0.0123, -0.004,
            ThinPlateSplineWarp.Create(points, 1000, 800), isFlippedHorizontally: true);
    }

    private static PhotoLibrary Restore(SavedLibrary saved, Func<PhotoItem, bool>? missing = null)
    {
        var photos = saved.Photos.Select(p => p.CreatePhoto()).ToList();
        foreach (var p in photos) p.IsMissing = missing?.Invoke(p) == true;
        var library = new PhotoLibrary(new MosaicProject());
        library.Restore(photos);
        return library;
    }

    private SavedLibrary SaveAndLoad(PhotoLibrary library, SavedSettings? settings = null, LibraryLoadState expected = LibraryLoadState.Loaded)
    {
        using (var store = new LibraryStore(_folder)) store.Save(SavedLibrary.Capture(library, settings ?? new SavedSettings()), []);
        return Load(expected)!;
    }

    private SavedLibrary? Load(LibraryLoadState expected)
    {
        using var store = new LibraryStore(_folder);
        var (state, saved) = store.Load();
        Assert.Equal(expected, state);
        return saved;
    }

    [Fact]
    public void Reopening_BringsBackPositionLightLayersAndSettings()
    {
        var library = new PhotoLibrary(new MosaicProject());
        var a = library.Add(Panel("a", WcsWithLens()));
        var b = library.Add(Panel("b", new WcsMatrix(new CelestialCoordinates(10, 20), 500, 400, 5, 0, 1000, 800)));
        var c = library.Add(Panel("c", new WcsMatrix(new CelestialCoordinates(30, 40), 500, 400, 5, 0, 1000, 800)));
        a.SetSourceFrames(["1.dng", "2.dng"]);
        a.Panel.Brightness = 25;
        a.Panel.Exposure = 1.3;
        a.Panel.Contrast = 0.8;
        a.Panel.Opacity = 0.4;
        a.Panel.IsAutoConfidenceEnabled = false;
        a.Panel.ConfidenceThreshold = 0.61f;
        b.Panel.IsVisible = false;
        library.Map.MoveUp(a.Panel);
        library.TakeOffMap(c);
        var settings = new SavedSettings(true, false, true, false, DetectionEngineMode.Photometric, AppPage.Sky);

        var saved = SaveAndLoad(library, settings);
        var again = Restore(saved);

        Assert.Equal(settings, saved.Settings);
        Assert.Equal(["a", "b", "c"], again.Photos.Select(p => p.Name));
        Assert.Equal(["b", "a"], again.Map.Panels.Select(p => p.Name));
        var a2 = again.Photos[0];
        Assert.Equal(["1.dng", "2.dng"], a2.SourceFrames);
        Assert.Equal((25, 1.3, 0.8, 0.4, 0.61f, false), (a2.Panel.Brightness, a2.Panel.Exposure, a2.Panel.Contrast,
            a2.Panel.Opacity, a2.Panel.ConfidenceThreshold, a2.Panel.IsAutoConfidenceEnabled));
        Assert.Equal("Ülker", a2.Panel.TargetName);
        Assert.False(again.Photos[1].Panel.IsVisible);
        Assert.True(again.Photos[2].Panel.IsSolved);

        // Exactly the same sky, lens correction included.
        for (int y = 0; y <= 800; y += 100)
        for (int x = 0; x <= 1000; x += 100)
        {
            Assert.Equal(a.Panel.Wcs!.PixelToEquatorial(x, y), a2.Panel.Wcs!.PixelToEquatorial(x, y));
        }
        Assert.NotNull(a2.Panel.Wcs!.SplineWarp);
    }

    [Theory]
    [InlineData(SkyProjection.Map)]
    [InlineData(SkyProjection.Rectilinear)]
    [InlineData(SkyProjection.Fisheye)]
    public void Reopening_KeepsTheKindOfLens(SkyProjection lens)
    {
        var library = new PhotoLibrary(new MosaicProject());
        var wcs = new WcsMatrix(new CelestialCoordinates(56.75, 24.1), 500, 400, 400, 33.3, 1000, 800, projection: lens);
        library.Add(Panel("a", wcs));

        var again = Restore(SaveAndLoad(library)).Photos[0].Panel.Wcs!;

        Assert.Equal(lens, again.Projection);
        Assert.Equal(wcs.PixelToEquatorial(0, 0), again.PixelToEquatorial(0, 0));
    }

    [Fact]
    public void LibraryFromBeforeKindsOfLens_OpensAsItWas()
    {
        var library = new PhotoLibrary(new MosaicProject());
        library.Add(Panel("a", WcsWithLens()));
        SaveAndLoad(library);
        string text = File.ReadAllText(LibraryFile);
        Assert.Contains(",\"Projection\":\"Map\"", text);
        File.WriteAllText(LibraryFile, text.Replace(",\"Projection\":\"Map\"", ""));

        var again = Restore(Load(LibraryLoadState.Loaded)!).Photos[0].Panel.Wcs!;

        Assert.Equal(WcsWithLens().PixelToEquatorial(20, 30), again.PixelToEquatorial(20, 30));
    }

    [Fact]
    public void UnknownPlace_StaysUnknown_AndAnInterruptedSearchIsDoneAgain()
    {
        var library = new PhotoLibrary(new MosaicProject());
        library.Add(Panel("running")).Panel.PlaceSearch = PlaceSearch.Running;
        library.Add(Panel("notfound")).Panel.PlaceSearch = PlaceSearch.Finished;

        var again = Restore(SaveAndLoad(library));

        Assert.All(again.Photos, p => Assert.False(p.Panel.IsSolved));
        Assert.Equal([PlaceSearch.NotStarted, PlaceSearch.Finished], again.Photos.Select(p => p.Panel.PlaceSearch));
    }

    [Fact]
    public void DamagedSave_FallsBackToTheOneBefore_AndIsNotDeleted()
    {
        var library = new PhotoLibrary(new MosaicProject());
        library.Add(Panel("a"));
        SaveAndLoad(library);
        library.Add(Panel("b"));
        SaveAndLoad(library);
        File.WriteAllText(LibraryFile, File.ReadAllText(LibraryFile)[..40]);

        var saved = Load(LibraryLoadState.LoadedFromBackup);

        Assert.Equal("a", Assert.Single(saved!.Photos).Name);
        Assert.Single(Directory.GetFiles(_folder, "library.damaged-*.json"));

        File.WriteAllText(Path.Combine(_folder, "library.bak"), "{}");
        File.WriteAllText(LibraryFile, "");
        Assert.Null(Load(LibraryLoadState.Damaged));
    }

    [Fact]
    public void NewerVersion_IsNeverOverwritten()
    {
        var library = new PhotoLibrary(new MosaicProject());
        library.Add(Panel("a"));
        SaveAndLoad(library);
        string newer = File.ReadAllText(LibraryFile).Replace("\"Version\":1", "\"Version\":99");
        File.WriteAllText(LibraryFile, newer);

        using var store = new LibraryStore(_folder);
        Assert.Equal(LibraryLoadState.TooNew, store.Load().State);
        store.Save(SavedLibrary.Capture(library, new SavedSettings()), []);

        Assert.False(store.CanSave);
        Assert.Equal(newer, File.ReadAllText(LibraryFile));
    }

    [Fact]
    public void SecondWindow_DoesNotTouchTheLibraryOfTheFirst()
    {
        var library = new PhotoLibrary(new MosaicProject());
        library.Add(Panel("a"));
        SaveAndLoad(library, new SavedSettings(Turkish: true));
        using var first = new LibraryStore(_folder);
        using var second = new LibraryStore(_folder);

        Assert.True(first.CanSave);
        Assert.False(second.CanSave);
        var (state, shared) = second.Load();
        Assert.Equal(LibraryLoadState.InUse, state);
        Assert.Empty(shared!.Photos);
        Assert.True(shared.Settings.Turkish);
    }

    [Fact]
    public void Count_IsReusedOnlyForTheSameFile_AndGoesWithItsPhoto()
    {
        var library = new PhotoLibrary(new MosaicProject());
        library.Add(Panel("a"));
        var saved = SavedLibrary.Capture(library, new SavedSettings());
        var stamp = new FileStamp(123, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var stars = new List<AstrophotographyObject>
        {
            new(1, new BoundingBox(1.25f, 2.5f, 3, 4), 0.9f, "bright_star", Snr: 12.5f),
            new(2, new BoundingBox(5, 6, 7, 8), 0.3f, Snr: float.PositiveInfinity),
        };
        using (var store = new LibraryStore(_folder)) store.Save(saved, [new("a", "key", stamp, stars)]);

        using var again = new LibraryStore(_folder);
        Assert.Null(again.LoadCount("a", stamp with { Length = 124 }));
        Assert.Null(again.LoadCount("a", null));
        var count = again.LoadCount("a", stamp);
        Assert.Equal("key", count!.Value.Key);
        Assert.Equal(stars, count.Value.Stars);

        library.Clear();
        again.Save(SavedLibrary.Capture(library, new SavedSettings()), []);
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "counts")));
    }

    [Fact]
    public void MissingPhoto_SurvivesSaving_AndReturnsToItsLayerWhenFound()
    {
        var library = new PhotoLibrary(new MosaicProject());
        var sky = new WcsMatrix(new CelestialCoordinates(10, 20), 500, 400, 5, 0, 1000, 800);
        foreach (string n in new[] { "a", "b", "c" }) library.Add(Panel(n, sky));
        library.MarkMissing(library.Photos[1]);
        Assert.Equal(["a", "c"], library.Map.Panels.Select(p => p.Name));

        var again = Restore(SaveAndLoad(library), p => p.Name == "b");
        Assert.Equal(["a", "c"], again.Map.Panels.Select(p => p.Name));

        again.MarkFound(again.Photos[1], @"D:\elsewhere\b.png");
        Assert.Equal(["a", "b", "c"], again.Map.Panels.Select(p => p.Name));
        Assert.True(again.Photos[1].Panel.IsSolved);
    }

    [Fact]
    public void Thumbnails_AreKeptWithTheirPhoto_AndDeletedWithIt()
    {
        var library = new PhotoLibrary(new MosaicProject());
        var a = library.Add(Panel("a"));
        var b = library.Add(Panel("b"), onMap: false);
        using var store = new LibraryStore(_folder);
        LibraryStore.PhotoThumbnail[] pictures = [new(a.Id, [1, 2, 3]), new(b.Id, [4, 5])];
        store.Save(SavedLibrary.Capture(library, new SavedSettings()), [], pictures);
        Assert.True(store.HasThumbnail(pictures[0]));
        Assert.False(store.HasThumbnail(new(a.Id, [1, 2, 3])));
        Assert.Equal(new byte[] { 4, 5 }, store.LoadThumbnail(b.Id));

        library.Remove(b);
        store.Save(SavedLibrary.Capture(library, new SavedSettings()), []);
        Assert.Null(store.LoadThumbnail(b.Id));
        Assert.Equal(new byte[] { 1, 2, 3 }, store.LoadThumbnail(a.Id));
    }

    [Fact]
    public void SameAs_NoticesEveryKindOfChange()
    {
        var library = new PhotoLibrary(new MosaicProject());
        var a = library.Add(Panel("a", WcsWithLens()));
        library.Add(Panel("b"));
        var settings = new SavedSettings();
        var before = SavedLibrary.Capture(library, settings);
        Assert.True(SavedLibrary.Capture(library, settings).SameAs(before));

        a.Panel.Wcs = a.Panel.Wcs!.WithFlip();
        var moved = SavedLibrary.Capture(library, settings);
        Assert.False(moved.SameAs(before));
        library.Map.MoveUp(a.Panel);
        Assert.False(SavedLibrary.Capture(library, settings).SameAs(moved));
        Assert.False(moved.SameAs(SavedLibrary.Capture(library, settings with { Turkish = true })));
    }

    [Fact]
    public void FramesAndSettingsOfAStack_AreKept_WithoutLookingLikeANewChange()
    {
        var library = new PhotoLibrary(new MosaicProject());
        var a = library.Add(Panel("a"));
        a.SetSourceFrames(["1.dng", "2.dng"], new StackRecipe(["d.dng"], ["f1.dng", "f2.dng"], 2.5f, SkipBadFrames: false, ReduceGradient: true));

        var saved = SaveAndLoad(library);
        var again = Restore(saved);
        var recipe = again.Photos[0].Recipe!;
        Assert.Equal(new[] { "1.dng", "2.dng" }, again.Photos[0].SourceFrames);
        Assert.Equal(new[] { "d.dng" }, recipe.Darks);
        Assert.Equal(new[] { "f1.dng", "f2.dng" }, recipe.Flats);
        Assert.Equal(2.5f, recipe.RejectionSigma);
        Assert.False(recipe.SkipBadFrames);
        Assert.True(recipe.ReduceGradient);

        var first = SavedLibrary.Capture(again, new SavedSettings());
        Assert.True(SavedLibrary.Capture(again, new SavedSettings()).SameAs(first));
        again.Photos[0].SetSourceFrames(["1.dng", "2.dng"], recipe with { RejectionSigma = 3f });
        Assert.False(SavedLibrary.Capture(again, new SavedSettings()).SameAs(first));
    }
}
