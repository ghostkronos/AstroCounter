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

    /// <summary>The photos that were given to be combined into this one; empty for an ordinary photo.</summary>
    public IReadOnlyList<string> SourceFrames { get; private set; } = [];
    public bool IsStack => SourceFrames.Count > 0;

    /// <summary>
    /// The file as it was when its place was looked for and its stars were counted; a later difference means that both
    /// may no longer be right.
    /// </summary>
    public FileStamp? Stamp { get; set; }

    /// <summary>
    /// The file is no longer the one the results belong to. They are kept and shown as such until the user has the
    /// photo processed again.
    /// </summary>
    public bool IsChanged { get; set; }

    /// <summary>The changed file even has another size, so that nothing known about the old one can be drawn over it.</summary>
    public bool HasOtherSize { get; set; }

    /// <summary>A small JPEG of the photo, or null until its file has been read once.</summary>
    public byte[]? Thumbnail { get; set; }

    /// <summary>The file is gone or unreadable. The photo is kept, off the map, until the user finds the file.</summary>
    public bool IsMissing { get; set; }

    /// <summary>Where a missing photo goes once its file is found.</summary>
    public bool OnMapWhenFound { get; set; }
    public int LayerWhenFound { get; set; }

    /// <summary>How the frames were combined, so that it can be done again the same way; null if unknown.</summary>
    public StackRecipe? Recipe { get; private set; }

    /// <summary>
    /// What became of each file while combining, dark and flat frames included. Null for an ordinary photo and for one
    /// combined before this was noted: then only <see cref="SourceFrames"/> is known, not which of them were used.
    /// </summary>
    public IReadOnlyList<SourceFrame>? Frames { get; private set; }

    public void SetSourceFrames(IEnumerable<string> paths, StackRecipe? recipe = null, IReadOnlyList<SourceFrame>? frames = null)
    {
        SourceFrames = paths.ToList();
        Recipe = recipe;
        Frames = frames;
    }
}

/// <summary>The user's choices for combining frames.</summary>
public sealed record StackRecipe(
    IReadOnlyList<string> Darks,
    IReadOnlyList<string> Flats,
    float RejectionSigma = 3.0f,
    bool SkipBadFrames = true,
    bool ReduceGradient = true);
