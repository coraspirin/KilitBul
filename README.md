# KilitBul

"Bu dosya başka bir programda açık olduğundan işlem tamamlanamıyor" hatası aldığınızda,
dosyayı **hangi uygulamanın kullandığını** gösterir ve isterseniz o uygulamayı durdurur.

- **Windows 11** içindir; Dosya Gezgini'nin modern sağ tık menüsüne asma kilit ikonlu **"Kilit Bul"** öğesi ekler.
- Dosya ve klasörlerde çalışır (klasörde alt klasörlerdeki tüm dosyalar taranır).
- Küçük, sade bir pencere: kilitleyen uygulamaların listesi ve tek bir **"Seçilen uygulamayı durdur"** butonu.

## Kurulum

1. [Releases](https://github.com/coraspirin/KilitBul/releases/latest) sayfasından `KilitBul-Setup-<sürüm>.exe`
   dosyasını indirip çalıştırın ve yönetici onayı verin.
   Program `C:\Program Files\Kilit Bul\` altına kurulur; .NET kurulumu gerekmez.
2. Kurulum Başlat menüsüne veya masaüstüne kısayol koymaz. Uygulama yalnızca sağ tık menüsünden açılır:
   dosya veya klasöre sağ tık → 🔒 **Kilit Bul**. (Hemen görünmezse Dosya Gezgini'ni kapatıp açın.)
3. Kaldırmak için: **Ayarlar → Uygulamalar** → **Kilit Bul** → Kaldır.

> Kurulum dosyası dijital olarak imzalı olmadığından Windows SmartScreen uyarı verebilir:
> **Daha fazla bilgi → Yine de çalıştır**.

### Güncellemeler

Kilit Bul her açıldığında [son sürümü](https://github.com/coraspirin/KilitBul/releases/latest) denetler.
Yeni bir sürüm varsa pencerede **"Güncelle"** şeridi çıkar; tıklayınca kurulum dosyası indirilir, GitHub'ın
bildirdiği SHA-256 özetiyle doğrulanır ve kurulum başlatılır. İnternet yoksa denetim sessizce atlanır.

### Kurulum ne yapar?

Windows 11'in modern menüsüne yalnızca imzalı bir uygulama paketi öğe ekleyebilir. Bu yüzden kurulum:

- `KilitBul.exe`, menü eklentisi `KilitBulShell.dll` ve küçük bir **sparse MSIX paketini** Program Files'a kopyalar,
- paketi imzalayan, her sürümde yeniden üretilen **kendinden imzalı "CN=KilitBul" sertifikasını** bu bilgisayarın
  *Güvenilir Kişiler* deposuna ekler (kaldırırken siler; sertifikanın özel anahtarı hiçbir yerde saklanmaz),
- paketi kurulumu yapan Windows kullanıcısı için kaydeder.

## Kullanım

1. Silinemeyen dosya/klasöre sağ tıklayın → **Kilit Bul**.
2. Açılan pencerede o öğeyi kullanan uygulamalar ikonlarıyla listelenir.
3. Bir uygulamayı seçip **Seçilen uygulamayı durdur**'a basın (veya `Delete`), onaylayın → uygulama kapatılır
   ve liste yenilenir. Liste boşalınca dosyayı silebilir veya taşıyabilirsiniz.

İpuçları: `F5` listeyi yeniler, `Esc` onayı veya pencereyi kapatır. Başka bir kullanıcının ya da yönetici olarak
çalışan bir uygulamayı durdurmak gerekiyorsa Kilit Bul yalnızca o işlem için yönetici izni (UAC) ister.
Sistem için kritik işlemler (System, csrss, lsass, winlogon vb.) soluk gösterilir ve seçilemez.

## Nasıl çalışır?

Windows'un resmi **Restart Manager API**'si (`rstrtmgr.dll`, Windows Installer'ın "dosyalar kullanımda"
penceresinde kullandığı mekanizma) ile dosyaları açık tutan işlemler sorgulanır. Klasörlerde dosyalar
1000'erli gruplar halinde sorgulanır; sonuç dönen gruplar ikiye bölünerek hangi dosyanın hangi işlem
tarafından kilitlendiği bulunur. Ayrıca klasör altından exe/dll yüklemiş işlemler de listelenir.

Restart Manager klasör tutamaçlarını görmediği için (ör. çalışma dizini o klasör olan bir `cmd`, `bash`,
`python` veya klasörü izleyen bir uygulama) sistemdeki açık tutamaçlar da `NtQuerySystemInformation` ile
taranır ve hedefin altındakiler listeye eklenir. 260 karakteri aşan uzun yollar da desteklenir.

## Bilinen kısıtlar

- Yalnızca Windows 11 (64 bit) desteklenir.
- Menü öğesi kurulumu yapan Windows kullanıcısı için kaydedilir; aynı bilgisayardaki başka kullanıcı hesaplarında görünmez.
- Normal kullanıcı olarak çalışırken yönetici olarak çalışan veya başka kullanıcıya ait işlemlerin klasör
  tutamaçları (ör. çalışma dizini) okunamaz; bu işlemler listede görünmeyebilir.
- Erişim izni olmayan alt klasörlerdeki dosyalar taramada atlanır.
- Çekirdek sürücülerinin tuttuğu kilitler (ör. antivirüs filtreleri) görünmez.

## Geliştirme

Gereksinim: .NET 8 SDK.

```
dotnet build
dotnet test                                                  # yalnızca Windows'ta
dotnet publish src/KilitBul -c Release -r win-x64 -o dist     # tek exe
```

Kurulum dosyası Windows SDK (makeappx, signtool) ve MSVC gerektirdiği için GitHub Actions'ta üretilir
(`.github/workflows/build.yml`): menü eklentisi DLL'i derlenir, sertifika üretilip sparse paket imzalanır,
paket runner'da deneme amaçlı kaydedilip kaldırılır, ardından NSIS ile `KilitBul-Setup-<sürüm>.exe` oluşturulur.

### Yeni sürüm yayınlama

1. `src/KilitBul/KilitBul.csproj` içindeki `<Version>`'ı artırın (ör. `1.4.0`).
2. İsterseniz sürüm notlarını `installer/release-notes/v1.4.0.md` olarak yazın (yoksa GitHub otomatik üretir).
3. Commit'leyip `main`'e gönderin.

CI, bu sürüm için henüz release yoksa `v1.4.0` etiketini ve GitHub Release'i oluşturup kurulum dosyasını ekler.
Sürüm değişmeden yapılan push'lar yeni release oluşturmaz. Kurulu uygulamalar bir sonraki açılışta yeni sürümü görür.

İkon `installer/make-icon.py` ile üretilir (`python3 installer/make-icon.py`; exe ikonu, pencere görseli ve MSIX logoları).

Proje yapısı:

| Dosya | Görev |
|---|---|
| `src/KilitBul/Services/RestartManager.cs` | Restart Manager P/Invoke sarmalayıcısı |
| `src/KilitBul/Services/LockFinder.cs` | Dosya/klasör tarama, kilit sahibini bulma |
| `src/KilitBul/Services/ProcessKiller.cs` | Kapatma / zorla sonlandırma, korumalı işlemler |
| `src/KilitBul/Services/ShellRegistration.cs` | Klasik sağ tık menüsü kaydı (`--register`, geliştirme için) |
| `src/KilitBul/Services/ElevationHelper.cs` | Yalnızca seçilen işlemi yönetici olarak sonlandırma (`--kill`) |
| `src/KilitBul/Services/UpdateService.cs` | GitHub Releases'ten güncelleme denetimi ve indirme |
| `src/KilitBul/ViewModels/MainViewModel.cs` | Arayüz mantığı (CommunityToolkit.Mvvm) |
| `shell/KilitBulShell.cpp` | Windows 11 modern menü eklentisi (IExplorerCommand, C++) |
| `installer/msix/AppxManifest.xml` | Menü eklentisini tanıtan sparse paket manifesti |
| `installer/KilitBul.nsi` | NSIS kurulum betiği |

GitHub Actions (`.github/workflows/build.yml`) her push'ta Windows üzerinde testleri çalıştırır,
`KilitBul-Setup-*.exe` dosyasını artefakt olarak yükler.
