namespace AstroCounter.Tests;

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;
using AstroCounter.Core.Models;
using SkiaSharp;
using Xunit;

public sealed class MapFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("map").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private string Make(string id = "one")
    {
        string secret = Directory.CreateDirectory(Path.Combine(_folder, "SecretFolder")).FullName, photo = Path.Combine(secret, "sky.png");
        using (var picture = new SKBitmap(300, 200))
        {
            picture.Erase(new SKColor(20, 30, 60));
            using var to = File.Create(photo);
            picture.Encode(to, SKEncodedImageFormat.Png, 100);
        }

        var wcs = new WcsMatrix(new CelestialCoordinates(310, 45), 150, 100, 120, 12, 300, 200);
        var item = new PhotoItem(new MosaicPanel(id, "Kuğu", 300, 200, wcs, photo)) { Stamp = FileStamp.Of(photo) };
        item.Panel.Opacity = 0.6;
        item.SetSourceFrames([Path.Combine(secret, "frame.dng")]);
        var star = new AstrophotographyObject(1, new BoundingBox(37, 47, 6, 6), 0.9f, PanelId: id);
        var count = new LibraryStore.PhotoCount(id, "Hybrid|0.050|" + photo, item.Stamp!, [star]);
        string file = Path.Combine(_folder, "Gökyüzüm.astromap");
        MapFile.Save(file, "Gökyüzüm", [new(SavedPhoto.Capture(item, 0), count, [1, 2, 3])], new SavedSettings(Turkish: true));
        return file;
    }

    [Fact]
    public void AMap_OpensAsALibrary_WithPlacesSettingsAndCounts()
    {
        var (folder, title) = MapFile.Unpack(Make(), Path.Combine(_folder, "maps"));
        Assert.Equal("Gökyüzüm", title);
        Assert.Equal("Gökyüzüm", MapFile.TitleOf(folder));
        using var store = new LibraryStore(folder);
        var (state, library) = store.Load();
        Assert.Equal(LibraryLoadState.Loaded, state);
        var photo = Assert.Single(library!.Photos);
        Assert.True(photo.OnMap);
        Assert.Equal(0.6, photo.Opacity);
        Assert.Equal(310, photo.Wcs!.CenterCoordinates.RaDegrees, 6);
        Assert.Equal(photo.Stamp, FileStamp.Of(photo.Path));
        var count = store.LoadCount("one", photo.Stamp);
        Assert.Equal("Hybrid|0.050|" + photo.Path, count!.Key);
        Assert.Equal(40, Assert.Single(count.Stars).CenterX);
        using var picture = SKBitmap.Decode(photo.Path);
        Assert.Equal((300, 200), (picture.Width, picture.Height));
    }

    [Fact]
    public void NothingAboutTheComputerGoesIntoTheFile()
    {
        using var zip = ZipFile.OpenRead(Make());
        foreach (var entry in zip.Entries)
        {
            using var from = entry.Open();
            using var memory = new MemoryStream();
            from.CopyTo(memory);
            Assert.DoesNotContain("SecretFolder", Encoding.UTF8.GetString(memory.ToArray()));
        }
    }

    [Fact]
    public void OpeningAgain_KeepsWhatWasChanged()
    {
        string file = Make(), maps = Path.Combine(_folder, "maps");
        string folder = MapFile.Unpack(file, maps).Folder;
        File.WriteAllText(Path.Combine(folder, "library.json"), "changed");
        Assert.Equal(folder, MapFile.Unpack(file, maps).Folder);
        Assert.Equal("changed", File.ReadAllText(Path.Combine(folder, "library.json")));
    }

    [Theory]
    [InlineData("\"Version\":1", "\"Version\":9", true)]
    [InlineData("\"Id\":\"one\"", "\"Id\":\"..\\\\one\"", false)]
    [InlineData("photos/one.jpg", "../../one.jpg", false)]
    public void ForeignOrHarmfulFiles_AreRefused(string from, string to, bool isTooNew)
    {
        string file = Make();
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            var list = zip.GetEntry("map.json")!;
            string text;
            using (var reader = new StreamReader(list.Open())) text = reader.ReadToEnd();
            Assert.Contains(from, text);
            list.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("map.json").Open());
            writer.Write(text.Replace(from, to));
        }

        var error = Assert.Throws<MapFile.UnreadableException>(() => MapFile.Unpack(file, Path.Combine(_folder, "maps")));
        Assert.Equal(isTooNew, error.IsTooNew);
        Assert.False(Directory.Exists(Path.Combine(_folder, "maps")) && Directory.EnumerateFiles(Path.Combine(_folder, "maps"), "library.json", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public void SomethingElse_IsRefused()
    {
        string file = Path.Combine(_folder, "x.astromap");
        File.WriteAllText(file, "not a map");
        Assert.Throws<MapFile.UnreadableException>(() => MapFile.Unpack(file, _folder));
    }
}
