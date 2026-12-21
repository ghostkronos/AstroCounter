namespace AstroCounter.Core.Library;

using AstroCounter.Core.Astrometry;

/// <summary>
/// One photo of the user. Every section of the app shows this same record, so a change made in one place is
/// seen everywhere. The panel holds position, light settings and star count; it stays with the photo while the
/// photo is off the map, which is why putting it back needs no new search.
/// </summary>
public sealed class PhotoItem
{
    public PhotoItem(MosaicPanel panel) => Panel = panel ?? throw new ArgumentNullException(nameof(panel));

    public MosaicPanel Panel { get; }
    public string Id => Panel.Id;
    public string Name => Panel.Name;
    public string? FilePath => Panel.FilePath;

    /// <summary>The frames this photo was combined from; empty for an ordinary photo.</summary>
    public IReadOnlyList<string> SourceFrames { get; private set; } = [];
    public bool IsStack => SourceFrames.Count > 0;

    /// <summary>The file as it was when the photo was added; a later difference means the picture may be another one.</summary>
    public FileStamp? Stamp { get; set; }

    /// <summary>A small JPEG of the photo, or null until its file has been read once.</summary>
    public byte[]? Thumbnail { get; set; }

    /// <summary>The file is gone or unreadable. The photo is kept, off the map, until the user finds the file.</summary>
    public bool IsMissing { get; set; }

    /// <summary>Where a missing photo goes once its file is found.</summary>
    public bool OnMapWhenFound { get; set; }
    public int LayerWhenFound { get; set; }

    public void SetSourceFrames(IEnumerable<string> paths) => SourceFrames = paths.ToList();
}
