namespace AstroCounter.UI.ViewModels;

using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using AstroCounter.Core.Library;

/// <summary>The list on the map page from which photos are put on the map, by a button or by dragging.</summary>
public partial class MainViewModel
{
    private bool _isAddListOpen, _isDraggingPhotos;
    private ICommand? _addToSkyCommand, _closeAddListCommand;

    public bool IsAddListOpen { get => _isAddListOpen; set => SetProperty(ref _isAddListOpen, value); }

    /// <summary>Photos of the list are being dragged: the map says that they can be dropped on it.</summary>
    public bool IsDraggingPhotos { get => _isDraggingPhotos; set => SetProperty(ref _isDraggingPhotos, value); }

    public IReadOnlyList<PhotoCard> OffMapCards => PhotosOffMap.Select(NewCard).ToList();
    public bool HasOffMap => PhotosOffMap.Count > 0;
    public bool HasNoneOffMap => !HasOffMap;

    /// <summary>On an empty map: the photos that are already here come first, otherwise files are chosen.</summary>
    public ICommand AddToSkyCommand => _addToSkyCommand ??= new RelayCommand(() =>
    {
        if (HasOffMap) IsAddListOpen = true;
        else AddPhotosCommand.Execute(null);
    });
    public ICommand CloseAddListCommand => _closeAddListCommand ??= new RelayCommand(() => IsAddListOpen = false);

    public string L_AddToSky => IsTurkish ? "Ekle" : "Add";
    public string L_AddListTitle => IsTurkish ? "Haritaya ekle" : "Add to the map";
    public string L_AddListHint => IsTurkish ? "Ekle'ye basın ya da fotoğrafı haritaya sürükleyin." : "Press Add, or drag a photo onto the map.";
    public string L_AddListEmpty => HasLibraryPhotos
        ? (IsTurkish ? "Bütün fotoğraflarınız haritada." : "All your photos are on the map.")
        : (IsTurkish ? "Henüz fotoğraf yok." : "No photos yet.");
    public string L_AddFromComputer => IsTurkish ? "Bilgisayardan ekle…" : "Add from computer…";
    public string L_AddListClose => IsTurkish ? "Listeyi kapat" : "Close the list";
    public string L_DropHint => IsTurkish ? "Haritaya bırakın" : "Drop on the map";
    public string L_DropHintNote => IsTurkish
        ? "Nereye bıraktığınız önemli değil; gökyüzündeki doğru yeri yıldızlardan bulunur."
        : "It does not matter where; the right place in the sky is found from the stars.";

    /// <summary>Dragging a selected photo takes the other selected ones along.</summary>
    public IReadOnlyList<PhotoItem> DraggedWith(PhotoItem photo) =>
        photo.Panel.IsSelected ? SelectedPhotos.Where(CanGoOnMap).ToList() : new[] { photo }.Where(CanGoOnMap).ToList();
}
