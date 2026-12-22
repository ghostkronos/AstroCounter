namespace AstroCounter.Core.Library;

using AstroCounter.Core.Astrometry;

/// <summary>
/// All photos the user has added, and which of them are on the map. Files on disk are never changed or deleted.
/// The last removal can be undone. Not thread safe: use it from the UI thread.
/// </summary>
public sealed class PhotoLibrary(MosaicProject map)
{
    private sealed record Removed(PhotoItem Item, int LibraryIndex, int MapIndex);

    private readonly List<PhotoItem> _photos = [];
    private List<Removed> _lastRemoval = [];

    public MosaicProject Map { get; } = map ?? throw new ArgumentNullException(nameof(map));
    public IReadOnlyList<PhotoItem> Photos => _photos;
    public bool CanUndo => _lastRemoval.Count > 0;

    /// <summary>Raised after photos were added, removed, restored or moved on or off the map.</summary>
    public event Action? Changed;

    public bool IsOnMap(PhotoItem photo) => Map.IndexOf(photo.Panel) >= 0;

    public PhotoItem? Find(MosaicPanel panel) => _photos.Find(p => ReferenceEquals(p.Panel, panel));

    public PhotoItem? Find(string? path) =>
        string.IsNullOrEmpty(path) ? null : _photos.Find(p => SameFile(p.FilePath, path));

    /// <summary>
    /// Adds a photo and shows it. A file that is already in the library is replaced in place, so there is never a
    /// second copy of it.
    /// </summary>
    /// <param name="panel">The photo.</param>
    /// <param name="onMap">False puts it into the library only. A photo that is replaced on the map stays there.</param>
    public PhotoItem Add(MosaicPanel panel, bool onMap = true)
    {
        ArgumentNullException.ThrowIfNull(panel);
        if (Find(panel) is { } known)
        {
            if (onMap) Map.AddPanel(panel);
            return known;
        }

        var item = new PhotoItem(panel) { Stamp = FileStamp.Of(panel.FilePath) };
        if (Find(panel.FilePath) is { } old)
        {
            item.SetSourceFrames(old.SourceFrames, old.Recipe, old.Frames);
            _photos[_photos.IndexOf(old)] = item;
            int layer = Map.IndexOf(old.Panel);
            Map.RemovePanel(old.Panel);
            if (layer >= 0 || onMap) Map.InsertPanel(layer < 0 ? Map.Count : layer, panel);
        }
        else
        {
            _photos.Add(item);
            if (onMap) Map.AddPanel(panel);
        }

        Changed?.Invoke();
        return item;
    }

    /// <summary>
    /// Puts a newly made picture in the place of an older one, as when frames are combined again: same entry in the
    /// list, no second copy. It is off the map, since its place in the sky has to be found anew.
    /// </summary>
    public PhotoItem Renew(PhotoItem old, MosaicPanel panel)
    {
        ArgumentNullException.ThrowIfNull(panel);
        int index = _photos.IndexOf(old);
        if (index < 0) return Add(panel, onMap: false);

        var item = new PhotoItem(panel) { Stamp = FileStamp.Of(panel.FilePath) };
        _photos[index] = item;
        Map.RemovePanel(old.Panel);
        foreach (var copy in _photos.Where(p => p != item && SameFile(p.FilePath, panel.FilePath ?? "")).ToList())
        {
            _photos.Remove(copy);
            Map.RemovePanel(copy.Panel);
        }

        // Undoing an earlier removal must not bring the old picture back.
        _lastRemoval = _lastRemoval.Where(r => r.Item != old).ToList();
        Changed?.Invoke();
        return item;
    }

    /// <summary>Fills the empty library with the photos of the last run, at their old layers.</summary>
    /// <param name="photos">In list order. Missing ones stay off the map.</param>
    public void Restore(IReadOnlyList<PhotoItem> photos)
    {
        if (_photos.Count > 0) throw new InvalidOperationException("The library is not empty.");
        _photos.AddRange(photos);
        foreach (var photo in photos.Where(p => p.OnMapWhenFound && !p.IsMissing).OrderBy(p => p.LayerWhenFound))
        {
            Map.AddPanel(photo.Panel);
        }

        Changed?.Invoke();
    }

    /// <summary>The file of a photo on the map turned out to be gone or unreadable.</summary>
    public void MarkMissing(PhotoItem photo)
    {
        int layer = Map.IndexOf(photo.Panel);
        photo.IsMissing = true;
        if (layer >= 0)
        {
            photo.OnMapWhenFound = true;
            photo.LayerWhenFound = layer;
            Map.RemovePanel(photo.Panel);
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Notes whether the file of a photo still is the one its place and its count belong to. They are kept either way.
    /// </summary>
    public void MarkChanged(PhotoItem photo, bool isChanged, bool hasOtherSize = false)
    {
        if (photo.IsChanged == isChanged && photo.HasOtherSize == hasOtherSize) return;
        (photo.IsChanged, photo.HasOtherSize) = (isChanged, hasOtherSize);
        Changed?.Invoke();
    }

    /// <summary>
    /// The file of a missing photo was found: it goes back to where it was. A file of the same length counts as the
    /// same picture, since moving often changes its date; with any other, the results stay those of the old file.
    /// </summary>
    public void MarkFound(PhotoItem photo, string path)
    {
        photo.Panel.CountedStarsKey = MosaicStarCounter.MovedKey(photo.Panel.CountedStarsKey, photo.Panel.FilePath, path);
        photo.Panel.FilePath = path;
        var stamp = FileStamp.Of(path);
        if (photo.Stamp == null || stamp?.Length == photo.Stamp.Length) photo.Stamp = stamp;
        photo.IsMissing = false;
        if (photo.OnMapWhenFound) Map.InsertPanel(photo.LayerWhenFound, photo.Panel);
        Changed?.Invoke();
    }

    /// <summary>Puts a photo on the map. Refused while its place in the sky is unknown.</summary>
    public bool PlaceOnMap(PhotoItem photo)
    {
        if (!_photos.Contains(photo) || !photo.Panel.IsSolved) return false;
        if (IsOnMap(photo)) return true;
        Map.AddPanel(photo.Panel);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Takes photos off the map. They stay in the library with their position and settings.</summary>
    public void TakeOffMap(params PhotoItem[] photos) => Take(photos.Where(IsOnMap), fromLibrary: false);

    /// <summary>
    /// Takes photos off the map whose place turned out to be unknown. Nobody removed them, so there is nothing to undo
    /// and an earlier removal can still be undone.
    /// </summary>
    public void LeaveOffMap(IReadOnlyList<PhotoItem> photos)
    {
        foreach (var photo in photos) Map.RemovePanel(photo.Panel);
        if (photos.Count > 0) Changed?.Invoke();
    }

    /// <summary>Removes photos from the library and the map.</summary>
    public void Remove(params PhotoItem[] photos) => Take(photos, fromLibrary: true);

    /// <summary>Removes every photo.</summary>
    public void Clear(bool canUndo = true)
    {
        Take(_photos, fromLibrary: true);
        Map.Clear();
        if (!canUndo) _lastRemoval = [];
        Changed?.Invoke();
    }

    /// <summary>
    /// Reverts the last removal, at the old places and layers. A photo whose file has been added again meanwhile
    /// is left as it is now.
    /// </summary>
    public IReadOnlyList<PhotoItem> Undo()
    {
        var restored = new List<PhotoItem>();
        var entries = _lastRemoval;
        _lastRemoval = [];

        foreach (var r in entries.OrderBy(r => r.LibraryIndex))
        {
            if (!_photos.Contains(r.Item))
            {
                if (Find(r.Item.FilePath) != null) continue;
                _photos.Insert(Math.Min(r.LibraryIndex, _photos.Count), r.Item);
            }

            restored.Add(r.Item);
        }

        foreach (var r in entries.Where(r => r.MapIndex >= 0 && restored.Contains(r.Item)).OrderBy(r => r.MapIndex))
        {
            Map.InsertPanel(r.MapIndex, r.Item.Panel);
        }

        if (entries.Count > 0) Changed?.Invoke();
        return restored;
    }

    private void Take(IEnumerable<PhotoItem> photos, bool fromLibrary)
    {
        var taken = photos.Where(_photos.Contains).Distinct()
            .Select(p => new Removed(p, _photos.IndexOf(p), Map.IndexOf(p.Panel)))
            .ToList();
        // Nothing removed: an earlier removal stays undoable.
        if (taken.Count == 0) return;

        foreach (var r in taken)
        {
            Map.RemovePanel(r.Item.Panel);
            if (fromLibrary) _photos.Remove(r.Item);
        }

        _lastRemoval = taken;
        Changed?.Invoke();
    }

    private static bool SameFile(string? a, string b) =>
        !string.IsNullOrEmpty(a) && b.Length > 0 && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
