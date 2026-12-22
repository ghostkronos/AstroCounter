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
using AstroCounter.Core.Processing;

/// <summary>How photos come in: the question what to do with them, the waiting line, and putting them on the map.</summary>
public partial class MainViewModel
{
    // ---------------------------------------------------------------- waiting line

    private readonly Queue<Func<Task>> _waiting = new();
    private bool _isWorking;

    /// <summary>Runs work that reads photos one after another. What comes in meanwhile waits instead of being refused.</summary>
    private Task RunInTurnAsync(Func<Task> work) => RunInTurnAsync(work, photoCount: 0);

    private Task RunInTurnAsync(Func<Task> work, int photoCount)
    {
        var done = new TaskCompletionSource();
        _waiting.Enqueue(async () =>
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                StatusMessage = IsTurkish ? $"Beklenmeyen hata: {ex.Message}" : $"Unexpected error: {ex.Message}";
            }
            finally
            {
                done.SetResult();
            }
        });
        OnWaitingChanged();

        if (!_isWorking) _ = WorkThroughWaitingAsync();
        else if (photoCount > 0)
        {
            StatusMessage = IsTurkish
                ? $"{photoCount} fotoğraf sıraya alındı; öncekiler bitince eklenecek."
                : $"{photoCount} photos are waiting; they are added when the earlier ones are done.";
        }

        return done.Task;
    }

    private async Task WorkThroughWaitingAsync()
    {
        _isWorking = true;
        while (_waiting.TryDequeue(out var next))
        {
            OnWaitingChanged();
            await next();
        }

        _isWorking = false;
    }

    /// <summary>Marks the app as busy with photos until the returned object is disposed.</summary>
    private CancellationToken BeginReading(string what)
    {
        BusyText = what;
        _isBatchImporting = true;
        IsLoading = true;
        ProgressValue = 2.0;
        _importCts?.Dispose();
        _importCts = new CancellationTokenSource();
        return _importCts.Token;
    }

    private void EndReading()
    {
        EndPlaceSearch(cancelled: true);
        _isBatchImporting = false;
        IsLoading = false;
        ProgressValue = 100;
        CommandManager.InvalidateRequerySuggested();
    }

    // ---------------------------------------------------------------- what to do with new files

    private IReadOnlyList<string> _offeredPhotos = [];
    private bool _offerIsSeries;

    public bool IsAskingAboutPhotos => _offeredPhotos.Count > 0;
    /// <summary>Only one stack is made at a time.</summary>
    public bool CanCombineOffered => _offeredPhotos.Count > 1 && _photo is not { IsStacking: true };
    internal void OnStackingChanged()
    {
        OnPropertyChanged(nameof(CanCombineOffered));
        OnPropertyChanged(nameof(IsBusyStacking));
    }

    public string OfferTitle => _offeredPhotos.Count == 1
        ? (IsTurkish ? $"'{Path.GetFileName(_offeredPhotos[0])}' ile ne yapalım?" : $"What shall we do with '{Path.GetFileName(_offeredPhotos[0])}'?")
        : (IsTurkish ? $"{_offeredPhotos.Count} fotoğrafla ne yapalım?" : $"What shall we do with {_offeredPhotos.Count} photos?");
    public string OfferNote => _offerIsSeries
        ? (IsTurkish
            ? "Aynı boyuttalar ve art arda çekilmiş görünüyorlar. Hepsi gökyüzünün aynı yerini gösteriyorsa birleştirmek en iyisi."
            : "They are equally large and seem to be taken one after another. If they all show the same part of the sky, combining is best.")
        : "";
    public bool HasOfferNote => _offerIsSeries;

    public string L_OfferCombine => IsTurkish ? "Birleştir" : "Combine";
    public string L_OfferCombineDesc => IsTurkish ? "Hepsinden tek, daha temiz bir fotoğraf yapılır." : "Makes one cleaner photo out of all of them.";
    public string L_OfferMap => IsTurkish ? "Haritaya koy" : "Put on the map";
    public string L_OfferMapDesc => IsTurkish ? "Her fotoğrafın yeri aranır, yıldızları sayılır." : "Looks for each photo's place and counts its stars.";
    public string L_OfferList => IsTurkish ? "Yalnızca listeye ekle" : "Only add to my photos";
    public string L_OfferListDesc => IsTurkish ? "Şimdilik Fotoğraflarım'da dursun, sonra karar veririm." : "Keep them in My photos for now; decide later.";

    /// <summary>Takes in files the user dropped or chose, asking first where the wish is not clear.</summary>
    public async Task OfferPhotosAsync(IReadOnlyList<string> files, bool askWhatToDo)
    {
        if (files.Count == 0 || BlockedByExport()) return;
        bool toMap = Page != AppPage.Photos;
        // Files dropped while the question is open belong to the same answer.
        var all = _offeredPhotos.Concat(files).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool series = await Task.Run(() => FrameSeries.LooksLikeOne(all));
        if (!askWhatToDo && !series && !IsAskingAboutPhotos)
        {
            await LoadImagesAsync(files, toMap);
            return;
        }

        SetOffer(_offeredPhotos.Concat(files).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), series);
    }

    private void SetOffer(IReadOnlyList<string> files, bool series)
    {
        _offeredPhotos = files;
        _offerIsSeries = series;
        if (files.Count == 0)
        {
            // The question fades away with the words it had.
            OnPropertyChanged(nameof(IsAskingAboutPhotos));
            return;
        }

        OnPropertyChanged(nameof(CanCombineOffered));
        OnPropertyChanged(nameof(OfferTitle));
        OnPropertyChanged(nameof(OfferNote));
        OnPropertyChanged(nameof(HasOfferNote));
        OnPropertyChanged(nameof(IsAskingAboutPhotos));
    }

    private IReadOnlyList<string> TakeOffer()
    {
        var files = _offeredPhotos;
        SetOffer([], series: false);
        return files;
    }

    private ICommand? _offerCombineCommand, _offerMapCommand, _offerListCommand, _offerCancelCommand;
    public ICommand OfferCombineCommand => _offerCombineCommand ??= new RelayCommand(() => OpenStacking(TakeOffer()));
    public ICommand OfferMapCommand => _offerMapCommand ??= new RelayCommand(() => _ = LoadImagesAsync(TakeOffer(), toMap: true));
    public ICommand OfferListCommand => _offerListCommand ??= new RelayCommand(() => _ = LoadImagesAsync(TakeOffer(), toMap: false));
    public ICommand OfferCancelCommand => _offerCancelCommand ??= new RelayCommand(() => TakeOffer());

    // ---------------------------------------------------------------- list only

    private static (int Width, int Height, byte[] Thumbnail, double Exposure)? ReadSmall(string path, PhotoLook? look = null)
    {
        try
        {
            using var picture = ImagePreprocessor.LoadImage(path);
            if (picture is not { Width: > 0, Height: > 0 }) return null;
            using var small = CreateDownscaledSkiaProxy(picture, 1024);
            double exposure = DarkPhoto.SuggestExposure(small);
            return (picture.Width, picture.Height, MakeThumbnail(small, look ?? new PhotoLook(Exposure: exposure)), exposure);
        }
        catch (Exception)
        {
            // Whatever a decoder says about a broken file, the user is told that it could not be read.
            return null;
        }
    }

    /// <summary>Adds photos to the list only: no place search, no count, and no large pictures in memory.</summary>
    private async Task ImportToLibraryAsync(List<string> files)
    {
        var token = BeginReading(B_Reading);
        int added = 0, unreadable = 0, brightened = 0;
        try
        {
            foreach (var group in files.Chunk(3))
            {
                StatusMessage = IsTurkish
                    ? $"Fotoğraflar ekleniyor… {added + unreadable}/{files.Count}"
                    : $"Adding photos… {added + unreadable}/{files.Count}";
                var read = await Task.WhenAll(group.Select(f => Task.Run(() => ReadSmall(f))));
                if (token.IsCancellationRequested) break;
                for (int i = 0; i < group.Length; i++)
                {
                    if (read[i] is not { } r)
                    {
                        unreadable++;
                        continue;
                    }

                    var panel = new MosaicPanel(Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(group[i]),
                        r.Width, r.Height, MosaicPanel.PlaceholderWcs(r.Width, r.Height), group[i]) { Exposure = r.Exposure };
                    panel.PropertyChanged += OnMosaicPanelPropertyChanged;
                    Library.Add(panel, onMap: false).Thumbnail = r.Thumbnail;
                    added++;
                    if (r.Exposure > 1.0) brightened++;
                }

                RefreshPhotoCards();
                ProgressValue = 100.0 * (added + unreadable) / files.Count;
            }

            StatusMessage = (IsTurkish ? $"{added} fotoğraf listeye eklendi." : $"{added} photos added to the list.")
                + (unreadable == 0 ? "" : IsTurkish ? $" {unreadable} dosya okunamadı." : $" {unreadable} files could not be read.")
                + BrightenedNote(brightened);
        }
        finally
        {
            EndReading();
        }
    }

    /// <summary>Gives photos that are only in the list their thumbnail, and notices files that changed.</summary>
    private async Task ReadOffMapPhotosAsync()
    {
        foreach (var photo in Library.Photos.Where(p => !p.IsMissing && !Library.IsOnMap(p)).ToList())
        {
            await ReadOffMapAsync(photo);
        }

        RefreshPhotoCards();
    }

    /// <summary>
    /// Returns the photo, marked if its file has changed, or null when it cannot be read. With <paramref name="renew"/>
    /// a changed one is started anew, as another photo that takes its place.
    /// </summary>
    private async Task<PhotoItem?> ReadOffMapAsync(PhotoItem photo, bool renew = false)
    {
        var look = photo.Panel.Look;
        var stamp = await Task.Run(() => FileStamp.Of(photo.FilePath));
        if (stamp != null && stamp == photo.Stamp && photo.Thumbnail != null)
        {
            Library.MarkChanged(photo, isChanged: false);
            return photo;
        }

        var read = stamp == null ? null : await Task.Run(() => ReadSmall(photo.FilePath!, look));
        if (!Library.Photos.Contains(photo) || Library.IsOnMap(photo)) return null;
        if (read is not { } r)
        {
            Library.MarkMissing(photo);
            return null;
        }

        if (stamp != photo.Stamp)
        {
            await LoadSavedCountAsync(photo);
            if (!Library.Photos.Contains(photo)) return null;
            // With nothing found out about the old file, there is nothing to ask the user about.
            bool hasResults = photo.Panel is { IsSolved: true } or { PlaceSearch: PlaceSearch.Finished } or { CountedStars: not null };
            if (hasResults && !renew)
            {
                Library.MarkChanged(photo, isChanged: true, r.Width != photo.Panel.Width || r.Height != photo.Panel.Height);
                photo.Thumbnail ??= r.Thumbnail;
                return photo;
            }

            photo = ReplaceChangedPhoto(photo, r.Width, r.Height);
        }

        photo.Thumbnail = r.Thumbnail;
        return photo;
    }

    // ---------------------------------------------------------------- on the map

    public Task PlaceOnMapAsync(IReadOnlyList<PhotoItem> photos) =>
        photos.Count == 0 || BlockedByExport() ? Task.CompletedTask : RunInTurnAsync(() => PlaceOnMapCoreAsync(photos), photos.Count);

    /// <summary>Puts photos of the list on the map. One whose place is unknown is looked for first and stays off if not found.</summary>
    private async Task PlaceOnMapCoreAsync(IReadOnlyList<PhotoItem> photos)
    {
        if (BlockedByExport()) return;
        var placed = new List<PhotoItem>();
        var notFound = new List<PhotoItem>();
        var token = BeginReading(B_Placing);
        try
        {
            for (int i = 0; i < photos.Count; i++)
            {
                if (!Library.Photos.Contains(photos[i]) || photos[i].IsMissing || Library.IsOnMap(photos[i])) continue;
                if (await ReadOffMapAsync(photos[i], renew: true) is not { } photo) continue;
                if (!photo.Panel.IsSolved)
                {
                    StatusMessage = IsTurkish
                        ? $"'{photo.Name}' gökyüzünde aranıyor… ({i + 1}/{photos.Count})"
                        : $"Looking for '{photo.Name}' in the sky… ({i + 1}/{photos.Count})";
                    await SearchPlaceAsync(photo.Panel, token);
                }

                if (Library.PlaceOnMap(photo)) placed.Add(photo);
                else if (Library.Photos.Contains(photo)) notFound.Add(photo);
                ProgressValue = 100.0 * (i + 1) / photos.Count;
            }
        }
        catch (OperationCanceledException)
        {
            // The user emptied the map meanwhile.
        }
        finally
        {
            EndReading();
        }

        if (placed.Count > 0) await ReadLibraryPhotosAsync(placed, renew: []);
        if (token.IsCancellationRequested) return;

        string text = placed.Count switch
        {
            0 => "",
            1 => IsTurkish ? $"'{placed[0].Name}' gökyüzündeki yerine kondu. " : $"'{placed[0].Name}' is at its place in the sky. ",
            _ => IsTurkish ? $"{placed.Count} fotoğraf gökyüzündeki yerine kondu. " : $"{placed.Count} photos are at their place in the sky. "
        };
        if (notFound.Count > 0)
        {
            string names = string.Join(", ", notFound.Take(3).Select(p => p.Name)) + (notFound.Count > 3 ? " …" : "");
            text += IsTurkish
                ? $"Yeri bulunamadı: {names}. Fotoğraflarım'da duruyor."
                : $"Place not found: {names}. Still in My photos.";
        }

        if (text.Length > 0) StatusMessage = text.TrimEnd();
        ShowPlaced(placed, notFound);
        RefreshPhotoCards();
    }
}
