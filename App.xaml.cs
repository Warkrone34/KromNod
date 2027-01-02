using System.Threading;
using System.Windows;
using KromNod.Models;
using KromNod.Services;
using KromNod.Services.Providers;

namespace KromNod;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Global\KromNod_SingleInstance";
    public const string ElevatedRestartArg = "--elevated-restart";
    private Mutex? _mutex;
    private EventWaitHandle? _showEvt;
    private CancellationTokenSource? _cts;

    private SettingsStoreService? _settings;
    private BleStripProvider? _ble;
    private OpenRgbProvider? _openRgb;
    private WledLanProvider? _wled;
    private GoveeLanProvider? _govee;
    private SerialAdalightProvider? _serial;
    private RazerChromaProvider? _razer;
    private MsiMysticLightProvider? _msi;
    private HardwareMonitorService? _monitor;
    private SyncEngineService? _sync;
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, MutexName, out bool created);
        if (!created && e.Args.Contains(ElevatedRestartArg))
        {
            // Yönetici olarak yeniden açılırken eski kopyanın kapanması beklenir.
            try { created = _mutex.WaitOne(8000); } catch (AbandonedMutexException) { created = true; }
        }
        if (!created)
        {
            try { using var ev = EventWaitHandle.OpenExisting(MutexName + "_Show"); ev.Set(); } catch { }
            Shutdown();
            return;
        }

        _showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, MutexName + "_Show");
        _cts = new CancellationTokenSource();
        Task.Run(() => ListenLoop(_cts.Token));

        bool minimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        _settings = new SettingsStoreService();
        if (!minimized && !e.Args.Contains(ElevatedRestartArg) && TryRestartElevatedForMsi(_settings)) return;
        DiagLog.Write($"Start elevated={SettingsStoreService.IsProcessElevated()} minimized={minimized} devices={_settings.State.Devices.Count}");
        _settings.EnsureElevatedAutostartIfApplicable();
        _ble = new BleStripProvider();
        _openRgb = new OpenRgbProvider();
        _wled = new WledLanProvider();
        _govee = new GoveeLanProvider();
        _serial = new SerialAdalightProvider();
        _razer = new RazerChromaProvider();
        _msi = new MsiMysticLightProvider();

        var pcInfo = MotherboardDetectorService.Detect();
        var providers = new ILightingProvider[] { _ble, _openRgb, _wled, _govee, _serial, _razer, _msi };
        _monitor = new HardwareMonitorService();
        _sync = new SyncEngineService(_settings, providers, _monitor);
        _ble.DeviceConnected += _ => { _sync?.ForceSyncNow(); _window?.PushState(); };

        _window = new MainWindow(_settings, _ble, _openRgb, _wled, _govee, _serial, _razer, _msi, _monitor, _sync, pcInfo, minimized);
        if (!minimized) _window.Show();

        // Automatic non-conflicting PC lighting & BLE discovery on startup
        _ = Task.Run(() => AutoDetectAndConnectAsync(pcInfo));
    }

    /// <summary>
    /// MSI ışıkları yönetici izni olmadan denetlenemez. Kayıtlı bir MSI cihazı varsa izin açılışta istenir;
    /// kullanıcı reddederse uygulama MSI olmadan açılır.
    /// </summary>
    private bool TryRestartElevatedForMsi(SettingsStoreService settings)
    {
        if (SettingsStoreService.IsProcessElevated() || Environment.ProcessPath is not { } exe) return false;
        if (!settings.State.Devices.Any(d => d.Enabled && d.Protocol == "msi")) return false;
        if (!System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "MysticLight_SDK_x64.dll"))) return false;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, ElevatedRestartArg) { UseShellExecute = true, Verb = "runas" });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            DiagLog.Write("Elevation declined: MSI lights stay disconnected");
            return false;
        }
        _mutex?.ReleaseMutex();
        Shutdown();
        return true;
    }

    public async Task AutoDetectAndConnectAsync(DetectedPcLightingInfo pcInfo)
    {
        if (_settings == null || _msi == null || _openRgb == null || _razer == null || _ble == null || _sync == null)
            return;

        // 1. Automatic MSI Motherboard detection via official SDK (zero conflict with MSI Center / LEDKeeper2)
        var msiTask = Task.Run(async () =>
        {
            if (!_msi.DllPresent) return;
            bool msiOk = await _msi.InitializeAsync();
            if (msiOk)
            {
                RegisterMsiDevice(pcInfo);
            }
            else if (_monitor?.IsElevated == true)
            {
                // On cold Windows boot, MSI Center's LEDKeeper2 service may finish starting 10-45s after logon.
                // Retry automatically in background so PC fans sync without any user clicks.
                _ = StartMsiColdBootRetryAsync(pcInfo);
            }
        });

        // 2. Auto-probe local OpenRGB SDK Server (if running -> detects ASUS, Gigabyte, ASRock, Corsair, RAM, GPU)
        var openRgbTask = Task.Run(async () =>
        {
            var found = await _openRgb.ConnectAndEnumerateAsync(_settings.State.Endpoints.OpenRgbHost, _settings.State.Endpoints.OpenRgbPort);
            if (found.Count > 0)
            {
                _settings.State.Endpoints.OpenRgbEnabled = true;
                foreach (var (addr, name, leds) in found)
                {
                    // Avoid double-controlling MSI motherboard if official MSI SDK is already connected
                    if (_msi.Connected && name.Contains("MSI", StringComparison.OrdinalIgnoreCase)) continue;
                    if (_settings.State.Devices.Any(d => d.Protocol == "openrgb" && d.Address == addr)) continue;
                    _settings.State.Devices.Add(new UniversalLightDevice
                    {
                        Name = name,
                        Protocol = "openrgb",
                        Address = addr,
                        LedCount = leds,
                        ZoneOrder = _settings.State.Devices.Count,
                        GroupId = SettingsStoreService.DefaultGroupFor("openrgb"),
                        Enabled = true
                    });
                }
                _settings.Save();
            }
        });

        // 3. Auto-probe Razer Chroma REST SDK (only if Razer process is active or previously enabled)
        var razerTask = Task.Run(async () =>
        {
            bool razerRunning = pcInfo.ActiveVendorApps.Contains("Razer Chroma") || _settings.State.Endpoints.RazerEnabled;
            if (!razerRunning) return;
            bool ok = await _razer.ConnectAsync();
            if (ok)
            {
                _settings.State.Endpoints.RazerEnabled = true;
                foreach (var zone in new[] { "keyboard", "mouse", "mousepad", "headset", "chromalink" })
                {
                    if (_settings.State.Devices.Any(d => d.Protocol == "razer" && d.Address == zone)) continue;
                    _settings.State.Devices.Add(new UniversalLightDevice
                    {
                        Name = $"Razer {char.ToUpper(zone[0])}{zone[1..]}",
                        Protocol = "razer",
                        Address = zone,
                        ZoneOrder = _settings.State.Devices.Count,
                        GroupId = "g-outer",
                        Enabled = true
                    });
                }
                _settings.Save();
            }
        });

        // 4. Parallel reconnect of all configured BLE strips
        var bleTasks = _settings.State.Devices
            .Where(d => d.Enabled && _ble.HandlesProtocol(d.Protocol))
            .Select(d => _ble.ConnectAsync(d))
            .ToArray();

        await Task.WhenAll(new Task[] { msiTask, openRgbTask, razerTask }.Concat(bleTasks));
        DiagLog.Write($"Initial connect done: msi={_msi.Connected} ble={_settings.State.Devices.Count(d => _ble.HandlesProtocol(d.Protocol) && _ble.IsConnected(d))}/{bleTasks.Length}");
        _sync.ForceSyncNow();
        _window?.PushState();
    }

    public void RegisterMsiDevice(DetectedPcLightingInfo pcInfo)
    {
        if (_settings == null || _msi == null) return;
        string board = !string.IsNullOrWhiteSpace(pcInfo.MotherboardModel) ? $"MSI {pcInfo.MotherboardModel}" : "MSI Mystic Light";
        var devices = _settings.State.Devices;
        var aggregate = devices.FirstOrDefault(d => d.Protocol == "msi" && d.Address == "sdk");
        var zones = _msi.GetZoneKeys();
        DiagLog.Write($"MSI connected: {zones.Count} zones [{string.Join(", ", zones.Select(z => z.Key))}]");

        if (zones.Count == 0)
        {
            // Açılışta SDK geç cevap verirse bölge listesi boş gelir; kayıtlı bölge varken toplu cihaz eklenirse
            // aynı fana iki ayrı renk gider.
            if (devices.Any(d => d.Protocol == "msi" && d.Address != "sdk")) return;
            if (aggregate == null)
                devices.Insert(0, new UniversalLightDevice { Id = "msi-board", Name = board, Protocol = "msi", Address = "sdk", ZoneOrder = 0, Enabled = true, GroupId = "g-inner" });
            else if (aggregate.Name == "MSI Mystic Light") aggregate.Name = board;
            _settings.Save();
            return;
        }

        // Every fan / ARGB header becomes its own controllable zone (still part of the same global sync clock).
        int added = 0;
        foreach (var (key, display) in zones)
        {
            if (devices.Any(d => d.Protocol == "msi" && d.Address == key)) continue;
            var seed = aggregate?.State ?? _settings.State.GlobalState;
            devices.Add(new UniversalLightDevice
            {
                Name = $"MSI · {display}",
                Protocol = "msi",
                Address = key,
                ZoneOrder = devices.Count,
                Enabled = true,
                GroupId = "g-inner",
                State = new LightingParams
                {
                    Power = seed.Power, Effect = seed.Effect, PrimaryHex = seed.PrimaryHex, SecondaryHex = seed.SecondaryHex,
                    TertiaryHex = seed.TertiaryHex, Brightness = seed.Brightness, Speed = seed.Speed, WaveSpread = seed.WaveSpread, Kelvin = seed.Kelvin
                }
            });
            added++;
        }
        if (aggregate != null && devices.Any(d => d.Protocol == "msi" && d.Address != "sdk"))
            devices.Remove(aggregate);
        if (added > 0 || aggregate != null) _settings.Save();
    }

    private async Task StartMsiColdBootRetryAsync(DetectedPcLightingInfo pcInfo)
    {
        if (_msi == null || _sync == null) return;
        var token = _cts?.Token ?? CancellationToken.None;
        // MSI Center / LEDKeeper2 can take several minutes to come up after a cold boot: keep trying quietly (every 6 s, up to 15 min).
        for (int i = 0; i < 150; i++)
        {
            if (token.IsCancellationRequested || _msi.Connected) return;
            try { await Task.Delay(6000, token); } catch { return; }
            if (token.IsCancellationRequested || _msi.Connected) return;
            if (await _msi.InitializeAsync())
            {
                DiagLog.Write($"MSI cold-boot retry succeeded on attempt {i + 1}");
                RegisterMsiDevice(pcInfo);
                _sync.ForceSyncNow();
                _window?.PushState();
                return;
            }
        }
        DiagLog.Write("MSI cold-boot retry gave up after 15 min");
    }

    private void ListenLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_showEvt != null && _showEvt.WaitOne(500))
                    Dispatcher.Invoke(() => _window?.RestoreFromTray());
            }
            catch { break; }
        }
    }

    public void ExitApplication()
    {
        try
        {
            _cts?.Cancel();
            _sync?.Dispose();
            _ble?.Dispose();
            _openRgb?.Dispose();
            _wled?.Dispose();
            _govee?.Dispose();
            _serial?.Dispose();
            _razer?.Dispose();
            _msi?.Dispose();
            _monitor?.Dispose();
            _window?.DisposeTray();
            _settings?.Save();
            _showEvt?.Dispose();
            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
        }
        catch { }
        Shutdown();
    }
}
