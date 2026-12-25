# LinkedIn Bağlantı Yöneticisi (LinkedIn Manager)

On binlerce LinkedIn bağlantınızı yerel **SQLite** veritabanı üzerinde hızlıca filtrelemenizi, gruplamanızı, etkileşim geçmişine göre analiz etmenizi ve yerleşik **WebView2** önizlemesiyle kontrollü biçimde yönetmenizi sağlayan **.NET 10 WPF** masaüstü uygulaması.

## Özellikler

- **Yüksek Performanslı Sanallaştırılmış Liste:** 30.000+ bağlantıyı akıcı şekilde listeleyen `DataGrid`, 180 ms debounced arka plan arama, tek geçişli (`O(N)`) filtreleme ve istatistik hesaplama.
- **Yerel SQLite Depolama (`connections.db`):** `Connections.csv` bir kez içe aktarılır; tüm durum, grup, not, konum, unvan ve kaldırma kayıtları WAL modundaki SQLite veritabanında anlık saklanır.
- **Etkileşim & Tanıdıklık Analizi:** LinkedIn veri arşivindeki `messages.csv`, `Endorsement_Given_Info.csv`, `Endorsement_Received_Info.csv` ve `Invitations.csv` dosyalarıyla eşleştirilerek mesaj sayısı, yetenek onayları ve davet yönüne (*Ben Ekledim / Beni Ekledi*) göre filtreleme.
- **Lazy Loading Fotoğraf Önbelleği:** Profil fotoğrafları yalnızca görüntülendiğinde/tarandığında `%TEMP%\linkedin_photo_cache` klasöründe bellek içi indeksle kilit oluşturmadan önbelleklenir; kaldırılan veya kalıcı silinen kişilerin fotoğrafları diskten otomatik silinir.
- **Yerleşik LinkedIn Canlı Önizleme (WebView2):** Kendi LinkedIn oturumunuzla profil önizleme, otomatik **Konum / Unvan / Fotoğraf** çekme, **1. Derece + Bölge** araması, tekli kaldırma ve ayarlanabilir bekleme süreli kontrollü toplu kaldırma kuyruğu.
- **Aktif / Kaldırılanlar Sekmeleri & Geri Al:** Kaldırılan kişiler aktif listeden gizlenip *Kaldırılanlar* sekmesine taşınır; `Aktife Geri Al`, `DB'den Tamamen Sil`, `Ctrl+Z` (20 adımlı geri alma), `DB Yedekle` ve tam CSV dışa aktarma desteği bulunur.

## Klavye Kısayolları

| Kısayol | İşlev |
|---|---|
| `K` | Seçili / işaretli kişileri **Kalsın** olarak işaretle |
| `I` | **İncele** olarak işaretle |
| `S` / `Del` | **Silinecek** olarak işaretle |
| `Esc` | İşareti kaldır |
| `Ctrl + F` | Arama kutusuna odaklan |
| `Ctrl + Z` | Son durum / grup / not işlemini geri al |

## Kurulum ve Çalıştırma

### Gereksinimler
- Windows 10 / 11
- [.NET 10 SDK](https://dotnet.microsoft.com/) (Desktop Runtime)
- Microsoft Edge WebView2 Runtime (Windows 11'de yerleşik gelir)

### Derleme ve Çalıştırma
```powershell
git clone https://github.com/rahmanyazgan/linkedin-manager.git
cd linkedin-manager
dotnet build .\LinkedInManager\LinkedInManager.csproj -c Release
.\LinkedInManager\bin\Release\net10.0-windows\LinkedInManager.exe
```

### İlk Kullanım
1. LinkedIn **Ayarlar → Veri Gizliliği → Verilerinizin bir kopyasını alın** bölümünden `Connections.csv` dosyanızı indirin.
2. Uygulama içinden **CSV İçe Aktar** butonuna tıklayarak `Connections.csv` dosyasını SQLite veritabanına aktarın.
3. Sağdaki **LinkedIn Canlı Önizleme** panelinde LinkedIn oturumunuzu bir kez açın (oturum yerel `webview_profile/` klasöründe saklanır).

## Gizlilik Notu
Kişisel verileriniz (`*.csv`, `*.db`, `webview_profile/`, `error.log`) `.gitignore` ile tamamen hariç tutulmuştur; uygulama yalnızca yerel makinenizde çalışır ve hiçbir veriyi üçüncü taraf sunuculara göndermez.
