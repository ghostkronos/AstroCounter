# AstroCounter

**Dil / Language:** [English](README.md) | **Türkçe**

[![Build & Test](https://github.com/ghostkronos/AstroCounter/actions/workflows/build-test.yml/badge.svg)](https://github.com/ghostkronos/AstroCounter/actions)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Gökyüzü fotoğraflarınız için ücretsiz bir Windows programı. Art arda çektiğiniz kareleri birleştirir, yıldızları sayar, fotoğrafın gökyüzünde nereyi gösterdiğini bulur ve hepsini kendi gök haritanızda toplar. Başlamak için gökbilim bilmeniz gerekmez.

> [!NOTE]
> Burada anlatılan arayüz **v2 önizlemesidir**. Yayımlanmış son sürüm [v1.4.1](https://github.com/ghostkronos/AstroCounter/releases) ve görünümü farklıdır.

![Başlangıç sayfası](assets/screenshots/v2/tr_01_start.png)

*Ekran görüntülerindeki gökyüzü fotoğrafları gerçek yıldız kataloğundan çizilmiştir.*

## Neler yapabilirsiniz?

**Kareleri birleştirin.** Aynı yerin birçok karesini verin; program onları yıldızlara göre hizalar, uydu izlerini ayıklar, kumlanmayı azaltır. Araya karışan dark kareleri kendisi tanır, kenar kararmasını ve şehir ışığını giderir.

**Fotoğraflarınız bir arada dursun.** Eklediğiniz her fotoğraf Fotoğraflarım'da kalır ve çalışmanız kendiliğinden kaydedilir. Asıl dosyalarınız hiç değiştirilmez ve silinmez.

![Fotoğraflarım](assets/screenshots/v2/tr_02_photos.png)

**Bir fotoğrafla ilgili her şey tek ekranda.** Işığını düzenleyin, yerini bulun, içindeki galaksi, bulutsu ve takımyıldızları görün, yıldızlarını sayın, yeni bir dosyaya kaydedin.

![Fotoğraf ekranı](assets/screenshots/v2/tr_05_photo.png)

**Kendi gök haritanızı oluşturun.** Yeri bulunan fotoğraflar haritada doğru yere oturur. Geniş açılı ve balıkgözü objektiflerin bükmesi hesaba katılır. Birden çok fotoğrafta görünen yıldız bir kez sayılır. Program emin olmadığında yanlış yer göstermez.

![Düz harita](assets/screenshots/v2/tr_03_map.png)

**Gök küresinin içinden bakın.** Aynı harita, çevrenizde dönen bir gökyüzü olarak da görünür. Bilgisayarınızda [Stellarium](https://stellarium.org/) varsa ikisi birlikte hareket edebilir.

![Gök küresi](assets/screenshots/v2/tr_04_dome.png)

**Haritayı kaydedin.** Fotoğrafların olduğu bölgeyi ya da bütün gökyüzünü PNG, TIFF veya JPG olarak, yıldız listesini CSV veya JSON olarak alın.

## Kurulum

Windows 10 veya 11 (64 bit) gerekir. [Releases](https://github.com/ghostkronos/AstroCounter/releases) sayfasından taşınabilir sürümü indirin, klasörü açın ve `AstroCounter.UI.exe` dosyasını çalıştırın. Başka bir şey kurmanız gerekmez.

**Açılan dosyalar:** DNG, FITS, TIFF, PNG, JPG, BMP. CR2, NEF ve ARW henüz açılmaz; önce DNG'ye çevirin.

Programdaki **Öğren** sayfasında (F1) ilk adımlar, çekim önerileri, sık karşılaşılan sorunlar, sözlük ve klavye kısayolları vardır.

## Stellarium ile kullanma

Gökyüzüm sayfasında yan paneldeki Katmanlar bölümünden **Stellarium'a bağlan**'a basın. Stellarium `C:\Program Files\Stellarium` klasöründe kuruluysa program onu gerekli ayarla kendisi açar. Başka yerde kuruluysa Stellarium'daki Uzaktan Kontrol eklentisini 8090 numaralı kapıda açın.

## Nasıl çalışır?

| İş | Yöntem |
|---|---|
| Yıldız sayma | Işık ölçümü (çok ölçekli, yumuşak yıldızlar için de) ve SDSS DR16 görüntüleriyle eğitilmiş YOLO11n modeli, DirectML ile ekran kartında |
| Yanlış sayım payı | Aynı arama fotoğrafın negatifinde de yapılır; orada bulunanlar gürültüdür |
| Yer bulma | Parlak yıldızların üçgenleri katalogla karşılaştırılır, aday yerler sönük yıldızlarla kanıtlanır |
| Objektif bükmesi | Düz ve balıkgözü objektif modelleri, radyal düzeltme ve ince levha eğrisi |
| Birleştirme | DirectX 12 destekli, en az 2 GB belleği olan ekran kartında; yoksa işlemcinin bütün çekirdeklerinde. Sonuç aynıdır |

**Kataloglar:** 10,5 kadire kadar 587.083 Gaia DR3 / Tycho-2 yıldızı, 15. kadire kadar 36,3 milyon yıldızlık derin katalog, 117.955 Hipparcos yıldızı, 13.963 OpenNGC cismi ve 88 takımyıldız. Derin katalog dosya sınırı nedeniyle `catalogs/deep` içinde parçalar halindedir ve derlemede kendiliğinden birleşir (254 MB).

## Kaynak koddan derleme

[.NET 10 SDK](https://dotnet.microsoft.com/download) gerekir.

```powershell
git clone https://github.com/ghostkronos/AstroCounter.git
cd AstroCounter
dotnet test src/AstroCounter.slnx -c Release
dotnet run --project src/AstroCounter.UI/AstroCounter.UI.csproj -c Release
```

Taşınabilir sürüm üretmek için:

```powershell
dotnet publish src/AstroCounter.UI/AstroCounter.UI.csproj -c Release -r win-x64 --self-contained true -o release/AstroCounter-portable-win-x64
```

Yapay zekâ modelini SDSS DR16 kareleriyle yeniden eğitmek için:

```powershell
pip install ultralytics onnx onnxruntime requests pillow numpy
python scripts/train_real_astro_dataset.py
```

| Klasör | İçinde ne var |
|---|---|
| `src/AstroCounter.Core` | Hesaplar: sayma, yer bulma, birleştirme, harita, kütüphane, kaydetme |
| `src/AstroCounter.UI` | Arayüz (WPF) |
| `src/AstroCounter.Tests` | Testler |
| `models`, `scripts` | Yapay zekâ modeli ve eğitim betiği |

## Lisans

Program [MIT lisansı](LICENSE) altındadır.

Yıldız katalogları bu lisansın dışındadır: **ESA/Gaia/DPAC** verisidir, [CC BY-NC 3.0 IGO](https://creativecommons.org/licenses/by-nc/3.0/igo/) ile dağıtılır ve ticari amaçla kullanılamaz. Kaynak ve atıf metni: [catalogs/README.md](src/AstroCounter.Core/catalogs/README.md).
