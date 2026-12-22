namespace AstroCounter.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;
using AstroCounter.Core.Models;
using AstroCounter.Core.Processing;
using SkiaSharp;

/// <summary>What the panel beside the map shows.</summary>
public enum SkyTab { Photos, Layers, Count, Export }

/// <summary>What the photo page needs from the rest of the app. The page itself is <see cref="PhotoViewModel"/>.</summary>
public partial class MainViewModel
{
    /// <summary>The same lower limit everywhere; the sensitivity filters afterwards without looking for stars again.</summary>
    internal static readonly TilingConfig CountConfig = new(DefaultConfidenceThreshold: 0.25f, MinConfidence: 0.02f);

    private PhotoViewModel? _photo;
    private AppPage _pageBehindPhoto = AppPage.Photos;
    private bool _mapLightIsStale, _mapFilterIsStale, _mapCountIsStale;

    public PhotoViewModel Photo => _photo ??= new PhotoViewModel(this);
    public bool IsPhotoPage => _page == AppPage.Photo;
    private AppPage MenuPage => _page == AppPage.Photo ? _pageBehindPhoto : _page;

    private ICommand? _openPhotoCommand, _openPanelCommand;
    /// <summary>Opens the photo of a card.</summary>
    public ICommand OpenPhotoCommand => _openPhotoCommand ??= new RelayCommand(
        p =>
        {
            var photo = ((PhotoCard)p!).Photo;
            if (IsPhotosPage && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) SelectPhoto(photo, several: true);
            else OpenPhoto(photo);
        },
        p => p is PhotoCard { IsMissing: false });
    /// <summary>Opens a photo of the map.</summary>
    public ICommand OpenPanelCommand => _openPanelCommand ??= new RelayCommand(p => OpenPhoto((MosaicPanel)p!), p => p is MosaicPanel);

    public void OpenPhoto(MosaicPanel panel)
    {
        if (Library.Find(panel) is { } photo) OpenPhoto(photo);
    }

    public void OpenPhoto(PhotoItem photo, PhotoStep step = PhotoStep.Light)
    {
        if (photo.IsMissing) return;
        ShowPhotoPage();
        Photo.Open(photo, step);
    }

    /// <summary>Opens the photo page for combining frames into a new photo.</summary>
    public void OpenStacking(IReadOnlyList<string> frames)
    {
        ShowPhotoPage();
        Photo.OpenNewStack(frames);
    }

    private void ShowPhotoPage()
    {
        if (_page != AppPage.Photo) _pageBehindPhoto = _page;
        Page = AppPage.Photo;
    }

    /// <summary>Goes back to where the photo was opened from. The map kept its position and zoom.</summary>
    public void LeavePhoto() => Page = _pageBehindPhoto;

    /// <summary>The map is not redrawn while another page is shown; what changed meanwhile is made up for here.</summary>
    private void OnPageChanged(AppPage before)
    {
        if (before == AppPage.Photo) _photo?.Leave();
        if (_page != AppPage.Sky) return;
        // The selection may have changed in My photos.
        RequestInvalidateOverlay?.Invoke();
        if (_mapLightIsStale) ScheduleMosaicDisplayRefresh(immediate: true);
        if (_mapCountIsStale && MosaicProject.Count > 0 && !_isBatchImporting) _ = ExecuteAnalyzeAsync(_methodChanged ? CountReuse.Current : CountReuse.All);
        else if (_mapFilterIsStale) ApplyLiveFilter();
        _mapLightIsStale = _mapFilterIsStale = _mapCountIsStale = _methodChanged = false;
    }

    /// <summary>Returns the photo as its file is now, or null when that is gone or cannot be read.</summary>
    internal async Task<PhotoItem?> CheckFileAsync(PhotoItem photo)
    {
        if (!Library.IsOnMap(photo)) await ReadOffMapAsync(photo);
        else if (await Task.Run(() => FileStamp.Of(photo.FilePath)) is var stamp && (stamp == null || stamp == photo.Stamp == photo.IsChanged))
        {
            await RunInTurnAsync(() => ReadLibraryPhotosAsync([photo], renew: []));
        }

        return Library.Photos.FirstOrDefault(p => p.Id == photo.Id && !p.IsMissing);
    }

    // ---------------------------------------------------------------- the panel beside the map

    private SkyTab _skyTab = SkyTab.Photos;
    private bool _isSkyPanelOpen = true;
    private ICommand? _toggleSkyPanelCommand;

    public bool IsSkyPanelOpen { get => _isSkyPanelOpen; set { if (SetProperty(ref _isSkyPanelOpen, value)) OnPropertyChanged(nameof(ShownLayers)); } }
    /// <summary>Only the signs of the menu are shown, to leave more room for the page.</summary>
    public bool IsMenuNarrow { get => _isMenuNarrow; set { if (SetProperty(ref _isMenuNarrow, value)) { OnPropertyChanged(nameof(IsMenuWide)); OnPropertyChanged(nameof(L_MenuSize)); OnPropertyChanged(nameof(L_TipMenu)); } } }
    public bool IsMenuWide => !_isMenuNarrow;
    private bool _isMenuNarrow;
    private ICommand? _toggleMenuCommand;
    public ICommand ToggleMenuCommand => _toggleMenuCommand ??= new RelayCommand(() => IsMenuNarrow = !IsMenuNarrow);
    public string L_MenuSize => IsMenuNarrow ? (IsTurkish ? "Menüyü genişlet" : "Widen the menu") : (IsTurkish ? "Menüyü daralt" : "Narrow the menu");
    public string L_TipStart => L_PageStart + " (Ctrl+1)";
    public string L_TipPhotos => L_PagePhotos + " (Ctrl+2)";
    public string L_TipSky => L_PageSky + " (Ctrl+3)";
    public string L_TipLogbook => L_PageLogbook + " (Ctrl+4)";
    public string L_TipLearn => L_PageLearn + " (Ctrl+5, F1)";
    public string L_TipMenu => L_MenuSize + " (Ctrl+M)";
    public ICommand ToggleSkyPanelCommand => _toggleSkyPanelCommand ??= new RelayCommand(() => IsSkyPanelOpen = !IsSkyPanelOpen);

    public SkyTab SkyTab
    {
        get => _skyTab;
        set
        {
            if (!SetProperty(ref _skyTab, value)) return;
            OnPropertyChanged(nameof(IsSkyPhotosTab));
            OnPropertyChanged(nameof(IsSkyLayersTab));
            OnPropertyChanged(nameof(IsSkyCountTab));
            OnPropertyChanged(nameof(IsSkyExportTab));
            OnPropertyChanged(nameof(ShownLayers));
            if (value != SkyTab.Count) Tool = ScanTool.Pan;
            if (value != SkyTab.Export) return;
            SyncDefaultCustomDimensions();
            RefreshExportPreviewProperties();
        }
    }

    public bool IsSkyPhotosTab { get => _skyTab == SkyTab.Photos; set { if (value) SkyTab = SkyTab.Photos; } }
    public bool IsSkyLayersTab { get => _skyTab == SkyTab.Layers; set { if (value) SkyTab = SkyTab.Layers; } }
    public bool IsSkyCountTab { get => _skyTab == SkyTab.Count; set { if (value) SkyTab = SkyTab.Count; } }
    public bool IsSkyExportTab { get => _skyTab == SkyTab.Export; set { if (value) SkyTab = SkyTab.Export; } }

    public void OpenSkyTab(SkyTab tab)
    {
        SkyTab = tab;
        IsSkyPanelOpen = true;
    }

    public string L_SkyTabPhotos => IsTurkish ? "Fotoğraflar" : "Photos";
    public string L_SkyTabLayers => IsTurkish ? "Katmanlar" : "Layers";
    public string L_SkyTabCount => IsTurkish ? "Sayım" : "Count";
    public string L_SkyTabExport => IsTurkish ? "Kaydet" : "Save";
    public string L_SkyPanel => IsTurkish ? "Yan paneli aç/kapat (Ctrl+B)" : "Show or hide the side panel (Ctrl+B)";
    public string L_OpenPhoto => IsTurkish ? "Aç" : "Open";
    public string L_OpenPhotoToolTip => IsTurkish
        ? "Fotoğrafı kendi ekranında açar: ışık, yer, cisimler, sayım, paylaşma"
        : "Opens the photo on its own page: light, place, objects, count, sharing";

    // ---------------------------------------------------------------- place

    /// <summary>Looks for a photo's place in the sky and notes how far the search came.</summary>
    private async Task<bool> SearchPlaceAsync(MosaicPanel panel, CancellationToken token)
    {
        panel.PlaceSearch = PlaceSearch.Running;
        bool found = await FindPlaceAsync(panel, token);
        if (!found && !panel.IsSolved)
        {
            found = await AlignToNeighborsAsync(panel, MosaicProject.Panels.Where(p => p != panel && p.IsSolved && p.Wcs != null).ToList());
        }

        token.ThrowIfCancellationRequested();
        panel.PlaceSearch = PlaceSearch.Finished;
        return found;
    }

    /// <summary>Looks for the place of one photo, without putting it on the map.</summary>
    public Task FindPlaceOfAsync(PhotoItem photo) => BlockedByExport() ? Task.CompletedTask
        : photo.IsChanged ? ProcessAgainAsync([photo], findPlace: true) : RunInTurnAsync(async () =>
    {
        if (!Library.Photos.Contains(photo) || photo.IsMissing) return;
        var token = BeginReading(B_Placing);
        StatusMessage = IsTurkish ? $"'{photo.Name}' gökyüzünde aranıyor…" : $"Looking for '{photo.Name}' in the sky…";
        bool found = false;
        try
        {
            found = await SearchPlaceAsync(photo.Panel, token);
        }
        catch (OperationCanceledException)
        {
            // The user emptied the map meanwhile.
        }
        finally
        {
            EndReading();
        }

        if (token.IsCancellationRequested) return;
        if (found && Library.IsOnMap(photo))
        {
            CurrentWcs = ResolveCanvasWcs();
            SolvedCoordinatesText = SolvedCenterText();
            await MosaicProject.UpdatePanelEdgeOverlapsAsync(CurrentWcs);
            RefreshMosaicProperties();
            if (IsSkyPage) await ExecuteAnalyzeAsync();
            else _mapCountIsStale = true;
        }

        StatusMessage = found
            ? (IsTurkish ? $"'{photo.Name}' için gökyüzündeki yer bulundu." : $"Found the place of '{photo.Name}' in the sky.")
            : photo.Panel.IsSolved
                ? (IsTurkish ? $"'{photo.Name}' için yeni bir yer bulunamadı; önceki duruyor." : $"No new place found for '{photo.Name}'; the earlier one is kept.")
                : (IsTurkish ? $"'{photo.Name}' için gökyüzündeki yer bulunamadı." : $"The place of '{photo.Name}' was not found.");
        ShowDone(photo, StatusMessage, PhotoStep.Place, isWarning: !found);
        RefreshPhotoCards();
    }, photoCount: 1);

    // ---------------------------------------------------------------- count

    /// <summary>Whether the stars of a photo were counted with the method that is chosen now.</summary>
    internal bool IsCountCurrent(MosaicPanel panel) =>
        panel.CountedStars != null && panel.CountedStarsKey == MosaicStarCounter.CountKey(_selectedEngineMode, CountConfig, panel.FilePath, _customModel);

    /// <summary>Photos that are only in the list get their saved count when they are opened.</summary>
    internal Task LoadSavedCountOfAsync(PhotoItem photo) => LoadSavedCountAsync(photo);

    /// <summary>
    /// Counts the stars of one photo; null when that did not work, or when the photo was started anew because its file
    /// had changed. The map uses the same count.
    /// </summary>
    internal async Task<DetectionResult?> CountStarsOfAsync(PhotoItem photo)
    {
        if (photo.IsChanged)
        {
            await ProcessAgainAsync([photo], count: true);
            return null;
        }

        DetectionResult? result = null;
        await RunInTurnAsync(async () => result = await CountStarsCoreAsync(photo), photoCount: 1);
        return result;
    }

    private async Task<DetectionResult?> CountStarsCoreAsync(PhotoItem photo)
    {
        if (!Library.Photos.Contains(photo) || photo.IsMissing) return null;
        if (_engine == null) InitializeEngine();
        if (_engine is not { } engine) return null;
        engine.Mode = _selectedEngineMode;
        string key = MosaicStarCounter.CountKey(engine.Mode, CountConfig, photo.FilePath, _customModel);
        var token = BeginReading(B_Counting);
        StatusMessage = IsTurkish ? $"'{photo.Name}' yıldızları sayılıyor…" : $"Counting the stars of '{photo.Name}'…";
        DetectionResult result;
        try
        {
            result = await engine.ProcessImageAsync(photo.FilePath!, CountConfig,
                new Progress<float>(done => { if (IsLoading) ProgressValue = done * 100.0; }), token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            EndReading();
        }

        KeepCount(photo.Panel, result, key);
        if (Library.IsOnMap(photo))
        {
            // The map shows the new count too: at once, or when it comes into view.
            if (IsSkyPage) await ExecuteAnalyzeAsync();
            else _mapCountIsStale = true;
        }

        StatusMessage = IsTurkish ? $"'{photo.Name}' yıldızları sayıldı." : $"Counted the stars of '{photo.Name}'.";
        return result;
    }

    private static void KeepCount(MosaicPanel panel, DetectionResult result, string key)
    {
        panel.CountedStars = result.AllObjects;
        panel.CountedStarsKey = key;
        panel.CountedNoise = result.NoisePeakSnrs;
        panel.DetectedStars ??= result.AllObjects;
        panel.AutoConfidenceThreshold = result.RecommendedConfidence;
    }

    // ---------------------------------------------------------------- light

    /// <summary>Gives the photos on the map the light settings of this one.</summary>
    internal async Task ApplyLightToMapAsync(MosaicPanel from)
    {
        var others = MosaicProject.Panels.Where(p => p != from).ToList();
        foreach (var p in others)
        {
            p.Look = from.Look;
        }

        StatusMessage = IsTurkish
            ? $"Işık ayarı haritadaki {others.Count} fotoğrafa daha uygulandı."
            : $"The light settings were applied to {others.Count} more photos on the map.";
        foreach (var p in others)
        {
            if (Library.Find(p) is { } photo && p.DisplayBaseSkiaBitmap is SKBitmap picture) await RenewThumbnailAsync(photo, picture);
        }
    }

    /// <summary>The small picture in the list shows the light settings too.</summary>
    internal async Task RenewThumbnailAsync(PhotoItem photo, SKBitmap picture)
    {
        var look = photo.Panel.Look;
        photo.Thumbnail = await Task.Run(() => MakeThumbnail(picture, look));
        RefreshPhotoCards();
    }

    private static byte[] MakeThumbnail(SKBitmap picture, PhotoLook look)
    {
        if (look.IsOriginal) return Thumbnail.Make(picture);
        using var shown = look.Apply(picture);
        return Thumbnail.Make(shown);
    }

    // ---------------------------------------------------------------- combined frames

    /// <summary>
    /// Takes the result of combining frames into the list. Frames combined again renew their photo: the light
    /// settings stay, and if it was on the map it goes back there once its place is found.
    /// </summary>
    public async Task<PhotoItem?> TakeStackAsync(
        string? renewId, string path, IReadOnlyList<string> frames, StackRecipe recipe, IReadOnlyList<SourceFrame>? outcome = null)
    {
        PhotoItem? made = null;
        bool wasOnMap = false;
        await RunInTurnAsync(async () =>
        {
            if (await Task.Run(() => ReadSmall(path)) is not { } read)
            {
                StatusMessage = IsTurkish ? "Birleştirme sonucu okunamadı." : "The combined photo could not be read.";
                return;
            }

            var old = (renewId == null ? null : Library.Photos.FirstOrDefault(p => p.Id == renewId)) ?? Library.Find(path);
            var panel = new MosaicPanel(old?.Id ?? Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(path),
                read.Width, read.Height, MosaicPanel.PlaceholderWcs(read.Width, read.Height), path);
            panel.PropertyChanged += OnMosaicPanelPropertyChanged;
            if (old == null)
            {
                made = Library.Add(panel, onMap: false);
            }
            else
            {
                wasOnMap = Library.IsOnMap(old);
                if (wasOnMap) TakeAway([old], fromLibrary: false, quietly: true);
                SavedPhoto.Capture(old, layer: 0).ApplySettings(panel);
                old.Panel.PropertyChanged -= OnMosaicPanelPropertyChanged;
                made = Library.Renew(old, panel);
            }

            made.SetSourceFrames(frames, recipe, outcome);
            made.Thumbnail = read.Thumbnail;
            RefreshPhotoCards();
            StatusMessage = IsTurkish
                ? $"Birleştirme bitti: '{made.Name}' Fotoğraflarım'da."
                : $"Frames combined: '{made.Name}' is in My photos.";
        });

        if (made != null && wasOnMap) _ = PlaceOnMapAsync([made]);
        return made;
    }
}
