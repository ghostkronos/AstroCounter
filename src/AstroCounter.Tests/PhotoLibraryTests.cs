namespace AstroCounter.Tests;

using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;

public class PhotoLibraryTests
{
    private static MosaicPanel Panel(string name, bool solved = true)
    {
        var center = solved ? new CelestialCoordinates(83.8, -5.4) : new CelestialCoordinates(180.0, 30.0);
        return new MosaicPanel(name, name, 1000, 800, new WcsMatrix(center, 500, 400, 2.5, 0.0, 1000, 800),
            Path.Combine(Path.GetTempPath(), name + ".png"), solved ? "M42" : null);
    }

    private static (PhotoLibrary Library, PhotoItem[] Photos) Three()
    {
        var library = new PhotoLibrary(new MosaicProject());
        return (library, [library.Add(Panel("a")), library.Add(Panel("b")), library.Add(Panel("c"))]);
    }

    private static string Names(IEnumerable<PhotoItem> photos) => string.Concat(photos.Select(p => p.Name));
    private static string Layers(PhotoLibrary library) => string.Concat(library.Map.Panels.Select(p => p.Name));

    [Fact]
    public void TakenOffTheMap_KeepsPositionAndLight_AndGoesBackWithoutANewSearch()
    {
        var (library, photos) = Three();
        var wcs = photos[1].Panel.Wcs;
        photos[1].Panel.Brightness = 25;

        library.TakeOffMap(photos[1]);
        Assert.Equal("ac", Layers(library));
        Assert.Equal("abc", Names(library.Photos));

        Assert.True(library.PlaceOnMap(photos[1]));
        Assert.True(library.IsOnMap(photos[1]));
        Assert.Same(wcs, photos[1].Panel.Wcs);
        Assert.Equal(25, photos[1].Panel.Brightness);
    }

    [Fact]
    public void AddedToTheListOnly_IsNotOnTheMap_AndNeverMovesOneThatIs()
    {
        var (library, photos) = Three();
        var d = library.Add(Panel("d"), onMap: false);
        Assert.Equal("abcd", Names(library.Photos));
        Assert.Equal("abc", Layers(library));

        // The file changed: the same photo again, in the list and on the map.
        library.Add(Panel("a"), onMap: false);
        library.Add(Panel("d"), onMap: false);
        Assert.Equal("abcd", Names(library.Photos));
        Assert.Equal("abc", Layers(library));

        Assert.True(library.PlaceOnMap(library.Find(d.FilePath)!));
        Assert.Equal("abcd", Layers(library));
    }

    [Fact]
    public void Undo_RestoresPlaceInTheListAndLayer()
    {
        var (library, photos) = Three();

        library.Remove(photos[0], photos[1]);
        Assert.Equal("c", Names(library.Photos));
        Assert.Equal("c", Layers(library));

        Assert.Equal("ab", Names(library.Undo()));
        Assert.Equal("abc", Names(library.Photos));
        Assert.Equal("abc", Layers(library));
        Assert.False(library.CanUndo);
    }

    [Fact]
    public void Undo_KeepsAPhotoOffTheMap_IfItWasOffBeforeTheRemoval()
    {
        var (library, photos) = Three();
        library.TakeOffMap(photos[1]);
        library.Remove(photos[1]);

        library.Undo();

        Assert.Equal("abc", Names(library.Photos));
        Assert.Equal("ac", Layers(library));
    }

    [Fact]
    public void Undo_DoesNotBringBackASecondCopyOfAFileAddedAgain()
    {
        var (library, photos) = Three();
        library.Remove(photos[1]);
        library.Add(Panel("b"));

        Assert.Empty(library.Undo());
        Assert.Equal("acb", Names(library.Photos));
        Assert.Equal("acb", Layers(library));
    }

    [Fact]
    public void Clear_CanBeUndone_AndClearingNothingKeepsTheEarlierUndo()
    {
        var (library, photos) = Three();
        library.TakeOffMap(photos[2]);

        library.Clear();
        library.Clear();
        Assert.Empty(library.Photos);
        Assert.Equal(0, library.Map.Count);

        library.Undo();
        Assert.Equal("abc", Names(library.Photos));
        Assert.Equal("ab", Layers(library));

        library.Clear(canUndo: false);
        Assert.False(library.CanUndo);
    }

    [Fact]
    public void AddingTheSameFileAgain_ReplacesItInItsLayer()
    {
        var (library, photos) = Three();
        photos[1].SetSourceFrames(["1.dng", "2.dng"]);

        var again = library.Add(Panel("b"));

        Assert.Equal("abc", Names(library.Photos));
        Assert.Equal("abc", Layers(library));
        Assert.Same(again, library.Photos[1]);
        Assert.True(again.IsStack);
    }

    [Fact]
    public void PhotoWithoutAKnownPlace_IsNotPutOnTheMap_AndShowsNoCoordinates()
    {
        var library = new PhotoLibrary(new MosaicProject());
        var photo = library.Add(Panel("moon", solved: false));
        library.TakeOffMap(photo);

        Assert.False(library.PlaceOnMap(photo));
        Assert.False(library.IsOnMap(photo));
        Assert.Equal("-", photo.Panel.CenterCoordinatesText);
        Assert.NotEqual("-", Panel("orion").CenterCoordinatesText);
    }

    [Fact]
    public void Status_DistinguishesSearchingGuessAndNotFound()
    {
        var panel = Panel("moon", solved: false);
        var changed = new List<string?>();
        panel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        var texts = new List<string> { panel.StatusText };
        panel.PlaceSearch = PlaceSearch.Running;
        texts.Add(panel.StatusText);
        panel.PlaceSearch = PlaceSearch.Finished;
        texts.Add(panel.StatusText);
        panel.EstimatedTarget = "Orion Nebula";
        texts.Add(panel.StatusText);

        Assert.Equal(4, texts.Distinct().Count());
        Assert.Contains("Orion Nebula", texts[3]);
        Assert.Contains(nameof(MosaicPanel.StatusText), changed);
    }

    [Theory]
    [InlineData("deep_sky_stack.png", false)]
    [InlineData("deepsky.tif", false)]
    [InlineData("orion_1.tif", true)]
    public async Task OnlyARealObjectNameInTheFileName_GivesAGuess(string file, bool guess)
    {
        var result = await new CataloguePlateSolver().SolveAsync(file, 1000, 800);
        Assert.Equal(guess, result.EstimatedTarget != null);
    }

    [Fact]
    public void Renewed_KeepsItsPlaceInTheList_ComesOffTheMap_AndTheOldPictureStaysAway()
    {
        var (library, photos) = Three();
        var panel = new MosaicPanel(photos[1].Id, "b2", 1200, 900, new WcsMatrix(new CelestialCoordinates(180, 30), 600, 450, 2.5, 0, 1200, 900),
            Path.Combine(Path.GetTempPath(), "b2.png"));

        var made = library.Renew(photos[1], panel);
        Assert.Equal(photos[1].Id, made.Id);
        Assert.Equal(new[] { "a", "b2", "c" }, library.Photos.Select(p => p.Name));
        Assert.Equal("ac", Layers(library));

        library.Undo();
        Assert.DoesNotContain(photos[1], library.Photos);
    }

    [Fact]
    public void Renewed_OntoTheFileOfAnotherEntry_LeavesOneOfThem()
    {
        var (library, photos) = Three();
        var made = library.Renew(photos[0], Panel("c"));
        Assert.Equal(new[] { "c", "b" }, library.Photos.Select(p => p.Name));
        Assert.Same(made, library.Find(photos[2].FilePath));
    }

    [Fact]
    public void LeavingOffTheMap_KeepsThePhoto_AndAnEarlierRemovalStaysUndoable()
    {
        var (library, photos) = Three();
        library.TakeOffMap(photos[0]);
        int changes = 0;
        library.Changed += () => changes++;

        library.LeaveOffMap([photos[1]]);
        Assert.Equal("c", Layers(library));
        Assert.Equal(3, library.Photos.Count);
        Assert.Equal(1, changes);

        Assert.Equal(new[] { photos[0] }, library.Undo());
        Assert.Equal("ac", Layers(library));
    }
}
