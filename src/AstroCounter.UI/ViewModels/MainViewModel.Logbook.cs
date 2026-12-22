namespace AstroCounter.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using AstroCounter.Core.Library;

/// <summary>A milestone as the logbook shows it.</summary>
public sealed record MilestoneRow(string Title, string Text, bool IsReached, bool HasProgress, double Percent, string ProgressText)
{
    public double Strength => IsReached ? 1 : 0.62;
    public string Glyph => IsReached ? "\uE735" : "\uE734";
}

public sealed record MilestoneList(string Title, IReadOnlyList<MilestoneRow> Rows);

/// <summary>The logbook: what was photographed so far, what was reached, and what comes next.</summary>
public partial class MainViewModel
{
    private HashSet<string> _milestones = [];
    private SkyFacts _facts = SkyFacts.None;
    private DispatcherTimer? _logbookTimer;
    private bool _isReviewing;
    private ICommand? _openLogbookCommand;

    /// <summary>The photos in the window of a shared map are someone else's.</summary>
    public bool HasLogbook => SharedMaps.Title == null;
    public bool IsLogbookPage { get => _page == AppPage.Logbook; set { if (value) Page = AppPage.Logbook; } }
    public ICommand OpenLogbookCommand => _openLogbookCommand ??= new RelayCommand(() => Page = AppPage.Logbook);

    public string L_PageLogbook => IsTurkish ? "Gözlem defteri" : "Logbook";
    public string L_LogbookIntro => IsTurkish
        ? "Gökyüzünde şimdiye kadar gördükleriniz. Fotoğraf ekledikçe defter kendiliğinden dolar."
        : "What you have seen of the sky so far. The logbook fills by itself as you add photos.";
    public string L_LogStars => IsTurkish ? "yıldız" : "stars";
    public string L_LogConstellations => IsTurkish ? "88 takımyıldızdan" : "of 88 constellations";
    public string L_LogMessier => IsTurkish ? "110 Messier cisminden" : "of 110 Messier objects";
    public string L_LogSky => IsTurkish ? "bütün gökyüzünden" : "of the whole sky";
    public string LogStars => $"{AstroCounter.Core.Models.Numbers.Grouped(_facts.Stars)}";
    public string LogConstellations => $"{_facts.Constellations}";
    public string LogMessier => $"{_facts.Messier.Count}";
    public string LogSky => ShareText(_facts.SkyShare);
    public string LogReached => IsTurkish ? $"{Logbook.All.Count} başarımdan {ReachedCount} tanesi sizin" : $"{ReachedCount} of {Logbook.All.Count} achievements are yours";
    private int ReachedCount => Logbook.All.Count(m => _milestones.Contains(m.Id));

    private string ShareText(double share) => (IsTurkish ? "%" : "") + (share * 100).ToString(share is > 0 and < 0.1 ? "0.0" : "0", AstroCounter.Core.Models.Numbers.Culture) + (IsTurkish ? "" : "%");

    /// <summary>The nearest one that is not reached yet.</summary>
    public string LogNext
    {
        get
        {
            var next = Logbook.All.Where(m => m.Reached != null && !_milestones.Contains(m.Id)).OrderByDescending(m => m.Reached!(_facts) / m.Goal).FirstOrDefault();
            if (next == null) return "";
            var (title, _, toDo) = WordsFor(next.Id);
            return (IsTurkish ? "Sırada: " : "Next: ") + $"{title}. {toDo}";
        }
    }

    public IReadOnlyList<MilestoneList> MilestoneLists => Enum.GetValues<MilestoneGroup>().Select(g => new MilestoneList(g switch
    {
        MilestoneGroup.Stars => IsTurkish ? "Yıldızlar" : "Stars",
        MilestoneGroup.Constellations => IsTurkish ? "Takımyıldızlar" : "Constellations",
        MilestoneGroup.DeepSky => IsTurkish ? "Derin gökyüzü" : "Deep sky",
        MilestoneGroup.Sky => IsTurkish ? "Gökyüzü" : "The sky",
        _ => IsTurkish ? "El emeği" : "Craft",
    }, Logbook.All.Where(m => m.Group == g).Select(RowOf).ToList())).ToList();

    private MilestoneRow RowOf(Milestone m)
    {
        var (title, story, toDo) = WordsFor(m.Id);
        bool reached = _milestones.Contains(m.Id);
        double now = Math.Min(m.Reached?.Invoke(_facts) ?? 0, m.Goal);
        bool counts = !reached && m is { Goal: not 1, Reached: not null };
        string progress = !counts ? "" : m.Goal < 1 ? $"{ShareText(now)} / {ShareText(m.Goal)}" : $"{AstroCounter.Core.Models.Numbers.Grouped(now)} / {AstroCounter.Core.Models.Numbers.Grouped(m.Goal)}";
        return new MilestoneRow(title, reached ? story : toDo, reached, counts, 100 * now / m.Goal, progress);
    }

    /// <summary>Its name, what is told once it is reached, and what to do for it.</summary>
    private (string Title, string Story, string ToDo) WordsFor(string id) => IsTurkish ? id switch
    {
        "firstLight" => ("İlk ışık", "Gökbilimciler bir teleskobun ilk görüntüsüne böyle der. Sizinki de haritada.", "Bir fotoğrafınızın gökyüzündeki yeri bulunsun."),
        "bothHalves" => ("Ekvatorun iki yanı", "Gök ekvatorunun hem kuzeyinden hem güneyinden ışık topladınız.", "Gök ekvatorunun iki yanından da fotoğraf çekin."),
        "sky1" => ("Anahtar deliği", "Bütün gökyüzünün yüzde biri: yaklaşık iki bin dolunay kadar yer.", "Gökyüzünün yüzde birini fotoğraflayın."),
        "sky10" => ("Pencere", "Gökyüzünün onda biri artık sizin haritanızda.", "Gökyüzünün onda birini fotoğraflayın."),
        "sky50" => ("Yarım küre", "Gökyüzünün yarısı. Bir yerden aynı anda görünen de bu kadardır.", "Gökyüzünün yarısını fotoğraflayın."),
        "ulughBeg" => ("Uluğ Bey", "Uluğ Bey'in 1437'de Semerkant'ta tamamlanan kataloğunda 1.018 yıldız vardı. Siz geçtiniz.", "Haritanızda 1.018 yıldız olsun."),
        "flamsteed" => ("Flamsteed", "Greenwich'in ilk gökbilimcisi John Flamsteed ömrü boyunca 2.935 yıldız ölçtü.", "Haritanızda 2.935 yıldız olsun."),
        "nakedEye" => ("Gözün ötesi", "Çıplak gözle bütün gökyüzünde en fazla 9.096 yıldız seçilir. Kameranız gözünüzü geçti.", "Haritanızda 9.096 yıldız olsun."),
        "hipparcos" => ("Hipparcos", "Hipparcos uydusu 118.218 yıldızın yerini ölçtü. Uygulamanın kullandığı kataloglardan biri de onunki.", "Haritanızda 118.218 yıldız olsun."),
        "draper" => ("Henry Draper", "Annie Jump Cannon 225.300 yıldızı ışığına göre tek tek sınıflandırdı. Siz de o kadarını topladınız.", "Haritanızda 225.300 yıldız olsun."),
        "figures3" => ("Tanıdık yüzler", "Üç takımyıldız. Artık gökyüzüne bakınca yön bulabilirsiniz.", "Üç takımyıldızın en az yarısını fotoğraflayın."),
        "figures12" => ("Masal anlatıcısı", "On iki takımyıldız, on iki hikâye.", "On iki takımyıldızı fotoğraflayın."),
        "figures44" => ("Yarı yolda", "88 takımyıldızın yarısı.", "44 takımyıldızı fotoğraflayın."),
        "figures88" => ("Bütün gökyüzü", "88 takımyıldızın hepsi. Bunu görmek için Dünya'nın iki yarısına da gitmek gerekir.", "88 takımyıldızın hepsini fotoğraflayın."),
        "andromeda" => ("2,5 milyon yıllık ışık", "Andromeda Gökadası'nın ışığı yola çıktığında Dünya'da henüz bizim türümüz yoktu.", "Andromeda Gökadası'nı (M 31) fotoğraflayın."),
        "orion" => ("Yıldız yuvası", "Avcı Bulutsusu'nda şu anda yeni yıldızlar doğuyor.", "Avcı Bulutsusu'nu (M 42) fotoğraflayın."),
        "pleiades" => ("Ülker", "Bu ışık Ülker'den yaklaşık 440 yıl önce, teleskop daha icat edilmeden yola çıktı.", "Ülker kümesini (M 45) fotoğraflayın."),
        "messier10" => ("Kuyrukluyıldız değil", "Charles Messier listesini, kuyrukluyıldız sanıp yanılmamak için yazmıştı. Onu sizde.", "On Messier cismi fotoğraflayın."),
        "messier50" => ("Messier'nin izinde", "Listenin neredeyse yarısı.", "50 Messier cismi fotoğraflayın."),
        "messier110" => ("Messier maratonu", "110 cismin hepsi. Bunu bir gecede yapmaya çalışanlar bile var.", "110 Messier cisminin hepsini fotoğraflayın."),
        "firstStack" => ("Sabır ışık toplar", "Birçok kareden tek, temiz bir fotoğraf yaptınız.", "Aynı yerin karelerini birleştirin."),
        "frames100" => ("Yüz kare", "Yüz kare birleştirmek, kumlanmayı tek kareye göre onda birine indirir.", "Birleştirdiğiniz fotoğraflarda toplam yüz kare olsun."),
        Logbook.Stellarium => ("İki gökyüzü", "Fotoğraflarınız ile Stellarium aynı yere baktı.", "Uygulamayı Stellarium'a bağlayın."),
        Logbook.Shared => ("Işığı paylaş", "Gökyüzünüzü başkasının da gezebileceği bir dosyaya koydunuz.", "Haritanızdan bir harita dosyası yapın."),
        Logbook.Catcher => ("Yıldız yakalayan", "Bir turda on kayan yıldız. Dilek hakkınız çok.", "Uygulama çalışırken geçen kayan yıldızlara tıklayın; bir turda on tane."),
        Logbook.Curious => ("Meraklı", "Kimsenin söylemediği bir şeyi buldunuz. Gökbilim de böyle ilerler.", "Uygulamada saklı bir şey var. Yedi Kız Kardeş'i düşünün, ya da ünlü bir sinyali yazın."),
        _ => (id, "", ""),
    } : id switch
    {
        "firstLight" => ("First light", "This is what astronomers call the first picture of a telescope. Yours is on the map.", "Have the place of one photo in the sky found."),
        "bothHalves" => ("Both sides of the equator", "You gathered light from north and south of the celestial equator.", "Take photos on both sides of the celestial equator."),
        "sky1" => ("Keyhole", "One percent of the whole sky: room for about two thousand full moons.", "Photograph one percent of the sky."),
        "sky10" => ("Window", "A tenth of the sky is on your map now.", "Photograph a tenth of the sky."),
        "sky50" => ("Hemisphere", "Half of the sky. That is as much as can be seen from one place at a time.", "Photograph half of the sky."),
        "ulughBeg" => ("Ulugh Beg", "The catalogue of Ulugh Beg, finished in Samarkand in 1437, held 1,018 stars. You have more.", "Have 1,018 stars on your map."),
        "flamsteed" => ("Flamsteed", "John Flamsteed, the first astronomer at Greenwich, measured 2,935 stars in his lifetime.", "Have 2,935 stars on your map."),
        "nakedEye" => ("Beyond the eye", "At most 9,096 stars in the whole sky can be seen with the naked eye. Your camera sees more.", "Have 9,096 stars on your map."),
        "hipparcos" => ("Hipparcos", "The Hipparcos satellite measured where 118,218 stars are. Its catalogue is one of those used in this app.", "Have 118,218 stars on your map."),
        "draper" => ("Henry Draper", "Annie Jump Cannon sorted 225,300 stars by their light, one by one. You gathered as many.", "Have 225,300 stars on your map."),
        "figures3" => ("Familiar faces", "Three constellations. You can find your way around the sky now.", "Photograph at least half of three constellations."),
        "figures12" => ("Storyteller", "Twelve constellations, twelve stories.", "Photograph twelve constellations."),
        "figures44" => ("Halfway", "Half of the 88 constellations.", "Photograph 44 constellations."),
        "figures88" => ("The whole sky", "All 88 constellations. Seeing them takes a journey to both halves of the Earth.", "Photograph all 88 constellations."),
        "andromeda" => ("Light 2.5 million years old", "When this light left the Andromeda Galaxy, our species did not exist yet.", "Photograph the Andromeda Galaxy (M 31)."),
        "orion" => ("Nursery of stars", "New stars are being born in the Orion Nebula right now.", "Photograph the Orion Nebula (M 42)."),
        "pleiades" => ("Seven Sisters", "This light left the Pleiades about 440 years ago, before the telescope was invented.", "Photograph the Pleiades (M 45)."),
        "messier10" => ("Not a comet", "Charles Messier wrote his list so as not to mistake these for comets. You have ten of them.", "Photograph ten Messier objects."),
        "messier50" => ("On Messier's trail", "Nearly half of the list.", "Photograph 50 Messier objects."),
        "messier110" => ("Messier marathon", "All 110. Some people try to see them in a single night.", "Photograph all 110 Messier objects."),
        "firstStack" => ("Patience gathers light", "You made one clean photo out of many frames.", "Combine frames of the same sky."),
        "frames100" => ("A hundred frames", "Combining a hundred frames brings the noise down to a tenth of that in a single one.", "Have a hundred frames in total in your combined photos."),
        Logbook.Stellarium => ("Two skies", "Your photos and Stellarium looked at the same place.", "Connect the app to Stellarium."),
        Logbook.Shared => ("Share the light", "You put your sky into a file that others can look around in.", "Make a map file of your map."),
        Logbook.Catcher => ("Catcher of stars", "Ten shooting stars in one round. That is a lot of wishes.", "Click the shooting stars that pass while the app is working; ten in one round."),
        Logbook.Curious => ("Curious", "You found something nobody told you about. That is how astronomy moves on, too.", "Something is hidden in the app. Think of the Seven Sisters, or type a famous signal."),
        _ => (id, "", ""),
    };

    /// <summary>Something that is reached by doing it once.</summary>
    internal void Reach(string id)
    {
        if (HasLogbook && _milestones.Add(id)) TellReached([Logbook.All.First(m => m.Id == id)]);
    }

    /// <summary>Looks through the photos a little later, once whatever is going on is over.</summary>
    private void ReviewLogbookSoon()
    {
        if (!HasLogbook || _isDisposed) return;
        if (_logbookTimer == null)
        {
            _logbookTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.5) };
            _logbookTimer.Tick += async (_, _) => await ReviewLogbookAsync();
        }

        _logbookTimer.Stop();
        _logbookTimer.Start();
    }

    private async Task ReviewLogbookAsync()
    {
        // The timer runs on until there is a quiet moment.
        if (_isReviewing || IsLoading || IsExporting || IsTourShown) return;
        _logbookTimer?.Stop();
        _isReviewing = true;
        try
        {
            var photos = Library.Photos.Where(p => !p.IsMissing).ToList();
            var places = photos.Where(p => p.Panel.IsSolved).Select(p => p.Panel.Wcs!).ToList();
            int stacks = photos.Count(p => p.IsStack), frames = photos.Sum(p => p.SourceFrames.Count), stars = MosaicUniqueStarsCount;
            var facts = await Task.Run(() => SkyFacts.From(places, stacks, frames, stars));
            if (_isDisposed) return;
            _facts = facts;
            var reached = Logbook.NewlyReached(facts, _milestones);
            _milestones.UnionWith(reached.Select(m => m.Id));
            TellReached(reached);
            RefreshLogbook();
        }
        finally
        {
            _isReviewing = false;
        }
    }

    private void TellReached(IReadOnlyList<Milestone> reached)
    {
        if (reached.Count == 0) return;
        RefreshLogbook();
        // Someone who comes with many photos is not told about each of them.
        var (title, story, _) = WordsFor(reached[^1].Id);
        Show(NoticeWith(
            reached.Count == 1 ? (IsTurkish ? $"Yeni başarım: {title}" : $"New achievement: {title}") : IsTurkish ? $"{reached.Count} yeni başarım" : $"{reached.Count} new achievements",
            "\uE735", 12, reached.Count == 1 ? story : string.Join(", ", reached.Take(4).Select(m => WordsFor(m.Id).Title)) + (reached.Count > 4 ? " …" : ""),
            L_PageLogbook, () => Page = AppPage.Logbook, () => true));
    }

    private void RefreshLogbook()
    {
        foreach (string name in (string[])[nameof(LogStars), nameof(LogConstellations), nameof(LogMessier), nameof(LogSky), nameof(LogReached), nameof(LogNext), nameof(MilestoneLists)]) OnPropertyChanged(name);
    }
}
