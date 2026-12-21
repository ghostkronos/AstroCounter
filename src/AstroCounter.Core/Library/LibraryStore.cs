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
    private sealed record SavedCount(string Key, string Detector, FileStamp Stamp, IReadOnlyList<AstrophotographyObject> Stars);

    /// <summary>The star count of one photo, to be kept beside the library.</summary>
    public sealed record PhotoCount(string PhotoId, string Key, FileStamp Stamp, IReadOnlyList<AstrophotographyObject> Stars);
    public sealed record PhotoThumbnail(string PhotoId, byte[] Jpeg);

    // A count is only reused by the very build that made it: a changed detector must count again.
    private static readonly string Detector = typeof(LibraryStore).Assembly.ManifestModule.ModuleVersionId.ToString("N");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        IgnoreReadOnlyProperties = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new WcsJsonConverter(), new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private readonly string _folder;
    private readonly FileStream? _lock;
    private readonly ConcurrentDictionary<string, IReadOnlyList<AstrophotographyObject>> _countsOnDisk = new();
    private readonly ConcurrentDictionary<string, byte[]> _thumbnailsOnDisk = new();
    private readonly Lock _saveGate = new();
    private bool _canSave;

    public LibraryStore(string folder)
    {
        _folder = folder;
        try
        {
            Directory.CreateDirectory(CountsFolder);
            Directory.CreateDirectory(ThumbnailsFolder);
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
    private string CountFile(string photoId) => Path.Combine(CountsFolder, photoId + ".json.gz");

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
            return saved is { Photos: not null, Settings: not null }
                && saved.Photos.All(p => p is { Width: > 0, Height: > 0, Name: not null } && SafeId().IsMatch(p.Id ?? ""))
                ? saved
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    public bool HasCount(PhotoCount count) =>
        _countsOnDisk.TryGetValue(count.PhotoId, out var known) && ReferenceEquals(known, count.Stars);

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
            WriteAndSwap(CountFile(c.PhotoId), null, stream =>
            {
                using var zip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true);
                JsonSerializer.Serialize(zip, new SavedCount(c.Key, Detector, c.Stamp, c.Stars), Json);
            });
            _countsOnDisk[c.PhotoId] = c.Stars;
        }

        foreach (var t in thumbnails ?? [])
        {
            if (HasThumbnail(t)) continue;
            WriteAndSwap(ThumbnailFile(t.PhotoId), null, stream => stream.Write(t.Jpeg));
            _thumbnailsOnDisk[t.PhotoId] = t.Jpeg;
        }

        WriteAndSwap(LibraryFile, BackupFile, stream => JsonSerializer.Serialize(stream, library, Json));
        var kept = library.Photos.Select(p => p.Id).ToHashSet();
        DeleteExcept(kept, _countsOnDisk, CountsFolder, ".json.gz");
        DeleteExcept(kept, _thumbnailsOnDisk, ThumbnailsFolder, ".jpg");
    }

    /// <summary>The saved count of a photo, unless the photo file or the detector has changed since.</summary>
    public (string Key, IReadOnlyList<AstrophotographyObject> Stars)? LoadCount(string photoId, FileStamp? stamp)
    {
        try
        {
            if (stamp == null || !File.Exists(CountFile(photoId))) return null;
            using var zip = new GZipStream(File.OpenRead(CountFile(photoId)), CompressionMode.Decompress);
            var saved = JsonSerializer.Deserialize<SavedCount>(zip, Json);
            if (saved?.Stars == null || saved.Detector != Detector || saved.Stamp != stamp) return null;
            _countsOnDisk[photoId] = saved.Stars;
            return (saved.Key, saved.Stars);
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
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
            if (photoIds.Contains(Path.GetFileName(file)[..^extension.Length])) continue;
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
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
