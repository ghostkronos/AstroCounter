namespace AstroCounter.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;

/// <summary>
/// The selection, which My photos and the map share (<see cref="MosaicPanel.IsSelected"/>), and what can be done with
/// the selected photos.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Asks the window to bring a part of the flat map into view; null means all of it.</summary>
    public event Action<MapArea?>? RequestShowArea;

    public IReadOnlyList<PhotoItem> SelectedPhotos => Library.Photos.Where(p => p.Panel.IsSelected).ToList();
    public bool HasSelection => Library.Photos.Any(p => p.Panel.IsSelected);
    public string SelectionText => IsTurkish ? $"{SelectedPhotos.Count} fotoğraf seçili" : $"{SelectedPhotos.Count} selected";
    public string L_ClearSelection => IsTurkish ? "Seçimi bırak" : "Clear selection";
    public string L_SelectPhoto => IsTurkish ? "Seç (Ctrl + tıklama)" : "Select (Ctrl + click)";

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(ActivePanelDisplayName));
        RefreshChosenOpacity();
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Selects a photo, or with <paramref name="several"/> adds it to the selection or takes it out again.</summary>
    public void SelectPhoto(PhotoItem photo, bool several)
    {
        if (Library.IsOnMap(photo))
        {
            SelectAndHighlightPanel(photo.Panel, toggleMultiSelect: several);
            return;
        }

        bool select = !several || !photo.Panel.IsSelected;
        if (!several) Deselect(Library.Photos);
        photo.Panel.IsSelected = select;
        if (!several) RequestInvalidateOverlay?.Invoke();
    }

    private void Deselect(IEnumerable<PhotoItem> photos)
    {
        foreach (var photo in photos) photo.Panel.IsSelected = false;
        if (SelectedMosaicPanel is { IsSelected: false }) SelectedMosaicPanel = null;
    }

    /// <summary>What a menu opened on a photo acts on: the selection if the photo belongs to it, otherwise only the photo.</summary>
    public IReadOnlyList<PhotoItem> TargetsOf(PhotoItem photo)
    {
        if (photo.Panel.IsSelected) return SelectedPhotos;
        SelectPhoto(photo, several: false);
        return [photo];
    }

    private ICommand? _togglePhotoCommand, _addSelectedCommand, _takeSelectedOffCommand, _removeSelectedCommand, _clearSelectionCommand;
    public ICommand TogglePhotoCommand => _togglePhotoCommand ??= new RelayCommand(
        p => SelectPhoto(((PhotoCard)p!).Photo, several: true), p => p is PhotoCard);
    public ICommand AddSelectedCommand => _addSelectedCommand ??= new RelayCommand(
        () => AddToMap(SelectedPhotos), () => SelectedPhotos.Any(CanGoOnMap) && !IsExporting);
    public ICommand TakeSelectedOffCommand => _takeSelectedOffCommand ??= new RelayCommand(
        () => TakeAway(SelectedPhotos, fromLibrary: false), () => SelectedPhotos.Any(Library.IsOnMap) && !IsExporting);
    public ICommand RemoveSelectedCommand => _removeSelectedCommand ??= new RelayCommand(
        () => TakeAway(SelectedPhotos, fromLibrary: true), () => HasSelection && !IsExporting);
    public ICommand ClearSelectionCommand => _clearSelectionCommand ??= new RelayCommand(ClearPanelSelection, () => HasSelection);

    public bool CanGoOnMap(PhotoItem photo) =>
        !photo.IsMissing && !Library.IsOnMap(photo) && photo.Panel.PlaceSearch != PlaceSearch.Running;

    public void AddToMap(IReadOnlyList<PhotoItem> photos)
    {
        var free = photos.Where(CanGoOnMap).ToList();
        Deselect(free);
        _ = PlaceOnMapAsync(free);
    }

    /// <summary>Takes photos off the map, and with <paramref name="fromLibrary"/> also out of the list. Can be undone.</summary>
    /// <param name="photos">The photos.</param>
    /// <param name="fromLibrary">False leaves them in My photos.</param>
    /// <param name="quietly">For steps of other work, which tells the user itself.</param>
    public void TakeAway(IReadOnlyList<PhotoItem> photos, bool fromLibrary, bool quietly = false)
    {
        if (BlockedByExport()) return;
        var taken = photos.Where(p => Library.Photos.Contains(p) && (fromLibrary || Library.IsOnMap(p))).ToArray();
        if (taken.Length == 0) return;

        string message = (taken.Length, fromLibrary) switch
        {
            (1, false) => IsTurkish ? $"'{taken[0].Name}' haritadan çıkarıldı. Fotoğraflarım'da duruyor." : $"'{taken[0].Name}' taken off the map. It is still in My photos.",
            (1, true) => IsTurkish ? $"'{taken[0].Name}' kaldırıldı. Dosyanız yerinde duruyor." : $"'{taken[0].Name}' removed. Your file is untouched.",
            (var n, false) => IsTurkish ? $"{n} fotoğraf haritadan çıkarıldı. Fotoğraflarım'da duruyorlar." : $"{n} photos taken off the map. They are still in My photos.",
            (var n, true) => IsTurkish ? $"{n} fotoğraf kaldırıldı. Dosyalarınız yerinde duruyor." : $"{n} photos removed. Your files are untouched.",
        };

        var fromMap = taken.Where(Library.IsOnMap).ToList();
        ForgetPictures(fromMap);
        Deselect(taken);
        if (fromLibrary) Library.Remove(taken);
        else Library.TakeOffMap(taken);
        if (!quietly) ShowUndoNotice(message);

        if (fromMap.Count == 0)
        {
            // The map does not change, so nothing has to be drawn or counted again.
            StatusMessage = message;
            return;
        }

        if (RenewMapAfterTaking(fromMap)) _ = AnalyzeAndSayAsync(message);
        else StatusMessage = message;
    }

    /// <summary>A running display refresh may still be copying the proxies: drop them and let the GC collect them.</summary>
    private static void ForgetPictures(IEnumerable<PhotoItem> photos)
    {
        foreach (var photo in photos)
        {
            photo.Panel.DisplayBaseSkiaBitmap = null;
            DetectionOverlay.InvalidatePanelCache(photo.FilePath);
        }
    }

    /// <summary>Makes up the map after photos left it. Returns false when it is empty now.</summary>
    private bool RenewMapAfterTaking(IReadOnlyList<PhotoItem> taken)
    {
        ResetScanMask();
        RefreshMosaicProperties();
        if (MosaicProject.Count == 0)
        {
            ResetWorkspace();
            return false;
        }

        CurrentWcs = ResolveCanvasWcs();
        SolvedCoordinatesText = SolvedCenterText();
        if (taken.Any(p => p.FilePath == SelectedImagePath)) ShowSomePhoto();
        OnPropertyChanged(nameof(CanvasWidth));
        OnPropertyChanged(nameof(CanvasHeight));
        OnPropertyChanged(nameof(IsRawFlatSingleImageActive));
        return true;
    }

    /// <summary>The map's controls always belong to a photo of the map, also while none is selected.</summary>
    private void ShowSomePhoto()
    {
        var selected = SelectedPhotos;
        SelectAndHighlightPanel(MosaicProject.Panels[0]);
        ClearPanelSelection();
        foreach (var photo in selected) photo.Panel.IsSelected = true;
    }

    /// <summary>Goes to the map and brings these photos into view.</summary>
    internal void ShowOnMap(params PhotoItem[] photos)
    {
        var shown = photos.Where(Library.IsOnMap).ToList();
        // Until it is on the map, its card is all there is to show.
        Page = shown.Count > 0 ? AppPage.Sky : AppPage.Photos;
        if (shown.Count == 0) return;

        foreach (var photo in shown) photo.Panel.IsVisible = true;
        if (MosaicProject.Count > 1)
        {
            SelectAndHighlightPanel(shown[0].Panel);
            foreach (var photo in shown.Skip(1)) photo.Panel.IsSelected = true;
            RequestInvalidateOverlay?.Invoke();
        }

        var area = MosaicProject.Count > 1 ? MapArea.Of(shown.Select(p => p.Panel), _activeEquirectangularProjection, CurrentWcs) : null;
        RequestShowArea?.Invoke(area);
        if (shown[0].Panel is { IsSolved: true, Wcs: { } wcs })
        {
            var middle = wcs.CenterCoordinates;
            double span = Math.Max(wcs.FovWidthDegrees, wcs.FovHeightDegrees);
            RequestSet3DCamera?.Invoke(middle.RaDegrees, middle.DecDegrees, Math.Clamp(span * 1.8, 10.0, 80.0));
        }

        StatusMessage = shown.Count > 1
            ? (IsTurkish ? $"{shown.Count} fotoğraf haritada gösteriliyor." : $"Showing {shown.Count} photos on the map.")
            : shown[0].Panel.IsSolved
                ? (IsTurkish ? $"'{shown[0].Name}' haritada gösteriliyor." : $"Showing '{shown[0].Name}' on the map.")
                : (IsTurkish ? $"'{shown[0].Name}' için gökyüzündeki yer bilinmiyor." : $"The place of '{shown[0].Name}' in the sky is not known.");
    }
}
