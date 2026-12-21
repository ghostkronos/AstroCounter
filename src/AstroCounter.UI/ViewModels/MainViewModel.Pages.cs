namespace AstroCounter.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;

/// <summary>
/// One photo as the Start and My photos pages show it. Not a record: a refreshed list must hold new items, or
/// screen readers keep pointing at the cards of the old one.
/// </summary>
public sealed class PhotoCard(PhotoItem photo)
{
    public PhotoItem Photo { get; } = photo;
    public MosaicPanel Panel => Photo.Panel;
    public string Name => Photo.Name;
    public string? Path => Photo.FilePath;
    public ImageSource? Picture => Photo.IsMissing ? null : Photo.Panel.CachedBitmap as ImageSource;
    public bool IsMissing => Photo.IsMissing;
    public bool IsPresent => !Photo.IsMissing;
    public string MissingText => CataloguePlateSolver.UseTurkishLanguage ? "Dosyası yerinde değil" : "File not found";
}

/// <summary>The menu on the left and what the pages behind it need.</summary>
public partial class MainViewModel
{
    private AppPage _page = AppPage.Start;

    public AppPage Page
    {
        get => _page;
        set
        {
            if (!SetProperty(ref _page, value)) return;
            OnPropertyChanged(nameof(IsStartPage));
            OnPropertyChanged(nameof(IsPhotosPage));
            OnPropertyChanged(nameof(IsSkyPage));
            OnPropertyChanged(nameof(IsLearnPage));
        }
    }

    // The menu's radio buttons set these; switching one off is the other one's work.
    public bool IsStartPage { get => _page == AppPage.Start; set { if (value) Page = AppPage.Start; } }
    public bool IsPhotosPage { get => _page == AppPage.Photos; set { if (value) Page = AppPage.Photos; } }
    public bool IsSkyPage { get => _page == AppPage.Sky; set { if (value) Page = AppPage.Sky; } }
    public bool IsLearnPage { get => _page == AppPage.Learn; set { if (value) Page = AppPage.Learn; } }

    public string L_PageStart => IsTurkish ? "Başla" : "Start";
    public string L_PagePhotos => IsTurkish ? "Fotoğraflarım" : "My photos";
    public string L_PageSky => IsTurkish ? "Gökyüzüm" : "My sky";
    public string L_PageLearn => IsTurkish ? "Öğren" : "Learn";

    public string L_StartTitle => IsTurkish ? "Ne yapmak istersiniz?" : "What would you like to do?";
    public string L_StartIntro => IsTurkish
        ? "Fotoğrafları pencerenin herhangi bir yerine de bırakabilirsiniz. Asıl dosyalarınız hiç değiştirilmez."
        : "You can also drop photos anywhere in the window. Your original files are never changed.";
    public string L_StartAdd => IsTurkish ? "Fotoğraf ekle" : "Add photos";
    public string L_StartAddDesc => IsTurkish
        ? "Yıldızları sayılır ve gökyüzündeki yeri aranır."
        : "Counts the stars and looks for the photo's place in the sky.";
    public string L_StartStack => IsTurkish ? "Kareleri birleştir" : "Combine frames";
    public string L_StartStackDesc => IsTurkish
        ? "Aynı yerin birçok karesinden tek, daha temiz bir fotoğraf yapın."
        : "Turn many frames of the same sky into one cleaner photo.";
    public string L_StartLight => IsTurkish ? "Işığı düzenle" : "Adjust the light";
    public string L_StartLightDesc => IsTurkish
        ? "Sönük yıldızları ve bulutsuları daha görünür yapın."
        : "Make faint stars and nebulae easier to see.";
    public string L_StartSky => IsTurkish ? "Gökyüzümü aç" : "Open my sky";
    public string L_StartSkyDesc => IsTurkish
        ? "Fotoğraflarınızı takımyıldızlarla birlikte gök haritasında görün."
        : "See your photos on the sky map, among the constellations.";
    public string L_StartRecent => IsTurkish ? "Son eklenenler" : "Recently added";

    public string L_ShowOnSky => IsTurkish ? "Haritada göster" : "Show on map";
    public string L_RemovePhoto => IsTurkish ? "Listeden kaldır" : "Remove";
    public string L_RemovePhotoToolTip => IsTurkish
        ? "Fotoğraf listeden ve haritadan çıkar. Diskteki dosya silinmez."
        : "Takes the photo off the list and the map. The file on disk is not deleted.";

    public IReadOnlyList<PhotoCard> PhotoCards => Library.Photos.Select(p => new PhotoCard(p)).ToList();
    public IReadOnlyList<PhotoCard> RecentPhotoCards => Library.Photos.Where(p => !p.IsMissing).Reverse().Take(4).Select(p => new PhotoCard(p)).ToList();
    public bool HasLibraryPhotos => Library.Photos.Any(p => !p.IsMissing);
    public string LibrarySummary => Library.Photos.Count switch
    {
        0 => IsTurkish ? "Henüz fotoğraf yok. Ekledikleriniz burada durur ve kendiliğinden kaydedilir." : "No photos yet. The ones you add stay here and are saved by themselves.",
        1 => IsTurkish ? "1 fotoğraf" : "1 photo",
        var n => IsTurkish ? $"{n} fotoğraf" : $"{n} photos"
    };

    private void RefreshPhotoCards()
    {
        OnPropertyChanged(nameof(PhotoCards));
        OnPropertyChanged(nameof(RecentPhotoCards));
        OnPropertyChanged(nameof(HasLibraryPhotos));
        OnPropertyChanged(nameof(LibrarySummary));
    }

    /// <summary>The stacking tool is a window of its own; the main window opens it.</summary>
    public event Action? RequestOpenStacking;

    private ICommand? _openStackingCommand, _openLightCommand, _openSkyCommand, _showPhotoCommand;
    public ICommand OpenStackingCommand => _openStackingCommand ??= new RelayCommand(() => RequestOpenStacking?.Invoke());
    public ICommand OpenSkyCommand => _openSkyCommand ??= new RelayCommand(() => Page = AppPage.Sky);
    public ICommand OpenLightCommand => _openLightCommand ??= new RelayCommand(
        () =>
        {
            Page = AppPage.Sky;
            IsLightPanelOpen = true;
        },
        () => MosaicProject.Count > 0);
    public ICommand ShowPhotoCommand => _showPhotoCommand ??= new RelayCommand(
        p => ShowPhoto(((PhotoCard)p!).Photo),
        p => p is PhotoCard card && Library.IsOnMap(card.Photo));

    private void ShowPhoto(PhotoItem photo)
    {
        Page = AppPage.Sky;
        if (MosaicProject.Count < 2) return;
        ClearPanelSelection();
        ExecuteSelectMosaicPanel(photo.Panel);
        StatusMessage = photo.Panel.IsSolved
            ? (IsTurkish ? $"'{photo.Name}' haritada gösteriliyor." : $"Showing '{photo.Name}' on the map.")
            : (IsTurkish ? $"'{photo.Name}' için gökyüzündeki yer bilinmiyor." : $"The place of '{photo.Name}' in the sky is not known.");
    }
}
