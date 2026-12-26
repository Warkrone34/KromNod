using System.Threading;
using System.Windows;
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
        _ble = new BleStripProvider();
        _openRgb = new OpenRgbProvider();
        _wled = new WledLanProvider();
        _govee = new GoveeLanProvider();
        _serial = new SerialAdalightProvider();
        _razer = new RazerChromaProvider();
        _msi = new MsiMysticLightProvider();

        var providers = new ILightingProvider[] { _ble, _openRgb, _wled, _govee, _serial, _razer, _msi };
        _monitor = new HardwareMonitorService();
        _sync = new SyncEngineService(_settings, providers, _monitor);

        _window = new MainWindow(_settings, _ble, _openRgb, _wled, _govee, _serial, _razer, _msi, _monitor, _sync, minimized);
        if (!minimized) _window.Show();

        _ = Task.Run(async () =>
        {
            if (_msi.DllPresent)
            {
                bool msiOk = await _msi.InitializeAsync();
                if (msiOk)
                {
                    if (_settings.State.Devices.All(d => d.Protocol != "msi"))
                    {
                        _settings.State.Devices.Insert(0, new Models.UniversalLightDevice
                        {
                            Id = "msi-board",
                            Name = "MSI Mystic Light",
                            Protocol = "msi",
                            Address = "sdk",
                            ZoneOrder = 0
                        });
                        _settings.Save();
                    }
                }
            }

            if (_settings.State.Endpoints.OpenRgbEnabled)
                await _openRgb.ConnectAndEnumerateAsync(_settings.State.Endpoints.OpenRgbHost, _settings.State.Endpoints.OpenRgbPort);

            if (_settings.State.Endpoints.RazerEnabled)
                await _razer.ConnectAsync();

            foreach (var d in _settings.State.Devices.Where(d => d.Enabled && _ble.HandlesProtocol(d.Protocol)))
                _ = _ble.ConnectAsync(d);

            _sync.ForceSyncNow();
        });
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
