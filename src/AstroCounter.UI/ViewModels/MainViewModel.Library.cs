namespace AstroCounter.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;
using AstroCounter.Core.Models;
using Microsoft.Win32;

/// <summary>Keeps the library between two runs: opening it, saving it by itself, and finding moved files.</summary>
public partial class MainViewModel
{
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(2);

    private LibraryStore? _store;
    private DispatcherTimer? _saveTimer;
    private SavedLibrary? _lastSaved;
    private Task _saving = Task.CompletedTask;
    private bool _saveFailed;

    /// <summary>Brings back the photos of the last run and starts saving. Call once, before anything is loaded.</summary>
    public async Task OpenLibraryAsync(string folder)
    {
        if (_store != null) return;
        _store = new LibraryStore(folder);
        var (state, saved) = _store.Load();

        if (saved != null)
        {
            ApplySavedSettings(saved.Settings);
            var photos = saved.Photos.Select(p => p.CreatePhoto()).ToList();
            foreach (var photo in photos) photo.Panel.PropertyChanged += OnMosaicPanelPropertyChanged;
            Library.Restore(photos);
            foreach (var photo in photos) photo.Thumbnail = await Task.Run(() => _store.LoadThumbnail(photo.Id));
        }

        if (_store.CanSave)
        {
            // After a damaged save the good state is written again at once.
            _lastSaved = state is LibraryLoadState.Loaded or LibraryLoadState.Empty ? CaptureLibrary() : null;
            _saveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = SaveInterval };
            _saveTimer.Tick += (_, _) => SaveIfChanged();
            _saveTimer.Start();
        }

        if (Library.Photos.Count > 0)
        {
            await MosaicProject.UpdatePanelEdgeOverlapsAsync(CurrentWcs);
            RefreshMosaicProperties();
            await RunInTurnAsync(() => ReadLibraryPhotosAsync(Library.Photos.ToList(), changed: []));
            _ = RunInTurnAsync(ReadOffMapPhotosAsync);
        }

        string? notice = state switch
        {
            LibraryLoadState.LoadedFromBackup => IsTurkish
                ? "Son kayıt bozuktu; bir önceki kayıt açıldı."
                : "The last save was damaged; the one before it was opened.",
            LibraryLoadState.Damaged => IsTurkish
                ? "Kayıtlı fotoğraf listesi okunamadı. Bozuk dosya silinmedi, kenara ayrıldı; fotoğraflarınız yerinde duruyor."
                : "The saved photo list could not be read. The damaged file was set aside, not deleted; your photos are untouched.",
            LibraryLoadState.InUse => IsTurkish
                ? "AstroCounter zaten açık ya da kayıt klasörüne yazılamıyor. Bu penceredeki çalışmalar kaydedilmeyecek."
                : "AstroCounter is already open, or its folder cannot be written. Work in this window will not be saved.",
            LibraryLoadState.TooNew => IsTurkish
                ? "Fotoğraf listeniz daha yeni bir AstroCounter ile kaydedilmiş. Ona dokunulmadı; bu penceredeki çalışmalar kaydedilmeyecek."
                : "Your photo list was saved by a newer AstroCounter. It was left alone; work in this window will not be saved.",
            _ => null
        };
        if (notice != null) StatusMessage = notice;
    }

    private void ApplySavedSettings(SavedSettings settings)
    {
        if (settings.Turkish != IsTurkish) ExecuteToggleLanguage();
        MosaicProject.UseFeatheredBlending = settings.FeatheredBlending;
        _isHarmonizeSkyToneEnabled = settings.HarmonizeSkyTone;
        SelectedEngineMode = settings.Engine;
        IsSphereModeActive = settings.SphereView;
        Page = settings.Page;
        OnPropertyChanged(string.Empty);
    }

    private SavedLibrary CaptureLibrary() => SavedLibrary.Capture(Library, new SavedSettings(
        IsTurkish, MosaicProject.UseFeatheredBlending, IsSphereModeActive, _isHarmonizeSkyToneEnabled, SelectedEngineMode, MenuPage));

    private List<LibraryStore.PhotoCount> CaptureCounts() => Library.Photos
        .Where(p => p.Panel is { CountedStars: not null, CountedStarsKey: not null } && p.Stamp != null)
        .Select(p => new LibraryStore.PhotoCount(p.Id, p.Panel.CountedStarsKey!, p.Stamp!, p.Panel.CountedStars!))
        .ToList();

    private List<LibraryStore.PhotoThumbnail> CaptureThumbnails() => Library.Photos
        .Where(p => p.Thumbnail != null)
        .Select(p => new LibraryStore.PhotoThumbnail(p.Id, p.Thumbnail!))
        .ToList();

    private void SaveIfChanged()
    {
        if (_store is not { CanSave: true } store || !_saving.IsCompleted) return;
        var library = CaptureLibrary();
        var counts = CaptureCounts();
        var thumbnails = CaptureThumbnails();
        if (library.SameAs(_lastSaved) && counts.TrueForAll(store.HasCount) && thumbnails.TrueForAll(store.HasThumbnail)) return;
        _saving = SaveAsync(store, library, counts, thumbnails);
    }

    private async Task SaveAsync(LibraryStore store, SavedLibrary library, List<LibraryStore.PhotoCount> counts, List<LibraryStore.PhotoThumbnail> thumbnails)
    {
        try
        {
            await Task.Run(() => store.Save(library, counts, thumbnails));
            _lastSaved = library;
            _saveFailed = false;
        }
        catch (Exception ex)
        {
            // Tried again at the next tick; said once.
            if (!_saveFailed)
            {
                StatusMessage = IsTurkish ? $"Çalışmanız kaydedilemedi: {ex.Message}" : $"Your work could not be saved: {ex.Message}";
            }

            _saveFailed = true;
        }
    }

    /// <summary>Saves what changed since the last tick, at closing.</summary>
    private void CloseLibrary()
    {
        _saveTimer?.Stop();
        if (_store is not { } store) return;
        _store = null;
        var library = CaptureLibrary();
        var counts = CaptureCounts();
        var thumbnails = CaptureThumbnails();
        if (!store.CanSave || (_saving.IsCompleted && library.SameAs(_lastSaved)
            && counts.TrueForAll(store.HasCount) && thumbnails.TrueForAll(store.HasThumbnail)))
        {
            store.Dispose();
            return;
        }

        try
        {
            // Off the UI thread, behind a save that may still be writing.
            Task.Run(() => store.Save(library, counts, thumbnails)).Wait(TimeSpan.FromSeconds(20));
        }
        catch (AggregateException ex)
        {
            System.Windows.MessageBox.Show(
                (IsTurkish ? "Son değişiklikler kaydedilemedi:\n" : "The last changes could not be saved:\n") + ex.InnerException?.Message,
                "AstroCounter");
        }

        store.Dispose();
    }

    /// <summary>
    /// Reads the files of photos that are already in the library. A photo whose file is gone is kept as missing;
    /// one whose file now holds another picture keeps its light settings but loses its position and count.
    /// </summary>
    private async Task ReadLibraryPhotosAsync(IReadOnlyList<PhotoItem> photos, HashSet<PhotoItem> changed)
    {
        _isBatchImporting = true;
        BusyText = B_Reading;
        IsLoading = true;
        ProgressValue = 2.0;
        _importCts?.Dispose();
        _importCts = new CancellationTokenSource();
        var token = _importCts.Token;
        StatusMessage = IsTurkish ? "Fotoğraflarınız açılıyor…" : "Opening your photos…";

        try
        {
            var stamps = await Task.Run(() => photos.Select(p => FileStamp.Of(p.FilePath)).ToList());
            token.ThrowIfCancellationRequested();
            var toRead = new List<PhotoItem>();
            for (int i = 0; i < photos.Count; i++)
            {
                if (stamps[i] == null) Library.MarkMissing(photos[i]);
                else if (stamps[i] != photos[i].Stamp) changed.Add(photos[i]);

                if (stamps[i] != null && Library.IsOnMap(photos[i])) toRead.Add(photos[i]);
            }

            var decoded = await DecodePhotosAsync(toRead.Select(p => p.FilePath!).ToList());
            if (token.IsCancellationRequested)
            {
                foreach (var d in decoded)
                {
                    d.KeptSkBmp?.Dispose();
                    d.ProxySkBmp?.Dispose();
                }

                token.ThrowIfCancellationRequested();
            }

            // The counts of large photos take a while to read as well.
            var wanted = toRead.Where(p => !changed.Contains(p)).Select(p => (p.Id, p.Stamp)).ToList();
            var counts = new System.Collections.Concurrent.ConcurrentDictionary<string, (string Key, IReadOnlyList<AstrophotographyObject> Stars)>();
            if (_store is { } store)
            {
                await Task.Run(() => Parallel.ForEach(wanted, new ParallelOptions { MaxDegreeOfParallelism = 4 }, p =>
                {
                    if (store.LoadCount(p.Id, p.Stamp) is { } count) counts[p.Id] = count;
                }));
            }

            for (int i = 0; i < toRead.Count; i++)
            {
                var (photo, d) = (toRead[i], decoded[i]);
                if (!Library.IsOnMap(photo))
                {
                    // Removed while it was being read.
                    d.ProxySkBmp?.Dispose();
                    continue;
                }

                if (d.WpfPreview == null || d.Width <= 0 || d.Height <= 0)
                {
                    Library.MarkMissing(photo);
                    continue;
                }

                if (changed.Contains(photo) || d.Width != photo.Panel.Width || d.Height != photo.Panel.Height)
                {
                    photo = ReplaceChangedPhoto(photo, d.Width, d.Height);
                }
                else if (counts.TryGetValue(photo.Id, out var count))
                {
                    photo.Panel.CountedStars = count.Stars;
                    photo.Panel.CountedStarsKey = count.Key;
                }

                photo.Thumbnail ??= d.Thumbnail;
                photo.Panel.CachedBitmap = d.WpfPreview;
                photo.Panel.DisplayBaseSkiaBitmap = d.ProxySkBmp;
                photo.Panel.DetectedStars = d.Stars;
                DetectionOverlay.CachePanelBitmap(photo.FilePath, d.WpfPreview);
            }

            if (string.IsNullOrEmpty(SelectedImagePath) && Array.Find(decoded, d => d.WpfPreview != null) is { } first)
            {
                ShowDecodedPhoto(first);
            }
            else if (decoded.Length > 0)
            {
                decoded[0].KeptSkBmp?.Dispose();
            }

            if (MosaicProject.Count == 1) ShowSettingsOf(MosaicProject.Panels[0]);
            await MosaicProject.UpdatePanelEdgeOverlapsAsync(CurrentWcs);
            RefreshMosaicProperties();

            var unsearched = MosaicProject.Panels.Where(p => !p.IsSolved && p.PlaceSearch == PlaceSearch.NotStarted).ToList();
            if (unsearched.Count > 0) await SolveAllPanelsCoreAsync(unsearched);
            token.ThrowIfCancellationRequested();

            CurrentWcs = ResolveCanvasWcs();
            SolvedCoordinatesText = SolvedCenterText();
            await MosaicProject.UpdatePanelEdgeOverlapsAsync(CurrentWcs);
            RefreshMosaicProperties();
            OnPropertyChanged(nameof(CanvasWidth));
            OnPropertyChanged(nameof(CanvasHeight));
            OnPropertyChanged(nameof(IsSingleImageActive));

            if (MosaicProject.Count > 0) await ExecuteAnalyzeAsync();
            else if (!HasMissingPhotos) StatusMessage = LibrarySummary;
            if (HasMissingPhotos) StatusMessage = MissingPhotosText;
        }
        catch (OperationCanceledException)
        {
            // Cleared by the user, who may still undo that.
        }
        catch (Exception ex)
        {
            StatusMessage = IsTurkish ? $"Fotoğraflar açılırken hata: {ex.Message}" : $"Error while opening photos: {ex.Message}";
        }
        finally
        {
            EndPlaceSearch(cancelled: true);
            _isBatchImporting = false;
            IsLoading = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private PhotoItem ReplaceChangedPhoto(PhotoItem old, int width, int height)
    {
        var panel = new MosaicPanel(old.Id, old.Name, width, height, MosaicPanel.PlaceholderWcs(width, height), old.FilePath);
        SavedPhoto.Capture(old, layer: 0).ApplySettings(panel);
        old.Panel.PropertyChanged -= OnMosaicPanelPropertyChanged;
        panel.PropertyChanged += OnMosaicPanelPropertyChanged;
        var photo = Library.Add(panel, onMap: false);
        photo.Thumbnail = null;
        return photo;
    }

    /// <summary>Lets the light and sensitivity controls show the settings of a photo.</summary>
    private void ShowSettingsOf(MosaicPanel panel)
    {
        _displayBrightness = panel.Brightness;
        _displayExposure = panel.Exposure;
        _displayContrast = panel.Contrast;
        _confidenceThreshold = panel.ConfidenceThreshold;
        _isAutoConfidenceEnabled = panel.IsAutoConfidenceEnabled;
        OnPropertyChanged(string.Empty);
    }

    private IEnumerable<PhotoItem> MissingPhotos => Library.Photos.Where(p => p.IsMissing);
    public bool HasMissingPhotos => MissingPhotos.Any();

    public string MissingPhotosText
    {
        get
        {
            var names = MissingPhotos.Select(p => Path.GetFileName(p.FilePath) ?? p.Name).ToList();
            string list = string.Join(", ", names.Take(3)) + (names.Count > 3 ? " …" : "");
            return IsTurkish
                ? $"{names.Count} fotoğrafın dosyası yerinde değil veya açılamıyor: {list}. Taşıdıysanız yeni yerini gösterin; konumu ve ayarları korunuyor."
                : $"{names.Count} photo file(s) were moved or cannot be opened: {list}. If you moved them, show the new place; position and settings are kept.";
        }
    }

    public string L_FindFile => IsTurkish ? "Dosyayı bul…" : "Find file…";
    public string L_RemoveMissing => IsTurkish ? "Listeden kaldır" : "Remove from list";

    private ICommand? _findMissingFileCommand, _removeMissingPhotosCommand;
    public ICommand FindMissingFileCommand => _findMissingFileCommand ??= new RelayCommand(
        async () => await ExecuteFindMissingFileAsync(), () => HasMissingPhotos && !_isBatchImporting && !IsExporting);
    public ICommand RemoveMissingPhotosCommand => _removeMissingPhotosCommand ??= new RelayCommand(
        () => TakeAway(MissingPhotos.ToList(), fromLibrary: true), () => HasMissingPhotos && !_isBatchImporting && !IsExporting);

    private async Task ExecuteFindMissingFileAsync()
    {
        if (MissingPhotos.FirstOrDefault() is not { } photo) return;
        string fileName = Path.GetFileName(photo.FilePath) ?? photo.Name;
        var dialog = new OpenFileDialog
        {
            Title = IsTurkish ? $"'{fileName}' dosyasının yeni yerini gösterin" : $"Show where '{fileName}' is now",
            FileName = fileName,
            Filter = (IsTurkish ? "Aynı türde dosyalar" : "Files of this type") + $"|*{Path.GetExtension(fileName)}|"
                + (IsTurkish ? "Tüm dosyalar" : "All files") + "|*.*",
        };
        if (dialog.ShowDialog() == true) await RelinkAsync(photo, dialog.FileName);
    }

    /// <summary>Points a missing photo to its file, and other missing ones to files beside it.</summary>
    public async Task RelinkAsync(PhotoItem photo, string path)
    {
        if (Library.Find(path) is { } other && other != photo)
        {
            StatusMessage = IsTurkish ? "Bu dosya zaten listenizde." : "That file is already in your list.";
            return;
        }

        var found = new List<PhotoItem>();
        var changed = new HashSet<PhotoItem>();
        if (FileStamp.Of(path)?.Length != photo.Stamp?.Length) changed.Add(photo);
        Library.MarkFound(photo, path);
        found.Add(photo);

        // Files usually move together. The others are only taken when name and size both match.
        string folder = Path.GetDirectoryName(path) ?? "";
        foreach (var p in MissingPhotos.ToList())
        {
            string candidate = Path.Combine(folder, Path.GetFileName(p.FilePath) ?? "");
            if (p.Stamp == null || FileStamp.Of(candidate)?.Length != p.Stamp.Length || Library.Find(candidate) != null) continue;
            Library.MarkFound(p, candidate);
            found.Add(p);
        }

        await RunInTurnAsync(() => ReadLibraryPhotosAsync(found, changed));
        await RunInTurnAsync(ReadOffMapPhotosAsync);
    }
}
