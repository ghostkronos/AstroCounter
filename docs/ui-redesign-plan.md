# Arayüz yenileme planı

Tarih: 2026-12-20. Dal: `feature/ui-redesign` (`preview/v2` üzerinden, `2d7d58a`).
Durum: 1. aşama (ortak fotoğraf kaydı), 2. aşama (otomatik kayıt), 3. aşama (sol menü ve sayfalar) ve 4. aşama (Fotoğraflarım ve Başla: kartlar, bırakma, yükleme sırası) bitti, 2026-12-22.
Sıradaki: 5. aşama, fotoğraf ekranı. O gelene kadar yeri bulunamayan ve yalnızca listede duran bir fotoğraf büyük açılamıyor; 5. aşamada çözülecek.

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
