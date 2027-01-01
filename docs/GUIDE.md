# KromNod — Kurulum ve Kullanım Rehberi / Setup & User Guide

> **Lisans / License:** KromNod ticari kullanıma kapalıdır. Yalnızca kişisel, eğitim ve ticari olmayan amaçlarla indirilebilir ve kullanılabilir. ([LICENSE](../LICENSE))

---

# Türkçe Rehber

## 1. Hızlı Kurulum

KromNod **self-contained** paketlendiği için bilgisayarınızda .NET Desktop Runtime kurulu olması **gerekmez**. Windows 10/11 (64-bit) ve yerleşik WebView2 yeterlidir.

### Yöntem A — Kurulum Sihirbazı (Önerilen)
1. [Releases](https://github.com/Warkrone34/KromNod/releases) sayfasından **`KromNod-Setup-x.x.x.exe`** dosyasını indirin.
2. Dosyayı çalıştırın, dil seçin (**Türkçe / English**) ve lisansı onaylayın.
3. İsterseniz **Masaüstü kısayolu** ve **Windows başlangıcında otomatik başlat** kutucuklarını işaretleyin.
4. **Kur** dediğinizde `%LOCALAPPDATA%\Programs\KromNod` klasörüne yönetici izni gerektirmeden kurulur.

### Yöntem B — Taşınabilir Paket (ZIP) + Tek Tık Kurulum
1. **`KromNod-Portable-x.x.x-win-x64.zip`** dosyasını indirip bir klasöre çıkarın.
2. Kurulum yapmadan kullanmak için doğrudan **`KromNod.exe`** çalıştırın.
3. Başlat menüsü, masaüstü kısayolu ve kaldırma kaydı eklemek için **`Install.cmd`** dosyasına çift tıklayın.

### Windows SmartScreen Uyarısı Çıkarsa
Ücretsiz/bireysel projelerde kod imzalama sertifikası bulunmadığı için Windows ilk açılışta *"Windows kişisel bilgisayarınızı korudu"* uyarısı gösterebilir:
- **Ek bilgi** → **Yine de çalıştır** seçeneğine tıklayın.
- İndirdiğiniz dosyanın doğruluğunu `SHA256SUMS.txt` ile kontrol edebilirsiniz:
  ```powershell
  Get-FileHash .\KromNod-Setup-1.0.0.exe -Algorithm SHA256
  ```

### Kaldırma
- **Windows Ayarlar → Uygulamalar → Yüklü uygulamalar → KromNod → Kaldır** yolunu kullanın.
- İsterseniz kayıtlı profilleriniz (`%APPDATA%\KromNod`) silinmeden korunur.

---

## 2. Cihazları Bağlama

KromNod içinde **Cihazlar** sekmesine geçin ve kullandığınız donanıma göre adımları izleyin:

### Bluetooth LE Şerit LED'ler (`MELK-OA21`, `ELK-BLEDOM`, `Triones`, `Govee BLE`)
> **Önemli:** BLE şerit LED'ler aynı anda yalnızca **1 cihaza** bağlanabilir. Telefondaki *Magic Lantern / Lotus Lantern / HappyLighting* uygulaması bağlıysa önce telefon uygulamasını tamamen kapatın (veya telefonun Bluetooth'unu 5 saniye kapatın).
1. Bilgisayarda Bluetooth'un açık olduğundan emin olun.
2. **BLE Tara (10s)** düğmesine basın.
3. Çıkan cihazın yanındaki **Ekle** düğmesine tıklayın. *(İsterseniz **Manuel Cihaz Ekle** bölümünden MAC adresini doğrudan da yazabilirsiniz.)*

### OpenRGB SDK (`ASUS Aura`, `Corsair`, `Logitech`, `Gigabyte`, `RAM`, `GPU`, fanlar)
1. [OpenRGB](https://openrgb.org/) uygulamasını açın → **SDK Server** sekmesine girin → **Start Server** (`127.0.0.1:6742`).
2. KromNod'da **Cihazlar → OpenRGB Bağlan** düğmesine basın. Algılanan tüm cihazlar otomatik eklenir.

### WLED (ESP32 / ESP8266 Wi-Fi LED)
1. WLED kontrolcünüzün yerel IP adresini öğrenin (ör. `192.168.1.50`).
2. **Manuel Cihaz Ekle** → Protokol: **`Wi-Fi · WLED (DRGB)`** → IP ve LED sayısını girip **Ekle** deyin.

### Govee Wi-Fi LAN
1. Govee telefon uygulamasında cihaz ayarlarından **LAN Control** seçeneğini açın.
2. KromNod'da **Govee LAN Tara** düğmesine basın.

### USB Serial / Adalight (`Arduino`, `ESP32`, `RP2040`)
1. Cihazı USB ile bağlayın. Sağ alttaki `COM:` listesinde port adını görün (ör. `COM3`).
2. **Manuel Cihaz Ekle** → Protokol: **`USB · Adalight (COM)`** → COM portu ve LED sayısını girip **Ekle** deyin.

### Razer Chroma REST
1. Razer Synapse'ta **Connect / Chroma** açıkken **Razer Bağlan** düğmesine tıklayın.

### İsteğe Bağlı: MSI Mystic Light SDK
Tescilli MSI DLL dosyası bu depoda yer almaz. Resmi SDK kullanmak isterseniz:
1. Resmi **`MysticLight_SDK_x64.dll`** dosyasını MSI geliştirici sayfasından indirin.
2. `KromNod.exe` ile aynı klasöre kopyalayın.
3. MSI Center / `LEDKeeper2` ile konuşabilmesi için **Görünüm & Ayarlar → Yönetici Olarak Yeniden Başlat** seçeneğini kullanın. *(MSI Center servislerini kapatmaz, çakışmadan çalışır.)* MSI cihazı kaydedildikten sonra KromNod bu izni her açılışta kendisi ister.

---

## 3. Senkronizasyon ve Kalibrasyon

- **Canlı Senkron Sahnesi:** Ana ekranda tüm cihazların anlık renk akışını gösterir.
- **Dalga Yayılımı (`0%–100%`):**
  - `0%`: Tüm cihazlar birebir aynı renkte kilitlenir.
  - `30%–70%`: Renk dalgası **Sıra (#1, #2, #3...)** değerine göre cihazlar arasında akar.
- **Gecikme Telafisi (`-200 ms` / `+200 ms`):** Bluetooth şeritler Wi-Fi/kablolu cihazlara göre biraz geç tepki verirse şeridin kaydırıcısını **`+30 ms` ile `+50 ms`** arasına alın.
- **RGB Kanal Kalibrasyonu:** Bazı ucuz LED şeritler maviye çalar; **B** kanalını `%85–90` seviyesine düşürerek tüm şeritlerin beyaz ve sıcak tonlarını eşitleyebilirsiniz.

---

## 4. Sistem ve Fan İzleme (Salt Okunur)

- KromNod **hiçbir fan hızını veya donanım ayarını değiştirmez.**
- Windows Defender'ın `WinRing0` uyarısına takılmamak için çekirdek sürücüsü **kullanmaz**.
- NVIDIA GPU değerleri ve CPU kullanımı doğrudan canlı okunur.
- Anakart kasa/CPU fan RPM ve kesin CPU sıcaklığı için ücretsiz **HWiNFO64** çalıştırıp ayarlarında **`Shared Memory Support`** seçeneğini açmanız yeterlidir; KromNod otomatik algılar.

---

## 5. Sorun Giderme

| Sorun | Çözüm |
| :--- | :--- |
| BLE şerit LED taramada çıkmıyor | Telefondaki kontrol uygulamasını kapatın (BLE aynı anda 1 cihaza bağlanır). Şeridin enerjisini kesip 3 saniye sonra tekrar takın. |
| Renkler farklı hızlarda değişiyor | Cihazlar sekmesinde yavaş cihazın **Gecikme Telafisi** değerini `+25` / `+40 ms` artırın. |
| Şeritlerin rengi aynı değil | İlgili cihazın **R / G / B kalibrasyon** kaydırıcılarını beyaz renkte eşitleyin. |
| OpenRGB bağlanmıyor | OpenRGB içinde **SDK Server → Start Server** (`127.0.0.1:6742`) çalıştığını doğrulayın. |
| Kasa fan RPM görünmüyor | HWiNFO64 açıp **Shared Memory Support** etkinleştirin. |
| MSI SDK yanıt vermiyor | `MysticLight_SDK_x64.dll` dosyasının `KromNod.exe` yanında olduğundan ve KromNod'un **Yönetici** modunda çalıştığından emin olun. |

---
---

# English Guide

## 1. Quick Installation

KromNod is published as a **self-contained Windows x64** package — no separate .NET Desktop Runtime installation is required.

### Option A — Setup Wizard (Recommended)
1. Download **`KromNod-Setup-x.x.x.exe`** from [Releases](https://github.com/Warkrone34/KromNod/releases).
2. Run the installer, choose your language (**English / Türkçe**), and accept the non-commercial license.
3. Optionally check **Create desktop shortcut** and **Launch silently in system tray at Windows startup**.
4. Installs cleanly per-user into `%LOCALAPPDATA%\Programs\KromNod` (no admin rights required).

### Option B — Portable ZIP + One-Click Installer
1. Extract **`KromNod-Portable-x.x.x-win-x64.zip`**.
2. Run **`KromNod.exe`** directly for portable use, or double-click **`Install.cmd`** to add shortcuts and a Windows Apps & Features uninstall entry.

### Windows SmartScreen Notice
Because indie non-commercial releases are unsigned, Windows may display *"Windows protected your PC"* on first launch. Click **More info → Run anyway**. You can verify file integrity with `SHA256SUMS.txt`:
```powershell
Get-FileHash .\KromNod-Setup-1.0.0.exe -Algorithm SHA256
```

### Uninstall
Go to **Windows Settings → Apps → Installed apps → KromNod → Uninstall**. Your saved presets in `%APPDATA%\KromNod` are optionally preserved.

---

## 2. Connecting Devices

Open the **Devices** tab inside KromNod:
- **Bluetooth LE Strips (`MELK-OA21`, `ELK-BLEDOM`, `Triones`, `Govee BLE`):** Close any mobile LED app first (BLE supports only 1 active connection), turn PC Bluetooth on, click **Scan BLE (10s)**, and click **Add**.
- **OpenRGB SDK:** Start OpenRGB → **SDK Server → Start Server (`127.0.0.1:6742`)**, then click **Connect OpenRGB** in KromNod.
- **WLED (ESP32/ESP8266):** Use **Add Device Manually** → `Wi-Fi · WLED (DRGB)`, enter IP address and LED count.
- **Govee LAN:** Enable **LAN Control** in the Govee mobile app, then click **Scan Govee LAN**.
- **USB Serial / Adalight:** Select `USB · Adalight (COM)` and enter your COM port and LED count.
- **Razer Chroma REST:** Ensure Synapse Chroma is running, then click **Connect Razer**.
- **Optional MSI Mystic Light SDK:** Place the official user-supplied `MysticLight_SDK_x64.dll` next to `KromNod.exe` and restart KromNod as Administrator. Once the MSI device is saved, KromNod asks for this permission at every launch.

---

## 3. Synchronization & Calibration

- **Wave Spread (`0%–100%`):** `0%` hard-locks all devices to the exact same color; higher values flow a phase-shifted wave across zones according to **Order (`#1, #2, ...`)**.
- **Latency Offset (`-200 ms` to `+200 ms`):** Compensate slower Bluetooth strips (typically `+30 ms` to `+50 ms`) so they snap in phase with wired devices.
- **RGB Channel Calibration:** Balance color shifts between mixed strips (e.g., dial down **B** to `85–90%` on cool-tinted LEDs).

---

## 4. Driverless Read-Only Monitoring

KromNod **never** modifies fan speeds and includes **zero kernel drivers** (no `WinRing0`, Defender-clean). GPU metrics and CPU usage are live out of the box. For motherboard fan RPMs and CPU package temperature, run **HWiNFO64** with **Shared Memory Support** enabled — KromNod picks it up automatically in read-only mode.
