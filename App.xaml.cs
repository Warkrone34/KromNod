using System.Threading;
using System.Windows;
using KromNod.Models;
using KromNod.Services;
using KromNod.Services.Providers;

namespace KromNod;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Global\KromNod_SingleInstance";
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

        _window = new MainWindow(_settings, _ble, _openRgb, _wled, _govee, _serial, _razer, _msi, _monitor, _sync, pcInfo, minimized);
        if (!minimized) _window.Show();

        // Automatic non-conflicting PC lighting & BLE discovery on startup
        _ = Task.Run(() => AutoDetectAndConnectAsync(pcInfo));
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
                foreach (var (idx, name, leds) in found)
                {
                    // Avoid double-controlling MSI motherboard if official MSI SDK is already connected
                    if (_msi.Connected && name.Contains("MSI", StringComparison.OrdinalIgnoreCase)) continue;
                    if (_settings.State.Devices.Any(d => d.Protocol == "openrgb" && d.Address == idx.ToString())) continue;
                    _settings.State.Devices.Add(new UniversalLightDevice
                    {
                        Name = name,
                        Protocol = "openrgb",
                        Address = idx.ToString(),
                        LedCount = leds,
                        ZoneOrder = _settings.State.Devices.Count,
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
        _sync.ForceSyncNow();
        _window?.PushState();
    }

    private void RegisterMsiDevice(DetectedPcLightingInfo pcInfo)
    {
        if (_settings == null) return;
        string boardTitle = !string.IsNullOrWhiteSpace(pcInfo.MotherboardModel)
            ? $"MSI {pcInfo.MotherboardModel}"
            : "MSI Mystic Light";
        var existing = _settings.State.Devices.FirstOrDefault(d => d.Protocol == "msi");
        if (existing == null)
        {
            _settings.State.Devices.Insert(0, new UniversalLightDevice
            {
                Id = "msi-board",
                Name = boardTitle,
                Protocol = "msi",
                Address = "sdk",
                ZoneOrder = 0,
                Enabled = true
            });
        }
        else if (existing.Name == "MSI Mystic Light" && !string.IsNullOrWhiteSpace(pcInfo.MotherboardModel))
        {
            existing.Name = boardTitle;
        }
        _settings.Save();
    }

    private async Task StartMsiColdBootRetryAsync(DetectedPcLightingInfo pcInfo)
    {
        if (_msi == null || _sync == null) return;
        var token = _cts?.Token ?? CancellationToken.None;
        for (int i = 0; i < 12; i++)
        {
            if (token.IsCancellationRequested || _msi.Connected) return;
            try { await Task.Delay(5000, token); } catch { return; }
            if (token.IsCancellationRequested || _msi.Connected) return;
            if (await _msi.InitializeAsync())
            {
                RegisterMsiDevice(pcInfo);
                _sync.ForceSyncNow();
                _window?.PushState();
                return;
            }
        }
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
