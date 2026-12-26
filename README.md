# KromNod

**Universal RGB Lighting Synchronization & Read-Only System Monitor for Windows**

KromNod unifies Bluetooth LE LED strips, Wi-Fi smart lights, USB serial controllers, OpenRGB servers, Razer Chroma peripherals, and optional motherboard RGB SDKs under a single phase-locked master clock — paired with a clean, driverless hardware monitor.

> **License — Non-Commercial Only:** This project is source-available strictly for personal, educational, and non-commercial use. Commercial use, resale, or monetization is prohibited without written permission from the author. See [LICENSE](LICENSE).

---

## Screenshots

| Lighting & Live Sync Stage | Universal Device Hub & Calibration |
| :---: | :---: |
| ![KromNod Lighting & Sync](docs/screenshots/kromnod-main.png) | ![KromNod Devices & Calibration](docs/screenshots/kromnod-devices.png) |

---

## Key Features

- **Phase-Locked Master Clock Engine (`22 Hz`)**
  - Single monotonic `Stopwatch` clock keeps every connected device synchronized without drift.
  - **Wave Spread (`0%–100%`)** smoothly shifts phase across ordered zones (`0%` locks every device to the exact same color).
  - **Per-Device Latency Compensation (`-200 ms` to `+200 ms`)** aligns slower Bluetooth strips with fast LAN, USB, and motherboard zones.
  - **Per-Device RGB Channel Calibration** balances color temperature differences between mixed LED strips.
  - Non-blocking parallel dispatch ensures a slow wireless link never stalls wired controllers.

- **7 Universal Lighting Protocols**
  | Protocol | Transport | Supported Hardware |
  | :--- | :--- | :--- |
  | `MELK / OA21` | Bluetooth LE (GATT `FFF0/FFF3`) | Magic Lantern / MELK LED strips |
  | `ELK-BLEDOM` | Bluetooth LE (GATT `FFF0/FFF3`) | ELK-BLEDOM generic USB LED strips |
  | `Triones` | Bluetooth LE | HappyLighting / Triones controllers |
  | `Govee BLE` | Bluetooth LE | Govee BLE strips (20-byte XOR frame) |
  | `OpenRGB SDK` | TCP (`127.0.0.1:6742`) | ASUS Aura, Corsair, Logitech, Gigabyte, ASRock, RAM, GPU, fans |
  | `WLED LAN` | Wi-Fi UDP DRGB (`21324`) & HTTP | ESP32 / ESP8266 WLED strips |
  | `Govee LAN` | Wi-Fi UDP (`4001/4003`) | Govee LAN-enabled lights |
  | `Adalight` | USB Serial (`COMx`, `115200`) | Arduino / ESP32 / RP2040 LED strips |
  | `Razer Chroma` | REST (`localhost:54235`) | Keyboard, Mouse, Mousepad, Headset, ChromaLink |
  | `MSI Mystic Light` | Optional Runtime SDK DLL | MSI motherboards (requires user-supplied official DLL) |

- **24 Built-In Lighting Effects**
  Static, Breathing, Rainbow Wave, Spectrum Cycle, Tri Palette, Dual Fade, Fireplace, Aurora, Sunset, Ocean, Comet, Twinkle, Heartbeat, Lava Flow, Pastel Flow, Cyber Pulse, Storm, Cinema Dim, Daylight (`2700 K–6500 K`), Strobe, Alert Beacon, **Thermal Reactive** (CPU/GPU °C), **Audio Pulse** (WASAPI Loopback), and **Screen Ambient** (real-time display average).

- **Driverless Read-Only System Monitor**
  - Zero kernel drivers (no `WinRing0`, completely clean for Windows Defender).
  - Live NVIDIA GPU metrics via read-only `nvml.dll` and CPU usage via Windows `PerformanceCounter`.
  - Optional read-only **HWiNFO64 Shared Memory** (`Global\HWiNFO_SENS_SM2`) support for CPU package temperature and motherboard fan RPMs.
  - Never modifies fan curves or hardware settings.

- **Appearance & Ergonomics**
  - Deep obsidian dark theme and warm paper light theme.
  - 6 curated organic accent palettes: Amber, Terracotta, Dusty Rose, Sage, Cashmere, Graphite.
  - Toggleable low-CPU analog ambient aura backdrop.
  - Built-in Turkish and English localization, tray icon with quick preset switching, and optional Windows startup launch.

---

## Download & Easy Install / Kolay Kurulum

1. **Setup Wizard (Recommended):** Download **`KromNod-Setup-x.x.x.exe`** from [Releases](https://github.com/Warkrone34/KromNod/releases) and follow the Turkish/English wizard.
2. **Portable ZIP:** Extract **`KromNod-Portable-x.x.x-win-x64.zip`** and run `KromNod.exe` directly — or double-click **`Install.cmd`** to add shortcuts and an uninstall entry.
3. **Full Guide (TR & EN):** Step-by-step device pairing, BLE tips, sync calibration, HWiNFO64 fan RPM setup, and troubleshooting → **[docs/GUIDE.md](docs/GUIDE.md)**

> No separate .NET runtime is needed. Everything is self-contained for Windows 10/11 (x64).

---

## Build from Source (Windows x64)

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download) and Microsoft Edge WebView2 Runtime (preinstalled on Windows 11).

```powershell
# Build self-contained binary, portable ZIP, SHA256SUMS.txt
# (and Inno Setup EXE automatically if ISCC.exe is installed)
.\installer\build-release.ps1 -Version 1.0.0
```

### Optional: MSI Mystic Light SDK Integration
Proprietary third-party binaries are **not** included in this repository. To enable native MSI motherboard control alongside MSI Center:
1. Download the official `MysticLight_SDK_x64.dll` directly from MSI's developer portal.
2. Place it beside `KromNod.exe` (or inside `Native/` before building).
3. Launch KromNod as Administrator when using MSI Mystic Light IPC.

*(Note: For Bluetooth LE strips, close any mobile controller app first since BLE strips accept only one active connection at a time.)*

---

## Türkçe Özet

**KromNod**, farklı marka ve bağlantı protokollerine sahip RGB aydınlatmaları tek bir faz kilitli saat altında senkronize eden ve hiçbir çekirdek sürücüsü kurmadan salt okunur sistem sıcaklığı/fan hızı izleme sunan hafif bir Windows masaüstü uygulamasıdır.

- **Evrensel destek:** Bluetooth LE (`MELK-OA21`, `ELK-BLEDOM`, `Triones`, `Govee BLE`), `OpenRGB SDK`, `WLED LAN`, `Govee LAN`, `USB Serial Adalight`, `Razer Chroma` ve isteğe bağlı resmi `MSI Mystic Light SDK`.
- **Hassas senkronizasyon:** Tek ana saat (`22 Hz`), dalga yayılımı (`0%–100%`), cihaz başına gecikme telafisi (`-200/+200 ms`) ve RGB kanal kalibrasyonu.
- **24 çalışan efekt:** Sabit, Nefes, Gökkuşağı Dalga, Spektrum, Üçlü Palet, Şömine, Kuzey Işıkları, Gün Batımı, Okyanus, Kuyruklu Yıldız, Nabız, Gün Işığı (K), Sıcaklık Reaktif, Müzik Nabzı, Ekran Uyumu ve daha fazlası.
- **Güvenli & sürücüsüz:** `WinRing0` gibi Windows Defender tarafından uyarı verilen çekirdek sürücüleri içermez; fan hızlarını asla değiştirmez.
- **Lisans:** Ticari kullanıma kapalıdır. Yalnızca kişisel, eğitim ve ticari olmayan kullanım içindir ([LICENSE](LICENSE)).

---

## Privacy & Local Storage
KromNod operates locally with no analytics, telemetry, ads, or user accounts. Preferences, presets, and configured device addresses are stored solely on your machine in `%APPDATA%\KromNod\state.json`.

---

## Hardware Safety & Trademark Notice / Donanım Güvenliği ve Marka Bildirimi

- **Read-Only Hardware Monitoring:** KromNod **never** modifies fan speeds, fan curves, clock frequencies (overclocking), voltages, or power limits. It contains zero kernel drivers (`WinRing0` is not used) and only queries read-only sensor APIs (`nvmlDeviceGet*`, Windows `PerformanceCounter`, and optional read-only HWiNFO64 shared memory).
- **Donanım Güvenliği:** KromNod hiçbir zaman fan hızlarını, fan eğrilerini, saat frekanslarını (overclock), voltajları veya güç limitlerini **değiştirmez**. Çekirdek sürücüsü içermez; yalnızca ışık senkronizasyonu ve salt okunur sıcaklık/fan izleme yapar.
- **Trademarks:** MSI, Mystic Light, Razer, Chroma, OpenRGB, WLED, Govee, ASUS, Corsair, Logitech, NVIDIA, HWiNFO, and Windows are trademarks of their respective owners. KromNod is an independent project and is not affiliated with, endorsed by, or sponsored by any of these companies.
- **Third-Party Components:** See [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt) for open-source and SDK attributions.
