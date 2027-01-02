# KromNod

**English** | **[Türkçe](#türkçe)**

**Multi-Protocol RGB Lighting Synchronization & Read-Only System Monitor for Windows**

> **License Notice (Non-Commercial Only):** KromNod is source-available strictly for personal, educational, research, and non-commercial use. Commercial use, resale, sublicensing, or monetization is prohibited without prior written permission from the author. See [LICENSE](LICENSE).

---

## Screenshots

| Lighting & Live Sync Stage | Device Hub & Calibration |
| :---: | :---: |
| ![KromNod Lighting & Sync](docs/screenshots/kromnod-main.png) | ![KromNod Devices & Calibration](docs/screenshots/kromnod-devices.png) |

*Screenshots display sample device entries rendered in the actual application interface.*

---

<a id="english"></a>
## English

### Overview
KromNod is a lightweight Windows desktop application (`.NET 10`, WPF + WebView2) designed to synchronize RGB lighting across mixed hardware backends from a single interface, paired with a read-only hardware monitor that does not bundle kernel drivers and never modifies fan speeds, voltages, power limits, or clock frequencies.

### Features & Honest Technical Scope

- **Master Clock Software Engine (`~30 Hz`)**
  - Evaluates active lighting effects against a single monotonic `Stopwatch` clock so software-side effect phases stay aligned across configured devices.
  - **Wave Spread (`0%–100%`)**: `0%` sends the same computed color to every enabled device; higher values shift the effect phase from group to group. Lights in the same group always stay in phase and get the same preset palette color.
  - **Per-Device Latency Offset (`-200 ms` to `+200 ms`)**: Lets you manually shift phase timing for slower wireless devices (such as Bluetooth LE strips) relative to wired devices.
  - **Per-Device RGB Channel Calibration (`20%–150%`)**: Adjusts R, G, and B multipliers per device to compensate for tint differences between mixed LED strips.
  - **Parallel Non-Blocking Dispatch**: Each device uses an independent in-flight send gate so a slow or disconnected wireless device does not stall other controllers.
  - *Limitation:* Physical visual timing still depends on each device's hardware, wireless link latency (Bluetooth/Wi-Fi), and third-party SDK/server responsiveness.

- **7 Provider Backends (10 Device Protocols)**
  | Protocol Key | Transport | Target Compatibility Scope |
  | :--- | :--- | :--- |
  | `ble_melk` | Bluetooth LE (GATT `FFF0/FFF3`) | MELK / OA21 / Magic Lantern 9-byte LED strips |
  | `ble_elk` | Bluetooth LE (GATT `FFF0/FFF3`) | Generic ELK-BLEDOM 9-byte LED strips |
  | `ble_triones` | Bluetooth LE (`FFD5/FFD9`, `FFE0/FFE1`) | Triones / HappyLighting 7-byte controllers |
  | `ble_govee` | Bluetooth LE (Govee GATT) | Govee BLE strips using 20-byte XOR frames |
  | `openrgb` | Local TCP (`127.0.0.1:6742`, ORGB v3) | Devices exposed by a separately running [OpenRGB](https://openrgb.org/) SDK Server |
  | `wled` | Wi-Fi UDP DRGB (`21324`) & HTTP JSON | ESP32 / ESP8266 controllers running WLED |
  | `govee_lan` | Wi-Fi UDP (`4001/4003`) | Govee lights with LAN Control enabled |
  | `adalight` | USB Serial (`COMx`, `115200` baud) | Arduino / ESP32 / RP2040 Adalight-compatible strips |
  | `razer` | Local REST (`localhost:54235`) | Peripherals exposed by Razer Synapse Chroma REST SDK |
  | `msi` | Optional Runtime SDK DLL | MSI motherboards when user supplies official `MysticLight_SDK_x64.dll` |

  *Compatibility Note:* Protocol implementations follow documented vendor and community frame formats. Not every hardware revision or firmware variant has been physically tested; compatibility may vary by device model and firmware. Third-party servers/software (OpenRGB, Razer Synapse, MSI Center, HWiNFO64) are not bundled and must be installed separately if you choose to use them.

- **24 Built-In Software Effects**
  Static, Breathing, Rainbow Wave, Spectrum Cycle, Tri Palette, Dual Fade, Fireplace, Aurora, Sunset, Ocean, Comet, Twinkle, Heartbeat, Lava Flow, Pastel Flow, Cyber Pulse, Storm, Cinema Dim, Daylight (`2700 K–6500 K`), Strobe, Alert Beacon, **Thermal** (maps live CPU/GPU temperature to color), **Audio Pulse** (WASAPI system audio loopback RMS level), and **Screen Ambient** (follows the picture on the screen you select, like a TV backlight: ~30 Hz DXGI Desktop Duplication with GPU downscaling, dominant-color detection, black-bar removal, smooth time-based transitions, and an optional screen edge per device; frames stay in memory on this PC; DRM-protected video is hidden by Windows, so the lights pulse your chosen colors with the system sound instead).

- **20 Ready-Made Colors & 14 Palettes**
  Named colors (amber, terracotta, turquoise, burgundy and more) and palettes are converted for LED output, so the hue stays the same even at low brightness. Save your own colors and palettes next to them.
- **Smooth Transitions:**
  Animated effects run at 34% brightness or more, because 8-bit LEDs show visible steps below that; Static keeps your exact brightness. On Windows 11, Bluetooth strips use a faster link so they stay in step with wired lights. For MSI lights, the board's own brightness level is raised during animated effects and restored afterwards (the original level is kept in `%APPDATA%\KromNod\msi-brightness.txt` until then).

- **Read-Only Hardware Monitor (No Fan Control / No Overclocking)**
  - **Strict Read-Only Guarantee:** KromNod contains **no** fan-speed control, fan-curve editing, overclocking, voltage tuning, or power-limit adjustment code.
  - **No Bundled Kernel Drivers:** Does not include `WinRing0` or `LibreHardwareMonitorLib`.
  - **Sensor Sources:**
    - NVIDIA GPU metrics via read-only `nvmlDeviceGet*` queries against the user's already-installed NVIDIA driver (`nvml.dll`).
    - CPU utilization via Windows `PerformanceCounter` (`readOnly: true`).
    - Optional motherboard fan RPM and CPU package temperature via read-only **HWiNFO64 Shared Memory** (`Global\HWiNFO_SENS_SM2`) if the user runs HWiNFO64 separately with Shared Memory Support enabled.

- **Interface & Desktop Integration**
  - Dark obsidian and warm light themes, 6 accent palettes (Amber, Terracotta, Dusty Rose, Sage, Cashmere, Graphite), toggleable low-FPS ambient aura canvas, Turkish & English UI, system tray icon with quick preset menu, and optional Windows startup (`HKCU\...\Run`, or a Task Scheduler logon task created once you start KromNod as administrator, so the MSI SDK also works after reboot without a UAC prompt).
- Zones, groups and palettes: every detected PC light zone (for example MSI fan / ARGB headers such as CPU fan and case fans) and every external strip is a separate zone. Zones can be grouped (default groups: outer LEDs / inside PC), each zone can have its own colors while effect, speed and timing stay on the shared sync clock, colors can be copied between zones or to the clipboard, and zone colors can be saved as reusable palettes. This changes LED colors only; fan speed is never changed.

### Download & Installation (Windows 10/11 x64)

1. **Setup Wizard (Recommended):** Download **`KromNod-Setup-x.x.x.exe`** from [Releases](https://github.com/Warkrone34/KromNod/releases). Installs per-user to `%LOCALAPPDATA%\Programs\KromNod` with Start Menu, Desktop shortcut (enabled by default), and Windows Apps & Features uninstaller.
2. **Portable ZIP:** Download and extract **`KromNod-Portable-x.x.x-win-x64.zip`**. Run `KromNod.exe` directly, or double-click **`Install.cmd`** to install shortcuts and an uninstall entry.
3. **Full Setup & Troubleshooting Guide (TR & EN):** [docs/GUIDE.md](docs/GUIDE.md)

*Requirements:* Windows 10/11 (64-bit) and Microsoft Edge WebView2 Runtime (preinstalled on Windows 11). The release package is self-contained and does not require a separate .NET Desktop Runtime installation.

*Unsigned Release Note:* Because this non-commercial project does not use a paid code-signing certificate, Windows SmartScreen may show an "Unknown publisher" warning on first run. You can verify release archives using the published `SHA256SUMS.txt` or build directly from source below.

### Build from Source

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows x64:

```powershell
# Builds self-contained win-x64 binary, Portable ZIP, SHA256SUMS.txt,
# and KromNod-Setup.exe if Inno Setup 6 (ISCC.exe) is installed
.\installer\build-release.ps1 -Version 1.1.2
```

#### Optional MSI Mystic Light SDK Setup
Proprietary third-party binaries are **never** redistributed in this repository. To use native MSI Mystic Light integration alongside MSI Center:
1. Download the official `MysticLight_SDK_x64.dll` directly from MSI.
2. Place it in the same directory as `KromNod.exe`.
3. Start KromNod. Once an MSI device is saved, it asks for administrator permission at launch (required by Windows UIPI to communicate with `LEDKeeper2.exe`); if you decline, it opens without MSI lighting. For the very first connection, use **Restart as Administrator** in the app settings.

### Privacy & Local Storage
KromNod includes no analytics, telemetry, ads, cloud sync, or user accounts. All preferences, saved colors, presets, and user-added device addresses are stored locally in `%APPDATA%\KromNod\state.json`. Network traffic only occurs on your local machine/LAN when you explicitly configure local protocols (`OpenRGB`, `Razer Chroma`, `WLED`, `Govee LAN`).

### Legal, Safety & Trademark Notice
- **No Warranty / As-Is:** This software is provided "as is" without warranty of any kind; use at your own discretion.
- **No Hardware Modification:** KromNod never modifies fan curves, fan RPMs, clock speeds (overclocking), voltages, or BIOS/EC settings.
- **Trademarks:** MSI, Mystic Light, Razer, Chroma, OpenRGB, WLED, Govee, ASUS, Corsair, Logitech, NVIDIA, HWiNFO, and Windows are trademarks or registered trademarks of their respective owners. KromNod is an independent project and is not affiliated with, endorsed by, or sponsored by any of these entities.
- **Third-Party Components:** See [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).

---
---

<a id="türkçe"></a>
## Türkçe

### Genel Bakış
**KromNod**, farklı protokol ve markalardaki RGB aydınlatmaları tek bir masaüstü arayüzünden senkronize etmek için geliştirilmiş hafif bir Windows uygulamasıdır (`.NET 10`, WPF + WebView2). Uygulama ayrıca çekirdek sürücüsü içermeyen ve fan hızı, voltaj, güç limiti veya saat frekansı (overclock) ayarlarına kesinlikle dokunmayan **salt okunur** bir sistem izleme ekranı sunar.

> **Lisans Bildirimi (Ticari Kullanıma Kapalıdır):** KromNod'un kaynak kodu ve derlenmiş sürümleri yalnızca kişisel, eğitim, araştırma ve ticari olmayan kullanım içindir. Yazarın yazılı izni olmadan ticari kullanım, satış, alt lisanslama veya gelir elde etme amaçlı dağıtım yasaktır. Ayrıntılar için [LICENSE](LICENSE) dosyasına bakın.

### Özellikler ve Dürüst Teknik Kapsam

- **Ana Saat Senkronizasyon Motoru (`~30 Hz`)**
  - Tüm aktif ışık efektlerini tek bir monotonik `Stopwatch` saatine göre hesaplayarak yazılımsal efekt fazını cihazlar arasında hizalar.
  - **Dalga Yayılımı (`%0–%100`):** `%0` seçildiğinde etkin tüm cihazlara birebir aynı hesaplanan renk gönderilir; yüksek değerlerde efekt fazı gruptan gruba kayarak akar. Aynı gruptaki ışıklar hep aynı fazda kalır ve hazır paletlerde aynı rengi alır.
  - **Cihaz Bazlı Gecikme Telafisi (`-200 ms` ile `+200 ms`):** Daha yavaş kablosuz cihazların (ör. Bluetooth LE şeritlerin) faz zamanlamasını kablolu cihazlara göre elle dengelemenizi sağlar.
  - **Cihaz Bazlı RGB Kanal Kalibrasyonu (`%20–%150`):** Farklı LED şeritler arasındaki renk tonu sapmalarını R, G ve B çarpanlarıyla dengelemenizi sağlar.
  - **Engellemesiz Paralel Gönderim:** Her cihaz kendi gönderim kilidiyle çalışır; yavaş veya bağlantısı kopmuş bir kablosuz cihaz diğer kontrolcüleri bekletmez.
  - *Sınırlama:* Gerçek fiziksel tepki süresi her cihazın kendi donanımına, Bluetooth/Wi-Fi gecikmesine ve üçüncü parti SDK/sunucu hızına bağlıdır.

- **7 Sağlayıcı Altyapısı (10 Cihaz Protokolü)**
  | Protokol Anahtarı | Bağlantı | Hedef Uyumluluk Kapsamı |
  | :--- | :--- | :--- |
  | `ble_melk` | Bluetooth LE (GATT `FFF0/FFF3`) | MELK / OA21 / Magic Lantern 9 baytlık şerit LED'ler |
  | `ble_elk` | Bluetooth LE (GATT `FFF0/FFF3`) | Standart ELK-BLEDOM 9 baytlık şerit LED'ler |
  | `ble_triones` | Bluetooth LE (`FFD5/FFD9`, `FFE0/FFE1`) | Triones / HappyLighting 7 baytlık kontrolcüler |
  | `ble_govee` | Bluetooth LE (Govee GATT) | 20 baytlık XOR paketli Govee BLE şeritler |
  | `openrgb` | Yerel TCP (`127.0.0.1:6742`, ORGB v3) | Ayrı çalıştırılan [OpenRGB](https://openrgb.org/) SDK Server'ın sunduğu cihazlar |
  | `wled` | Wi-Fi UDP DRGB (`21324`) ve HTTP JSON | WLED çalıştıran ESP32 / ESP8266 kontrolcüler |
  | `govee_lan` | Wi-Fi UDP (`4001/4003`) | LAN Control özelliği açık Govee aydınlatmalar |
  | `adalight` | USB Seri (`COMx`, `115200` baud) | Arduino / ESP32 / RP2040 Adalight uyumlu şeritler |
  | `razer` | Yerel REST (`localhost:54235`) | Razer Synapse Chroma REST SDK üzerinden sunulan çevre birimleri |
  | `msi` | İsteğe Bağlı SDK DLL | Kullanıcının resmi `MysticLight_SDK_x64.dll` dosyasını eklediği MSI anakartlar |

  *Uyumluluk Notu:* Protokoller belgelenmiş üretici ve topluluk çerçeve formatlarına göre uygulanmıştır. Piyasadaki her donanım revizyonu ve yazılım sürümü tek tek fiziksel olarak test edilmemiştir; uyumluluk model ve firmware sürümüne göre değişebilir. Üçüncü parti yazılımlar (`OpenRGB`, `Razer Synapse`, `MSI Center`, `HWiNFO64`) KromNod ile birlikte dağıtılmaz; kullanmak isterseniz ayrıca kurmanız gerekir.

- **24 Yerleşik Yazılım Efekti**
  Sabit Renk, Nefes, Gökkuşağı Dalga, Spektrum Döngü, Üçlü Palet, Çift Geçiş, Şömine, Kuzey Işıkları, Gün Batımı, Okyanus, Kuyruklu Yıldız, Yıldız Parıltı, Nabız, Lav Akışı, Pastel Akış, Yeşil Nabız, Fırtına, Gece Sinema, Gün Işığı (`2700 K–6500 K`), Flaş/Strobe, Acil Çakar, **Sıcaklık Reaktif** (anlık CPU/GPU °C değerine göre renk), **Müzik Nabzı** (WASAPI sistem sesi geri döngüsü RMS seviyesi) ve **Ekran Uyumu** (seçtiğiniz ekrandaki görüntüyü TV arkası ışık gibi izler: ekran kartında küçültülen ~30 Hz DXGI Desktop Duplication, baskın renk seçimi, siyah bantları ayıklama, yumuşak geçiş ve cihaz başına isteğe bağlı ekran kenarı; kareler yalnızca bu bilgisayarın belleğinde işlenir; DRM korumalı görüntüyü Windows gizlediği için o sırada seçtiğiniz renkler sistem sesiyle dalgalanır).

- **20 Hazır Renk ve 14 Palet**
  Kehribar, terakota, turkuaz, bordo gibi adlandırılmış renkler ve paletler LED çıkışına göre dönüştürülür; ton kısık ışıkta da aynı kalır. Kendi renk ve paletlerinizi de kaydedebilirsiniz.
- **Yumuşak Geçişler:**
  Hareketli efektler en az %34 parlaklıkta çalışır, çünkü 8 bit LED'ler bunun altında kademeli görünür; Sabit Renk parlaklık ayarınızı aynen korur. Windows 11'de Bluetooth şeritler kablolu ışıklarla aynı anda değişsin diye daha hızlı bağlantı kullanır. MSI ışıklarında anakartın kendi parlaklık kademesi hareketli efektlerde yükseltilir, sonra geri alınır (asıl değer o zamana kadar `%APPDATA%\KromNod\msi-brightness.txt` dosyasında durur).

- **Salt Okunur Sistem İzleme (Fan Kontrolü Yok / Overclock Yok)**
  - **Kesin Salt Okunur Garantisi:** KromNod içinde fan hızı değiştirme, fan eğrisi düzenleme, overclock (hız aşırtma), voltaj veya güç limiti değiştirme kodu **kesinlikle bulunmaz**.
  - **Çekirdek Sürücüsü İçermez:** `WinRing0` veya `LibreHardwareMonitorLib` kullanılmaz.
  - **Sensör Kaynakları:**
    - NVIDIA GPU verileri, sistemde zaten kurulu olan resmi NVIDIA sürücüsünden (`nvml.dll`) yalnızca salt okunur `nvmlDeviceGet*` çağrılarıyla alınır.
    - CPU kullanımı Windows `PerformanceCounter` (`readOnly: true`) ile okunur.
    - Anakart kasa/CPU fan RPM ve CPU paket sıcaklığı için kullanıcı **HWiNFO64** uygulamasını *Shared Memory Support* açık şekilde ayrı çalıştırırsa KromNod bu verileri yalnızca okuma (`Read`) modunda gösterir.

- **Arayüz ve Masaüstü Deneyimi**
  - Koyu obsidyen ve açık tema, 6 vurgu paleti (Kehribar, Terakota, Gül Kurusu, Adaçayı, Kaşmir, Grafit), açılıp kapatılabilen düşük kare hızlı ortam aurası, Türkçe ve İngilizce dil desteği, sistem tepsisinden hızlı profil seçimi ve isteğe bağlı Windows başlangıcında başlatma (`HKCU\...\Run`; KromNod yönetici olarak bir kez başlatıldığında oluşturulan Görev Zamanlayıcı girişi sayesinde MSI SDK yeniden başlatmadan sonra UAC sormadan da çalışır).
- Bölgeler, gruplar ve paletler: algılanan her PC ışık bölgesi (ör. MSI fan / ARGB başlıkları: CPU fanı, kasa fanları) ve her harici şerit ayrı bir bölgedir. Bölgeler gruplanabilir (varsayılan: dış LED'ler / PC içi), efekt, hız ve zamanlama ortak senkron saatinde kalırken her bölgeye ayrı renk atanabilir, renkler bölgeler arasında veya panoya kopyalanabilir ve bölge renkleri yeniden kullanılabilir palet olarak kaydedilebilir. Yalnızca LED rengini değiştirir; fan hızına dokunulmaz.

### İndirme ve Kurulum (Windows 10/11 64-bit)

1. **Kurulum Sihirbazı (Önerilen):** [Releases](https://github.com/Warkrone34/KromNod/releases) sayfasından **`KromNod-Setup-x.x.x.exe`** dosyasını indirip çalıştırın. `%LOCALAPPDATA%\Programs\KromNod` klasörüne yönetici izni gerekmeden kurulur; Başlat Menüsü, varsayılan işaretli Masaüstü kısayolu ve Windows Uygulamalar kaldırma kaydı oluşturur.
2. **Taşınabilir ZIP:** **`KromNod-Portable-x.x.x-win-x64.zip`** dosyasını çıkarıp doğrudan `KromNod.exe` çalıştırabilir veya **`Install.cmd`** ile tek tıkla kısayol ve kaldırma kaydı ekleyebilirsiniz.
3. **Detaylı Kurulum ve Sorun Giderme Rehberi (TR & EN):** [docs/GUIDE.md](docs/GUIDE.md)

*Gereksinimler:* Windows 10/11 (64-bit) ve Microsoft Edge WebView2 Runtime (Windows 11'de yerleşik gelir). Paket self-contained olduğu için ayrı .NET Desktop Runtime kurulumu gerekmez.

*İmzasız Sürüm Notu:* Ticari olmayan bireysel projelerde ücretli kod imzalama sertifikası bulunmadığından Windows SmartScreen ilk açılışta *"Bilinmeyen yayımcı"* uyarısı gösterebilir. İndirdiğiniz paketi `SHA256SUMS.txt` ile doğrulayabilir veya doğrudan kaynak koddan kendiniz derleyebilirsiniz.

### Kaynak Koddan Derleme

Windows x64 üzerinde [.NET 10 SDK](https://dotnet.microsoft.com/download) gerektirir:

```powershell
# Self-contained win-x64, Portable ZIP, SHA256SUMS.txt ve
# Inno Setup 6 (ISCC.exe) kuruluysa KromNod-Setup.exe üretir
.\installer\build-release.ps1 -Version 1.1.2
```

#### İsteğe Bağlı MSI Mystic Light SDK Kurulumu
Üçüncü parti tescilli ikili dosyalar bu depoda **dağıtılmaz**. MSI Center ile birlikte yerel MSI anakart kontrolü kullanmak için:
1. Resmi `MysticLight_SDK_x64.dll` dosyasını doğrudan MSI'dan indirin.
2. `KromNod.exe` ile aynı klasöre koyun.
3. KromNod'u başlatın. Kayıtlı bir MSI cihazı varsa açılışta yönetici izni ister (Windows UIPI, `LEDKeeper2.exe` ile haberleşmek için bunu zorunlu tutar); reddederseniz MSI ışıkları olmadan açılır. İlk bağlantı için uygulama ayarlarındaki **Yönetici Olarak Yeniden Başlat** seçeneğini kullanın.

### Gizlilik ve Yerel Depolama
KromNod hiçbir analitik, telemetri, reklam, bulut senkronizasyonu veya kullanıcı hesabı içermez. Tüm tercihler, kayıtlı renkler, profiller ve eklediğiniz cihaz adresleri yalnızca kendi bilgisayarınızda `%APPDATA%\KromNod\state.json` dosyasında saklanır. Ağ iletişimi yalnızca yerel makine/yerel ağ protokollerini (`OpenRGB`, `Razer Chroma`, `WLED`, `Govee LAN`) siz eklediğinizde gerçekleşir.

### Yasal, Donanım Güvenliği ve Marka Bildirimi
- **Garanti Reddi:** Yazılım "olduğu gibi" (as-is), herhangi bir garanti olmaksızın sunulur; kullanım sorumluluğu kullanıcıya aittir.
- **Donanım Değişikliği Yok:** KromNod hiçbir zaman fan eğrilerini, fan devirlerini, saat frekanslarını (overclock), voltajları veya BIOS/EC ayarlarını değiştirmez.
- **Ticari Markalar:** MSI, Mystic Light, Razer, Chroma, OpenRGB, WLED, Govee, ASUS, Corsair, Logitech, NVIDIA, HWiNFO ve Windows ilgili sahiplerinin ticari markalarıdır. KromNod bağımsız bir projedir; adı geçen şirketlerle herhangi bir bağlantısı, ortaklığı veya onayı yoktur.
- **Üçüncü Parti Bileşenler:** Açık kaynak ve SDK lisans bildirimleri için [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt) dosyasına bakın.
