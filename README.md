# LinkedIn Connection Manager / LinkedIn Bağlantı Yöneticisi

On binlerce LinkedIn bağlantınızı yerel **SQLite** veritabanı üzerinde hızlıca filtrelemenizi, gruplamanızı, etkileşim geçmişine göre analiz etmenizi ve yerleşik **WebView2** önizlemesiyle kontrollü biçimde yönetmenizi sağlayan **.NET 10 WPF** masaüstü uygulaması.

> **English:** A high-performance **.NET 10 WPF** desktop app backed by local **SQLite** and embedded **WebView2** to filter, group, analyze interaction history, and safely manage tens of thousands of LinkedIn connections with built-in **TR / EN** language switching.

---

## Özellikler / Features

- **Türkçe / İngilizce Dil Desteği (TR / EN):** Üst bardaki `EN` / `TR` düğmesiyle uygulama içi anlık dil geçişi ve yerel tercih kaydı. / Instant in-app **TR / EN** language toggle with persisted preference.
- **Yüksek Performanslı Sanallaştırılmış Liste:** 30.000+ bağlantıyı akıcı şekilde listeleyen `DataGrid`, 180 ms debounced arka plan arama, tek geçişli (`O(N)`) filtreleme ve istatistik hesaplama. / Virtualized 30,000+ row `DataGrid`, 180 ms debounced off-thread search, single-pass `O(N)` filtering & stats.
- **Yerel SQLite Depolama (`connections.db`):** `Connections.csv` bir kez içe aktarılır; tüm durum, grup, not, konum, unvan ve kaldırma kayıtları WAL modundaki SQLite veritabanında anlık saklanır. / WAL-mode local SQLite persistence with online backup (`DB Yedekle` / `Backup DB`).
- **Etkileşim & Tanıdıklık Analizi:** LinkedIn arşivindeki `messages.csv`, `Endorsement_Given_Info.csv`, `Endorsement_Received_Info.csv` ve `Invitations.csv` dosyalarıyla eşleştirilerek mesaj sayısı, yetenek onayları ve davet yönüne (*Ben Ekledim / Beni Ekledi*) göre filtreleme. / Interaction scoring & filtering from LinkedIn archive CSVs.
- **Lazy Loading Fotoğraf Önbelleği:** Profil fotoğrafları `%TEMP%\linkedin_photo_cache` içinde bellek içi indeksle kilit oluşturmadan önbelleklenir; kaldırılan veya kalıcı silinen kişilerin fotoğrafları diskten otomatik silinir. / Zero-I/O scroll lazy avatar cache in `%TEMP%\linkedin_photo_cache`; automatically purged for removed/deleted people.
- **Yerleşik LinkedIn Canlı Önizleme (WebView2):** Kendi LinkedIn oturumunuzla profil önizleme, otomatik **Konum / Unvan / Fotoğraf** çekme, **1. Derece + Bölge** araması, tekli kaldırma ve ayarlanabilir bekleme süreli kontrollü toplu kaldırma kuyruğu.
- **Canlı Davetiye Senkronizasyonu / Live Invitation Sync:** `LinkedIn'den Senkronize Et` düğmesi yerleşik tarayıcıda `Gönderilenler` (`/mynetwork/invitation-manager/sent/`) sayfasını kaydırıp sayfalayarak bekleyen tüm davetiyeleri doğrudan listeler; artık listede olmayanlar *Artık Beklemiyor* olarak kapatılır. İptal işlemi önce aynı sayfadaki kartın **Geri çek / Withdraw** düğmesiyle, bulunamazsa profil sayfasından yapılır (masaüstü + Android tablet). / Scrolls & paginates LinkedIn's Sent Invitations page to list all pending invites live, closes ones no longer listed, and withdraws directly from the Sent page card (profile fallback) on both desktop and Android tablet.
- **Davetiyeler Sekmesi & Geri Alma (ZIP / CSV):** LinkedIn dışa aktarım `.zip` dosyasından (veya `Invitations.csv`) doğrudan içe aktarım, `connections.db` ile çapraz eşleştirerek **Bekleyen Gönderilen Davetiyeler** tespiti, `Gönderilenler Sayfası` (`/mynetwork/invitation-manager/sent/`) kısayolu, tekli ve kontrollü kuyrukla **`Geri Al / Withdraw`** otomasyonu. / Import invitations directly from LinkedIn export `.zip` or `Invitations.csv`, list pending sent invites, open LinkedIn's Sent Invitations page, and withdraw single or queued invitations safely.
- **Aktif / Kaldırılanlar Sekmeleri & Geri Al:** Kaldırılan kişiler aktif listeden gizlenip *Kaldırılanlar* sekmesine taşınır; `Aktife Geri Al` (`Restore to Active`), `DB'den Tamamen Sil` (`Delete Permanently`), `Ctrl+Z` (20 adımlı geri alma) ve tam CSV dışa aktarma desteği bulunur.
- **Özgün Uygulama İkonu & Klasik Menü:** Hiçbir üçüncü taraf marka/logo içermeyen özgün ağ düğümü (network hub) uygulama simgesi (`Assets/app.ico`), `Dosya` (`CSV İçe/Dışa Aktar`, `DB Yedekle`, `Çıkış`) ve `Yardım → Hakkında` penceresi.

---

## Klavye Kısayolları / Keyboard Shortcuts

| Kısayol / Shortcut | TR | EN |
|---|---|---|
| `K` | **Kalsın** olarak işaretle | Mark as **Keep** |
| `I` | **İncele** olarak işaretle | Mark as **Review** |
| `S` / `Del` | **Silinecek** olarak işaretle | Mark as **To Remove** |
| `Esc` | İşareti kaldır | Clear mark |
| `Ctrl + F` | Arama kutusuna odaklan | Focus search box |
| `Ctrl + Z` | Son durum / grup / not işlemini geri al | Undo last status / group / note action |

---

## Kurulum ve Çalıştırma / Build & Run

### 1. Masaüstü — Windows (.NET 10 WPF) — `desktop-csharp/`
- Windows 10 / 11, [.NET 10 SDK](https://dotnet.microsoft.com/), Microsoft Edge WebView2 Runtime

```powershell
git clone https://github.com/rahmanyazgan/linkedin-manager.git
cd linkedin-manager\desktop-csharp

# Geliştirme / hızlı derleme
dotnet build .\LinkedInManager.csproj -c Release

# Bağımsız tek dosya EXE üretme -> desktop-csharp\dist\LinkedInManager.exe
.\build_exe.ps1

# Windows Setup kurulum paketi üretme (Inno Setup 6 gerektirir) -> desktop-csharp\dist\LinkedInManager-Setup-1.0.0.exe
.\build_setup.ps1
```

### 2. Android Tablet (Kotlin + Jetpack Compose) — `mobile-kotlin/`
- Yalnızca **geniş ekranlı tabletler** (`smallestScreenWidthDp >= 600`, yatay `sensorLandscape`) için 3 panelli (Filtreler + Sanallaştırılmış Liste + Canlı WebView) arayüz.
- Paket / Application ID: `com.rahmanyazgan.linkedinmanager`
- TR / EN dil desteği, yerel WAL SQLite (`connections.db`), SAF ile `Connections.csv` ve etkileşim CSV içe/dışa aktarma, tekli ve kontrollü kuyruk kaldırma, özgün 3 düğümlü ağ ikonu.

```powershell
cd mobile-kotlin
.\build_apk.ps1
# Çıktı: mobile-kotlin\com.rahmanyazgan.linkedinmanager.apk
```

### İlk Kullanım / Getting Started
1. LinkedIn **Ayarlar → Veri Gizliliği → Verilerinizin bir kopyasını alın** (*Settings → Data Privacy → Get a copy of your data*) bölümünden `Connections.csv` dosyanızı indirin.
2. Uygulama içinden **CSV İçe Aktar / Import CSV** butonuna tıklayarak `Connections.csv` dosyasını SQLite veritabanına aktarın.
3. Sağdaki **LinkedIn Canlı Önizleme / Live Preview** panelinde LinkedIn oturumunuzu bir kez açın (oturum yerel `webview_profile/` klasöründe saklanır).

---

## Gizlilik Notu / Privacy Note
Kişisel verileriniz (`*.csv`, `*.db`, `webview_profile/`, `error.log`) `.gitignore` ile tamamen hariç tutulmuştur; uygulama yalnızca yerel makinenizde çalışır ve hiçbir veriyi üçüncü taraf sunuculara göndermez.
