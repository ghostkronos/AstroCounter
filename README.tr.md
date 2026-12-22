# AstroCounter

**Dil / Language:** [English](README.md) | **Türkçe**

[![Build & Test](https://github.com/ghostkronos/AstroCounter/actions/workflows/build-test.yml/badge.svg)](https://github.com/ghostkronos/AstroCounter/actions)
[![License: AGPL-3.0](https://img.shields.io/badge/License-AGPL--3.0-blue.svg)](LICENSE)

Gökyüzü fotoğraflarınız için ücretsiz bir Windows programı. Art arda çektiğiniz kareleri birleştirir, yıldızları sayar, fotoğrafın gökyüzünde nereyi gösterdiğini bulur ve hepsini kendi gök haritanızda toplar. Başlamak için gökbilim bilmeniz gerekmez.

**[Son sürümü indirin](https://github.com/ghostkronos/AstroCounter/releases/latest)**, [Kurulum](#kurulum), [İlk adımlar](#i̇lk-adımlar), [Sık sorulanlar](#sık-sorulanlar), [Kaynak koddan derleme](#kaynak-koddan-derleme)

![Başlangıç sayfası](assets/screenshots/v2/tr_01_start.png)

*Ekran görüntülerindeki gökyüzü fotoğrafları gerçek yıldız kataloğundan çizilmiştir.*

## Neler yapabilirsiniz?

**Kareleri birleştirin.** Aynı yerin birçok karesini verin; program onları yıldızlara göre hizalar, uydu izlerini ayıklar, kumlanmayı azaltır. Araya karışan dark kareleri kendisi tanır, kenar kararmasını ve şehir ışığını giderir. Çok karanlık çıkmış kareleri önce aydınlatır.

**Fotoğraflarınız bir arada dursun.** Eklediğiniz her fotoğraf Fotoğraflarım'da kalır ve çalışmanız kendiliğinden kaydedilir: yerler ve sayımlar sonraki açılışta hazırdır, yalnızca siz isteyince yeniden hesaplanır. Birleştirilmiş bir fotoğrafın altında hangi karelerden oluştuğunu görürsünüz. Asıl dosyalarınız hiç değiştirilmez ve silinmez.

![Fotoğraflarım](assets/screenshots/v2/tr_02_photos.png)

**Bir fotoğrafla ilgili her şey tek ekranda.** Işığını düzenleyin, köşe kararmasını giderin, kumlanmayı istediğiniz kadar azaltın; aslıyla karşılaştırmak için fotoğrafa basılı tutun. Yerini bulun, bir galaksiye, bulutsuya ya da yıldıza tıklayıp ne olduğunu okuyun. Yıldızlarını sayın, yeni bir dosyaya kaydedin.

![Fotoğraf ekranı](assets/screenshots/v2/tr_05_photo.png)

**Kendi gök haritanızı oluşturun.** Yeri bulunan fotoğraflar haritada doğru yere oturur. Geniş açılı ve balıkgözü objektiflerin bükmesi hesaba katılır. Birden çok fotoğrafta görünen yıldız bir kez sayılır. Program emin olmadığında yanlış yer göstermez.

![Düz harita](assets/screenshots/v2/tr_03_map.png)

**Gök küresinin içinden bakın.** Aynı harita, çevrenizde dönen bir gökyüzü olarak da görünür. Bilgisayarınızda [Stellarium](https://stellarium.org/) varsa ikisi birlikte ve aynı duruşla hareket edebilir.

![Gök küresi](assets/screenshots/v2/tr_04_dome.png)

**Gökyüzünüzü paylaşın.** Bütün haritayı tek bir `.astromap` dosyası olarak kaydedin. Dosyayı AstroCounter'da açan kişi, fotoğrafları ve sayımlarıyla birlikte sizin gökyüzünüzde gezer; kendi haritası değişmez. Dosyada fotoğrafların kopyaları vardır; klasör adları ve çekim yeri gibi kamera bilgileri yoktur. Haritayı PNG, TIFF veya JPG olarak, yıldız listesini CSV veya JSON olarak da alabilirsiniz.

**Gözlem defterinizi doldurun.** Kaç yıldız, takımyıldız ve Messier cismi topladığınızı gösterir; ulaşılacak 26 başarım vardır.

![Gözlem defteri](assets/screenshots/v2/tr_06_logbook.png)

**Kaybolmazsınız.** Her sayfa ilk açılışta kendini tanıtır. Öğreticiyi atlayabilir, tümden kapatabilir ya da **Bu sayfayı tanıt** ile yeniden açabilirsiniz. Program çalışırken gökyüzüne de bakın: kayan yıldızlar yakalanabilir.

## Kurulum

Windows 10 veya 11 (64 bit) gerekir. [Releases](https://github.com/ghostkronos/AstroCounter/releases/latest) sayfasında iki paket var, istediğinizi alın:

- **Kurulumlu:** `AstroCounter-Setup-win-x64.exe`. Programı kendi kullanıcı hesabınıza kurar ve Başlat menüsüne ekler. Yönetici izni istemez.
- **Kurulumsuz:** `AstroCounter-portable-win-x64.zip`. Bir klasöre açıp `AstroCounter.UI.exe` dosyasını çalıştırın.

Başka bir şey kurmanız gerekmez. Paketler imzalı olmadığı için Windows ilk açılışta uyarabilir: **Ek bilgi**'ye, sonra **Yine de çalıştır**'a basın.

**Güncellemeler:** Program açılınca GitHub'da yeni sürüm olup olmadığına bakar, varsa arka planda indirir ve siz programı kapatınca kurar. Fotoğraflarınız, haritanız, sayımlarınız ve ayarlarınız ayrı bir klasörde (`%LOCALAPPDATA%\AstroCounter`) durduğu için yerinde kalır. Bu sırada sizinle ilgili bir bilgi gönderilmez. İstemezseniz Yardım sayfasından kapatabilirsiniz. 1.4.1 ve öncesinde bu özellik yoktur; o sürümlerden geçerken yenisini bir kez elle indirin.

**Açılan dosyalar:** DNG, FITS, TIFF, PNG, JPG, BMP. CR2, NEF ve ARW henüz açılmaz; önce DNG'ye çevirin.

**Bilgisayar:** Kurulu program yaklaşık 550 MB yer kaplar. DirectX 12 destekli, en az 2 GB belleği olan bir ekran kartı birleştirmeyi hızlandırır; yoksa program işlemciyle çalışır. İnternet yalnızca güncellemeler için kullanılır, fotoğraflarınız bilgisayarınızdan çıkmaz.

**Kaldırmak:** Kurulumlu sürümü Windows Ayarları'ndaki uygulama listesinden kaldırın, kurulumsuz sürümde klasörü silin. Kütüphaneniz `%LOCALAPPDATA%\AstroCounter` klasöründe kalır; onu da istemiyorsanız ayrıca silin. Asıl fotoğraf dosyalarınız bu klasörde değildir.

## İlk adımlar

1. **Fotoğraf ekleyin.** Dosyayı ya da klasörü pencereye bırakın. Aynı yerin birçok karesini çektiyseniz önce **Kareleri birleştir** ile tek fotoğraf yapın. Birleştirme sonucu haritaya siz isteyince eklenir.
2. **Fotoğrafı açın.** Fotoğraflarım'da üstüne tıklayın. Alttaki şeritte sırayla Birleştir, Işık, Yerini bul, Cisimler, Sayım ve Paylaş vardır; istediğinizden başlayabilirsiniz.
3. **Gökyüzünüzde görün.** Yeri bulunan fotoğrafı haritaya ekleyin. Düz harita ile gök küresi arasında üstteki düğmelerle geçin, bir yıldıza ya da cisme tıklayıp bilgisini okuyun.

**Daha iyi sonuç için:** Üçayak ve zamanlayıcı kullanın. Parlak bir yıldıza elle netleyin. Tek uzun poz yerine çok sayıda kısa kare çekin. Olanak varsa DNG kaydedin; sönük yıldızlar JPG'de kaybolur.

Programdaki **Yardım** sayfasında (F1) ilk adımlar, çekim önerileri, sık karşılaşılan sorunlar, sözlük ve klavye kısayolları vardır.

## Stellarium ile kullanma

Gökyüzüm sayfasında yan paneldeki Katmanlar bölümünden **Stellarium'a bağlan**'a basın. Program, Stellarium'un Uzaktan Kontrol eklentisini açar, eski ayarların bir kopyasını saklar ve Stellarium'u başlatır.

Elle nasıl yapılır, bağlanmazsa ne yapmalı, tam olarak ne değişir: [AstroCounter ve Stellarium](docs/stellarium.tr.md).

## Sık sorulanlar

**Fotoğrafın yeri bulunamadı.** En sık nedenler çok az yıldız, bulut, bulanıklık ya da kadrajın çoğunu ağaç ve binaların kaplamasıdır. Aynı yerin birkaç karesini birleştirmek çoğu zaman yardımcı olur.

**Yıldız sayısı çok fazla ya da çok az.** Fotoğrafın Sayım bölümünde hassasiyeti değiştirin; ağaç, lamba ya da tarih yazısı varsa o alanı dışarıda bırakın.

**Fotoğraf listede ama dosyası bulunamıyor.** Dosya taşınmış ya da adı değişmiştir. **Dosyayı bul**'a basıp yeni yerini gösterin.

**Yanlışlıkla kaldırdım.** Ctrl+Z ile geri alın.

**Bir hata gördüm.** [Yeni bir issue açın](https://github.com/ghostkronos/AstroCounter/issues/new) ve ne yaparken olduğunu yazın. Hataların kaydı `%LOCALAPPDATA%\AstroCounter\errors.log` dosyasındadır. İçinde klasör adları geçebilir; eklemeden önce bakın.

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
python scripts/download_real_astro_dataset.py
python scripts/train.py
```

| Klasör | İçinde ne var |
|---|---|
| `src/AstroCounter.Core` | Hesaplar: sayma, yer bulma, birleştirme, harita, kütüphane, kaydetme |
| `src/AstroCounter.UI` | Arayüz (WPF) |
| `src/AstroCounter.Tests` | Testler |
| `models`, `scripts` | Yapay zekâ modeli ve eğitim betiği |

## Lisans

Telif hakkı (c) 2026 AstroCounter katkıcıları. Program, [GNU Affero Genel Kamu Lisansı sürüm 3](LICENSE) altında özgür yazılımdır: kullanabilir, değiştirebilir, değiştirilmiş haliyle de dağıtabilirsiniz; aynı lisansla kalması ve kaynak kodunun açık olması gerekir. Hiçbir garanti verilmez. v1.4.1 ve öncesinin kaynak kodu MIT lisansıyla yayımlanmıştı.

Yıldız katalogları bu lisansın dışındadır: **ESA/Gaia/DPAC** verisidir, [CC BY-NC 3.0 IGO](https://creativecommons.org/licenses/by-nc/3.0/igo/) ile dağıtılır ve ticari amaçla kullanılamaz. Kaynak ve atıf metni: [catalogs/README.md](src/AstroCounter.Core/catalogs/README.md).

Gök cismi kataloğunun (OpenNGC), takımyıldız çizgilerinin ve YOLO modelinin de kendi koşulları vardır: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). AstroCounter'ın Stellarium projesiyle bir bağı yoktur ve proje tarafından onaylanmış değildir.
