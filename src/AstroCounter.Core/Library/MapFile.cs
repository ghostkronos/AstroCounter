namespace AstroCounter.Core.Library;

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Export;
using AstroCounter.Core.Processing;
using SkiaSharp;

/// <summary>
/// A sky map in one file, to be given to others: the photos on the map as pictures, where they belong, their order and
/// settings, and their counted stars. It is a zip archive. What says something about the giver's computer stays out:
/// no folders, and no data from inside the photo files, such as the place where a phone took them.
/// </summary>
public static class MapFile
{
    public const string Extension = ".astromap";
    /// <summary>To be raised when older versions could no longer read the file.</summary>
    public const int CurrentVersion = 1;
    private const string ListName = "map.json", ReadyName = "ready";
    private const long LargestList = 64L << 20;

    public sealed record Photo(SavedPhoto Saved, LibraryStore.PhotoCount? Count, byte[]? Thumbnail);

    private sealed record Contents(string Format, int Version, string Title, SavedLibrary Library);

    /// <summary>The file is not a map, is damaged, or was made by a newer version.</summary>
    public sealed class UnreadableException(bool isTooNew = false, Exception? inner = null) : Exception(isTooNew ? "Too new" : "Not a map file", inner)
    {
        public bool IsTooNew { get; } = isTooNew;
    }

    /// <summary>Writes the map. The file appears only when it is complete.</summary>
    /// <param name="path">Where to write.</param>
    /// <param name="title">The name of the map.</param>
    /// <param name="photos">The photos on the map.</param>
    /// <param name="settings">How the map is shown.</param>
    /// <param name="progress">Told after each photo.</param>
    /// <param name="cancel">Gives up; nothing is left behind.</param>
    public static void Save(string path, string title, IReadOnlyList<Photo> photos, SavedSettings settings, IProgress<ExportProgress>? progress = null, CancellationToken cancel = default)
    {
        string temp = path + ".tmp";
        try
        {
            using (var zip = new ZipArchive(File.Create(temp), ZipArchiveMode.Create))
            {
                var kept = new List<SavedPhoto>();
                for (int i = 0; i < photos.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var (saved, count, thumbnail) = photos[i];
                    progress?.Report(new ExportProgress(5 + (90 * i / photos.Count), "load", saved.Name));
                    var (picture, kind) = Encode(saved.Path!);
                    string name = $"photos/{saved.Id}.{kind}";
                    Put(zip, name, CompressionLevel.NoCompression, to => to.Write(picture));
                    if (thumbnail != null) Put(zip, $"thumbnails/{saved.Id}.jpg", CompressionLevel.NoCompression, to => to.Write(thumbnail));
                    // The key of a count holds the path of the photo.
                    if (count != null) Put(zip, $"counts/{saved.Id}.stars", CompressionLevel.Optimal, to => LibraryStore.WriteCount(to, count with { Key = MosaicStarCounter.MovedKey(count.Key, saved.Path, "")! }));
                    kept.Add(saved with { Path = name, SourceFrames = [], Frames = null, Recipe = null, Stamp = null, OnMap = true });
                }

                cancel.ThrowIfCancellationRequested();
                progress?.Report(new ExportProgress(96, "encode", ""));
                Put(zip, ListName, CompressionLevel.Optimal, to => JsonSerializer.Serialize(to, new Contents("AstroCounter map", CurrentVersion, title, new SavedLibrary(kept, settings with { Page = AppPage.Sky, Tours = Tours.None, Milestones = null, BestCatch = 0 })), LibraryStore.Json));
            }

            File.Move(temp, path, overwrite: true);
            progress?.Report(new ExportProgress(100, "done", ""));
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    private static void Put(ZipArchive zip, string name, CompressionLevel level, Action<Stream> write)
    {
        using var to = zip.CreateEntry(name, level).Open();
        write(to);
    }

    /// <summary>The picture in its full size, since places and counts are given in its pixels.</summary>
    private static (byte[] Data, string Kind) Encode(string path)
    {
        using var picture = ImagePreprocessor.LoadImage(path) ?? throw new IOException(path);
        // A JPEG cannot be larger, and has no transparent parts.
        bool fits = picture.Width < 65000 && picture.Height < 65000;
        using var data = picture.Encode(fits ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 93) ?? throw new IOException(path);
        return (data.ToArray(), fits ? "jpg" : "png");
    }

    /// <summary>
    /// Unpacks a map into a folder of its own below <paramref name="maps"/>, which then is a library that the app can
    /// open. A map that was opened before is not unpacked again, so that what was changed in it stays.
    /// </summary>
    /// <param name="path">The map.</param>
    /// <param name="maps">Where opened maps are kept.</param>
    /// <param name="own">The language and the introductions seen are those of the one who opens it.</param>
    /// <returns>The folder and the name of the map.</returns>
    public static (string Folder, string Title) Unpack(string path, string maps, SavedSettings? own = null)
    {
        try
        {
            using var file = File.OpenRead(path);
            string folder = Path.Combine(maps, Convert.ToHexString(SHA256.HashData(file))[..24].ToLowerInvariant());
            if (File.Exists(Path.Combine(folder, ReadyName))) return (folder, File.ReadAllText(Path.Combine(folder, ReadyName)));
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            var contents = ReadList(zip);
            var library = contents.Library;
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            foreach (string part in (string[])["photos", "thumbnails", "counts"]) Directory.CreateDirectory(Path.Combine(folder, part));

            var photos = new List<SavedPhoto>();
            foreach (var photo in library.Photos)
            {
                // Only names made here are used, never those in the archive.
                string? kind = photo.Path == $"photos/{photo.Id}.jpg" ? "jpg" : photo.Path == $"photos/{photo.Id}.png" ? "png" : null;
                string picture = Path.GetFullPath(Path.Combine(folder, "photos", $"{photo.Id}.{kind}"));
                if (kind == null || !Take(zip, $"photos/{photo.Id}.{kind}", picture)) throw new UnreadableException();
                Take(zip, $"thumbnails/{photo.Id}.jpg", Path.Combine(folder, "thumbnails", photo.Id + ".jpg"));
                var stamp = FileStamp.Of(picture);
                string counted = Path.Combine(folder, "counts", photo.Id + ".stars");
                if (stamp != null && Take(zip, $"counts/{photo.Id}.stars", counted))
                {
                    var count = LibraryStore.ReadCount(counted, photo.Id, _ => true);
                    File.Delete(counted);
                    if (count != null)
                    {
                        using var to = File.Create(counted);
                        LibraryStore.WriteCount(to, count with { Key = count.Key + picture, Stamp = stamp });
                    }
                }

                photos.Add(photo with { Path = picture, Stamp = stamp, OnMap = true, SourceFrames = [], Frames = null, Recipe = null });
            }

            using (var list = File.Create(Path.Combine(folder, "library.json"))) JsonSerializer.Serialize(list, new SavedLibrary(photos, own == null ? library.Settings : library.Settings with { Turkish = own.Turkish, Tours = own.Tours }), LibraryStore.Json);
            string title = string.IsNullOrWhiteSpace(contents.Title) ? Path.GetFileNameWithoutExtension(path) : contents.Title.Trim();
            title = title.Length > 80 ? title[..80] : title;
            File.WriteAllText(Path.Combine(folder, ReadyName), title);
            return (folder, title);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or NotSupportedException or ArgumentException)
        {
            throw new UnreadableException(inner: e);
        }
    }

    /// <summary>The name of the map a folder was unpacked from; null for the user's own library.</summary>
    public static string? TitleOf(string folder)
    {
        string ready = Path.Combine(folder, ReadyName);
        return File.Exists(ready) ? File.ReadAllText(ready) : null;
    }

    private static Contents ReadList(ZipArchive zip)
    {
        using var from = (zip.GetEntry(ListName) ?? throw new UnreadableException()).Open();
        using var memory = new MemoryStream();
        CopyAtMost(from, memory, LargestList);
        memory.Position = 0;
        using (var look = JsonDocument.Parse(memory))
        {
            if (!look.RootElement.TryGetProperty("Version", out var version) || !version.TryGetInt32(out int number)) throw new UnreadableException();
            if (number > CurrentVersion) throw new UnreadableException(isTooNew: true);
        }

        memory.Position = 0;
        var contents = JsonSerializer.Deserialize<Contents>(memory, LibraryStore.Json);
        if (contents?.Library is not { Settings: not null, Photos.Count: > 0 } library || !LibraryStore.IsSound(library)) throw new UnreadableException();
        if (library.Photos.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != library.Photos.Count) throw new UnreadableException();
        return contents;
    }

    private static bool Take(ZipArchive zip, string name, string target)
    {
        if (zip.GetEntry(name) is not { } entry) return false;
        using var from = entry.Open();
        using var to = File.Create(target);
        // More than the archive announces is not a picture but an attempt to fill the disk.
        CopyAtMost(from, to, Math.Min(entry.Length, 2L << 30));
        return true;
    }

    private static void CopyAtMost(Stream from, Stream to, long most)
    {
        var buffer = new byte[1 << 16];
        for (int n; (n = from.Read(buffer)) > 0;)
        {
            if ((most -= n) < 0) throw new InvalidDataException();
            to.Write(buffer, 0, n);
        }
    }
}
