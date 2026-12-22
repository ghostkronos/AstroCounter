namespace AstroCounter.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;
using AstroCounter.Core.Library;

/// <summary>One stop of an introduction.</summary>
/// <param name="Spot">The part of the window it is about (<see cref="Tour.SpotProperty"/>); empty when it is about the page.</param>
/// <param name="Title">What it is.</param>
/// <param name="Body">What it is good for.</param>
public sealed record TourStep(string Spot, string Title, string Body);

/// <summary>A button of the help page that starts an introduction.</summary>
public sealed record TourChoice(string Text, ICommand Command);

/// <summary>
/// Short introductions. Each page shows its own at the first visit, once there is something to show; it can be left at
/// any time and opened again from the menu.
/// </summary>
public partial class MainViewModel
{
    private Tours _toursSeen, _tour;
    private int _tourStep;
    private bool _canOfferTours;
    private DispatcherTimer? _tourTimer;
    private ICommand? _tourNextCommand, _tourBackCommand, _tourSkipCommand, _tourNeverCommand, _startTourCommand;

    public bool IsTourShown => _tour != Tours.None;
    private IReadOnlyList<TourStep> TourSteps => StepsOf(_tour);
    private TourStep? Stop => _tourStep < TourSteps.Count ? TourSteps[_tourStep] : null;
    public string TourSpot => Stop?.Spot ?? "";
    public string TourTitle => Stop?.Title ?? "";
    public string TourBody => Stop?.Body ?? "";
    public string TourStepText => $"{_tourStep + 1} / {TourSteps.Count}";
    public string TourNextText => _tourStep + 1 < TourSteps.Count ? (IsTurkish ? "İleri" : "Next") : IsTurkish ? "Tamam" : "Done";
    public bool CanTourGoBack => _tourStep > 0;
    /// <summary>At the last stop there is nothing left to skip.</summary>
    public bool CanTourBeSkipped => _tourStep + 1 < TourSteps.Count;
    public string L_TourBack => IsTurkish ? "Geri" : "Back";
    public string L_TourSkip => IsTurkish ? "Öğreticiyi atla" : "Skip";
    public string L_TourNever => IsTurkish ? "Hiçbir sayfada kendiliğinden açılmasın" : "Do not open by itself on any page";
    public string L_TourStart => IsTurkish ? "Bu sayfayı tanıt" : "Show me around";
    public string L_LearnTours => IsTurkish ? "Sayfaları tanıyın" : "Get to know the pages";

    public ICommand TourNextCommand => _tourNextCommand ??= new RelayCommand(() => GoToStop(_tourStep + 1), () => IsTourShown);
    public ICommand TourBackCommand => _tourBackCommand ??= new RelayCommand(() => GoToStop(_tourStep - 1), () => IsTourShown && CanTourGoBack);
    public ICommand TourSkipCommand => _tourSkipCommand ??= new RelayCommand(EndTour, () => IsTourShown);
    public ICommand TourNeverCommand => _tourNeverCommand ??= new RelayCommand(() => { _toursSeen = Tours.All; EndTour(); }, () => IsTourShown);
    public ICommand StartTourCommand => _startTourCommand ??= new RelayCommand(() => StartTour(TourOfPage), () => TourOfPage != Tours.None && !IsTourShown && !IsExporting);

    private Tours TourOfPage => _page switch
    {
        AppPage.Start => Tours.Start,
        AppPage.Photos => Tours.Photos,
        AppPage.Sky => Tours.Sky,
        AppPage.Logbook => Tours.Logbook,
        AppPage.Photo => _photo is { IsCombineStep: true } ? Tours.Combine : Tours.Photo,
        _ => Tours.None,
    };

    public IReadOnlyList<TourChoice> TourChoices
    {
        get
        {
            var list = new List<TourChoice>
            {
                new(L_PageStart, new RelayCommand(() => ShowTour(Tours.Start, () => Page = AppPage.Start))),
                new(L_PagePhotos, new RelayCommand(() => ShowTour(Tours.Photos, () => Page = AppPage.Photos))),
                new(IsTurkish ? "Bir fotoğrafın sayfası" : "The page of a photo", new RelayCommand(() => ShowTour(Tours.Photo, () => OpenPhoto(Library.Photos.Last(p => !p.IsMissing))), () => HasLibraryPhotos)),
                new(L_StartStack, new RelayCommand(() => ShowTour(Tours.Combine, () => OpenStacking([])))),
                new(L_PageSky, new RelayCommand(() => ShowTour(Tours.Sky, () => Page = AppPage.Sky))),
            };
            if (HasLogbook) list.Add(new(L_PageLogbook, new RelayCommand(() => ShowTour(Tours.Logbook, () => Page = AppPage.Logbook))));
            return list;
        }
    }

    private void ShowTour(Tours tour, Action go)
    {
        // Seen before it is shown, so that the page does not start its own as well.
        _toursSeen |= tour;
        go();
        StartTour(tour);
    }

    private void StartTour(Tours tour)
    {
        if (tour == Tours.None) return;
        _tourTimer?.Stop();
        _toursSeen |= tour;
        _tour = tour;
        if (tour == Tours.Sky) IsSkyPanelOpen = true;
        GoToStop(0);
    }

    private void GoToStop(int step)
    {
        if (step < 0) return;
        if (step >= TourSteps.Count)
        {
            EndTour();
            return;
        }

        _tourStep = step;
        TellTour();
    }

    private void EndTour()
    {
        if (!IsTourShown) return;
        // The words stay while the card fades away.
        _tour = Tours.None;
        OnPropertyChanged(nameof(IsTourShown));
        CommandManager.InvalidateRequerySuggested();
    }

    private void TellTour()
    {
        foreach (string name in (string[])[nameof(TourTitle), nameof(TourBody), nameof(TourStepText), nameof(TourNextText), nameof(CanTourGoBack), nameof(CanTourBeSkipped), nameof(IsTourShown), nameof(TourSpot)]) OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Opens the introduction of the page in view, if it was not seen yet and the page is ready for it.</summary>
    private void OfferTourSoon()
    {
        if (!_canOfferTours || _isDisposed) return;
        if (_tourTimer == null)
        {
            _tourTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(900) };
            _tourTimer.Tick += (_, _) =>
            {
                if (IsLoading || IsExporting || IsAskingAboutPhotos) return;
                _tourTimer!.Stop();
                var tour = TourOfPage;
                bool isReady = tour switch
                {
                    Tours.Photos or Tours.Photo => HasLibraryPhotos,
                    Tours.Sky => MosaicProject.Count > 0,
                    _ => SharedMaps.Title == null,
                };
                if (tour != Tours.None && isReady && !IsTourShown && !_toursSeen.HasFlag(tour)) StartTour(tour);
            };
        }

        _tourTimer.Stop();
        if (TourOfPage is var next and not Tours.None && !_toursSeen.HasFlag(next)) _tourTimer.Start();
    }

    private IReadOnlyList<TourStep> StepsOf(Tours tour) => (tour, IsTurkish) switch
    {
        (Tours.Start, true) =>
        [
            new("start.add", "Buradan başlayın", "Bir gece fotoğrafı ekleyin. Uygulama yıldızlarını sayar ve gökyüzünün neresi olduğunu bulur. Fotoğrafı pencereye bırakmanız da yeter."),
            new("start.ways", "Daha fazlası", "Aynı yerin birçok karesini tek temiz fotoğrafa çevirebilir, ışığını düzenleyebilir ya da birinin paylaştığı haritayı açabilirsiniz."),
            new("menu", "Sayfalar", "Fotoğraflarınız, gökyüzünüz ve başarımlarınız burada. Takılırsanız Yardım'a bakın."),
        ],
        (Tours.Start, false) =>
        [
            new("start.add", "Start here", "Add a photo of the night sky. The app counts its stars and finds which part of the sky it shows. Dropping it on the window is enough."),
            new("start.ways", "There is more", "Turn many frames of the same sky into one clean photo, adjust the light, or open a map someone shared with you."),
            new("menu", "The pages", "Your photos, your sky and your achievements are here. If you get stuck, look into Help."),
        ],
        (Tours.Photos, true) =>
        [
            new("photos.list", "Bütün fotoğraflarınız", "Açmak için fotoğrafa tıklayın. Sağ tıklayınca yapabilecekleriniz listelenir."),
            new("photos.list", "Birden çok seçmek", "Ctrl ile tıklayın ya da köşedeki işareti kullanın. Seçimi bırakmak için boş bir yere tıklamanız yeter."),
        ],
        (Tours.Photos, false) =>
        [
            new("photos.list", "All your photos", "Click a photo to open it. A right click lists what you can do with it."),
            new("photos.list", "Selecting several", "Click with Ctrl, or use the mark in the corner. A click on an empty place clears the selection."),
        ],
        (Tours.Photo, true) =>
        [
            new("photo.steps", "Sırayla ilerleyin", "Işık, yer, cisimler, sayım, paylaşma. İstediğiniz bölüme istediğiniz zaman geçebilirsiniz."),
            new("photo.settings", "Seçtiğiniz bölümün ayarları", "Yaptığınız değişiklik hemen görünür. Asıl dosyanıza hiç dokunulmaz."),
            new("photo.view", "Fotoğrafa yaklaşın", "Tekerlekle yakınlaşın, tutup kaydırın. Işık bölümünde fotoğrafa basılı tutunca aslını görürsünüz. Bir cisme tıklayınca ne olduğu yazar."),
        ],
        (Tours.Photo, false) =>
        [
            new("photo.steps", "One step after the other", "Light, place, objects, count, sharing. Go to any of them whenever you like."),
            new("photo.settings", "The settings of that step", "What you change is seen at once. Your original file is never touched."),
            new("photo.view", "Come closer", "Zoom with the wheel, hold and drag to move. In the light step, press and hold the photo to see the original. Click an object to read what it is."),
        ],
        (Tours.Combine, true) =>
        [
            new("combine.add", "Aynı yerin karelerini ekleyin", "Arka arkaya çektiğiniz kareleri ya da bulundukları klasörü verin. Ne kadar çok kare, o kadar az kumlanma."),
            new("combine.more", "Dark ve flat kareler", "Çektiyseniz buradan ekleyin. Yoksa hiç dokunmayın, ayarlar kendiliğinden iyi çalışır."),
        ],
        (Tours.Combine, false) =>
        [
            new("combine.add", "Add frames of the same sky", "Give the frames you took one after the other, or their folder. The more frames, the less noise."),
            new("combine.more", "Dark and flat frames", "Add them here if you took some. If not, leave this alone; the settings work well by themselves."),
        ],
        (Tours.Sky, true) =>
        [
            new("sky.view", "Kendi gökyüzünüz", "Fotoğraflarınız gerçek yerlerinde duruyor. Tekerlekle yakınlaşın, tutup kaydırın. Bir yıldıza ya da bulutsuya tıklayınca ne olduğu yazar."),
            new("sky.mode", "Düz harita, gök küresi", "Gök küresinde gökyüzüne içinden bakarsınız."),
            new("sky.panel", "Yandaki bölümler", "Hangi fotoğrafın önde duracağını, nelerin çizileceğini, sayımı ve kaydetmeyi buradan yönetirsiniz. Haritanızı tek dosya olarak paylaşmak da Kaydet bölümünde."),
        ],
        (Tours.Sky, false) =>
        [
            new("sky.view", "Your own sky", "Your photos are at their real places. Zoom with the wheel, hold and drag to move. Click a star or a nebula to read what it is."),
            new("sky.mode", "Flat map, sky sphere", "In the sky sphere you look at the sky from inside."),
            new("sky.panel", "The parts beside it", "Choose which photo lies in front, what is drawn, how stars are counted and what is saved. Sharing your map as one file is under Save as well."),
        ],
        (Tours.Logbook, true) =>
        [
            new("log.numbers", "Şimdiye kadar", "Haritanızdaki yıldızlar, gördüğünüz takımyıldızlar ve gökyüzünün ne kadarını fotoğrafladığınız."),
            new("log.next", "Sıradaki hedef", "En yakın olduğunuz başarım burada yazar. Bulutsuz bir gecede nereye bakacağınızı seçmek için iyi bir başlangıç."),
        ],
        (Tours.Logbook, false) =>
        [
            new("log.numbers", "So far", "The stars on your map, the constellations you have seen and how much of the sky you photographed."),
            new("log.next", "What comes next", "The achievement you are nearest to. A good way to choose where to look on a clear night."),
        ],
        _ => [],
    };
}
