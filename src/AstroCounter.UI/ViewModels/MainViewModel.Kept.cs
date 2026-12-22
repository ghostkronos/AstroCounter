namespace AstroCounter.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;
using SkiaSharp;

/// <summary>
/// What was worked out once stays as it is until the user asks for it again: places, counts, and what was made from
/// them for the map. When something no longer fits, the user is told and decides.
/// </summary>
public partial class MainViewModel
{
    private (string Key, LibraryStore.MapCount Count)? _mapCountToSave;
    private (string Key, LibraryStore.MapPicture Picture)? _mapPictureToSave;
    private bool _showsSavedCount;
    /// <summary>The method was changed while the map was not in view; its photos are counted the new way when it is.</summary>
    private bool _methodChanged;

    private string B_Opening => IsTurkish ? "Kayıtlı sonuçlar açılıyor" : "Opening saved results";
    private string B_Merging => IsTurkish ? "Ortak yıldızlar eşleştiriliyor" : "Matching shared stars";
    private string SavedCountText => IsTurkish ? "Kayıtlı sayım" : "Saved count";

    // ---------------------------------------------------------------- the map as it was

    private bool UsesKeptCount(MosaicPanel panel, CountReuse reuse) =>
        panel.CountedStars != null && (reuse == CountReuse.All || (reuse == CountReuse.Current && IsCountCurrent(panel)));

    private async Task<LibraryStore.MapCount?> LoadMapCountAsync(WcsMatrix? canvas, EquirectangularProjection? projection)
    {
        if (_store is not { } store) return null;
        var panels = MosaicProject.Panels.ToList();
        return await Task.Run(() => MapKey.ForCount(panels, canvas, projection) is { } key ? store.LoadMapCount(key) : null);
    }

    /// <summary>Written with the next save, not at once: the user may be changing one thing after another.</summary>
    private async Task KeepMapCountAsync(LibraryStore.MapCount count, WcsMatrix? canvas, EquirectangularProjection? projection)
    {
        if (_store is not { CanSave: true }) return;
        var panels = MosaicProject.Panels.ToList();
        if (await Task.Run(() => MapKey.ForCount(panels, canvas, projection)) is { } key) _mapCountToSave = (key, count);
    }

    /// <summary>Null when the picture cannot be kept, as when nothing is known about a file.</summary>
    private string? MapPictureKey(IReadOnlyList<MosaicPanel> drawn, EquirectangularProjection? projection) => MapKey.ForPicture(
        drawn.Select(p => (p, Library.Find(p) is { } photo ? DrawnFrom(photo) : null)).ToList(),
        projection, _isHarmonizeSkyToneEnabled, MosaicProject.UseFeatheredBlending);

    /// <summary>A changed file is drawn as it is now, unless it no longer fits; then the small copy of the old one is.</summary>
    private static FileStamp? DrawnFrom(PhotoItem photo) =>
        !photo.IsChanged ? photo.Stamp
        : photo.HasOtherSize ? photo.Stamp is { } old ? old with { Length = -old.Length } : null
        : FileStamp.Of(photo.FilePath);

    private void KeepMapPicture(string key, SKBitmap picture)
    {
        if (_store is not { CanSave: true }) return;
        var pixels = new byte[picture.Width * picture.Height * 4];
        for (int y = 0; y < picture.Height; y++)
        {
            Marshal.Copy(picture.GetPixels() + (y * picture.RowBytes), pixels, y * picture.Width * 4, picture.Width * 4);
        }

        _mapPictureToSave = (key, new LibraryStore.MapPicture(picture.Width, picture.Height, pixels));
    }

    private static BitmapSource ToWpfBitmap(LibraryStore.MapPicture picture)
    {
        using var bitmap = new SKBitmap(picture.Width, picture.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (int y = 0; y < picture.Height; y++)
        {
            Marshal.Copy(picture.Pixels, y * picture.Width * 4, bitmap.GetPixels() + (y * bitmap.RowBytes), picture.Width * 4);
        }

        return ConvertToWpfBitmap(bitmap);
    }

    /// <summary>Shows the map as it was last drawn, before the photos themselves have been read.</summary>
    private async Task ShowSavedMapPictureAsync()
    {
        if (_store is not { } store || MosaicCompositeBitmap != null) return;
        var projection = EquirectangularProjection.CreateForPanels(MosaicProject.Panels, CurrentWcs, targetMaxDim: 3200);
        var drawn = MosaicProject.Panels.Where(p => p is { IsVisible: true, IsSolved: true, Wcs: not null }).ToList();
        if (MapPictureKey(drawn, projection) is not { } key) return;
        var picture = await Task.Run(() => store.LoadMapPicture(key) is { } kept ? ToWpfBitmap(kept) : null);
        if (picture == null || MosaicCompositeBitmap != null) return;
        ActiveEquirectangularProjection = projection;
        MosaicCompositeBitmap = picture;
        MosaicTextureRevision++;
        RequestInvalidateOverlay?.Invoke();
    }

    /// <summary>What was worked out for the map since the last save.</summary>
    private Action<LibraryStore>? TakeMapToSave()
    {
        var (count, picture) = (_mapCountToSave, _mapPictureToSave);
        (_mapCountToSave, _mapPictureToSave) = (null, null);
        if (count == null && picture == null) return null;
        return store =>
        {
            if (count is var (countKey, stars)) store.KeepMapCount(countKey, stars);
            if (picture is var (pictureKey, pixels)) store.KeepMapPicture(pictureKey, pixels);
        };
    }

    // ---------------------------------------------------------------- what no longer fits

    private IEnumerable<PhotoItem> ChangedPhotos => Library.Photos.Where(p => p is { IsChanged: true, IsMissing: false });
    private int OutdatedCounts => MosaicProject.Panels.Count(p => p.CountedStars != null && !IsCountCurrent(p));
    public bool HasChangedPhotos => ChangedPhotos.Any();
    public bool HasOutdatedCounts => !IsLoading && OutdatedCounts > 0;

    public string ChangedPhotosText
    {
        get
        {
            var names = ChangedPhotos.Select(p => p.Name).ToList();
            string list = string.Join(", ", names.Take(3)) + (names.Count > 3 ? " …" : "");
            return IsTurkish
                ? $"{names.Count} fotoğrafın dosyası sonradan değişmiş: {list}. Yeri ve yıldız sayısı eski dosyaya ait. Yeniden işlerseniz yeni sonuçlar saklanır."
                : $"The file of {names.Count} photo(s) has changed since: {list}. Place and star count belong to the old file. Process them again to keep new results.";
        }
    }

    public string OutdatedCountsText => IsTurkish
        ? $"{OutdatedCounts} fotoğrafın sayımı güncel değil: başka bir yöntemle ya da programın eski bir sürümüyle yapılmış. İsterseniz yeniden sayabilirsiniz."
        : $"The count of {OutdatedCounts} photo(s) is out of date: it was made with another method or an older version of the app. You can count again if you like.";
    public string L_ProcessAgain => IsTurkish ? "Yeniden işle" : "Process again";
    public string L_CountAgain => IsTurkish ? "Yeniden say" : "Count again";
    public string L_CountAllAgain => IsTurkish ? "Tüm yıldızları yeniden say" : "Count all stars again";
    public string L_CountAllAgainToolTip => IsTurkish
        ? "Haritadaki bütün fotoğraflarda yıldızları baştan arar. Bitince yeni sayım eskisinin yerine saklanır."
        : "Looks for the stars in all photos of the map from scratch. The new count then replaces the old one.";

    private ICommand? _processChangedCommand, _countOutdatedCommand;
    public ICommand ProcessChangedCommand => _processChangedCommand ??= new RelayCommand(
        () => _ = ProcessAgainAsync(ChangedPhotos.ToList()), () => HasChangedPhotos && !_isBatchImporting && !IsExporting);
    public ICommand CountOutdatedCommand => _countOutdatedCommand ??= new RelayCommand(
        () => _ = ExecuteAnalyzeAsync(CountReuse.Current), () => HasOutdatedCounts && !_isBatchImporting && !IsExporting);

    private void RefreshKeptState()
    {
        OnPropertyChanged(nameof(HasChangedPhotos));
        OnPropertyChanged(nameof(ChangedPhotosText));
        OnPropertyChanged(nameof(HasOutdatedCounts));
        OnPropertyChanged(nameof(OutdatedCountsText));
        CommandManager.InvalidateRequerySuggested();
    }

    // ---------------------------------------------------------------- again, because the user asked

    /// <summary>Counts every photo of the map from scratch.</summary>
    private async Task CountMapAgainAsync()
    {
        await RenewChangedOnMapAsync();
        await ExecuteAnalyzeAsync(CountReuse.None);
    }

    /// <summary>A place or a count that is found now belongs to the file as it is now, so the photo starts anew.</summary>
    private Task RenewChangedOnMapAsync()
    {
        var changed = ChangedPhotos.Where(Library.IsOnMap).ToHashSet();
        return changed.Count == 0 ? Task.CompletedTask : RunInTurnAsync(() => ReadLibraryPhotosAsync(changed.ToList(), changed));
    }

    /// <summary>
    /// Processes photos whose file has changed: what was known about the old file is given up, and its place is looked
    /// for and its stars are counted again where that had been done before.
    /// </summary>
    /// <param name="photos">Those whose file has not changed are left alone.</param>
    /// <param name="findPlace">Look for the place even if that was never done.</param>
    /// <param name="count">Count even if that was never done.</param>
    internal Task ProcessAgainAsync(IReadOnlyList<PhotoItem> photos, bool findPlace = false, bool count = false) =>
        BlockedByExport() ? Task.CompletedTask : RunInTurnAsync(() => ProcessAgainCoreAsync(photos, findPlace, count), photos.Count);

    private async Task ProcessAgainCoreAsync(IReadOnlyList<PhotoItem> photos, bool findPlace, bool count)
    {
        var changed = photos.Where(p => p is { IsChanged: true, IsMissing: false } && Library.Photos.Contains(p)).ToList();
        var onMap = changed.Where(Library.IsOnMap).ToList();
        if (onMap.Count > 0) await ReadLibraryPhotosAsync(onMap, [.. onMap]);

        foreach (var old in changed.Except(onMap))
        {
            bool searches = findPlace || old.Panel.PlaceSearch == PlaceSearch.Finished || old.Panel.IsSolved;
            await LoadSavedCountAsync(old);
            bool counts = count || old.Panel.CountedStars != null;
            if (await ReadOffMapAsync(old, renew: true) is not { } photo) continue;
            if (searches)
            {
                var token = BeginReading(B_Placing);
                StatusMessage = IsTurkish ? $"'{photo.Name}' gökyüzünde aranıyor…" : $"Looking for '{photo.Name}' in the sky…";
                try
                {
                    await SearchPlaceAsync(photo.Panel, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                finally
                {
                    EndReading();
                }
            }

            if (counts) await CountStarsCoreAsync(photo);
        }

        RefreshPhotoCards();
        RefreshKeptState();
        if (changed.Count == 0) return;
        if (_photo?.Item is { } open && changed.Exists(p => p.Id == open.Id)) _photo.OnResultsChanged();
        StatusMessage = changed.Count == 1
            ? (IsTurkish ? $"'{changed[0].Name}' yeniden işlendi; yeni sonuçlar saklandı." : $"'{changed[0].Name}' was processed again; the new results are kept.")
            : (IsTurkish ? $"{changed.Count} fotoğraf yeniden işlendi; yeni sonuçlar saklandı." : $"{changed.Count} photos were processed again; the new results are kept.");
    }

    /// <summary>A map cannot be saved with a photo that no longer has the size its place was found for.</summary>
    private bool BlockedByChangedSize()
    {
        var odd = MosaicProject.Panels.Where(p => p.IsVisible).Select(Library.Find).OfType<PhotoItem>().Where(p => p.HasOtherSize).ToList();
        if (odd.Count == 0) return false;
        string text = StatusMessage = IsTurkish
            ? $"Harita kaydedilmedi: '{odd[0].Name}' dosyası değişmiş ve boyutu artık farklı. Önce yeniden işleyin."
            : $"The map was not saved: the file of '{odd[0].Name}' has changed and now has another size. Process it again first.";
        Show(NoticeWith(text, "\uE783", 20, "", L_ProcessAgain, () => _ = ProcessAgainAsync(odd), () => odd.Exists(p => p.HasOtherSize && Library.IsOnMap(p)), isWarning: true));
        return true;
    }
}
