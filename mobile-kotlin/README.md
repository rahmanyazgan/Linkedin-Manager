# LinkedIn Manager — Android Tablet (Kotlin + Jetpack Compose)

Android tabletler (`smallestScreenWidthDp >= 600`, yatay geniş ekran) için geliştirilmiş 3 panelli **Kotlin + Jetpack Compose + SQLite + WebView** uygulaması.

- **Paket / Application ID:** `com.rahmanyazgan.linkedinmanager`
- **Dil Desteği:** Türkçe / İngilizce (`TR` / `EN`) anlık geçiş
- **3 Panelli Tablet Arayüzü:** Sol filtre paneli + orta sanallaştırılmış liste (`LazyColumn`) + sağ yerleşik LinkedIn `WebView` önizleme
- **Davetiyeler & Canlı Senkronizasyon:** `Gönderilenler` sayfasından canlı davetiye tarama, LinkedIn ZIP/CSV içe aktarma, tekli ve kuyruklu `Geri Al / Withdraw` otomasyonu

## Release APK Derleme

```powershell
.\build_apk.ps1
```
veya `build_apk.bat` dosyasına çift tıklayın. Çıktı doğrudan `mobile-kotlin\com.rahmanyazgan.linkedinmanager.apk` olarak üretilir.
