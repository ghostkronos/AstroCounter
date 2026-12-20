# AstroCounter v1.4.1

**Dil / Language:** [**English Documentation (EN)**](README.md) | **Türkçe (TR)**

[![Build & Test](https://github.com/ghostkronos/AstroCounter/actions/workflows/build-test.yml/badge.svg)](https://github.com/ghostkronos/AstroCounter/actions)
[![Version](https://img.shields.io/badge/Version-v1.4.1-00E5FF.svg)](https://github.com/ghostkronos/AstroCounter/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Framework](https://img.shields.io/badge/.NET-10.0_WPF-purple.svg)](https://dotnet.microsoft.com/)
[![ONNX Runtime](https://img.shields.io/badge/ONNX_Runtime-DirectML-orange.svg)](https://onnxruntime.ai/)
[![Stellarium](https://img.shields.io/badge/Stellarium-1%3A1_Sync_%26_WCS-10B981.svg)](https://stellarium.org/)

---

> [!NOTE]
> **Proje Kapsamı:**  
> AstroCounter; yüksek çözünürlüklü astrofotoğraf analizi, tam çözünürlüklü fotometrik yıldız sayımı, çoklu mozaik kenetleme, kör geometrik gökyüzü çözümleme (plate solving), 3B gök küresi (planetarium) görselleştirmesi ve gerçek zamanlı Stellarium senkronizasyonu için geliştirilmiş açık kaynaklı bir masaüstü uygulamasıdır. Yazılım, Sloan Digital Sky Survey (SDSS DR16) gerçek gökyüzü gözlem verileriyle eğitilmiş `YOLO11n ONNX` sinir ağı modeli (`models/astro_yolo11n.onnx`), 2,5 Milyon yıldızlı yoğun **Gaia DR3 / Tycho-2** referans kataloğu (`catalogs/gaia_tycho_dense.bin`), 13.963 derin uzay cismini kapsayan **OpenNGC** kataloğu ve 88 resmi IAU takımyıldızının tamamıyla birlikte gelir.

---

## Genel Bakış

Yüksek çözünürlüklü astrofotoğraflar ve çok parçalı gökyüzü mozaikleri genellikle 24 MP ile 100 MP+ üzerinde boyuta ve çok karanlık doğrusal istiflerden yoğun şehir ışık kirliliğine veya kayıplı JPEG sıkıştırma izlerine kadar uzanan uç dinamik aralık farklarına sahiptir. Standart nesne tespit yöntemleri tam kare görüntüleri küçük girdi matrislerine sıkıştırdığında, sönük yıldızlar ve derin uzay cisimleri kaybolur.

**AstroCounter v1.4.1**, beş temel astronomik görüntü işleme katmanını pencere içinde serbestçe sürüklenebilen modern, animasyonlu **Observatory Glass** masaüstü arayüzünde birleştirir:

1. **Yoğun Gökyüzü Katalog Paketi (587 Bin Yıldız + 14K DSO + 88 Takımyıldız):**
   - **587.083 Gaia DR3 / Tycho-2 Referans Yıldızı:** 10.5 kadire kadar gerçek yıldızlardan oluşan ikili katalog (`catalogs/gaia_tycho_dense.bin`), 180 deklinasyon şeridi ve hızlı 1 MB akış okuyucusuyla geniş açıdan dar açıya tüm fotoğrafları çözer.
   - **13.963 OpenNGC Derin Uzay Cismi:** Çekirdeğe gömülü sıkıştırılmış veri akışı (`Resources/open_ngc.catalog.gz`) ile tüm 110 Messier nesnesi, 7.840 NGC ve 5.386 IC nesnesini kapsar; kadraj içine düşen gök cisimlerini otomatik tespit eder.
   - **88 Resmi IAU Takımyıldızı:** 695 çizgi segmentinden oluşan tam takımyıldız ağı (`Resources/constellations_88.catalog.gz`) ve çift dilli (Türkçe/İngilizce) isim desteği.
2. **Çoklu Tespit Motoru (`Hibrit Füzyon`, `Fotometri`, `DirectML`):** Çok ölçekli yumuşak-PSF fotometrisini (DAOStarFinder standardı ve yakın ikili yıldız ayrıştırması), Windows DirectML donanım hızlandırmalı 640×640 örtüşmeli dilimleme (SAHI) ve `YOLO11n ONNX` derin öğrenme çıkarımı ile bir arada sunar.
3. **Format Duyarlı Otomatik Güven & Canlı Mozaik Gökyüzü Tonu Eşitleme:** Her fotoğrafın arka plan gürültü dirsek noktasını ve dosya formatını analiz ederek `.jpg`/`.jpeg` sıkıştırma artefaktlarını bastırır, `.tiff`/`.fits`/`.png` karelerinde ise sönük yıldızları korur. Canlı **Mozaik Gökyüzü Tonu Eşitleme (`MosaicSkyHarmonizer`)** hem **2D** hem **3D** ekranda paneller arası ton farklarını ve radyal ışık kubbesi eğimini otomatik eşitler.
4. **Kör Geometrik Gökyüzü Çözümleme & Çoklu Mozaik Kenetleme:** Alt-piksel hassasiyetinde yıldız merkezlerini çıkarır, ölçek ve dönüşten bağımsız üçgen kenar oranlarını RANSAC ile J2000 kataloğuna karşı doğrular, örtüşen mozaik karelerini yıldız eşleşmeleriyle birbirine kenetler ve küresel gök koordinatlarında (`RA`/`Dec`) 100.000+ yıldızı mükerrer sayım olmadan birleştirir.
5. **Eşdikdörtgen (Plate Carrée) 2D Görünüm, 3D Gök Küresi & Çift Yönlü Stellarium Senkronizasyonu:** Hizalanmış mozaikleri kırpılmış silindirik eşdikdörtgen 2D gökyüzü projeksiyonunda sunar, 360° etkileşimli 3D gök kubbesi ve Stellarium ile çift yönlü canlı kamera senkronizasyonu sağlar; doğal mozaik boyutunda, 4K/8K veya 360° panoramik çıktı üretir.

![AstroCounter v1.4.1 Eşdikdörtgen 2D Gökyüzü Mozaiği](assets/screenshots/01_2d_equirectangular_mosaic.png)

---

## Sistem Mimarisi ve İşleyiş Akışı

```mermaid
flowchart TD
    A["Girdi Astrofotoğrafları (FITS / DNG / TIFF / PNG / JPG / BMP)"] --> B["Radyometrik Analiz & Format Duyarlı Gürültü Eşiği"]
    B --> C{"Pozlama ve Format Durumu"}
    C -->|Çok Karanlık| D["Astronomik MTF Parlaklık Germe"]
    C -->|Çok Parlak| E["Bilineer Işık Kirliliği Çıkarımı"]
    C -->|Kayıplı / Kayıpsız Format| F["Fotoğraf Başına Otomatik Güven Kalibrasyonu"]
    D --> G["Dengelenmiş Çoklu Panel Görüntü Belleği"]
    E --> G
    F --> G
    G --> H["Fotometrik PSF / SNR Motoru"]
    G --> I["SAHI 640x640 Dilimleme + DirectML (YOLO11n ONNX)"]
    G --> J["İntegral Görüntü Parlak Yıldız Çıkarıcı"]
    H --> K["Küresel RA/Dec Tekilleştirme & Canlı Eşik Filtreleme"]
    I --> K
    J --> L["RANSAC Katalog Çözücü + İkili Mozaik Köprüleme"]
    L --> M["Gnomonik WCS Çözümü (RA, Dec, Ölçek, Açı)"]
    M --> N["2D Sınırsız Tuval & 3D Gök Küresi İzdüşümü"]
    M <--> O["Çift Yönlü 1:1 Stellarium HTTP Senkronizasyonu (2D & 3D)"]
```

---

## v1.4.1 Sürümündeki Temel Özellikler

### 0. Fotoğraf Birleştirme (Stackleme)
* **Tek düğmeyle:** Aynı yerin art arda çekilmiş fotoğraflarını (DNG, FITS, TIFF, PNG, JPG) yıldızlara göre hizalar, uydu izlerini ayıklar, kumlanmayı azaltır. Listeye karışmış dark kareleri kendisi tanır; kenar kararmasını ve şehir ışığını giderir. Parlatılmamış sonuç ayrıca 32 bit TIFF olarak saklanır. Uygun bir ekran kartı varsa (DirectX 12, en az 2 GB kendi belleği) ağır işler kartta, yoksa işlemcinin bütün çekirdeklerinde yapılır; sonuç aynıdır.

### 1. Yoğun Astrometrik Katalog Paketi (Gaia DR3, Tycho-2, OpenNGC ve IAU 88)
* **587.083 Gaia DR3 / Tycho-2 Yıldızı:** Yüksek performanslı ikili katalog biçimi (`catalogs/gaia_tycho_dense.bin`, 11.2 MB), 180 deklinasyon şeridi ve 1 MB toplu bellek akışı ile 10.5 kadire kadar yıldızları çözer.
* **Derin katalog (36,3 milyon yıldız):** Gaia DR3'ün 15. kadire kadar olan sönük yıldızları. GitHub'ın dosya sınırı nedeniyle `catalogs/deep` içinde parçalar halinde durur, derleme sırasında kendiliğinden birleşir (254 MB).
* **13.963 OpenNGC Derin Uzay Cismi:** Çekirdeğe gömülü sıkıştırılmış veri akışı (`Resources/open_ngc.catalog.gz`) ile 110 Messier nesnesi, 7.840 NGC bulutsu/galaksi/küme ve 5.386 IC hedefini kapsar; kadraj içine düşen nesneleri anında filtreler.
* **88 Resmi IAU Takımyıldızının Tamamı:** 695 çizgi segmentinden oluşan tam takımyıldız ağı (`Resources/constellations_88.catalog.gz`) ve Türkçe/İngilizce isim desteği.

### 2. Modern Minimalist Arayüz & Sürüklenebilir Yüzer Pencereler
* **Pencere İçi Taşınabilir Araç Panelleri:** **Katmanlar (`🏷️`)**, **Görüntü & Işık (`☀️`)**, **Otomatik Güven (`⚡`)**, **Mozaik & Fotoğraf Yöneticisi (`🖼️`)**, **Gelişmiş Dışa Aktarım (`🚀`)** ve **Kullanım Kılavuzu & Yardım Merkezi (`❓`)** pencerelerinin tamamı başlık çubuklarından tutularak çalışma alanı içinde istenilen yere sürüklenebilir.
* **Çoklu Fotoğraf Seçimi & Seçimsiz Temiz Görünüm:**
  - **Fotoğraflar** panelindeki kartlara tıklayarak, **`☑ Tümü`** düğmesini kullanarak veya 2D/3D ekranda `Ctrl`/`Shift` basılı tutup fotoğraflara çift tıklayarak birden fazla fotoğrafı aynı anda seçebilirsiniz.
  - Hiçbir fotoğraf seçili değilken fotoğrafların etrafında **herhangi bir dış çerçeve çizgisi (outline) çizilmez**; yalnızca seçilen fotoğraflar turkuaz çerçeve ile vurgulanır.
  - 2D veya 3D ekranda **boşluğa çift tıklandığında** tüm seçimler anında sıfırlanır.
* **Sürükle-Bırak Katman Sıralama:** Fotoğraflar panelindeki kartları doğrudan fareyle sürükleyip bırakarak (veya aşağı/yukarı butonlarıyla) üst üste binen mozaik karelerinin katman sırasını değiştirebilir ve kosinüs S-eğrisi yumuşak kenar geçişi (`Feathered Alpha Blending`) ile dikiş izlerini yok edebilirsiniz.
* **Aşama Aşama Canlı Backend Durum Bildirimi:** İlk fotoğraflar yüklendiğinde ve binlerce yıldız sayılırken alt durum çubuğunda arka planda yürütülen işlem aşama aşama (`[Aşama 1/3 - Astrometri]`, `[Aşama 2/3 - Mozaik Kenetleme]`, `[Aşama 3/3 - Yıldız Sayımı: Tam çözünürlükte sayılıyor...]`) canlı olarak gösterilir.

### 2. Çoklu Tespit Motoru (`DirectML` + `Fotometri`) & SDSS Eğitilmiş `YOLO11n`
* **DirectML Motor Seçici & Yapay Zekâ Model Rozeti:** Üst araç çubuğundan **Hibrit Füzyon**, **Fotometri** ve **DirectML** modları arasında anında geçiş yapılabilir; yanında aktif **`🧠 Yapay Zekâ Modeli: YOLO11n ONNX`** rozeti yer alır.
* **Format Duyarlı Fotoğraf Başına Otomatik Güven (Auto-Confidence):** Arka planda her fotoğrafın dosya formatını (`.jpg` kayıplı sıkıştırma vs. `.tiff`/`.fits`/`.png` kayıpsız) ve arka plan gürültüsünü analiz ederek fotoğraf başına en uygun güven eşiğini otomatik atar; kullanıcı **Otomatik Güven (`⚡`)** panelinden her fotoğrafın eşiğini tek tek sürgüyle de değiştirebilir.
* **2D Bölgesel Tarama Alanı (ROI) Araçları:** 2D ekranda **Dikdörtgen** veya **Çokgen** araçlarıyla belirli bir alanı **Sadece Tara** veya **Hariç Tut** maskesi olarak çizebilirsiniz.

### 3. 2D ve 3D Ekranda Canlı Gökyüzü Tonu Eşitleme & Çoklu Fotoğraf Işık Ayarları
* **Canlı Mozaik Gökyüzü Tonu Eşitleme (`2D` & `3D`):** **Görüntü & Işık (`☀️`)** panelinde varsayılan olarak açık gelen **Mozaik Gökyüzü Tonu Eşitle** özelliği, panellerin gökyüzü parlaklığını örnekleyerek radyal vinyet/ışık kubbesi farklarını hem **2D Eşdikdörtgen Görünüm** hem de **3D Gök Kubbe** üzerinde eşzamanlı olarak dengeler.
* **Seçili Fotoğraflara Manuel Renk/Pozlama Kontrolü:** Eşitleme sonrasında **Saydamlık**, **Parlaklık**, **Pozlama (Gama)** ve **Kontrast** ayarları seçili panellere (hiç seçim yoksa tüm panellere) yakınlaştırma veya kamera açısını bozmadan uygulanır.

### 4. Kırpılmış Eşdikdörtgen 2D Görünüm, 3D Gök Kubbesi & Gelişmiş Dışa Aktarım
* **Kırpılmış Plate Carrée 2D Projeksiyon & Sınırsız Kaydırma:** Hizalanmış mozaik panelleri gökyüzü geometrisine uygun kırpılmış eşdikdörtgen harita üzerinde çizilir; imleç merkezli pürüzsüz yakınlaştırma (`%5` – `%2000`) ve genel bakışta akıllı etiket sadeleştirmesi sunar.
* **2D ve 3D Ekranda Çift Yönlü 1:1 Stellarium Senkronizasyonu:**
  - **Canlı Senkron: Bağlan** düğmesi yerel Stellarium kurulumunu HTTP Uzaktan Kontrol servisi (`localhost:8090`) açık olarak otomatik başlatır ve bağlanır.
  - Hem **2D Görünüm** hem de **3D Küre** modunda kamerayı çevirdiğinizde veya yakınlaştırdığınızda Stellarium anında aynı gök koordinatına odaklanır; Stellarium içinde gezinildiğinde de AstroCounter senkronize olarak hareket eder.
* **Doğal Mozaik Boyutu, Özel Çözünürlük & 360° Dışa Aktarım (`Export`):** **Dışa Aktar (`🚀`)** panelinden **Doğal Tam Mozaik Alanı**, **1x**, **2x**, **4K**, **8K** veya **Özel Çözünürlük** seçenekleriyle `PNG`, `Kayıpsız TIFF`, `JPG`, `CSV` ve `JSON` çıktısı alabilir; boş köşe algılayan **akıllı filigran** (`AstroCounter v1.4.1` + tespit sayısı) ve **donmayı önleyen ilerleme ekranıyla** çalışabilirsiniz.

---

## Ekran Görüntüleri ve Arayüz Önizlemesi

### 1. Kırpılmış Eşdikdörtgen 2D Mozaik & Gökyüzü Tonu Eşitleme
Çoklu astrofotoğraf mozaiğinin (`124.624` tekilleştirilmiş gök cismi) otomatik gökyüzü tonu eşitleme, 88 IAU takımyıldızı, Hipparcos referans yıldızları ve hizalanamayan kare uyarılarıyla kırpılmış Plate Carrée 2D gökyüzü haritasındaki görünümü.
![2D Eşdikdörtgen Mozaik ve Gökyüzü Eşitleme](assets/screenshots/01_2d_equirectangular_mosaic.png)

### 2. 3D Gök Kubbe Planetaryum (Eşitlenmiş Canlı Görünüm)
Birleştirilmiş ve gökyüzü tonu dengelenmiş mozaik panellerinin Herkül (`M13`, `M92`), Kuzey Tacı ve Ejderha takımyıldızlarıyla birebir hizalandığı etkileşimli 360° 3D gök küresi görünümü.
![3D Gök Kubbe Planetaryum](assets/screenshots/02_3d_celestial_dome.png)

### 3. Entegre Görüntü & Işık Paneli (`Mozaik Gökyüzü Tonu Eşitle`)
Aktif hedef kapsamı (`Seçili Panel` / `Tüm Paneller`), canlı eşitleme durumu (`Aktif (7 panel • 3 ton eşitlendi)`) ve eşitleme üzerine uygulanabilen Saydamlık, Parlaklık, Pozlama ve Kontrast ayarları.
![Gökyüzü Tonu Eşitleme ve Işık Paneli](assets/screenshots/03_sky_harmonize_light_panel.png)

### 4. Gelişmiş Dışa Aktarım Paneli & Doğal Mozaik Alanı
**Doğal Tam Mozaik Alanı** (`13.775 × 7.405 px`), `1x`, `2x`, `4K`, `8K` ve **Özel Çözünürlük** seçenekleriyle `2D Mozaik`, `360° Panorama`, `CSV` ve `JSON` çıktısı sunan akıllı filigran destekli dışa aktarım ekranı.
![Gelişmiş Dışa Aktarım Paneli](assets/screenshots/04_advanced_export_panel.png)

### 5. 360° × 180° Eşitlenmiş Panoramik Gökyüzü Haritası Çıktısı
Radyal ışık kubbesi düzeltmesi uygulanmış, kesintisiz 360° × 180° panoramik gökyüzü çıktısı ve boş köşeye otomatik yerleşen `AstroCounter v1.4.1` akıllı filigranı.
![360 Panoramik Dışa Aktarım](assets/screenshots/05_360_equirectangular_export.png)

---

## Stellarium Kurulumu ve Yapılandırma

Çift yönlü gökyüzü senkronizasyonunu hem 2D hem 3D ekranda kullanmak için bilgisayarınızda Stellarium masaüstü uygulamasının kurulu olması yeterlidir.

### 1. Stellarium İndirme ve Kurulum
* **Resmi Web Sitesi:** https://stellarium.org/
* **Doğrudan Windows 64-bit Kurulum Paketi (GitHub Releases):** https://github.com/Stellarium/stellarium/releases/latest

### 2. Otomatik Bağlantı (Önerilen)
Stellarium varsayılan dizinine (`C:\Program Files\Stellarium`) kuruluysa ek bir yapılandırma gerekmez:
1. AstroCounter'ı çalıştırın ve üst araç çubuğundaki **Canlı Senkron: Bağlan** düğmesine tıklayın.
2. AstroCounter, Stellarium'u pencereli modda ve `8090` portunda HTTP Uzaktan Kontrol servisi açık olarak otomatik başlatır ve çift yönlü bağlantıyı kurar.

---

## Kurulum ve Kullanım

### Seçenek A: Kurulumsuz Taşınabilir Sürüm (Portable v1.4.1)
1. `AstroCounter-v1.4.1-portable-win-x64` klasörünü açın.
2. `AstroCounter.UI.exe` dosyasını doğrudan çalıştırın. Python, CUDA veya ayrı bir .NET çalışma zamanı kurulumu gerektirmez.

### Seçenek B: Kaynak Koddan Derleme
Gereksinimler: Windows 10/11 x64 ve [.NET 10.0 SDK](https://dotnet.microsoft.com/download).

```powershell
# Depoyu klonlayın
git clone https://github.com/ghostkronos/AstroCounter.git
cd AstroCounter

# Otomatik birim testlerini çalıştırın
dotnet test src/AstroCounter.slnx -c Release

# Uygulamayı başlatın
dotnet run --project src/AstroCounter.UI/AstroCounter.UI.csproj -c Release
```

Bağımsız taşınabilir (Portable) sürüm üretmek için:
```powershell
dotnet publish src/AstroCounter.UI/AstroCounter.UI.csproj -c Release -r win-x64 --self-contained true -o release/AstroCounter-v1.4.1-portable-win-x64
```

---

## SDSS Gözlem Verileriyle YOLO11 ONNX Modeli Eğitme

AstroCounter, Sloan Digital Sky Survey (SDSS DR16 SkyServer) üzerinden gerçek astronomik gökyüzü karelerini indirip otomatik etiketleyen ve `models/astro_yolo11n.onnx` modelini eğiten hazır bir eğitim betiği (`scripts/train_real_astro_dataset.py`) içerir:

```powershell
pip install ultralytics onnx onnxruntime requests pillow numpy
python scripts/train_real_astro_dataset.py
```

---

## Proje Dizin Yapısı

```text
AstroCounter/
├── Directory.Build.props                # Deterministik derleme yapılandırması
├── assets/                              # Arayüz logoları, simgeler, örnek görseller ve ekran görüntüleri
│   └── screenshots/                     # Arayüz önizleme ekran görüntüleri
├── models/
│   └── astro_yolo11n.onnx               # SDSS DR16 verileriyle eğitilmiş YOLO11n ONNX modeli
├── scripts/                             # SDSS DR16 veri seti oluşturucu ve YOLO11 eğitim betikleri
├── src/
│   ├── AstroCounter.slnx                # Visual Studio / .NET çözüm dosyası
│   ├── AstroCounter.Core/               # Çekirdek kütüphane (Fotometri, SAHI, WCS, Mozaik, Gökyüzü Tonu Eşitleyici, Stellarium API)
│   │   ├── Astrometry/                  # RANSAC çözücü, EquirectangularProjection, Gaia/Tycho 587K, OpenNGC, 88 Takımyıldız
│   │   ├── Export/                      # Doğal/Özel/4K/8K Mozaik, 360° Panoramik Harita, Filigran, CSV ve JSON dışa aktarıcılar
│   │   ├── Inference/                   # DirectML ONNX ve fotometrik tespit motorları
│   │   ├── Models/                      # Veri modelleri ve bölge geometrisi
│   │   ├── Processing/                  # FITS/TIFF çözücüler, MosaicSkyHarmonizer, SAHI dilimleyici
│   │   ├── Resources/                   # Gömülü OpenNGC ve 88 IAU Takımyıldız ikili veri akışları
│   │   └── Stellarium/                  # Stellarium HTTP istemcisi ve pencereli başlatıcı
│   ├── AstroCounter.UI/                 # WPF masaüstü arayüzü (MVVM, çift dilli TR/EN, 2D & 3D Küre)
│   └── AstroCounter.Tests/              # xUnit otomatik birim testleri (137 test)
├── README.md                            # İngilizce dokümantasyon (Varsayılan)
└── README.tr.md                         # Türkçe dokümantasyon
```

---

## Lisans

Bu proje MIT Lisansı altında lisanslanmıştır. Ayrıntılar için [LICENSE](LICENSE) dosyasına bakabilirsiniz.

Yıldız katalogları bu lisansın dışındadır: **ESA/Gaia/DPAC** verisidir, [CC BY-NC 3.0 IGO](https://creativecommons.org/licenses/by-nc/3.0/igo/) ile dağıtılır ve ticari amaçla kullanılamaz. Kaynak ve atıf metni: [catalogs/README.md](src/AstroCounter.Core/catalogs/README.md).
