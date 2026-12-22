using AstroCounter.Core.Library;
namespace AstroCounter.UI.ViewModels;

/// <summary>A question or word on the Learn page with its answer.</summary>
public sealed record LearnEntry(string Title, string Body);

/// <summary>A step of the first photo's way, with a button that goes there.</summary>
public sealed record LearnStep(string Number, string Title, string Body, string Button, System.Windows.Input.ICommand Command);

/// <summary>The texts of the Learn page: a first way through the app, help when something does not work, words and keys.</summary>
public partial class MainViewModel
{
    private System.Windows.Input.ICommand? _openPhotosCommand;
    public System.Windows.Input.ICommand OpenPhotosCommand => _openPhotosCommand ??= new RelayCommand(() => Page = AppPage.Photos);

    public string L_LearnIntro => IsTurkish
        ? "Gökyüzü fotoğrafçılığına yeni başlıyorsanız buradan başlayın."
        : "If you are new to photographing the sky, start here.";
    public string L_LearnSteps => IsTurkish ? "İlk fotoğrafınız" : "Your first photo";
    public string L_LearnShooting => IsTurkish ? "Çekerken" : "When you take photos";
    public string L_LearnProblems => IsTurkish ? "Bir şey ters giderse" : "If something goes wrong";
    public string L_LearnWords => IsTurkish ? "Sözlük" : "Words";
    public string L_LearnKeys => IsTurkish ? "Klavye" : "Keyboard";

    private static LearnEntry E(string title, string body) => new(title, body);

    public IReadOnlyList<LearnStep> LearnSteps => IsTurkish
        ?
        [
            new("1", "Fotoğraf ekleyin", "Dosyayı ya da klasörü pencereye bırakın. Aynı yerin birçok karesini çektiyseniz önce onları birleştirebilirsiniz.", L_StartAdd, AddPhotosCommand),
            new("2", "Fotoğrafı açın", "Fotoğraflarım'da bir fotoğrafa tıklayın. Işığını düzenlemek, yerini ve içindeki cisimleri görmek, yıldızlarını saymak hep oradadır.", L_PagePhotos, OpenPhotosCommand),
            new("3", "Gökyüzünüzde görün", "Yeri bulunan fotoğraflar kendi gök haritanızda doğru yere oturur. Yeni fotoğraf ekledikçe haritanız büyür.", L_PageSky, OpenSkyCommand)
        ]
        :
        [
            new("1", "Add a photo", "Drop a file or a folder on the window. If you took many frames of the same sky, you can combine them first.", L_StartAdd, AddPhotosCommand),
            new("2", "Open the photo", "Click a photo in My photos. Adjusting its light, seeing its place and what is in it, and counting its stars are all there.", L_PagePhotos, OpenPhotosCommand),
            new("3", "See it on your sky", "Photos whose place is found sit in the right spot on your own sky map. The map grows as you add photos.", L_PageSky, OpenSkyCommand)
        ];

    public IReadOnlyList<LearnEntry> LearnShooting => IsTurkish
        ?
        [
            E("Kamerayı sabitleyin", "Üçayak kullanın ve zamanlayıcıyla çekin; elle basmak bile kamerayı sallar."),
            E("Yıldızlara netleyin", "Otomatik netleme karanlıkta şaşırır. Elle netlemeye geçin, parlak bir yıldızı ekranda büyütüp en küçük nokta olana kadar ayarlayın."),
            E("Tek uzun kare yerine çok kare", "Gökyüzü döndüğü için uzun pozda yıldızlar çizgi olur. Aynı yerin birçok kısa karesini çekip burada birleştirmek daha temiz sonuç verir."),
            E("Ham dosya olarak çekin", "Kameranız ya da telefonunuz DNG kaydedebiliyorsa onu seçin; sönük yıldızlar JPG'de kaybolur. CR2, NEF ve ARW dosyaları şimdilik açılmıyor; önce DNG'ye çevirin.")
        ]
        :
        [
            E("Keep the camera still", "Use a tripod and the self-timer; even pressing the button shakes the camera."),
            E("Focus on the stars", "Autofocus gets lost in the dark. Focus by hand: enlarge a bright star on the screen and turn until it is the smallest dot."),
            E("Many frames instead of one long one", "The sky turns, so stars become lines in a long exposure. Taking many short frames of the same sky and combining them here gives a cleaner result."),
            E("Save raw files", "If your camera or phone can save DNG, choose it; faint stars get lost in a JPG. CR2, NEF and ARW files do not open yet; convert them to DNG first.")
        ];

    public IReadOnlyList<LearnEntry> LearnProblems => IsTurkish
        ?
        [
            E("Fotoğrafın yeri bulunamadı", "Program emin olmadığında yanlış yer göstermez. En sık nedenler: çok az yıldız görünmesi, bulut, bulanıklık ya da kadrajın çoğunun ağaç ve bina olması. Aynı yerin birkaç karesini birleştirmek sönük yıldızları ortaya çıkarır ve çoğu zaman yardımcı olur."),
            E("Yıldız sayısı çok fazla ya da çok az", "Fotoğrafın Sayım bölümünde hassasiyeti değiştirin. Ağaç, lamba veya tarih yazısı varsa o alanı dışarıda bırakın."),
            E("Fotoğraf çok karanlık", "Işık bölümünde parlaklığı ve pozlamayı artırın. Asıl dosyanız değişmez, istediğiniz an sıfırlayabilirsiniz."),
            E("Fotoğraf listede ama dosyası bulunamıyor", "Dosya taşınmış ya da adı değişmiştir. Dosyayı bul'a basıp yeni yerini gösterin."),
            E("Yanlışlıkla kaldırdım", "Ctrl+Z ile geri alın. Program diskteki fotoğraflarınızı hiçbir zaman silmez.")
        ]
        :
        [
            E("The place of a photo was not found", "When the app is not sure, it does not show a wrong place. The usual reasons: too few stars, clouds, blur, or trees and buildings filling most of the photo. Combining several frames of the same sky brings out faint stars and often helps."),
            E("Far too many or too few stars", "Change the sensitivity in the Count part of the photo. If there are trees, lamps or a date stamp, leave that area out."),
            E("The photo is too dark", "Raise brightness and exposure in the Light part. Your file does not change and you can reset it at any time."),
            E("The photo is listed but its file is not found", "The file was moved or renamed. Press Find file and show where it is now."),
            E("I removed something by mistake", "Undo it with Ctrl+Z. The app never deletes your photos from the disk.")
        ];

    public IReadOnlyList<LearnEntry> LearnWords => IsTurkish
        ?
        [
            E("Kare", "Arka arkaya çekilen fotoğraflardan her biri."),
            E("Birleştirme (stacking)", "Aynı yerin birçok karesini üst üste koyup ortalamasını almak. Kumlanma azalır, sönük yıldızlar ortaya çıkar."),
            E("Kumlanma (gürültü)", "Karanlık fotoğraflardaki renkli, ince noktalar. Yıldız değildir; ışık az olunca kameradan gelir."),
            E("Dark kare", "Mercek kapağı kapalıyken, aynı ayarlarla çekilen kare. Kameranın hep parlak duran noktalarını temizler."),
            E("Flat kare", "Düz, aydınlık bir yüzeyin karesi. Toz lekelerini ve köşe kararmasını düzeltir."),
            E("Yerini bulma (plate solving)", "Fotoğraftaki yıldızların dizilişini gerçek yıldız haritasıyla karşılaştırıp nereye baktığınızı bulmak."),
            E("RA ve Dec", "Gökyüzünün boylamı ve enlemi. Her yıldızın adresi gibidir."),
            E("Bulutsu, galaksi, küme", "Bulutsu gaz ve toz bulutu, galaksi milyarlarca yıldızlık bir ada, küme ise birbirine yakın yıldız topluluğudur.")
        ]
        :
        [
            E("Frame", "One of many photos taken one after the other."),
            E("Combining (stacking)", "Laying many frames of the same sky over each other and taking their average. Noise fades and faint stars come out."),
            E("Noise", "The fine coloured grain in dark photos. It is not stars; it comes from the camera when there is little light."),
            E("Dark frame", "A frame taken with the lens covered and the same settings. It removes dots of the camera that always shine."),
            E("Flat frame", "A frame of an even, bright surface. It corrects dust spots and dark corners."),
            E("Finding the place (plate solving)", "Comparing the pattern of stars in the photo with the real star map to find out where you were looking."),
            E("RA and Dec", "The longitude and latitude of the sky: the address of every star."),
            E("Nebula, galaxy, cluster", "A nebula is a cloud of gas and dust, a galaxy an island of billions of stars, a cluster a group of stars close together.")
        ];

    // The licence asks that whoever uses the program is told of it and can get the source code.
    private const string SourceCode = "https://github.com/ghostkronos/AstroCounter";
    private System.Windows.Input.ICommand? _openSourceCodeCommand, _openLicenceCommand;
    public string L_LearnLicence => IsTurkish ? "Lisans" : "Licence";
    public string L_LearnLicenceBody => IsTurkish
        ? "Telif hakkı (c) 2026 AstroCounter katkıcıları. AstroCounter özgür yazılımdır: GNU AGPL sürüm 3 ile, hiçbir garanti verilmeden dağıtılır. Aynı lisansla kalması koşuluyla değiştirip dağıtabilirsiniz. Yıldız katalogları (ESA/Gaia/DPAC) ticari amaçla kullanılamaz; gök cisimleri OpenNGC'den gelir. AstroCounter'ın Stellarium projesiyle bir bağı yoktur."
        : "Copyright (c) 2026 AstroCounter Contributors. AstroCounter is free software under the GNU AGPL, version 3, and comes without any warranty. You may change it and pass it on under the same licence. The star catalogues (ESA/Gaia/DPAC) may not be used commercially; sky objects come from OpenNGC. AstroCounter is not affiliated with the Stellarium project.";
    public string L_LearnSource => IsTurkish ? "Kaynak kodu" : "Source code";
    public string L_LearnLicenceText => IsTurkish ? "Lisans metni" : "Licence text";
    public System.Windows.Input.ICommand OpenSourceCodeCommand => _openSourceCodeCommand ??= new RelayCommand(() => OpenInBrowser(SourceCode));
    public System.Windows.Input.ICommand OpenLicenceCommand => _openLicenceCommand ??= new RelayCommand(() => OpenInBrowser("https://www.gnu.org/licenses/agpl-3.0.html"));

    private void OpenInBrowser(string address)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusMessage = IsTurkish ? $"Tarayıcı açılamadı. Adres: {address}" : $"The browser could not be opened. Address: {address}";
        }
    }

    public IReadOnlyList<LearnEntry> LearnKeys => IsTurkish
        ?
        [
            E("Ctrl+1, 2, 3, 4, 5", "Sayfalar arasında geç"),
            E("Ctrl+O", "Fotoğraf ekle"),
            E("Ctrl+Z", "Son kaldırmayı geri al"),
            E("Esc", "Geri dön, çizimi ya da seçimi bırak"),
            E("Ok tuşları", "Haritada gez (önce haritaya tıklayın)"),
            E("+  −  0", "Haritada yakınlaş, uzaklaş, hepsini göster"),
            E("Delete", "Seçili fotoğrafları haritadan çıkar"),
            E("Ctrl+B", "Haritanın yan panelini aç ya da kapat"),
            E("Ctrl+M", "Sol menüyü daralt ya da genişlet"),
            E("Ctrl+E", "Haritayı kaydetme bölümünü aç"),
            E("F1", "Bu sayfa"),
            E("F11", "Pencereyi büyüt ya da eski boyuna getir")
        ]
        :
        [
            E("Ctrl+1, 2, 3, 4, 5", "Go to a page"),
            E("Ctrl+O", "Add photos"),
            E("Ctrl+Z", "Undo the last removal"),
            E("Esc", "Go back, give up a drawing or a selection"),
            E("Arrow keys", "Move around the map (click the map first)"),
            E("+  −  0", "Zoom in, zoom out, show everything on the map"),
            E("Delete", "Take the selected photos off the map"),
            E("Ctrl+B", "Show or hide the side panel of the map"),
            E("Ctrl+M", "Narrow or widen the menu on the left"),
            E("Ctrl+E", "Open the part that saves the map"),
            E("F1", "This page"),
            E("F11", "Enlarge the window or bring it back")
        ];
}
