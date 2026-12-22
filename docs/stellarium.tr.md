# AstroCounter ve Stellarium

**Dil / Language:** [English](stellarium.md) | **Türkçe**

[Stellarium](https://stellarium.org/) ücretsiz bir gökyüzü programıdır. İkisi bağlıyken haritanız ile Stellarium aynı yere bakar: birini oynatınca öteki de gelir. Harita, gökyüzünün Stellarium'daki duruşunu da alır (hangi yön yukarıda). Bağlantı bitince yine kuzey yukarıda olur.

## Kendiliğinden

1. Stellarium'u [stellarium.org](https://stellarium.org/) adresinden kurun. Bir kez açıp kapatın; ayar dosyasını o zaman yazar.
2. AstroCounter'da **Gökyüzüm** sayfasını, oradan **Katmanlar** bölümünü açın ve **Stellarium'a bağlan**'a basın.

Program, Stellarium'un kendi Uzaktan Kontrol eklentisini açar ve Stellarium'u başlatır. `%APPDATA%\Stellarium\config.ini` dosyasında değiştirdiği yalnızca şudur:

```ini
[plugins_load_at_startup]
RemoteControl = true

[RemoteControl]
autostart = true
```

Dosyanın eski hali yanında `config.ini.astrocounter-yedek` adıyla saklanır. Stellarium eklentisi kapalı olarak zaten açıksa program dosyaya dokunmaz, çünkü Stellarium üzerine yazar; Stellarium'u kapatıp düğmeye yeniden basın.

## Elle

Düğme işe yaramazsa ya da ayarı kendiniz yapmak isterseniz bu yolu izleyin. Parantez içindekiler Stellarium'un İngilizce adlarıdır; Türkçe adlar sürüme göre biraz değişebilir.

1. Stellarium'u açın ve **F2**'ye basın (Configuration, yapılandırma penceresi).
2. **Eklentiler** (Plugins) sekmesine geçin, listeden **Uzaktan Kontrol**'ü (Remote Control) seçin.
3. **Başlangıçta yükle** (Load at startup) kutusunu işaretleyin. Bu olmadan eklenti bir sonraki açılışta yine kapalı olur.
4. **Stellarium'u kapatıp yeniden açın.** Eklenti yalnızca Stellarium açılırken yüklenir.
5. Yine **F2, Eklentiler, Uzaktan Kontrol**'e gidin ve **yapılandır** (configure) düğmesine basın.
6. **Sunucu etkin** (Server enabled) kutusunu, bir de her seferinde uğraşmamak için **Açılışta kendiliğinden başlat** (Enable automatically on startup) kutusunu işaretleyin.
7. Kapı numarasını (port) **8090**, parolayı kapalı bırakın.
8. Pencerede ayarları kaydetme düğmesi varsa basın. AstroCounter'da **Stellarium'a bağlan**'a basın.

Eklentiyi AstroCounter olmadan denemek için, Stellarium açıkken tarayıcınızda <http://localhost:8090> adresini açın. Stellarium'un denetimlerinin olduğu bir sayfa gelmelidir.

## Bağlanmıyorsa

| Ne oluyor | Ne yapmalı |
|---|---|
| `localhost:8090` sayfası açılmıyor | Eklenti yüklü değil ya da sunucusu kapalı: 3-6. adımlar |
| Çalışıyordu, yeniden açınca çalışmıyor | **Load at startup** ya da **Enable automatically on startup** işaretli değil |
| 8090'ı başka bir program kullanıyor | Eklentinin penceresinde başka bir numara seçin; AstroCounter onu Stellarium'un ayarından okur |
| Parola konmuş | Eklentinin penceresinden kapatın; AstroCounter parola giremez |
| Stellarium bulunamıyor | Alışılmadık bir klasördedir: önce kendiniz açın, sonra düğmeye basın |
| Windows güvenlik duvarını soruyor | İki program da aynı bilgisayarda; başka ağlardan erişim gerekmez |

## Geri almak için

Stellarium'da **Load at startup** işaretini kaldırın. Ya da Stellarium'u kapatıp `config.ini.astrocounter-yedek` dosyasını `config.ini` yerine koyun.

## Lisans ve ad

AstroCounter ayrı bir programdır. İçinde Stellarium'un kodu yoktur ve Stellarium'la birlikte dağıtılmaz; onunla belgelenmiş [Uzaktan Kontrol arayüzü](https://stellarium.org/doc/head/remoteControlDoc.html) üzerinden, HTTP ile konuşur. Stellarium, GNU GPL sürüm 2 ya da sonrası ile dağıtılan özgür bir yazılımdır. Özgür Yazılım Vakfı, [soketlerle](https://www.gnu.org/licenses/gpl-faq.html#MereAggregation) konuşan programları olağan durumda ayrı programlar sayar.

Stellarium, sahibinin tescilli markasıdır; adı burada yalnızca AstroCounter'ın neyle çalıştığını söylemek için geçer. AstroCounter'ın Stellarium projesiyle bir bağı yoktur ve proje tarafından onaylanmış değildir.
