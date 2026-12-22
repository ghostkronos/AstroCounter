namespace AstroCounter.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;

/// <summary>
/// One photo as the Start and My photos pages show it. Not a record: a refreshed list must hold new items, or
/// screen readers keep pointing at the cards of the old one.
/// </summary>
public sealed class PhotoCard(PhotoItem photo, bool isOnMap)
{
    private static readonly ConditionalWeakTable<byte[], ImageSource> Thumbnails = new();

    public PhotoItem Photo { get; } = photo;
    public bool IsOnMap { get; } = isOnMap;
    public bool CanGoOnMap => !IsOnMap && !Photo.IsMissing;
    public MosaicPanel Panel => Photo.Panel;
    public string Name => Photo.Name;
    public string? Path => Photo.FilePath;
    /// <summary>The photo as it is. On the map its sky is matched to the other photos, which would make it look different here.</summary>
    public ImageSource? Picture =>
        (Photo.Thumbnail is { } jpeg ? Thumbnails.GetValue(jpeg, Decode) : null)
        ?? (IsOnMap ? Photo.Panel.CachedBitmap as ImageSource : null);

    private static ImageSource Decode(byte[] jpeg)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(jpeg);
        image.EndInit();
        image.Freeze();
        return image;
    }

    public bool IsMissing => Photo.IsMissing;
    public bool IsPresent => !Photo.IsMissing;
    public string MissingText => CataloguePlateSolver.UseTurkishLanguage ? "Dosyası yerinde değil" : "File not found";
    public bool IsChanged => Photo is { IsChanged: true, IsMissing: false };
    public string ChangedText => CataloguePlateSolver.UseTurkishLanguage ? "Dosyası değişmiş, sonuçlar eski" : "File has changed, results are old";
    public bool IsStack => Photo.IsStack;
    public string FramesText => SourceFrameRow.Short(Photo);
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
            var before = _page;
            if (!SetProperty(ref _page, value)) return;
            OnPropertyChanged(nameof(IsStartPage));
            OnPropertyChanged(nameof(IsPhotosPage));
            OnPropertyChanged(nameof(IsSkyPage));
            OnPropertyChanged(nameof(IsLearnPage));
            OnPropertyChanged(nameof(IsPhotoPage));
            OnPropertyChanged(nameof(IsLogbookPage));
            OnPageChanged(before);
            EndTour();
            OfferTourSoon();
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
    public string L_PageLearn => IsTurkish ? "Yardım" : "Help";

    public string L_StartTitle => IsTurkish ? "Ne yapmak istersiniz?" : "What would you like to do?";
    public string L_StartIntro => IsTurkish
        ? "Fotoğrafları pencerenin herhangi bir yerine de bırakabilirsiniz. Asıl dosyalarınız hiç değiştirilmez."
        : "You can also drop photos anywhere in the window. Your original files are never changed.";
    public string L_StartAdd => IsTurkish ? "Fotoğraf ekle" : "Add photos";
    public string L_StartAddDesc => IsTurkish
        ? "Yıldızları sayılır ve gökyüzündeki yeri aranır."
        : "Counts the stars and looks for the photo's place in the sky.";
    public string L_DropHere => IsTurkish ? "İlk fotoğrafınızı buraya bırakın" : "Drop your first photo here";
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
    public string L_StartRecent => IsTurkish ? "Önceki fotoğraflar" : "Earlier photos";

    public string L_ShowOnSky => IsTurkish ? "Haritada göster" : "Show on map";
    public string L_AddToMap => IsTurkish ? "Haritaya ekle" : "Add to map";
    public string L_TakeOffMap => IsTurkish ? "Haritadan çıkar" : "Take off map";
    public string L_RemovePhoto => IsTurkish ? "Kütüphaneden kaldır" : "Remove from library";
    public string L_FileStays => IsTurkish ? "dosya silinmez" : "file is kept";
    public string L_DeleteKey => IsTurkish ? "Delete tuşu" : "Delete key";
    public string L_SharePhoto => IsTurkish ? "Paylaş" : "Share";
    public string L_MorePhoto => IsTurkish ? "Diğer işlemler" : "More";
    public string L_RemovePhotoToolTip => IsTurkish
        ? "Fotoğraf listeden ve haritadan çıkar. Diskteki dosya silinmez."
        : "Takes the photo off the list and the map. The file on disk is not deleted.";

    public IReadOnlyList<PhotoCard> PhotoCards => Library.Photos.Select(NewCard).ToList();
    /// <summary>The photo added last is shown large on the start page, the ones before it below.</summary>
    public IReadOnlyList<PhotoCard> LatestPhotoCards => Library.Photos.Where(p => !p.IsMissing).Reverse().Take(1).Select(NewCard).ToList();
    public IReadOnlyList<PhotoCard> RecentPhotoCards => Library.Photos.Where(p => !p.IsMissing).Reverse().Skip(1).Take(5).Select(NewCard).ToList();
    private PhotoCard NewCard(PhotoItem photo) => new(photo, Library.IsOnMap(photo));
    private List<PhotoItem> PhotosOffMap => Library.Photos.Where(p => !p.IsMissing && !Library.IsOnMap(p)).ToList();
    public bool HasSeveralOffMap => PhotosOffMap.Count > 1;
    public string L_AddAllToMap => IsTurkish ? $"{PhotosOffMap.Count} fotoğrafı haritaya ekle" : $"Add {PhotosOffMap.Count} photos to the map";
    public bool HasLibraryPhotos => Library.Photos.Any(p => !p.IsMissing);
    public bool HasNoLibraryPhotos => !HasLibraryPhotos;
    public bool HasNoCards => Library.Photos.Count == 0;
    public bool HasRecentPhotos => Library.Photos.Count(p => !p.IsMissing) > 1;
    public string LibrarySummary => Library.Photos.Count switch
    {
        0 => IsTurkish ? "Henüz fotoğraf yok. Ekledikleriniz burada durur ve kendiliğinden kaydedilir." : "No photos yet. The ones you add stay here and are saved by themselves.",
        var n => IsTurkish
            ? MosaicProject.Count == 0 ? $"{n} fotoğraf, haritada henüz yok" : $"{n} fotoğraf, {MosaicProject.Count} tanesi haritada"
            : $"{n} photo{(n == 1 ? "" : "s")}, {MosaicProject.Count} on the map"
    };

    private void RefreshPhotoCards()
    {
        OnPropertyChanged(nameof(PhotoCards));
        OnPropertyChanged(nameof(RecentPhotoCards));
        OnPropertyChanged(nameof(LatestPhotoCards));
        OnPropertyChanged(nameof(HasLibraryPhotos));
        OnPropertyChanged(nameof(HasNoLibraryPhotos));
        OnPropertyChanged(nameof(HasNoCards));
        OnPropertyChanged(nameof(HasRecentPhotos));
        OnPropertyChanged(nameof(LibrarySummary));
        OnPropertyChanged(nameof(HasSeveralOffMap));
        OnPropertyChanged(nameof(L_AddAllToMap));
        OnPropertyChanged(nameof(OffMapCards));
        OnPropertyChanged(nameof(HasOffMap));
        OnPropertyChanged(nameof(HasNoneOffMap));
        OnPropertyChanged(nameof(L_AddListEmpty));
        OnSelectionChanged();
    }

    private ICommand? _openStackingCommand, _openLightCommand, _openSkyCommand, _showPhotoCommand, _addToMapCommand, _addAllToMapCommand;
    public ICommand OpenStackingCommand => _openStackingCommand ??= new RelayCommand(() => OpenStacking([]));
    public ICommand OpenSkyCommand => _openSkyCommand ??= new RelayCommand(() => Page = AppPage.Sky);
    public ICommand OpenLightCommand => _openLightCommand ??= new RelayCommand(
        () =>
        {
            // With several photos the user picks one from the list first.
            var present = Library.Photos.Where(p => !p.IsMissing).ToList();
            if (present.Count == 1) OpenPhoto(present[0]);
            else
            {
                Page = AppPage.Photos;
                StatusMessage = IsTurkish ? "Işığını düzenlemek istediğiniz fotoğrafa tıklayın." : "Click the photo whose light you want to adjust.";
            }
        },
        () => HasLibraryPhotos);
    public ICommand ShowPhotoCommand => _showPhotoCommand ??= new RelayCommand(
        p => ShowOnMap(((PhotoCard)p!).Photo), p => p is PhotoCard);
    public ICommand AddToMapCommand => _addToMapCommand ??= new RelayCommand(
        p => AddToMap([((PhotoCard)p!).Photo]), p => p is PhotoCard card && CanGoOnMap(card.Photo) && !IsExporting);
    public ICommand AddAllToMapCommand => _addAllToMapCommand ??= new RelayCommand(
        () => _ = PlaceOnMapAsync(PhotosOffMap), () => HasSeveralOffMap && !IsExporting);
}
