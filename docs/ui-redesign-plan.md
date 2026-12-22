# Arayüz yenileme planı

Tarih: 2026-12-20. Dal: `feature/ui-redesign` (`preview/v2` üzerinden, `2d7d58a`).
Durum: 1. aşama (ortak fotoğraf kaydı), 2. aşama (otomatik kayıt), 3. aşama (sol menü ve sayfalar), 4. aşama (Fotoğraflarım ve Başla: kartlar, bırakma, yükleme sırası), 5. aşama (fotoğraf ekranı, adım şeridi, birleştirme bu ekranda, Gökyüzüm'de tek yan panel), 6. aşama (bağlantılar: tek fotoğraf menüsü, ortak seçim, haritada ekleme listesi ve sürükleme, geri alınabilen bildirimler), 7. aşama (Öğren, sade TR/EN metinler, klavye, küçük pencere, README) ve 8. aşama (yanlış yer hatası) bitti, 2026-12-22.
Görünüm, hareket ve uzun işlemler (bölüm 9) de bitti, 2026-12-22.
Saklanan sonuçlar ve birleştirilen fotoğrafın kareleri (bölüm 10) bu dala birleştirildi ve yeni görünüme uyduruldu, 2026-12-22.
Tamamı `main` dalına alındı, 2026-12-22.

## 1. Yapı

Sol menü: **Başla**, **Fotoğraflarım**, **Gökyüzüm**, **Öğren**. Altta küçük: ayarlar ve dil.

- **Başla:** Ne yapılabileceğini gösteren kartlar (birleştir, güzelleştir, ne var, say, haritaya ekle) ve bırakma alanı.
- **Fotoğraflarım:** Tüm fotoğraflar, küçük resim ve durumlarıyla.
- **Gökyüzüm:** 2D/3D harita.
- **Öğren:** Kısa rehber ve terimler.
- **Fotoğraf ekranı:** Menüde yer almaz, bir fotoğraf açılınca gelir. Altında adım şeridi vardır:
  Birleştir → Işık → Yerini bul → Cisimler → Sayım → Paylaş.

## 2. Temel kural: tek fotoğraf, çok görünüm

Bölümler birbirine dosya göndermez. Hepsi aynı fotoğraf kaydını gösterir. Bir yerde yapılan değişiklik her yerde görünür.

Bugünkü engel: yüklenen her fotoğraf doğrudan `MosaicProject` paneli oluyor. "Kütüphanede ama haritada değil" diye bir durum yok.
Ayrıca `SelectedImagePath` ile panel listesi yol karşılaştırmasıyla eşleştiriliyor ve birleştirme penceresi ayrı bir liste tutuyor.

Yeni kayıt, `PhotoItem`:

| Alan | Anlamı |
|---|---|
| Kimlik, ad, dosya yolu, küçük resim | Aslı yerinde kalır, hiç değiştirilmez |
| Tür | Tek fotoğraf veya birleştirme sonucu |
| Kaynak kareler ve birleştirme ayarları | Yalnızca birleştirme sonucunda; tekrar birleştirmek için |
| Işık ayarları | Asla dosyaya yazılmaz, gösterirken uygulanır |
| Konum | Aranmadı / Aranıyor / Kesin / Tahmin / Bulunamadı |
| Haritada mı | Kullanıcının seçimi |
| Sayım sonucu | Hangi ayarla yapıldığı ile birlikte |

`PhotoItem`, fotoğrafın `MosaicPanel` kaydını (konum, ışık, sayım) elinde tutar; aynı bilgi ikinci bir yerde saklanmaz. `MosaicProject` yalnızca haritada olanların katman listesidir. Hesaplama kodu böylece değişmez.

## 3. Bölümler arası akışlar

### Birleştirme sonucunu haritaya alma
1. Birleştirme bitince sonuç kendiliğinden Fotoğraflarım'a eklenir. Kaynak kareler ayrı kart olmaz, sonucun içinde durur.
2. Sonuç ekranında ana düğme **Haritaya ekle**, yanında **Işığı düzenle** vardır.
3. Haritaya ekle: konum bilinmiyorsa önce aranır. Kullanıcı beklemek zorunda değildir, iş arkada sürer.
4. Bulununca "Gökyüzündeki yerine kondu" bildirimi ve **Göster** düğmesi çıkar. Göster, haritayı o fotoğrafa götürür.
5. Bulunamazsa fotoğraf haritaya konmaz. Nedeni ve denenebilecekler söylenir, fotoğraf Fotoğraflarım'da kalır.

Yeniden birleştirme aynı kaydı günceller. Haritada ikinci kopya oluşmaz, ışık ayarları korunur.

### Hızlı ekleme
- Dosyalar uygulamanın **her yerine** bırakılabilir. Davranış bulunulan yere göre değişir:

| Nereye bırakıldı | Ne olur |
|---|---|
| Başla | Ne yapılacağı önerilir |
| Fotoğraflarım | Yalnızca eklenir |
| Gökyüzüm | Eklenir, yeri aranır, bulununca haritaya konur |
| Birleştir adımı | Kare listesine eklenir |

- Aynı boyutta, yakın zamanda çekilmiş çok sayıda kare gelirse sorulur: "Bunları birleştireyim mi, ayrı ayrı mı ekleyeyim?" Kendiliğinden birleştirme yapılmaz.
- Gökyüzüm'de **+ Ekle**, Fotoğraflarım'dan seçtiren bir yan liste açar. Listeden haritaya sürüklemek de olur.
- Yükleme sürerken gelen yeni fotoğraflar sıraya girer. Bugün reddediliyorlar.

### Çıkarma ve geri alma
İki ayrı işlem, iki ayrı ad:

- **Haritadan çıkar:** Fotoğraf Fotoğraflarım'da kalır, bulunan konumu da unutulmaz. Tekrar eklemek anında olur.
- **Kütüphaneden kaldır:** Kayıt silinir, haritadan da gider. Diskteki dosya **asla** silinmez ve metinde bu yazar.

İkisinde de onay penceresi yerine birkaç saniyelik **Geri al** bildirimi olur. Haritada `Delete` tuşu yalnızca haritadan çıkarır.

### Her yerde aynı işlemler
Fotoğraf kartı, haritadaki fotoğraf ve fotoğraf ekranı aynı menüyü kullanır:
Aç, Haritaya ekle veya Haritadan çıkar, Haritada göster, Paylaş, Kütüphaneden kaldır.
Çoklu seçimde aynı işlemler toplu yapılır.

### Gezinme
- Haritadaki fotoğrafa çift tıklamak fotoğraf ekranını açar. Geri, haritaya aynı konum ve yakınlıkla döner.
- Seçim ortaktır: haritada seçilen, Fotoğraflarım'da da seçilidir.
- Süren işler menünün altında tek bir küçük alanda görünür, sayfa değişince durmaz.

## 4. Doğruluk

- Yeri bulunmamış fotoğrafa koordinat yazılmaz. Bugün varsayılan `12h 00m, +30°` görünüyor (`MainViewModel.LoadImagesAsync`).
- Dosya adında `deep_sky` geçmesi "Orion" tahminine yetmez (`CataloguePlateSolver.cs`, 343. satır). Bu kural kalkar.
- Tahmini konum haritaya kesinmiş gibi konmaz.
- Ayar değişince eski sayım "güncel değil" diye işaretlenir.

## 5. Yapım sırası

Her aşama sonunda uygulama çalışır, testler geçer ve ayrı commit olur.

1. **Temel:** `PhotoItem`, `PhotoLibrary`, harita üyeliği, iki çıkarma işlemi, geri alma. Core içinde, arayüzsüz ve testli. Bölüm 4'teki iki yanıltıcı bilgi düzeltilir.
2. **Kayıt:** Kütüphane otomatik kaydedilir (`%LOCALAPPDATA%\AstroCounter`). Önce geçici dosyaya yazılıp sonra yer değiştirilir. Taşınmış dosyalar için "Dosyayı bul".
3. **İskelet:** Sol menü ve sayfalar. Mevcut 2D/3D ekran Gökyüzüm'e taşınır.
4. **Fotoğraflarım ve Başla:** Kartlar, bırakma davranışı, yükleme sırası.
5. **Fotoğraf ekranı:** Adım şeridi. Birleştirme penceresi buraya alınır, yüzen paneller kalkar.
6. **Bağlantılar:** Haritaya ekle, Göster, yan liste, sürükleme, bildirimler, ortak seçim.
7. **Öğren ve düzen:** Öğren, TR/EN metinler, klavye, küçük pencere, README ekran görüntüleri.
8. **En son: yanlış yeri "bulundu" sayma hatası** (kullanıcı kararı, 2026-12-22). Ayrıntı bölüm 8'de.

`MainViewModel.cs` (5.322 satır) tek seferde bölünmez. Her aşamada yalnızca taşınan bölümün mantığı ayrılır.

## 6. Bitti sayılması için

- 24 kare bırak → birleştir → haritaya ekle → göster: dosya penceresi açmadan tamamlanır.
- Haritadan çıkarılıp geri eklenen fotoğraf, yeniden aranmadan aynı yere gelir.
- Uygulama kapanıp açılınca fotoğraflar, konumlar, ışık ayarları ve sayımlar yerindedir.
- Hiçbir işlem kullanıcının asıl dosyasını değiştirmez veya silmez.
- Yeri bulunamayan fotoğraf hiçbir yerde koordinatla görünmez.

## 7. Verilen kararlar

- Birleştirme sonucu haritaya kendiliğinden değil, **Haritaya ekle** düğmesiyle eklenir (kullanıcı kararı, 2026-12-20).

## 8. Bilinen hata: yanlış yer "bulundu" sayılabiliyor (çözüldü, 2026-12-22)

2026-12-22'de 1. aşama denenirken bulundu; arayüz değişikliklerinden önce de vardı.

- Yıldız kataloğundan çizilen yapay Orion karesi (merkez RA 83,8 / Dec -1, 45"/piksel, 1600x1100) Perseus'a yerleştirildi (RA 50,1 / Dec +46,75) ve "bulundu" dendi.
- Yalnızca 8 yıldız eşleşti, katalog kilidi 29 yıldızdı. Doğru çözülen karelerde kilit 682-1585 yıldızdı.
- Lens düzeltmesi (en fazla 43 piksel) sapmayı 23,9'dan 0,02 piksele indirip yanlış eşleşmeyi kusursuz gösterdi.
- Aynı yöntemle 70"/piksel Orion ve 90-130"/piksel Kuğu, 90"/piksel Büyük Ayı doğru bulundu.
- Bakılacak yer: `StarPatternPlateSolver.cs` (kabul koşulu), `CatalogLockRefiner.cs` (lens düzeltmesi).
- Bitti sayılması: yanlış yer yerine "Yeri bulunamadı" denmesi, doğru bulunanların bozulmaması, farklı bölge ve ölçeklerle testler.

Neden: milyonlarca üçgen karşılaştırılınca gökyüzünün bir yerinde 7-8 yıldız şans eseri de uyar; çözücü bu sayıyı yeterli sayıyordu. Lens düzeltmesi de her noktadan geçebildiği için küçük sapması bir şey kanıtlamıyordu.

Çözüm:

- `PlaceEvidence.cs`: aday yer, fotoğraftaki en fazla 300 yıldızla denetlenir ve bu uyumun şansla kaç kez çıkacağı hesaplanır. Denenen yer sayısı ve lens eğrisinin kullandığı yıldızlar hesaptan düşülür. Kanıtlanmayan yer verilmez; sıradaki adaya, sonra ayna görüntüsüne bakılır.
- `CatalogLockRefiner.cs`: düzeltme ancak eşleşmelerin en az dörtte üçü tek bir yumuşak lens eğrisine uyuyorsa ve bu şansla açıklanamıyorsa kabul edilir.
- Ölçüm (yapay kareler; önce → sonra): rastgele yıldızlarda yanlış yer 22/150 → 0, gerçek gökyüzünde 104/428 → 0; doğru bulunan 69 karenin hepsi aynı isabetle duruyor. Dar alan, az yıldız ve gürültülü şehir göğü karelerinde de yanlış yer kalmadı, kayıp yok.
- Gerçek fotoğraflarla henüz denenmedi. Testler: `WrongPlaceTests.cs`.

Yıldız çizimi: `HipparcosCatalog.AllStars`, kadir <= 8, zemin RGB 12,13,18, yarıçap max(1,3; 7,5 - 0,9 x kadir), saydamlık 300 - 28 x kadir (70-255 arası), bulanıklık 0,8.

### Lens bükülmesi ve geniş açı (2026-12-22)

Soru: gerçek merceklerle çekilen fotoğraflar neden bulunamıyor ya da küreye tam oturmuyor? Katalogdan çizilen 516 yapay kareyle ölçüldü: 35 mm karşılığı 12-200 mm, fıçı bükülmesi %2-10, yastık bükülmesi %3-6, balıkgözü, ortası kaymış mercek. Çizim, uygulamanın kendi hesabını kullanmaz.

Bulunan nedenler:

- Olağan bükülme asıl neden değildi: 24-28 mm karelerin hepsi zaten bulunuyordu, yalnızca köşeleri kayıyordu.
- Görüş açısı sınırı düz orantıyla hesaplanıyordu; yaklaşık 22 mm'den geniş hiçbir mercek (telefonun 0,5x kamerası) bulunamıyordu.
- Desen listesinde yalnızca 266 yıldız ve bilinen bölgeler vardı; 50-200 mm karelerin çoğu bu yüzden bulunamıyordu.
- Balıkgözü düz mercek sayılıyordu; köşeler yüzlerce piksel kayıyordu.
- Merkezden 40 dereceden uzakta düzeltmeli ve düzeltmesiz hesap farklı düzlem kullanıyordu (24 mm'de 48 derecede 72 piksel).

Çözüm:

- `SkyPatternFinder.cs`: bütün gökyüzünü, 13-191 mm düz ve 12-24 mm balıkgözü mercek varsayımlarıyla arar; eğriliği ortadan dışa doğru öğrenir. Eski yol önce denenir. Kararı yine `PlaceEvidence` verir, eşiği değişmedi.
- `WcsMatrix.Projection`: düz mercek ya da balıkgözü. Geniş karelerde ikisi de denenir, daha çok yıldızı daha küçük sapmayla oturtan kalır (`HybridPlateSolver.LockWholeFrame`).
- EXIF okunmuyor; bu ölçümlerde gerekmedi.

| Mercek | Bulunan, önce | Sonra | En kötü köşe, önce | Sonra |
|---|---|---|---|---|
| 13-16 mm | 0/60 | 60/60 | - | 0,2 px |
| 24-28 mm | 168/168 | 168/168 | 152,8 px | 0,3 px |
| 50 mm | 57/84 | 84/84 | 1,0 px | 1,0 px |
| 85 mm | 6/72 | 72/72 | 0,4 px | 0,6 px |
| 200 mm (bilinen derin gökyüzü bölgeleri) | 42/72 | 72/72 | 1,1 px | 1,1 px |
| Balıkgözü 12-15 mm | 0/36 | 36/36 | - | 1,2 px |
| Balıkgözü 24-35 mm | 24/24 | 24/24 | 327,3 px | 0,2 px |

Yanlış yer: önce 0, sonra 0. Tipik sapma ortada 0,01-0,02, kenarda 0,02-0,05 piksel.

- Ayrı 866 karelik denemede (rastgele gökyüzü, telefon, şehir ışığı, ayna görüntüsü, dar alan, az yıldız, rastgele yıldız): bulunan 136 → 405, yanlış yer 0, önceden bulunup kaybolan 0. Rastgele yıldızlı 150 karenin hiçbirine yer verilmedi.
- Bedeli: yer bulunamayan fotoğraf tek başına yaklaşık 3-6 saniye sürüyor (önce 1-2); arama tabloları bir kez kurulunca bellekte yaklaşık 215 MB kalıyor.
- Kalan sınırlar: kareye az yıldız oturuyorsa (gürültülü şehir göğü, yaklaşık 110 yıldızdan az) köşeler 30-70 piksel kayabilir; bir şehir karesinde köşe sapması 4,5'ten 33 piksele çıktı. 3 dereceden dar kareler yalnızca bilinen bölgelerde bulunur.
- Kütüphane kaydı mercek türünü de yazar. Bu alanın olmadığı eski kayıtlar eskisi gibi açılır.
- Tek düz dönüşüm geniş açılı fotoğrafı bükemez: 24 mm'de ortalama 53, en çok 155 piksel sapma ölçüldü. Ekrandaki 2B harita ve 3B küre bunu kullanmıyordu; dışa aktarılan 2B görüntü, yıldız işaretleri ve kenar geçişleri kullanıyordu. Artık hepsi `PanelPlacement` ile gökyüzünü nokta nokta izler.
- Testler: `LensTests.cs`.

### Gerçek fotoğraflar (2026-12-22)

Kullanıcının kendi gece çekimlerinden bir örneklemle ölçüldü: telefon JPG'leri, ham DNG kareler, dışa aktarılmış TIFF'ler ve yığınlar. Fotoğraflar yalnızca okundu; depoda hiçbiri yok, testlerdeki kareler yine katalogdan çizilir.

| Grup | Yıldızlı kare | Bulunan, önce | Sonra |
|---|---|---|---|
| Telefon JPG (12 ve 108 MP) | 16 | 9 | 16 |
| Ham DNG | 17 | 8 | 17 |
| Dışa aktarılmış TIFF | 8 | 6 | 8 |
| İşlenmiş yığınlar | 13 | 12 | 13 |
| Doğrusal (işlenmemiş) panel yığınları | 9 | 5 | 9 |

"Önce", mercek düzeltmesinden önceki sürümdür (`05ad4bd`). Gündüz panoraması ve yalnızca gürültü olan iki kare reddedildi. Yanlış yer görülmedi. Sabit ayakla çekilen serilerde yer, gökyüzünün dönüş hızıyla ilerliyor; izli karelerde yıldızlar izin üstünde, poz süresi kadar kalıyor.

Gerçek fotoğrafların gösterdiği hatalar ve çözümleri:

- Doğrusal 32 bit yığınlar neredeyse simsiyah açılıyordu. Gökyüzü aralığın en altına sıkışmışsa artık aralığı gökyüzü belirler (`ImagePreprocessor`).
- Bulutlu karelerde aday listesini bulut parçaları dolduruyordu. Diğer yollar yer bulamazsa, yıldızı hemen çevresindeki göğe göre ölçen `PhotometricStarFinder` listesi de denenir. Kanıt eşiği aynı.
- Düz mercek ile balıkgözü arasında yanlış seçim köşeleri 2-3 piksel kaydırıyordu. Seçimi artık ortadan köşeye her bölgenin eşit sayıldığı bir ölçü yapar (`WholeFrameLock.Agreement`); balıkgözü açıkça daha iyi olmalıdır.
- Sınırlar 12 MP'ye göreydi; daha büyük karelerde piksel sayısıyla büyür. Yıldızları iz bırakmış karelerde ikinci, daha gevşek bir deneme yapılır.
- Aydınlık gökte yanmış parlak yıldızlar listenin gerisine düşüyordu; oturtma başarısız olursa yıldızlar büyüklüğe göre sıralanıp yeniden denenir.
- `.tif` adıyla kaydedilmiş DNG açılmıyordu; artık içeriğinden tanınır.

Yer doğruluğu: yıldızı keskin karelerde sapma ortada 0,4-0,8, kenarda 0,4-0,9, köşede çoğunlukla 0,6-2 piksel. 108 MP karelerde yaklaşık 2,5-4,5 piksel; 82-292 saniyelik izli karelerde yaklaşık 3 piksel. Çok uzun izli bir karede (yaklaşık yarım saat) yer doğru ama yıldız eşlemesi yaklaşıktır.

Ölçülen mercek (ana kamera): düz mercek, 35 mm karşılığı 25,0 mm, köşede yaklaşık %1,1-1,4 dışa bükülme, ortası yaklaşık 12-15 piksel kaymış. JPG, DNG, TIFF ve yığınlarda aynı çıktı: bu telefonda JPG'nin merceği ayrıca düzeltilmiyor. Çözücü bu sayıları kullanmaz.

- Komşu panel yığınları gökyüzünde ortanca 0,5-0,8 piksel uyuşuyor. Dışa aktarılan 2B görüntüde aynı yıldız, komşu iki panelde ortanca 24, en çok 148 piksel ayrı çiziliyordu; `PanelPlacement` ile tek noktada (testte 0,1 pikselin altında).
- JPG'deki EXIF yönü uygulanmıyor; fotoğraf yan görünür, yer bundan etkilenmez. Şimdi değiştirmek kayıtlı fotoğrafların yerini bozar.
- Yapay kareler yeniden ölçüldü: 516/516 bulundu; ayrı 866 karede bulunan 405 → 454, kaybolan 0, yanlış yer 0.
- Bedeli: yer bulunamayan fotoğrafta bir arama daha yapılır, süre yaklaşık iki katına çıkar. 35 mm balıkgözünde köşe sapması 0,1'den 2,4 piksele çıktı; gürültülü şehir göğünde bazı köşeler iyileşti, bazıları kötüleşti (en çok 73 piksel).
- Testler: `HardPhotoTests.cs`.

## 9. Görünüm, hareket ve uzun işlemler (2026-12-22)

Kullanıcının isteği: modern ve sade bir görünüm, hiçbir şeyin bir anda atlamaması, uzun işlerde uygulamanın donmadığının açıkça görünmesi.

### Görünüm

- Arayüz renksiz gridir; renk yalnızca gökyüzünde, fotoğraflarda ve durum işaretlerindedir. Bütün renkler `Theme.xaml` içinde adlıdır.
- Üç çeşit düğme vardır: sayfanın asıl işi için beyaz, diğer işler için gri, ikincil işler için zeminsiz. Çerçeve, gölge ve renk geçişi yoktur.
- Pencere çerçevesi de uygulamayla aynı renktedir (Windows 11; eski sürümlerde Windows'un rengi kalır).

### Hareket

`Motion/` klasöründedir. Yeni bir şey gösterirken `Visibility` yerine bunlar kullanılır:

| Araç | Ne yapar |
|---|---|
| `Motion.Shown`, `Motion.From` | Yumuşakça belirir ve kaybolur |
| `Reveal` | Yer açarak açılır, çevresindekiler kayar |
| `GlidePanel` | Kartlar yeni yerlerine kayar |
| `Rail` | Seçim işareti düğmeler arasında kayar |
| `Motion.Text`, `Number`, `Value`, `Picture` | Yazı, sayı, çubuk ve resim yumuşakça değişir |
| `Glide` | Harita ve küre yeni bakışa kayar |

Windows'ta animasyonlar kapalıysa hepsi anında olur.

### Uzun işlemler

- Dönen yıldız izleri (`StarTrail`), yüzde, o anki iş ve geçen süre birlikte görünür. İzler kendi iş parçacığında çizilir; ekran meşgulken de döner.
- Birleştirme sayfasının ortasında, harita kaydederken bütün pencerede, diğer işlerde altta bir kartta durur. Başka sayfaya geçilince kart görünmeye devam eder.

### Kaldırılan donmalar

14 gerçek fotoğrafla ölçüldü. Bilgisayar o sırada başka programlarla yüklüydü, süreler üst sınır sayılmalıdır.

| Ne zaman | Önce | Sonra |
|---|---|---|
| Sayım bitince | 8,9 sn | 0,2-0,6 sn |
| Kütüphane açılırken | 4,1 + 3,2 sn | 0,6-0,7 sn |
| Dil değişince | 2,6 sn | yaklaşık 0,25 sn |

Kenar geçişlerinin yeni hesabı 12 rastgele haritada (90 fotoğraf) eskisiyle birebir aynı sonucu verdi. Pencere ilk açılırken yaklaşık 3 saniye boyunca açılış ekranı görünür; bu süre kısaltılmadı.

## 10. Saklanan sonuçlar ve birleştirilen fotoğrafın kareleri

İşlenmiş bir fotoğraf her açılışta yeniden işlenmez. Sonuç, kullanıcı yeniden isteyene kadar olduğu gibi kalır.

- **Saklananlar:** yer (aranıp bulunamadıysa o da), yıldız sayımı ve ölçülen kumlanma, haritadaki ortak sayım ve çizilmiş harita resmi. Son ikisi `map/` klasöründe birer dosyadır; neyden yapıldıkları değişince (`MapKey`) kendiliğinden yenilenir, harita boşalınca silinir. Bozuk ya da eksik dosya yeniden yapılır (`CheckedFile`: sonunda sağlama toplamı).
- **Asıl fotoğrafın ekran resmi ayrıca saklanmaz:** 15 fotoğrafı okumak yaklaşık 0,8 sn tutuyor.
- **Eski sayım:** Yöntem, ayar, model ya da sayım sürümü (`MosaicStarCounter.CountingVersion`) farklıysa eski sayım gösterilir, "güncel değil" denir ve "Yeniden say" önerilir. Kendiliğinden sayılmaz. Yıldız arama değişirse `CountingVersion`, yıldız birleştirme değişirse `MergingVersion`, harita çizimi değişirse `MapKey.DrawingVersion` artırılmalıdır.
- **Dosyası değişen fotoğraf:** Eski yer ve sayım korunur, açıkça söylenir ve "Yeniden işle" önerilir. Boyutu da değiştiyse eski sonuçlar yeni resmin üzerine çizilmez ve harita kaydedilmez.
- **Kareler:** Uygulamada birleştirilen fotoğrafın altında hangi karelerden yapıldığı yazar: birleştirilenler, kullanılmayanlar ve nedeni, dark ve flat kareler, yerinde olmayan dosyalar. Bu bilgi kaydedilmeden önce birleştirilenlerde yalnızca verilen kareler gösterilir ve hangilerinin kullanıldığının bilinmediği söylenir. Başka fotoğraflarda bu bölüm hiç yoktur.

Ölçüm (15 fotoğraf, haritada 88.770 yıldız, aynı bilgisayar): açılış önce 32-33 sn, sonra yaklaşık 4 sn. Yeni sürümün ilk açılışı eski sayımları çevirdiği için yaklaşık 28 sn sürer.

## 11. İkinci tur (2026-12-22 ve 23, dal `feature/v2`)

Kullanıcının denemeden sonra verdiği listedeki işler. "Öğren" sayfasının adı artık "Yardım"dır.

- **İşaretler:** Düz harita, gök küresi ve fotoğraf aynı işaret katmanını çizer. Yazılar üst üste gelmez; tıklanınca küçük bir bilgi kartı açılır, kaydırınca ya da uzaklaşınca kapanır. Katmanlar gruplara ayrılır.
- **Işık:** Köşe kararması ve kumlanma için ayrı ayar vardır. Fotoğrafa basılı tutunca aslı görünür. Görünürlük gibi ayarlar seçili fotoğraflara uygulanır.
- **Çok karanlık fotoğraf:** Ham dosyada okunurken, ötekilerde pozlama ayarıyla aydınlatılır (`DarkPhoto`); birleştirmede hizalamadan önce yapılır. DNG sayımlarının sürümü bu yüzden bir ileridedir (`MosaicStarCounter.VersionFor`). JPG'nin çekim yönü uygulanır.
- **Stellarium:** Eklentiyi ve Stellarium'u program açar, gökyüzünün duruşunu ondan alır, bağlantı bitince kuzey yine yukarıdadır. Ayrıntı: `docs/stellarium.tr.md`.
- **Harita dosyası (`.astromap`):** Fotoğraf kopyaları, yerleri ve sayımlarıyla tek dosya. Ayrı pencerede, ayrı bir klasörden açılır; açanın kendi kütüphanesine dokunmaz. Windows'ta dosya türü olarak kaydedilmez.
- **Öğretici:** Her sayfa ilk açılışta kendini tanıtır; atlanabilir, tümden kapatılabilir, menüden yeniden açılır. `Tour.Spot` ile işaretlenen parça aydınlık kalır.
- **Gözlem defteri:** 26 başarım (`Core/Library/Logbook.cs`). Öğretici açıkken bildirim gösterilmez.
- **Oyun:** Uzun işlerde arkada kayan yıldızlar geçer, tıklanınca yakalanır.
- **Güncelleme:** `Core/Updates/AppUpdater` GitHub'daki son sürüme bakar, paketi özetiyle (sha256) doğrular ve kütüphanenin yanına açar. Kapanışta yeni sürümün kendisi `--install-update` ile başlar, eskisinin yerine geçer; bir dosya değiştirilemezse hepsi geri konur. Kullanıcının dosyalarına dokunulmaz. Yalnızca yayınlanmış pakette çalışır. Sürüm sayısını `release.yml` etiketten alır; paketin adı `win-x64.zip` ile bitmelidir.
- **Sol menü** Ctrl+M ile yalnızca simgelere daralır; durum saklanır. Alttaki konum artık ekranın ortasıdır.
- **Işık ve eşitleme:** Göğü eşitlenen bir fotoğrafa elle verilen karartma ikinci kez uygulanmaz (`MosaicSkyHarmonizer.LookAfterEvening`).
- **Sayılar** programın dilinde yazılır (`Numbers`), Windows ayarına bakılmaz.
