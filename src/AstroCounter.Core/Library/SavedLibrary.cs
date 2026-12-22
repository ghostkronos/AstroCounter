namespace AstroCounter.Core.Library;

using System.Text.Json;
using System.Text.Json.Serialization;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Inference;

/// <summary>Everything that is kept between two runs of the app, except star counts (see <see cref="LibraryStore"/>).</summary>
public sealed record SavedLibrary(IReadOnlyList<SavedPhoto> Photos, SavedSettings Settings)
{
    public const int CurrentVersion = 1;
    public int Version { get; init; } = CurrentVersion;

    public static SavedLibrary Capture(PhotoLibrary library, SavedSettings settings) =>
        new(library.Photos.Select(p => SavedPhoto.Capture(p, library.Map.IndexOf(p.Panel))).ToList(), settings);

    /// <summary>Cheap: positions are compared by reference, since they never change once created.</summary>
    public bool SameAs(SavedLibrary? other) =>
        other != null && Settings == other.Settings && Photos.SequenceEqual(other.Photos);
}

public sealed record SavedSettings(
    bool Turkish = false,
    bool FeatheredBlending = true,
    bool SphereView = false,
    bool HarmonizeSkyTone = true,
    DetectionEngineMode Engine = DetectionEngineMode.HybridFusion,
    AppPage Page = AppPage.Start);

/// <summary>The pages of the menu, and the photo page, which opens from them. The last one of the menu opens again at the next start.</summary>
public enum AppPage { Start, Photos, Sky, Learn, Photo }

/// <summary>One photo as it is written to disk. <see cref="Wcs"/> is null while the place is unknown.</summary>
public sealed record SavedPhoto(
    string Id,
    string Name,
    string? Path,
    int Width,
    int Height,
    IReadOnlyList<string> SourceFrames,
    bool OnMap,
    int Layer,
    WcsMatrix? Wcs,
    string? TargetName,
    string? EstimatedTarget,
    PlaceSearch PlaceSearch,
    double Opacity,
    bool IsVisible,
    double Brightness,
    double Exposure,
    double Contrast,
    bool AutoBrightness,
    bool Feathered,
    double FeatherFraction,
    float Confidence,
    float AutoConfidence,
    bool IsAutoConfidence,
    FileStamp? Stamp,
    StackRecipe? Recipe = null,
    IReadOnlyList<SourceFrame>? Frames = null)
{
    public static SavedPhoto Capture(PhotoItem photo, int layer)
    {
        var p = photo.Panel;
        return new SavedPhoto(
            p.Id, p.Name, p.FilePath, p.Width, p.Height, photo.SourceFrames,
            OnMap: layer >= 0 || (photo.IsMissing && photo.OnMapWhenFound),
            Layer: layer >= 0 ? layer : photo.LayerWhenFound,
            p.IsSolved ? p.Wcs : null,
            p.IsSolved ? p.TargetName : null,
            p.EstimatedTarget,
            // A search that is cut off by closing the app has to be done again.
            p.PlaceSearch == PlaceSearch.Running ? PlaceSearch.NotStarted : p.PlaceSearch,
            p.Opacity, p.IsVisible, p.Brightness, p.Exposure, p.Contrast, p.IsAutoBrightnessEnabled,
            p.UseFeatheredBlending, p.FeatherFraction,
            p.ConfidenceThreshold, p.AutoConfidenceThreshold, p.IsAutoConfidenceEnabled,
            photo.Stamp,
            photo.Recipe,
            photo.Frames);
    }

    public PhotoItem CreatePhoto()
    {
        var panel = new MosaicPanel(Id, Name, Width, Height, Wcs ?? MosaicPanel.PlaceholderWcs(Width, Height), Path, TargetName)
        {
            EstimatedTarget = EstimatedTarget,
            PlaceSearch = PlaceSearch,
        };
        ApplySettings(panel);
        var photo = new PhotoItem(panel) { Stamp = Stamp, OnMapWhenFound = OnMap, LayerWhenFound = Layer };
        photo.SetSourceFrames(SourceFrames ?? [], Recipe, Frames);
        return photo;
    }

    /// <summary>Applies the user's light and counting settings, not the position.</summary>
    public void ApplySettings(MosaicPanel panel)
    {
        panel.Opacity = Opacity;
        panel.IsVisible = IsVisible;
        panel.Brightness = Brightness;
        panel.Exposure = Exposure;
        panel.Contrast = Contrast;
        panel.IsAutoBrightnessEnabled = AutoBrightness;
        panel.UseFeatheredBlending = Feathered;
        panel.FeatherFraction = FeatherFraction;
        panel.IsAutoConfidenceEnabled = IsAutoConfidence;
        panel.AutoConfidenceThreshold = AutoConfidence;
        panel.ConfidenceThreshold = Confidence;
    }
}

/// <summary>Tells whether a file still is the one the position and the count were made from.</summary>
public sealed record FileStamp(long Length, DateTime ModifiedUtc)
{
    public static FileStamp? Of(string? path)
    {
        try
        {
            var info = string.IsNullOrEmpty(path) ? null : new FileInfo(path);
            return info is { Exists: true } ? new FileStamp(info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>Writes a position so that reading it back gives exactly the same projection, lens correction included.</summary>
internal sealed class WcsJsonConverter : JsonConverter<WcsMatrix>
{
    private sealed record Data(
        double Ra, double Dec, double X, double Y, double Scale, double Rotation, int Width, int Height,
        double K1, double K2, bool Flipped, double[]? Lens, SkyProjection Projection = SkyProjection.Map);

    public override WcsMatrix? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var d = JsonSerializer.Deserialize<Data>(ref reader, options);
        return d == null ? null : new WcsMatrix(
            new CelestialCoordinates(d.Ra, d.Dec), d.X, d.Y, d.Scale, d.Rotation, d.Width, d.Height, d.K1, d.K2,
            d.Lens == null ? null : ThinPlateSplineWarp.FromData(d.Lens), d.Flipped, d.Projection);
    }

    public override void Write(Utf8JsonWriter writer, WcsMatrix w, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, new Data(
            w.CenterCoordinates.RaDegrees, w.CenterCoordinates.DecDegrees, w.ReferencePixelX, w.ReferencePixelY,
            w.PixelScaleArcsec, w.RotationDegrees, w.ImageWidth, w.ImageHeight, w.RadialDistortionK1,
            w.RadialDistortionK2, w.IsFlippedHorizontally, w.SplineWarp?.ToData(), w.Projection), options);
}
