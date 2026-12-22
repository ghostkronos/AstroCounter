namespace AstroCounter.Core.Library;

using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Models;

public enum LibraryLoadState
{
    /// <summary>No saved library yet.</summary>
    Empty,
    Loaded,
    /// <summary>The newest save was damaged; the one before it was used.</summary>
    LoadedFromBackup,
    /// <summary>Nothing readable. The damaged file was set aside, not deleted.</summary>
    Damaged,
    /// <summary>Another window of the app owns the library, or the folder cannot be written. Nothing is saved.</summary>
    InUse,
    /// <summary>Written by a newer version of the app. Nothing is saved, so nothing of it is lost.</summary>
    TooNew,
}

/// <summary>
/// Keeps the library in one folder. A save never leaves a half-written file: it is written beside the old one and
/// then swapped in, and the previous save stays as a backup. The user's photos are only referred to, never copied
/// or changed.
/// </summary>
public sealed partial class LibraryStore : IDisposable
{
    /// <summary>How counts were written before <see cref="CountKind"/>; still read.</summary>
    private sealed record OldCount(string Key, FileStamp Stamp, IReadOnlyList<AstrophotographyObject> Stars);

    /// <summary>The star count of one photo, to be kept beside the library.</summary>
    /// <param name="PhotoId">The photo.</param>
    /// <param name="Key">How it was counted (<see cref="MosaicStarCounter.CountKey"/>). Another key means the count is out of date.</param>
    /// <param name="Stamp">The file as it was then.</param>
    /// <param name="Stars">What was found.</param>
    public sealed record PhotoCount(string PhotoId, string Key, FileStamp Stamp, IReadOnlyList<AstrophotographyObject> Stars)
    {
        /// <summary>What noise alone produced, for telling how far the count can be trusted; null if unknown.</summary>
        public IReadOnlyList<float>? Noise { get; init; }
    }

    /// <summary>The stars of all photos on the map, each counted once.</summary>
    public sealed record MapCount(IReadOnlyList<AstrophotographyObject> Stars, int Found, int Repeated, TimeSpan Elapsed);

    /// <summary>The map as it was drawn: four bytes for each pixel (blue, green, red, alpha), row after row.</summary>
    public sealed record MapPicture(int Width, int Height, byte[] Pixels);

    public sealed record PhotoThumbnail(string PhotoId, byte[] Jpeg);

    // To be changed together with the layout of the file; the old ones are then made again.
    private const string CountKind = "stars 1", MapCountKind = "map stars 1", MapPictureKind = "map picture 1";
    private const string CountExtension = ".stars", OldCountExtension = ".json.gz";

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        IgnoreReadOnlyProperties = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new WcsJsonConverter(), new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private readonly string _folder;
    private readonly FileStream? _lock;
    private readonly ConcurrentDictionary<string, PhotoCount> _countsOnDisk = new();
    private readonly ConcurrentDictionary<string, byte[]> _thumbnailsOnDisk = new();
    private readonly Lock _saveGate = new(), _mapGate = new();
    private bool _canSave;
    // What the two files of the map were made from; null until they were looked at. Spares reading them in vain.
    private string? _mapCountKey, _mapPictureKey;

    public LibraryStore(string folder)
    {
        _folder = folder;
        try
        {
            Directory.CreateDirectory(CountsFolder);
            Directory.CreateDirectory(ThumbnailsFolder);
            Directory.CreateDirectory(MapFolder);
            _lock = new FileStream(Path.Combine(folder, "library.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            _canSave = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _canSave = false;
        }
    }

    /// <summary>%LOCALAPPDATA%\AstroCounter, or the folder in the ASTROCOUNTER_DATA environment variable.</summary>
    public static string DefaultFolder =>
        Environment.GetEnvironmentVariable("ASTROCOUNTER_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AstroCounter");

    public bool CanSave => _canSave;

    private string LibraryFile => Path.Combine(_folder, "library.json");
    private string BackupFile => Path.Combine(_folder, "library.bak");
    private string CountsFolder => Path.Combine(_folder, "counts");
    private string ThumbnailsFolder => Path.Combine(_folder, "thumbnails");
    private string ThumbnailFile(string photoId) => Path.Combine(ThumbnailsFolder, photoId + ".jpg");
    private string CountFile(string photoId) => Path.Combine(CountsFolder, photoId + CountExtension);
    private string OldCountFile(string photoId) => Path.Combine(CountsFolder, photoId + OldCountExtension);
    private string MapFolder => Path.Combine(_folder, "map");
    private string MapCountFile => Path.Combine(MapFolder, "stars.bin");
    private string MapPictureFile => Path.Combine(MapFolder, "picture.bin");

    public (LibraryLoadState State, SavedLibrary? Library) Load()
    {
        // The photos belong to the other window; only the language and view settings are shared.
        if (!_canSave) return (LibraryLoadState.InUse, Read(LibraryFile) is { Version: <= SavedLibrary.CurrentVersion } own ? own with { Photos = [] } : null);
        bool exists = File.Exists(LibraryFile), hasBackup = File.Exists(BackupFile);
        if (!exists && !hasBackup) return (LibraryLoadState.Empty, null);

        if (exists && Read(LibraryFile) is { } saved) return Accept(saved, LibraryLoadState.Loaded);

        if (exists)
        {
            try
            {
                File.Move(LibraryFile, Path.Combine(_folder, $"library.damaged-{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // It could not even be moved: leave it alone rather than overwrite it.
                _canSave = false;
            }
        }

        return hasBackup && Read(BackupFile) is { } backup
            ? Accept(backup, LibraryLoadState.LoadedFromBackup)
            : (LibraryLoadState.Damaged, null);
    }

    /// <summary>The settings of a library, without opening it.</summary>
    public static SavedSettings? SettingsIn(string folder) => Read(Path.Combine(folder, "library.json"))?.Settings;

    private (LibraryLoadState, SavedLibrary?) Accept(SavedLibrary saved, LibraryLoadState state)
    {
        if (saved.Version <= SavedLibrary.CurrentVersion) return (state, saved);
        _canSave = false;
        return (LibraryLoadState.TooNew, null);
    }

    private static SavedLibrary? Read(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            var saved = JsonSerializer.Deserialize<SavedLibrary>(stream, Json);
            if (saved is { Version: > SavedLibrary.CurrentVersion }) return saved;
            return saved != null && IsSound(saved) ? saved : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    internal static bool IsSound(SavedLibrary saved) => saved is { Photos: not null, Settings: not null }
        && saved.Photos.All(p => p is { Width: > 0, Height: > 0, Name: not null } && SafeId().IsMatch(p.Id ?? ""));

    public bool HasCount(PhotoCount count) =>
        _countsOnDisk.TryGetValue(count.PhotoId, out var known)
        && ReferenceEquals(known.Stars, count.Stars) && known.Key == count.Key && known.Stamp == count.Stamp;

    public bool HasThumbnail(PhotoThumbnail thumbnail) =>
        _thumbnailsOnDisk.TryGetValue(thumbnail.PhotoId, out var known) && ReferenceEquals(known, thumbnail.Jpeg);

    /// <summary>Saves the library, and the counts and thumbnails that are not on disk yet. Throws when the disk refuses.</summary>
    public void Save(SavedLibrary library, IReadOnlyList<PhotoCount> counts, IReadOnlyList<PhotoThumbnail>? thumbnails = null)
    {
        if (!_canSave) return;
        using var _ = _saveGate.EnterScope();

        foreach (var c in counts)
        {
            if (HasCount(c)) continue;
            WriteAndSwap(CountFile(c.PhotoId), null, stream => WriteCount(stream, c));
            _countsOnDisk[c.PhotoId] = c;
            Delete(OldCountFile(c.PhotoId));
        }

        foreach (var t in thumbnails ?? [])
        {
            if (HasThumbnail(t)) continue;
            WriteAndSwap(ThumbnailFile(t.PhotoId), null, stream => stream.Write(t.Jpeg));
            _thumbnailsOnDisk[t.PhotoId] = t.Jpeg;
        }

        WriteAndSwap(LibraryFile, BackupFile, stream => JsonSerializer.Serialize(stream, library, Json));
        var kept = library.Photos.Select(p => p.Id).ToHashSet();
        DeleteExcept(kept, _countsOnDisk, CountsFolder, CountExtension);
        DeleteExcept(kept, _countsOnDisk, CountsFolder, OldCountExtension);
        DeleteExcept(kept, _thumbnailsOnDisk, ThumbnailsFolder, ".jpg");

        // What was worked out for the map goes with its photos.
        int onMap = library.Photos.Count(p => p.OnMap);
        using var map = _mapGate.EnterScope();
        if (onMap < 2 && _mapCountKey != "")
        {
            Delete(MapCountFile);
            _mapCountKey = "";
        }

        if (onMap == 0 && _mapPictureKey != "")
        {
            Delete(MapPictureFile);
            _mapPictureKey = "";
        }
    }

    /// <summary>
    /// The saved count of a photo, as long as it belongs to this state of its file. It may have been made with other
    /// settings than the ones chosen now: the key tells.
    /// </summary>
    public PhotoCount? LoadCount(string photoId, FileStamp? stamp)
    {
        if (stamp == null) return null;
        var count = ReadCount(CountFile(photoId), photoId, made => made == stamp);
        if (count != null) return _countsOnDisk[photoId] = count;

        // Not noted as being on disk, so that the next save writes it in the new way.
        return LoadOldCount(photoId) is { } old && old.Stamp == stamp ? new PhotoCount(photoId, old.Key, stamp, old.Stars) : null;
    }

    internal static void WriteCount(Stream target, PhotoCount c) => CheckedFile.Write(target, CountKind, c.Key, to =>
    {
        to.Write(c.Stamp.Length);
        to.Write(c.Stamp.ModifiedUtc.Ticks);
        StarData.Write(to, c.Stars);
        StarData.WriteNumbers(to, c.Noise);
    });

    internal static PhotoCount? ReadCount(string file, string photoId, Func<FileStamp, bool> isWanted) => CheckedFile.Read(file, CountKind, (key, from) =>
    {
        var made = new FileStamp(from.ReadInt64(), new DateTime(from.ReadInt64(), DateTimeKind.Utc));
        return isWanted(made) ? new PhotoCount(photoId, key, made, StarData.Read(from)) { Noise = StarData.ReadNumbers(from) } : null;
    });

    private OldCount? LoadOldCount(string photoId)
    {
        try
        {
            if (!File.Exists(OldCountFile(photoId))) return null;
            using var zip = new GZipStream(File.OpenRead(OldCountFile(photoId)), CompressionMode.Decompress);
            return JsonSerializer.Deserialize<OldCount>(zip, Json) is { Stars: not null, Key: not null } old ? old : null;
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- the whole map

    /// <summary>
    /// Keeps the stars of the map. There is one such file, and it only saves work: when it cannot be written, the
    /// stars are put together again at the next start.
    /// </summary>
    public void KeepMapCount(string key, MapCount count) => KeepForMap(MapCountFile, key, ref _mapCountKey, stream => CheckedFile.Write(stream, MapCountKind, key, to =>
    {
        to.Write(count.Found);
        to.Write(count.Repeated);
        to.Write(count.Elapsed.Ticks);
        StarData.Write(to, count.Stars);
    }));

    /// <summary>The kept stars of the map, if they were made from exactly this (<see cref="MapKey.ForCount"/>).</summary>
    public MapCount? LoadMapCount(string key) => _mapCountKey is { } known && known != key ? null : CheckedFile.Read(MapCountFile, MapCountKind, (made, from) =>
    {
        _mapCountKey = made;
        if (made != key) return null;
        int found = from.ReadInt32(), repeated = from.ReadInt32();
        var elapsed = new TimeSpan(from.ReadInt64());
        return new MapCount(StarData.Read(from), found, repeated, elapsed);
    });

    /// <summary>Keeps the picture of the map; one file, like <see cref="KeepMapCount"/>.</summary>
    public void KeepMapPicture(string key, MapPicture picture) => KeepForMap(MapPictureFile, key, ref _mapPictureKey, stream => CheckedFile.Write(stream, MapPictureKind, key, to =>
    {
        to.Write(picture.Width);
        to.Write(picture.Height);
        using var zip = new ZLibStream(to.BaseStream, CompressionLevel.Fastest, leaveOpen: true);
        zip.Write(picture.Pixels);
    }));

    /// <summary>The kept picture of the map, if it was made from exactly this (<see cref="MapKey.ForPicture"/>).</summary>
    public MapPicture? LoadMapPicture(string key) => _mapPictureKey is { } known && known != key ? null : CheckedFile.Read(MapPictureFile, MapPictureKind, (made, from) =>
    {
        _mapPictureKey = made;
        if (made != key) return null;
        int width = from.ReadInt32(), height = from.ReadInt32();
        var pixels = new byte[checked(width * height * 4)];
        using var zip = new ZLibStream(from.BaseStream, CompressionMode.Decompress);
        zip.ReadExactly(pixels);
        return new MapPicture(width, height, pixels);
    });

    private void KeepForMap(string file, string key, ref string? known, Action<Stream> write)
    {
        if (!_canSave) return;
        using var _ = _mapGate.EnterScope();
        known = "";
        try
        {
            WriteAndSwap(file, null, write);
            known = key;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Delete(file);
        }
    }

    /// <summary>The saved thumbnail of a photo. Whether the photo file changed since is for the caller to check.</summary>
    public byte[]? LoadThumbnail(string photoId)
    {
        try
        {
            if (!File.Exists(ThumbnailFile(photoId))) return null;
            return _thumbnailsOnDisk[photoId] = File.ReadAllBytes(ThumbnailFile(photoId));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void DeleteExcept<T>(HashSet<string> photoIds, ConcurrentDictionary<string, T> known, string folder, string extension)
    {
        foreach (string id in known.Keys.Where(id => !photoIds.Contains(id)).ToList()) known.TryRemove(id, out _);
        foreach (string file in Directory.EnumerateFiles(folder, "*" + extension))
        {
            if (!photoIds.Contains(Path.GetFileName(file)[..^extension.Length])) Delete(file);
        }
    }

    private static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void WriteAndSwap(string target, string? backup, Action<Stream> write)
    {
        string temp = target + ".tmp";
        using (var stream = File.Create(temp))
        {
            write(stream);
            stream.Flush(flushToDisk: true);
        }

        if (backup != null && File.Exists(target)) File.Replace(temp, target, backup, ignoreMetadataErrors: true);
        else File.Move(temp, target, overwrite: true);
    }

    // The id becomes a file name.
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex SafeId();

    public void Dispose() => _lock?.Dispose();
}
