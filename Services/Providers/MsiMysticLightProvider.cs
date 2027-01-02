using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using KromNod.Models;

namespace KromNod.Services.Providers;

/// <summary>
/// Optional runtime bridge to the official MSI MysticLight_SDK_x64.dll.
/// The proprietary DLL is NOT bundled in this repository. If placed beside KromNod.exe,
/// KromNod detects it automatically and communicates safely without conflicting with MSI Center.
/// </summary>
public sealed class MsiMysticLightProvider : ILightingProvider
{
    private const string DllName = "MysticLight_SDK_x64.dll";
    private const int MLAPI_OK = 0;

    private delegate void CallbackDelegate();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_Initialize();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_Release();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_GetDeviceInfo(
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_BSTR)] out string[] pDevType,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_BSTR)] out string[] pLedCount);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_GetLedInfo(
        [MarshalAs(UnmanagedType.BStr)] string type, int index,
        [MarshalAs(UnmanagedType.BStr)] out string pName,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_BSTR)] out string[] pLedStyles);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_GetLedColor(
        [MarshalAs(UnmanagedType.BStr)] string type, int index, out int r, out int g, out int b);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_SetLedColor(
        [MarshalAs(UnmanagedType.BStr)] string type, int index, int r, int g, int b);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_SetLedStyle(
        [MarshalAs(UnmanagedType.BStr)] string type, int index, [MarshalAs(UnmanagedType.BStr)] string style);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_GetLedBright([MarshalAs(UnmanagedType.BStr)] string type, int index, out int level);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_GetLedMaxBright([MarshalAs(UnmanagedType.BStr)] string type, int index, out int level);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_SetLedBright([MarshalAs(UnmanagedType.BStr)] string type, int index, int level);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_GetLedName(
        [MarshalAs(UnmanagedType.BStr)] string type,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_BSTR)] out string[] ledNames);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_SetLedColorsSync(
        [MarshalAs(UnmanagedType.BStr)] string type,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_BSTR)] ref string[] ledName,
        int[] r, int[] g, int[] b);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int MLAPI_MysticLightControlNotify(CallbackDelegate funcPointer);

    private sealed class WorkItem
    {
        public Action Action = () => { };
        public ManualResetEventSlim Done = new(false);
    }

    private readonly BlockingCollection<WorkItem> _queue = new();
    private readonly Thread _staThread;
    private readonly bool _isElevated;
    private readonly bool _dllPresent;
    private CallbackDelegate? _notifyDelegate;
    private bool _sdkInitialized;
    private bool _directStyleApplied;
    private volatile bool _wantFullBright;
    private bool? _fullBrightApplied;
    private bool? _lastColorOk;
    // Kullanıcının MSI Center'daki kademesi; bilgisayar KromNod açıkken kapanırsa da geri yüklenebilsin diye diskte durur.
    private static readonly string UserBrightFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KromNod", "msi-brightness.txt");
    private long _sendMs;
    private int _sendCount;
    private bool _paused;
    private bool _disposed;
    private DateTime _lastWriteUtc = DateTime.MinValue;
    private readonly List<(string Type, int Index, string Name, string Hex, string[] Styles)> _zones = new();
    private readonly Dictionary<string, string[]> _ledNameMap = new();

    public string ProviderKey => "msi";
    public bool DllPresent => _dllPresent;
    public bool Connected => _sdkInitialized;
    public bool PausedByMsi => _paused;
    public string StatusMessage { get; private set; } = "Not initialized";
    public event Action? Changed;

    public MsiMysticLightProvider()
    {
        _dllPresent = File.Exists(Path.Combine(AppContext.BaseDirectory, DllName));
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            _isElevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { _isElevated = false; }

        _staThread = new Thread(StaLoop) { IsBackground = true, Name = "KromNod-MSI-STA" };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
    }

    public bool HandlesProtocol(string protocol) => protocol == "msi";
    public bool IsConnected(UniversalLightDevice device) => _sdkInitialized && !_paused;

    private void StaLoop()
    {
        try
        {
            foreach (var item in _queue.GetConsumingEnumerable())
            {
                try { item.Action(); } catch { }
                finally { item.Done.Set(); }
            }
        }
        catch { }
    }

    private bool RunOnSta(Action action, int timeoutMs = 4500)
    {
        if (_disposed) return false;
        var item = new WorkItem { Action = action };
        try { _queue.Add(item); } catch { return false; }
        return item.Done.Wait(timeoutMs);
    }

    public Task<bool> InitializeAsync()
    {
        return Task.Run(() =>
        {
            if (!_dllPresent)
            {
                StatusMessage = "Optional MSI SDK DLL not present (see README)";
                Changed?.Invoke();
                return false;
            }
            if (!_isElevated)
            {
                StatusMessage = "Administrator mode required for MSI Mystic Light IPC";
                Changed?.Invoke();
                return false;
            }

            int rc = -999;
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                bool ok = RunOnSta(() =>
                {
                    rc = MLAPI_Initialize();
                    if (rc == MLAPI_OK)
                    {
                        _sdkInitialized = true;
                        _notifyDelegate = OnMsiNotify;
                        try { MLAPI_MysticLightControlNotify(_notifyDelegate); } catch { }
                        RefreshZonesUnsafe();
                    }
                }, 7500);

                if (ok && rc == MLAPI_OK) break;
                if (attempt < 2) Thread.Sleep(900);
            }

            if (!_sdkInitialized)
            {
                StatusMessage = rc == -999 ? "MSI SDK timed out (7.5s)" : $"MSI SDK error ({rc})";
                Changed?.Invoke();
                return false;
            }

            StatusMessage = $"Connected ({_zones.Count} zones)";
            Changed?.Invoke();
            return true;
        });
    }

    private void OnMsiNotify()
    {
        _paused = true;
        StatusMessage = "Paused (MSI Center active)";
        Changed?.Invoke();
        _ = Task.Run(async () =>
        {
            await Task.Delay(3500);
            _paused = false;
            _directStyleApplied = false; // MSI Center stili değiştirmiş olabilir
            _fullBrightApplied = null;
            if (_sdkInitialized) StatusMessage = $"Connected ({_zones.Count} zones)";
            Changed?.Invoke();
        });
    }

    private void RefreshZonesUnsafe()
    {
        _zones.Clear();
        _ledNameMap.Clear();
        _directStyleApplied = false;
        _fullBrightApplied = null;
        if (!_sdkInitialized) return;
        if (MLAPI_GetDeviceInfo(out var types, out var counts) != MLAPI_OK || types == null) { DiagLog.Write("MSI GetDeviceInfo failed"); return; }
        DiagLog.Write($"MSI device types=[{string.Join(",", types)}] counts=[{string.Join(",", counts ?? Array.Empty<string>())}]");

        for (int i = 0; i < types.Length; i++)
        {
            string t = types[i];
            try
            {
                int nrc = MLAPI_GetLedName(t, out var names);
                DiagLog.Write($"MSI GetLedName({t}) rc={nrc} names=[{string.Join(",", names ?? Array.Empty<string>())}]");
                if (nrc == MLAPI_OK && names != null)
                    _ledNameMap[t] = names;
            }
            catch { }

            if (counts != null && i < counts.Length && int.TryParse(counts[i], out int n))
            {
                for (int idx = 0; idx < n; idx++)
                {
                    string name = $"{t} #{idx + 1}";
                    string[] styles = Array.Empty<string>();
                    string hex = "#000000";
                    try
                    {
                        if (MLAPI_GetLedInfo(t, idx, out var lName, out var sty) == MLAPI_OK)
                        {
                            if (!string.IsNullOrWhiteSpace(lName)) name = lName;
                            if (sty != null) styles = sty;
                            DiagLog.Write($"MSI LedInfo({t},{idx}) name='{lName}' styles=[{string.Join(",", styles)}]");
                        }
                    }
                    catch { }
                    try
                    {
                        if (MLAPI_GetLedColor(t, idx, out int r, out int g, out int b) == MLAPI_OK)
                            hex = new RgbColor(r, g, b).ToHex();
                    }
                    catch { }
                    _zones.Add((t, idx, name, hex, styles));
                }
            }
        }
    }

    public List<SavedColorItem> ImportCurrentColors()
    {
        var items = new List<SavedColorItem>();
        if (!_sdkInitialized) return items;
        RunOnSta(RefreshZonesUnsafe, 4000);
        foreach (var z in _zones)
        {
            if (z.Hex == "#000000") continue;
            if (items.Any(x => x.Hex == z.Hex)) continue;
            items.Add(new SavedColorItem
            {
                Name = z.Name.Length > 18 ? z.Name[..18] : z.Name,
                Hex = z.Hex,
                Source = "msi"
            });
        }
        return items;
    }

    /// <summary>
    /// Individually addressable MSI zones (e.g. CPU fan / case fan / ARGB headers). Key format:
    /// "Type|LedName" (named LED) or "Type|#Index" (indexed device when no LED names are exposed).
    /// </summary>
    public List<(string Key, string Display)> GetZoneKeys()
    {
        var list = new List<(string, string)>();
        if (!_sdkInitialized) return list;
        foreach (var kv in _ledNameMap)
            foreach (var led in kv.Value)
                if (!string.IsNullOrWhiteSpace(led)) list.Add(($"{kv.Key}|{led}", led));
        if (list.Count == 0)
            foreach (var z in _zones)
                list.Add(($"{z.Type}|#{z.Index}", z.Name));
        return list;
    }

    private readonly ConcurrentDictionary<string, (int R, int G, int B, TaskCompletionSource<bool> Tcs)> _pending = new();
    private int _flushQueued;

    public Task<bool> SendColorAsync(UniversalLightDevice device, int r, int g, int b, bool force = false)
    {
        if (!_sdkInitialized || _paused || _disposed) return Task.FromResult(false);

        r = Math.Clamp(r, 0, 255); g = Math.Clamp(g, 0, 255); b = Math.Clamp(b, 0, 255);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Latest-wins per zone: a newer frame replaces (and completes) the older pending frame of the SAME zone only,
        // so several zones (CPU fan, case fans, board) never starve each other and callers can never deadlock.
        _pending.AddOrUpdate(device.Address,
            _ => (r, g, b, tcs),
            (_, old) => { old.Tcs.TrySetResult(false); return (r, g, b, tcs); });

        if (Interlocked.Exchange(ref _flushQueued, 1) == 0)
        {
            try { _queue.Add(new WorkItem { Action = FlushPending }); }
            catch { Interlocked.Exchange(ref _flushQueued, 0); tcs.TrySetResult(false); }
        }
        return tcs.Task;
    }

    private void FlushPending()
    {
        Interlocked.Exchange(ref _flushQueued, 0);
        if (!_sdkInitialized) { CompleteAllPending(false); return; }

        if (!_directStyleApplied)
        {
            foreach (var z in _zones)
            {
                // Prioritize live-streaming Direct All Sync / Direct before Steady
                var preferred = z.Styles.FirstOrDefault(s =>
                    s.Equals("Direct All Sync", StringComparison.OrdinalIgnoreCase) ||
                    s.Equals("Direct", StringComparison.OrdinalIgnoreCase))
                    ?? z.Styles.FirstOrDefault(s =>
                        s.Equals("Steady", StringComparison.OrdinalIgnoreCase) ||
                        s.Equals("Static", StringComparison.OrdinalIgnoreCase));
                if (preferred != null)
                {
                    try { DiagLog.Write($"MSI style {z.Type}#{z.Index} -> {preferred} rc={MLAPI_SetLedStyle(z.Type, z.Index, preferred)}"); } catch { }
                }
            }
            _directStyleApplied = _zones.Count > 0; // bölgeler henüz okunmadıysa sonraki karede yeniden denenir
        }

        if (_zones.Count > 0 && _fullBrightApplied != _wantFullBright)
        {
            _fullBrightApplied = _wantFullBright;
            try { ApplyBrightLevel(_wantFullBright); } catch (Exception ex) { DiagLog.Write($"MSI brightness failed: {ex.GetType().Name}"); }
        }

        foreach (var key in _pending.Keys.ToArray())
        {
            if (!_pending.TryRemove(key, out var p)) continue;
            bool ok = false;
            long t0 = Environment.TickCount64;
            try { ok = ApplyColor(key, p.R, p.G, p.B); } catch { }
            _sendMs += Environment.TickCount64 - t0;
            if (++_sendCount == 200) DiagLog.Write($"MSI color call average {_sendMs / 200.0:F1} ms");
            if (_lastColorOk != ok)
            {
                _lastColorOk = ok;
                DiagLog.Write($"MSI color {key} -> {p.R},{p.G},{p.B}: {(ok ? "ok" : "FAILED")}");
            }
            p.Tcs.TrySetResult(ok);
        }
    }

    /// <summary>
    /// MSI rengi kendi 1-5 kademesiyle bir kez daha kısar; 1/5'te geçişler basamaklı görünür.
    /// 100 = hareketli efekt (kademe sonuna açılır), altı = kullanıcının kademesi. Bir sonraki renkten hemen önce uygulanır.
    /// </summary>
    public Task<bool> SendBrightnessAsync(UniversalLightDevice device, int percent)
    {
        _wantFullBright = percent >= 100;
        return Task.FromResult(true);
    }

    private void ApplyBrightLevel(bool full)
    {
        var saved = File.Exists(UserBrightFile)
            ? File.ReadAllLines(UserBrightFile).Select(l => l.Split('=')).Where(p => p.Length == 2 && int.TryParse(p[1], out _))
                .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => int.Parse(g.First()[1]))
            : null;
        if (full && saved == null)
        {
            saved = new Dictionary<string, int>();
            foreach (var z in _zones)
                if (MLAPI_GetLedBright(z.Type, z.Index, out int now) == MLAPI_OK) saved[$"{z.Type}#{z.Index}"] = now;
            Directory.CreateDirectory(Path.GetDirectoryName(UserBrightFile)!);
            File.WriteAllLines(UserBrightFile, saved.Select(kv => $"{kv.Key}={kv.Value}"));
        }
        if (saved == null) return; // hiç değiştirilmedi

        bool allOk = true;
        foreach (var z in _zones)
        {
            if (!saved.TryGetValue($"{z.Type}#{z.Index}", out int level)) continue;
            if (full && MLAPI_GetLedMaxBright(z.Type, z.Index, out int max) == MLAPI_OK) level = max;
            int rc = MLAPI_SetLedBright(z.Type, z.Index, level);
            allOk &= rc == MLAPI_OK;
            DiagLog.Write($"MSI brightness {z.Type}#{z.Index} -> {level} rc={rc}");
        }
        if (!full && allOk) File.Delete(UserBrightFile);
    }

    private void CompleteAllPending(bool result)
    {
        foreach (var key in _pending.Keys.ToArray())
            if (_pending.TryRemove(key, out var p)) p.Tcs.TrySetResult(result);
    }

    private bool ApplyColor(string key, int r, int g, int b)
    {
        int sep = key.IndexOf('|');
        if (sep > 0)
        {
            string type = key[..sep];
            string led = key[(sep + 1)..];
            if (led.StartsWith('#') && int.TryParse(led.AsSpan(1), out int idx))
                return MLAPI_SetLedColor(type, idx, r, g, b) == MLAPI_OK;

            var names = new[] { led };
            if (MLAPI_SetLedColorsSync(type, ref names, new[] { r }, new[] { g }, new[] { b }) == MLAPI_OK)
                return true;
            // Fallback: positional index of the LED name inside its device type
            if (_ledNameMap.TryGetValue(type, out var all))
            {
                int pos = Array.IndexOf(all, led);
                if (pos >= 0) return MLAPI_SetLedColor(type, pos, r, g, b) == MLAPI_OK;
            }
            return false;
        }

        // "sdk": legacy aggregate = every LED on the board
        bool sentSync = false;
        foreach (var kv in _ledNameMap)
        {
            if (kv.Value.Length == 0) continue;
            var names = kv.Value;
            var rs = Enumerable.Repeat(r, names.Length).ToArray();
            var gs = Enumerable.Repeat(g, names.Length).ToArray();
            var bs = Enumerable.Repeat(b, names.Length).ToArray();
            try
            {
                if (MLAPI_SetLedColorsSync(kv.Key, ref names, rs, gs, bs) == MLAPI_OK) sentSync = true;
            }
            catch { }
        }
        if (!sentSync)
        {
            foreach (var z in _zones)
            {
                try { MLAPI_SetLedColor(z.Type, z.Index, r, g, b); } catch { }
            }
        }
        return true;
    }

    public Task<bool> SendPowerAsync(UniversalLightDevice device, bool on) =>
        SendColorAsync(device, on ? 236 : 0, on ? 169 : 0, on ? 70 : 0, force: true);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            CompleteAllPending(false);
            if (_sdkInitialized)
            {
                RunOnSta(() => { try { ApplyBrightLevel(false); } catch { } try { MLAPI_Release(); } catch { } _sdkInitialized = false; }, 1500);
            }
        }
        catch { }
        _queue.CompleteAdding();
    }
}
