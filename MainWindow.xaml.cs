using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using KromNod.Models;
using KromNod.Services;
using KromNod.Services.Providers;
using Microsoft.Web.WebView2.Core;

namespace KromNod;

public partial class MainWindow : Window
{
    private readonly SettingsStoreService _settings;
    private readonly BleStripProvider _ble;
    private readonly OpenRgbProvider _openRgb;
    private readonly WledLanProvider _wled;
    private readonly GoveeLanProvider _govee;
    private readonly SerialAdalightProvider _serial;
    private readonly RazerChromaProvider _razer;
    private readonly MsiMysticLightProvider _msi;
    private readonly HardwareMonitorService _monitor;
    private readonly SyncEngineService _sync;
    private readonly DetectedPcLightingInfo _pcInfo;

    private readonly JsonSerializerOptions _jsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private NotifyIcon? _trayIcon;
    private ToolStripMenuItem? _presetsMenu;
    private System.Drawing.Icon? _icon;
    private bool _webReady;
    private bool _forceExit;
    private DateTime _lastFramePushUtc = DateTime.MinValue;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow(
        SettingsStoreService settings,
        BleStripProvider ble,
        OpenRgbProvider openRgb,
        WledLanProvider wled,
        GoveeLanProvider govee,
        SerialAdalightProvider serial,
        RazerChromaProvider razer,
        MsiMysticLightProvider msi,
        HardwareMonitorService monitor,
        SyncEngineService sync,
        DetectedPcLightingInfo pcInfo,
        bool startMinimized)
    {
        InitializeComponent();

        _settings = settings;
        _ble = ble;
        _openRgb = openRgb;
        _wled = wled;
        _govee = govee;
        _serial = serial;
        _razer = razer;
        _msi = msi;
        _monitor = monitor;
        _sync = sync;
        _pcInfo = pcInfo;

        SetupTray();
        SourceInitialized += (_, _) => ApplyWindowTheme();
        Closing += (_, e) => { if (!_forceExit) { e.Cancel = true; Hide(); } };

        _ble.Changed += PushState;
        _openRgb.Changed += PushState;
        _razer.Changed += PushState;
        _msi.Changed += PushState;
        _monitor.Updated += snap => { if (_webReady && IsVisible) PushTelemetry(snap); };
        _sync.FramePublished += OnLiveFrames;

        _ = InitWebViewAsync();
        if (startMinimized) Hide();
    }

    private void ApplyWindowTheme()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = _settings.State.ThemeMode == "light" ? 0 : 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        }
        catch { }
    }

    private void SetupTray()
    {
        _icon = BuildTrayIcon();
        _presetsMenu = new ToolStripMenuItem(_settings.State.Language == "en" ? "Presets" : "Profiller");
        RebuildPresetMenu();

        var menu = new ContextMenuStrip();
        menu.Items.Add("KromNod", null, (_, _) => RestoreFromTray());
        menu.Items.Add(_presetsMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_settings.State.Language == "en" ? "All Lights Off" : "Tüm Işıkları Kapat", null, (_, _) => { _sync.TurnAllOff(); PushState(); });
        menu.Items.Add(_settings.State.Language == "en" ? "Exit" : "Çıkış", null, (_, _) =>
        {
            _forceExit = true;
            (System.Windows.Application.Current as App)?.ExitApplication();
        });

        _trayIcon = new NotifyIcon { Icon = _icon, Text = "KromNod", Visible = true, ContextMenuStrip = menu };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RebuildPresetMenu()
    {
        if (_presetsMenu == null) return;
        Dispatcher.BeginInvoke(() =>
        {
            _presetsMenu.DropDownItems.Clear();
            foreach (var p in _settings.State.Presets.Take(10))
            {
                var id = p.Id;
                _presetsMenu.DropDownItems.Add(p.Name, null, (_, _) => { ApplyPreset(id); PushState(); });
            }
        });
    }

    private static System.Drawing.Icon BuildTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(Color.FromArgb(17, 17, 19));
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var ring = new Pen(Color.FromArgb(236, 169, 70), 2.8f);
            g.DrawArc(ring, 6, 6, 20, 20, -40, 250);
            using var rim = new Pen(Color.FromArgb(245, 244, 242), 2.4f);
            g.DrawArc(rim, 6, 6, 20, 20, 222, 85);
            using var core = new SolidBrush(Color.FromArgb(236, 169, 70));
            g.FillEllipse(core, 13, 13, 6, 6);
        }
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    public void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void DisposeTray()
    {
        try
        {
            if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); _trayIcon = null; }
            _icon?.Dispose();
        }
        catch { }
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KromNod", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await WebView.EnsureCoreWebView2Async(env);

            string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            WebView.CoreWebView2.SetVirtualHostNameToFolderMapping("kromnod.local", wwwroot, CoreWebView2HostResourceAccessKind.Allow);
            WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            WebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;

            WebView.CoreWebView2.WebMessageReceived += OnWebMessage;
            WebView.CoreWebView2.NavigationCompleted += (_, _) =>
            {
                _webReady = true;
                PushState();
                PushTelemetry(_monitor.Latest);
            };
            WebView.Source = new Uri("https://kromnod.local/index.html");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"WebView2 init failed:\n{ex.Message}", "KromNod", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Post(object payload)
    {
        if (!_webReady) return;
        try
        {
            var json = JsonSerializer.Serialize(payload, _jsonOpts);
            Dispatcher.BeginInvoke(() =>
            {
                try { if (_webReady && WebView.CoreWebView2 != null) WebView.CoreWebView2.PostWebMessageAsJson(json); }
                catch { }
            });
        }
        catch { }
    }

    private void OnLiveFrames(List<LiveDeviceFrame> frames)
    {
        if (!_webReady || !IsVisible) return;
        if ((DateTime.UtcNow - _lastFramePushUtc).TotalMilliseconds < 65) return;
        _lastFramePushUtc = DateTime.UtcNow;
        Post(new { type = "frames", data = frames, screenProtected = _sync.ScreenProtected });
    }

    public void PushState()
    {
        foreach (var d in _settings.State.Devices)
            if (string.IsNullOrEmpty(d.GroupId)) d.GroupId = SettingsStoreService.DefaultGroupFor(d.Protocol);
        RebuildPresetMenu();
        Post(new
        {
            type = "state",
            data = new
            {
                appState = _settings.State,
                isElevated = _monitor.IsElevated,
                pcInfo = _pcInfo,
                bleScanning = _ble.IsScanning,
                bleDiscovered = _ble.GetDiscovered(),
                screens = ScreenAmbientService.ListScreens(),
                serialPorts = SerialAdalightProvider.ListAvailablePorts(),
                providers = new
                {
                    openrgb = new { connected = _openRgb.Connected, message = _openRgb.StatusMessage },
                    razer = new { connected = _razer.Connected, message = _razer.StatusMessage },
                    msi = new { dllPresent = _msi.DllPresent, connected = _msi.Connected, paused = _msi.PausedByMsi, message = _msi.StatusMessage }
                }
            }
        });
    }

    private void PushTelemetry(TelemetrySnapshot snap) =>
        Post(new { type = "telemetry", data = snap, history = _monitor.GetHistory() });

    private void ApplyPreset(string id)
    {
        var p = _settings.State.Presets.FirstOrDefault(x => x.Id == id);
        if (p == null) return;
        _settings.State.ActivePresetId = p.Id;
        ClearOwnColors();
        ApplyParams(_settings.State.GlobalState, p);
        if (_settings.State.SyncAll)
            foreach (var d in _settings.State.Devices) ApplyParams(d.State, p);
        _settings.Save();
        _sync.ForceSyncNow();
    }

    private static void ApplyParams(LightingParams dst, ScenePreset p)
    {
        dst.Power = true;
        dst.Effect = p.Effect;
        dst.PrimaryHex = p.PrimaryHex;
        dst.SecondaryHex = p.SecondaryHex;
        dst.TertiaryHex = p.TertiaryHex;
        dst.Brightness = p.Brightness;
        dst.Speed = p.Speed;
        dst.WaveSpread = p.WaveSpread;
        dst.Kelvin = p.Kelvin;
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var r = doc.RootElement;
            string act = r.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";

            switch (act)
            {
                case "getState":
                    PushState();
                    PushTelemetry(_monitor.Latest);
                    break;

                case "setUiPrefs":
                    if (r.TryGetProperty("themeMode", out var tm)) { _settings.State.ThemeMode = tm.GetString() ?? "dark"; ApplyWindowTheme(); }
                    if (r.TryGetProperty("accentKey", out var ak)) _settings.State.AccentKey = ak.GetString() ?? "KEHRIBAR";
                    if (r.TryGetProperty("auraEnabled", out var au)) _settings.State.AuraEnabled = au.GetBoolean();
                    if (r.TryGetProperty("language", out var lg)) _settings.State.Language = lg.GetString() ?? "tr";
                    if (r.TryGetProperty("onboardingCompleted", out var ob)) _settings.State.OnboardingCompleted = ob.GetBoolean();
                    _settings.Save();
                    PushState();
                    break;

                case "setSync":
                    _settings.State.SyncAll = r.GetProperty("syncAll").GetBoolean();
                    _settings.Save();
                    _sync.ForceSyncNow();
                    PushState();
                    break;

                case "setAutoSync":
                    _settings.State.AutoSync = r.GetProperty("autoSync").GetBoolean();
                    _settings.Save();
                    _sync.ForceSyncNow();
                    PushState();
                    break;

                case "setScreenMonitor":
                    _settings.State.ScreenMonitor = r.GetProperty("id").GetString() ?? "";
                    _settings.Save();
                    PushState();
                    break;

                case "autoDetectPc":
                    {
                        var fresh = MotherboardDetectorService.Detect();
                        _pcInfo.MotherboardVendor = fresh.MotherboardVendor;
                        _pcInfo.MotherboardModel = fresh.MotherboardModel;
                        _pcInfo.IsMsiBoard = fresh.IsMsiBoard;
                        _pcInfo.ActiveVendorApps = fresh.ActiveVendorApps;
                        _pcInfo.ConflictGuardActive = fresh.ConflictGuardActive;
                        if (System.Windows.Application.Current is App appInst)
                            await appInst.AutoDetectAndConnectAsync(_pcInfo);
                        Post(new { type = "toast", message = _settings.State.Language == "en" ? "PC lighting scan complete" : "PC ışıkları taraması tamamlandı" });
                        PushState();
                        break;
                    }

                case "updateLighting":
                    UpdateLighting(r);
                    break;

                case "turnAllOff":
                    _sync.TurnAllOff();
                    PushState();
                    break;

                case "saveColor":
                    _settings.State.SavedColors.Insert(0, new SavedColorItem
                    {
                        Name = r.TryGetProperty("name", out var cn) && !string.IsNullOrWhiteSpace(cn.GetString()) ? cn.GetString()!.Trim() : r.GetProperty("hex").GetString()!,
                        Hex = (r.GetProperty("hex").GetString() ?? "#ECA946").ToUpperInvariant(),
                        Source = "user"
                    });
                    _settings.Save();
                    PushState();
                    break;

                case "deleteColor":
                    _settings.State.SavedColors.RemoveAll(c => c.Id == r.GetProperty("id").GetString());
                    _settings.Save();
                    PushState();
                    break;

                case "savePreset":
                    {
                        var g = _settings.State.GlobalState;
                        var pr = new ScenePreset
                        {
                            Name = r.GetProperty("name").GetString()?.Trim() ?? "Preset",
                            Effect = g.Effect, PrimaryHex = g.PrimaryHex, SecondaryHex = g.SecondaryHex, TertiaryHex = g.TertiaryHex,
                            Brightness = g.Brightness, Speed = g.Speed, WaveSpread = g.WaveSpread, Kelvin = g.Kelvin
                        };
                        _settings.State.Presets.Insert(0, pr);
                        _settings.State.ActivePresetId = pr.Id;
                        _settings.Save();
                        PushState();
                        break;
                    }

                case "applyPreset":
                    ApplyPreset(r.GetProperty("id").GetString() ?? "");
                    PushState();
                    break;

                case "deletePreset":
                    _settings.State.Presets.RemoveAll(p => p.Id == r.GetProperty("id").GetString());
                    _settings.Save();
                    PushState();
                    break;

                case "addDevice":
                    {
                        var dev = new UniversalLightDevice
                        {
                            Name = r.GetProperty("name").GetString()?.Trim() ?? "LED Device",
                            Protocol = r.GetProperty("protocol").GetString() ?? "ble_melk",
                            Address = r.GetProperty("address").GetString()?.Trim() ?? "",
                            LedCount = r.TryGetProperty("ledCount", out var lc) ? Math.Clamp(lc.GetInt32(), 1, 300) : 30,
                            ZoneOrder = _settings.State.Devices.Count,
                            GroupId = SettingsStoreService.DefaultGroupFor(r.GetProperty("protocol").GetString() ?? "ble_melk"),
                            Enabled = true
                        };
                        _settings.State.Devices.Add(dev);
                        _settings.Save();
                        if (_ble.HandlesProtocol(dev.Protocol)) _ = _ble.ConnectAsync(dev);
                        _sync.ForceSyncNow();
                        PushState();
                        break;
                    }

                case "updateDevice":
                    {
                        string id = r.GetProperty("id").GetString() ?? "";
                        var dev = _settings.State.Devices.FirstOrDefault(x => x.Id == id);
                        if (dev != null)
                        {
                            if (r.TryGetProperty("name", out var dn)) dev.Name = dn.GetString() ?? dev.Name;
                            if (r.TryGetProperty("enabled", out var en)) dev.Enabled = en.GetBoolean();
                            if (r.TryGetProperty("zoneOrder", out var zo)) dev.ZoneOrder = zo.GetInt32();
                            if (r.TryGetProperty("latencyOffsetMs", out var lo)) dev.LatencyOffsetMs = Math.Clamp(lo.GetInt32(), -200, 200);
                            if (r.TryGetProperty("calR", out var cr)) dev.CalR = Math.Clamp(cr.GetDouble(), 0.2, 1.5);
                            if (r.TryGetProperty("calG", out var cg)) dev.CalG = Math.Clamp(cg.GetDouble(), 0.2, 1.5);
                            if (r.TryGetProperty("calB", out var cb)) dev.CalB = Math.Clamp(cb.GetDouble(), 0.2, 1.5);
                            if (r.TryGetProperty("screenZone", out var sz) && ScreenColorAnalyzer.Zones.Contains(sz.GetString())) dev.ScreenZone = sz.GetString()!;
                            if (r.TryGetProperty("ledCount", out var lcnt)) dev.LedCount = Math.Clamp(lcnt.GetInt32(), 1, 300);
                            _settings.Save();
                            _sync.ForceSyncNow();
                            PushState();
                        }
                        break;
                    }

                case "removeDevice":
                    {
                        string id = r.GetProperty("id").GetString() ?? "";
                        _ble.Disconnect(id);
                        _settings.State.Devices.RemoveAll(d => d.Id == id);
                        _settings.Save();
                        PushState();
                        break;
                    }

                case "bleScan":
                    _ble.StartScan(10);
                    PushState();
                    break;

                case "discoverGovee":
                    {
                        var found = await _govee.DiscoverAsync(2200);
                        int added = 0;
                        foreach (var (ip, model) in found)
                        {
                            if (_settings.State.Devices.Any(d => d.Protocol == "govee_lan" && d.Address == ip)) continue;
                            _settings.State.Devices.Add(new UniversalLightDevice
                            {
                                Name = model, Protocol = "govee_lan", Address = ip, ZoneOrder = _settings.State.Devices.Count
                            });
                            added++;
                        }
                        if (added > 0) { _settings.Save(); _sync.ForceSyncNow(); }
                        Post(new { type = "toast", message = $"{added} Govee LAN" });
                        PushState();
                        break;
                    }

                case "connectOpenRgb":
                    {
                        string host = r.TryGetProperty("host", out var h) ? h.GetString() ?? "127.0.0.1" : "127.0.0.1";
                        int port = r.TryGetProperty("port", out var p) ? p.GetInt32() : 6742;
                        _settings.State.Endpoints.OpenRgbHost = host;
                        _settings.State.Endpoints.OpenRgbPort = port;
                        _settings.State.Endpoints.OpenRgbEnabled = true;
                        var devs = await _openRgb.ConnectAndEnumerateAsync(host, port);
                        if (devs.Count == 0 && TryStartLocalOpenRgbServer())
                        {
                            await Task.Delay(2500);
                            devs = await _openRgb.ConnectAndEnumerateAsync(host, port);
                        }
                        foreach (var (addr, name, leds) in devs)
                        {
                            if (_msi.Connected && name.Contains("MSI", StringComparison.OrdinalIgnoreCase)) continue;
                            if (_settings.State.Devices.Any(d => d.Protocol == "openrgb" && d.Address == addr)) continue;
                            _settings.State.Devices.Add(new UniversalLightDevice
                            {
                                Name = name, Protocol = "openrgb", Address = addr, LedCount = leds, ZoneOrder = _settings.State.Devices.Count, GroupId = SettingsStoreService.DefaultGroupFor("openrgb")
                            });
                        }
                        _settings.Save();
                        _sync.ForceSyncNow();
                        Post(new { type = "toast", message = _openRgb.StatusMessage });
                        PushState();
                        break;
                    }

                case "connectRazer":
                    {
                        _settings.State.Endpoints.RazerEnabled = true;
                        bool ok = await _razer.ConnectAsync();
                        if (ok)
                        {
                            foreach (var zone in new[] { "keyboard", "mouse", "mousepad", "headset", "chromalink" })
                            {
                                if (_settings.State.Devices.Any(d => d.Protocol == "razer" && d.Address == zone)) continue;
                                _settings.State.Devices.Add(new UniversalLightDevice
                                {
                                    Name = $"Razer {char.ToUpper(zone[0])}{zone[1..]}", Protocol = "razer", Address = zone, ZoneOrder = _settings.State.Devices.Count
                                });
                            }
                        }
                        _settings.Save();
                        _sync.ForceSyncNow();
                        Post(new { type = "toast", message = _razer.StatusMessage });
                        PushState();
                        break;
                    }

                case "connectMsi":
                    {
                        bool ok = await _msi.InitializeAsync();
                        if (ok && System.Windows.Application.Current is App appInst2)
                            appInst2.RegisterMsiDevice(_pcInfo);
                        Post(new { type = "toast", message = _msi.StatusMessage });
                        PushState();
                        break;
                    }

                case "importMsiColors":
                    {
                        var imported = await Task.Run(() => _msi.ImportCurrentColors());
                        int added = 0;
                        foreach (var c in imported)
                        {
                            if (_settings.State.SavedColors.Any(x => x.Hex.Equals(c.Hex, StringComparison.OrdinalIgnoreCase) && x.Source == "msi")) continue;
                            _settings.State.SavedColors.Insert(0, c);
                            added++;
                        }
                        _settings.Save();
                        Post(new { type = "toast", message = added > 0 ? $"+{added} MSI" : _msi.StatusMessage });
                        PushState();
                        break;
                    }

                case "setAutostart":
                    _settings.SetAutostart(r.GetProperty("enabled").GetBoolean());
                    PushState();
                    break;

                case "restartAsAdmin":
                    if (Environment.ProcessPath is { } exe)
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(exe, App.ElevatedRestartArg) { UseShellExecute = true, Verb = "runas" });
                            _forceExit = true;
                            (System.Windows.Application.Current as App)?.ExitApplication();
                        }
                        catch { }
                    }
                    break;

                default:
                    if (HandleZoneAction(act, r))
                    {
                        _settings.Save();
                        _sync.ForceSyncNow();
                        PushState();
                    }
                    break;
            }
        }
        catch { }
    }

    private static readonly System.Collections.Generic.HashSet<string> ColorEffects = new()
    {
        "static", "breathing", "dual_fade", "tri_palette", "comet", "twinkle", "heartbeat", "strobe", "audio_pulse"
    };

    private static string HexOr(JsonElement r, string name, string? fallback)
    {
        if (r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            && v.GetString() is { } s && System.Text.RegularExpressions.Regex.IsMatch(s, "^#[0-9A-Fa-f]{6}$"))
            return s.ToUpperInvariant();
        return fallback ?? "";
    }

    private (string P, string S, string T) EffectiveColors(UniversalLightDevice d)
    {
        var st = _settings.State.SyncAll ? _settings.State.GlobalState : d.State;
        return d.UseOwnColors
            ? (string.IsNullOrEmpty(d.OwnPrimaryHex) ? st.PrimaryHex : d.OwnPrimaryHex,
               string.IsNullOrEmpty(d.OwnSecondaryHex) ? st.SecondaryHex : d.OwnSecondaryHex,
               string.IsNullOrEmpty(d.OwnTertiaryHex) ? st.TertiaryHex : d.OwnTertiaryHex)
            : (st.PrimaryHex, st.SecondaryHex, st.TertiaryHex);
    }

    private void SetOwnColors(UniversalLightDevice d, string? p, string? s, string? t)
    {
        var eff = EffectiveColors(d);
        d.OwnPrimaryHex = string.IsNullOrEmpty(p) ? eff.P : p;
        d.OwnSecondaryHex = string.IsNullOrEmpty(s) ? eff.S : s;
        d.OwnTertiaryHex = string.IsNullOrEmpty(t) ? eff.T : t;
        d.UseOwnColors = true;
    }

    private void ClearOwnColors()
    {
        foreach (var d in _settings.State.Devices) d.UseOwnColors = false;
    }

    /// <summary>Palette-driven effects need a color-using effect, otherwise zone colors would be invisible.</summary>
    private void EnsureColorEffect()
    {
        var g = _settings.State.GlobalState;
        g.Power = true;
        if (!ColorEffects.Contains(g.Effect)) g.Effect = "static";
        foreach (var d in _settings.State.Devices)
        {
            d.State.Power = true;
            if (!ColorEffects.Contains(d.State.Effect)) d.State.Effect = "static";
        }
    }

    private List<PaletteEntry> SnapshotPalette()
    {
        var entries = new List<PaletteEntry>();
        foreach (var d in _settings.State.Devices.OrderBy(x => x.ZoneOrder))
        {
            var e = EffectiveColors(d);
            entries.Add(new PaletteEntry { Target = $"device:{d.Id}", PrimaryHex = e.P, SecondaryHex = e.S, TertiaryHex = e.T });
        }
        return entries;
    }

    private void ApplyPaletteEntries(ColorPalette pal)
    {
        var devices = _settings.State.Devices.OrderBy(x => x.ZoneOrder).ToList();
        var slotEntries = pal.Entries.Where(x => x.Target.StartsWith("slot:")).ToList();
        if (slotEntries.Count > 0)
        {
            // Hazır palet renkleri gruplara dağıtılır: aynı gruptaki şeritler hep aynı rengi alır.
            var groups = devices.Select(d => d.GroupId).Distinct().ToList();
            foreach (var d in devices)
            {
                var e = slotEntries[groups.IndexOf(d.GroupId) % slotEntries.Count];
                SetOwnColors(d, e.PrimaryHex, e.SecondaryHex, e.TertiaryHex);
            }
        }
        foreach (var e in pal.Entries.Where(x => x.Target.StartsWith("group:")))
        {
            string gid = e.Target[6..];
            foreach (var d in devices.Where(d => d.GroupId == gid))
                SetOwnColors(d, e.PrimaryHex, e.SecondaryHex, e.TertiaryHex);
        }
        foreach (var e in pal.Entries.Where(x => x.Target.StartsWith("device:")))
        {
            var d = devices.FirstOrDefault(x => x.Id == e.Target[7..]);
            if (d != null) SetOwnColors(d, e.PrimaryHex, e.SecondaryHex, e.TertiaryHex);
        }
        EnsureColorEffect();
        // Renkleri karıştıran efektlerde palet kendi rengini göstermez; uygulanınca sabit renge geçilir.
        foreach (var p in _settings.State.Devices.Select(d => d.State).Append(_settings.State.GlobalState))
            if (p.Effect is "dual_fade" or "tri_palette" or "twinkle" or "audio_pulse") p.Effect = "static";
    }

    /// <summary>Zone / group / palette actions. Returns true when state changed.</summary>
    private bool HandleZoneAction(string act, JsonElement r)
    {
        var st = _settings.State;
        string Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        UniversalLightDevice? Dev(string id) => st.Devices.FirstOrDefault(x => x.Id == id);

        switch (act)
        {
            case "setDeviceColors":
                {
                    var d = Dev(Str("id"));
                    if (d == null) return false;
                    bool own = !r.TryGetProperty("useOwn", out var uo) || uo.GetBoolean();
                    if (!own) { d.UseOwnColors = false; return true; }
                    SetOwnColors(d, HexOr(r, "primaryHex", null), HexOr(r, "secondaryHex", null), HexOr(r, "tertiaryHex", null));
                    EnsureColorEffect();
                    return true;
                }

            case "setGroupColors":
                {
                    string gid = Str("groupId");
                    foreach (var d in st.Devices.Where(x => x.GroupId == gid))
                        SetOwnColors(d, HexOr(r, "primaryHex", null), HexOr(r, "secondaryHex", null), HexOr(r, "tertiaryHex", null));
                    EnsureColorEffect();
                    return true;
                }

            case "setDeviceGroup":
                {
                    var d = Dev(Str("id"));
                    string gid = Str("groupId");
                    if (d == null || st.Groups.All(g => g.Id != gid)) return false;
                    d.GroupId = gid;
                    return true;
                }

            case "addGroup":
                {
                    string name = Str("name").Trim();
                    if (name.Length == 0 || st.Groups.Count >= 12) return false;
                    st.Groups.Add(new LightGroup { Name = name[..Math.Min(name.Length, 32)] });
                    return true;
                }

            case "renameGroup":
                {
                    var g = st.Groups.FirstOrDefault(x => x.Id == Str("id"));
                    string name = Str("name").Trim();
                    if (g == null || name.Length == 0) return false;
                    g.Name = name[..Math.Min(name.Length, 32)];
                    return true;
                }

            case "deleteGroup":
                {
                    string gid = Str("id");
                    if (st.Groups.Count <= 1 || st.Groups.All(g => g.Id != gid)) return false;
                    st.Groups.RemoveAll(g => g.Id == gid);
                    string fallback = st.Groups[0].Id;
                    foreach (var d in st.Devices.Where(x => x.GroupId == gid)) d.GroupId = fallback;
                    return true;
                }

            case "copyColors":
                {
                    var src = Dev(Str("fromId"));
                    if (src == null) return false;
                    var c = EffectiveColors(src);
                    string toId = Str("toId"), toGroup = Str("toGroupId");
                    var targets = toGroup.Length > 0
                        ? st.Devices.Where(x => x.GroupId == toGroup && x.Id != src.Id).ToList()
                        : st.Devices.Where(x => x.Id == toId && x.Id != src.Id).ToList();
                    if (targets.Count == 0) return false;
                    foreach (var t in targets) SetOwnColors(t, c.P, c.S, c.T);
                    EnsureColorEffect();
                    return true;
                }

            case "clearOwnColors":
                ClearOwnColors();
                return true;

            case "savePalette":
                {
                    string name = Str("name").Trim();
                    if (name.Length == 0 || st.Palettes.Count >= 40) return false;
                    var entries = new List<PaletteEntry>();
                    if (r.TryGetProperty("entries", out var earr) && earr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in earr.EnumerateArray())
                        {
                            string target = el.TryGetProperty("target", out var tv) && tv.ValueKind == JsonValueKind.String ? tv.GetString() ?? "" : "";
                            string pHex = HexOr(el, "primaryHex", "#E07B10");
                            string sHex = HexOr(el, "secondaryHex", pHex);
                            string tHex = HexOr(el, "tertiaryHex", pHex);
                            if (target.Length > 0 && pHex.Length == 7)
                                entries.Add(new PaletteEntry { Target = target, PrimaryHex = pHex, SecondaryHex = sHex, TertiaryHex = tHex });
                        }
                    }
                    if (entries.Count == 0) entries = SnapshotPalette();
                    st.Palettes.Insert(0, new ColorPalette { Name = name[..Math.Min(name.Length, 32)], Source = "user", Entries = entries });
                    return true;
                }

            case "updatePalette":
                {
                    var p = st.Palettes.FirstOrDefault(x => x.Id == Str("id"));
                    if (p == null) return false;
                    p.Entries = SnapshotPalette();
                    p.Source = "user";
                    return true;
                }

            case "duplicatePalette":
                {
                    var p = st.Palettes.FirstOrDefault(x => x.Id == Str("id"));
                    if (p == null || st.Palettes.Count >= 40) return false;
                    string baseName = string.IsNullOrWhiteSpace(Str("name")) ? p.Name + " (2)" : Str("name").Trim();
                    st.Palettes.Insert(0, new ColorPalette
                    {
                        Name = baseName,
                        Entries = p.Entries.Select(e => new PaletteEntry
                        {
                            Target = e.Target, PrimaryHex = e.PrimaryHex, SecondaryHex = e.SecondaryHex, TertiaryHex = e.TertiaryHex
                        }).ToList()
                    });
                    return true;
                }

            case "deletePalette":
                return st.Palettes.RemoveAll(x => x.Id == Str("id")) > 0;

            case "applyPalette":
                {
                    var p = st.Palettes.FirstOrDefault(x => x.Id == Str("id"));
                    if (p == null) return false;
                    ApplyPaletteEntries(p);
                    return true;
                }
        }
        return false;
    }

    private static bool TryStartLocalOpenRgbServer()
    {
        try
        {
            if (Process.GetProcessesByName("OpenRGB").Length > 0) return false;
            string[] candidates =
            {
                @"C:\Program Files\OpenRGB\OpenRGB.exe",
                @"C:\Program Files (x86)\OpenRGB\OpenRGB.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\OpenRGB\OpenRGB.exe")
            };
            var exe = candidates.FirstOrDefault(File.Exists);
            if (exe == null) return false;
            Process.Start(new ProcessStartInfo(exe, "--server --startminimized") { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    private void UpdateLighting(JsonElement r)
    {
        string targetId = r.TryGetProperty("deviceId", out var did) ? did.GetString() ?? "all" : "all";
        var target = (targetId == "all" || _settings.State.SyncAll)
            ? _settings.State.GlobalState
            : _settings.State.Devices.FirstOrDefault(d => d.Id == targetId)?.State ?? _settings.State.GlobalState;

        if (r.TryGetProperty("power", out var p)) target.Power = p.GetBoolean();
        if (r.TryGetProperty("effect", out var ef) && ef.GetString() is { } efs) target.Effect = efs;
        if (r.TryGetProperty("primaryHex", out var ph) && ph.GetString() is { } phs) target.PrimaryHex = phs.ToUpperInvariant();
        if (r.TryGetProperty("secondaryHex", out var sh) && sh.GetString() is { } shs) target.SecondaryHex = shs.ToUpperInvariant();
        if (r.TryGetProperty("tertiaryHex", out var th) && th.GetString() is { } ths) target.TertiaryHex = ths.ToUpperInvariant();
        if (r.TryGetProperty("brightness", out var br)) target.Brightness = Math.Clamp(br.GetInt32(), 0, 100);
        if (r.TryGetProperty("speed", out var sp)) target.Speed = Math.Clamp(sp.GetInt32(), 1, 100);
        if (r.TryGetProperty("waveSpread", out var ws)) target.WaveSpread = Math.Clamp(ws.GetInt32(), 0, 100);
        if (r.TryGetProperty("kelvin", out var kv)) target.Kelvin = Math.Clamp(kv.GetInt32(), 2700, 6500);

        // Picking a main color means "all lights": per-zone palette colors are cleared so the choice is visible everywhere.
        if ((targetId == "all" || _settings.State.SyncAll) &&
            (r.TryGetProperty("primaryHex", out _) || r.TryGetProperty("secondaryHex", out _) || r.TryGetProperty("tertiaryHex", out _)))
            ClearOwnColors();

        if (targetId == "all" || _settings.State.SyncAll)
        {
            foreach (var d in _settings.State.Devices)
            {
                d.State.Power = target.Power;
                d.State.Effect = target.Effect;
                d.State.PrimaryHex = target.PrimaryHex;
                d.State.SecondaryHex = target.SecondaryHex;
                d.State.TertiaryHex = target.TertiaryHex;
                d.State.Brightness = target.Brightness;
                d.State.Speed = target.Speed;
                d.State.WaveSpread = target.WaveSpread;
                d.State.Kelvin = target.Kelvin;
            }
        }

        _settings.Save();
        _sync.ForceSyncNow();
        PushState();
    }
}
