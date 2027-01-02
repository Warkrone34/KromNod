using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using System.Diagnostics;
using KromNod.Models;
using KromNod.Services.Providers;
using NAudio.Wave;

namespace KromNod.Services;

/// <summary>
/// High-precision Auto-Sync RGB engine with per-device Latest-Wins mailbox dispatch:
///   - Single monotonic Stopwatch master clock (~60 Hz evaluation)
///   - Automatic real-time per-device send latency measurement (EMA)
///   - Predictive phase lead-time in animated effects (BLE receives future frame by measured latency)
///   - Micro-delay alignment on instant static/color changes so fast wired/MSI and slower BLE snap together
///   - Latest-Wins per-device worker eliminates BLE buffer bloat and guarantees final color is never dropped
/// </summary>
public sealed class SyncEngineService : IDisposable
{
    private const string ScreenEffect = "screen_ambient";

    private sealed class DeviceMailbox
    {
        public readonly object Lock = new();
        public readonly SemaphoreSlim Signal = new(0, 1);
        public UniversalLightDevice? Device;
        public ILightingProvider? Provider;
        public int PendingR, PendingG, PendingB;
        public int PendingDim = 100, SentDim = -1;
        public bool PendingForce;
        public int PendingDelayMs;
        public bool WasPowered, NeedPowerOn;
        public bool HasPending;
        public int LastSentR = -1, LastSentG = -1, LastSentB = -1;
        public long LastSendTickMs;
        public double EmaLatencyMs;
        public bool WorkerStarted;
        public bool WasConnected;
    }

    private readonly SettingsStoreService _settings;
    private readonly IReadOnlyList<ILightingProvider> _providers;
    private readonly HardwareMonitorService _monitor;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Threading.Timer _tickTimer;
    private readonly ConcurrentDictionary<string, DeviceMailbox> _mailboxes = new();
    private readonly CancellationTokenSource _cts = new();

    private WasapiLoopbackCapture? _audio;
    private float _audioLevel;
    private bool _audioActive;
    private readonly object _audioLock = new();
    private bool _wasProtected;
    private uint _frameNo;
    private double _smoothTempC = double.NaN, _lastTempSec;

    public bool ScreenProtected => _screen.ProtectedContent;

    private sealed class ScreenSmoothState
    {
        public (double R, double G, double B) Mid, Color;
        public double LastMs = double.NegativeInfinity;
    }

    private readonly ScreenAmbientService _screen = new();
    private readonly ConcurrentDictionary<string, ScreenSmoothState> _screenSmooth = new();
    private bool _disposed;

    public event Action<List<LiveDeviceFrame>>? FramePublished;

    public SyncEngineService(
        SettingsStoreService settings,
        IReadOnlyList<ILightingProvider> providers,
        HardwareMonitorService monitor)
    {
        _settings = settings;
        _providers = providers;
        _monitor = monitor;
        UsePreciseClock();
        _tickTimer = new System.Threading.Timer(_ =>
        {
            // Cihaz listesi arayüzden değişirken numaralandırma bozulabilir; o kare atlanır, uygulama çökmez.
            try { Tick(false); } catch (InvalidOperationException) { }
        }, null, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(15));
        UpdateAudioState();
    }

    public void ForceSyncNow()
    {
        foreach (var mb in _mailboxes.Values)
        {
            lock (mb.Lock) { mb.LastSentR = -1; }
        }
        UpdateAudioState();
        Tick(force: true);
    }

    public void TurnAllOff()
    {
        _settings.State.GlobalState.Power = false;
        foreach (var d in _settings.State.Devices)
        {
            // Donanım "kapan" komutu yollanmaz: şerit sonradan gelen renkleri yok sayıyordu. Siyah renk yeterli.
            d.State.Power = false;
        }
        _settings.Save();
        ForceSyncNow();
    }

    public void UpdateAudioState()
    {
        lock (_audioLock) UpdateAudioStateLocked();
    }

    private void UpdateAudioStateLocked()
    {
        bool needAudio = _settings.State.SyncAll
            ? (_settings.State.GlobalState.Power && _settings.State.GlobalState.Effect == "audio_pulse")
            : _settings.State.Devices.Any(d => d.Enabled && d.State.Power && d.State.Effect == "audio_pulse");

        needAudio |= _screen.ProtectedContent;

        if (needAudio && !_audioActive)
        {
            try
            {
                _audio = new WasapiLoopbackCapture();
                _audio.DataAvailable += OnAudioData;
                _audio.StartRecording();
                _audioActive = true;
            }
            catch { _audioActive = false; }
        }
        else if (!needAudio && _audioActive)
        {
            StopAudio();
        }
    }

    private void OnAudioData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded < 4)
        {
            _audioLevel *= 0.84f; // ses durunca son seviyede takılı kalmasın
            return;
        }
        float sumSq = 0;
        int count = e.BytesRecorded / 4;
        for (int i = 0; i < e.BytesRecorded - 3; i += 4)
        {
            float s = BitConverter.ToSingle(e.Buffer, i);
            sumSq += s * s;
        }
        float rms = MathF.Sqrt(sumSq / Math.Max(1, count));
        float target = Math.Clamp(rms * 5.8f, 0f, 1f);
        _audioLevel = target > _audioLevel
            ? _audioLevel * 0.3f + target * 0.7f
            : _audioLevel * 0.84f + target * 0.16f;
    }

    private void StopAudio()
    {
        try
        {
            if (_audio != null)
            {
                _audio.DataAvailable -= OnAudioData;
                _audio.StopRecording();
                _audio.Dispose();
                _audio = null;
            }
        }
        catch { }
        _audioActive = false;
        _audioLevel = 0;
    }

    /// <summary>
    /// Ekran rengine doğru, kare hızından bağımsız yumuşatma. Hız kaydırıcısı geçiş süresini belirler.
    /// </summary>
    private (double R, double G, double B)? SmoothScreenColor(UniversalLightDevice dev, LightingParams st)
    {
        if (_screen.GetColor(dev.ScreenZone) is not { } target) return null;
        if (_screen.ProtectedContent) target = ProtectedFallback(st);
        var s = _screenSmooth.GetOrAdd(dev.Id, _ => new ScreenSmoothState());
        lock (s)
        {
            double now = _clock.Elapsed.TotalMilliseconds;
            (s.Mid, s.Color) = ScreenStep(s.Mid, s.Color, target, now - s.LastMs, st.Speed);
            s.LastMs = now;
            return s.Color;
        }
    }

    /// <summary>Korumalı yayında görüntü okunamaz: seçili iki renk, sistem sesinin seviyesiyle dalgalanır.</summary>
    private (double R, double G, double B) ProtectedFallback(LightingParams st)
    {
        var c1 = RgbColor.FromHex(st.PrimaryHex);
        var c2 = RgbColor.FromHex(st.SecondaryHex);
        double level = _audioLevel;
        var mix = Lerp((c1.R, c1.G, c1.B), (c2.R, c2.G, c2.B), level * 0.7);
        return Scale(ScreenColorAnalyzer.SrgbToLed(mix.Item1, mix.Item2, mix.Item3), 0.22 + 0.78 * level);
    }

    /// <summary>
    /// İki kademeli yumuşatma: geçiş yavaş başlar, yavaş biter; sahne kesilse bile ani sıçrama olmaz.
    /// Hız 1..100 → geçişin %95'i yaklaşık 4 sn .. 0,25 sn.
    /// </summary>
    public static ((double R, double G, double B) Mid, (double R, double G, double B) Color) ScreenStep(
        (double R, double G, double B) mid, (double R, double G, double B) color, (double R, double G, double B) target, double dtMs, int speed)
    {
        double tauMs = 850.0 * Math.Pow(50.0 / 850.0, (Math.Clamp(speed, 1, 100) - 1) / 99.0);
        double a = 1.0 - Math.Exp(-Math.Max(0, dtMs) / tauMs);
        mid = Lerp(mid, target, a);
        return (mid, Lerp(color, mid, a));
    }

    private static double DefaultLatencyMs(string protocol) => protocol switch
    {
        "ble_melk" or "ble_elk" or "ble_triones" or "ble_govee" => 65.0,
        "msi" => 22.0,
        "wled" or "govee_lan" => 12.0,
        "openrgb" or "razer" or "adalight" => 10.0,
        _ => 20.0
    };

    private static bool IsBle(string protocol) =>
        protocol is "ble_melk" or "ble_elk" or "ble_triones" or "ble_govee";

    private DeviceMailbox GetOrCreateMailbox(UniversalLightDevice dev, ILightingProvider prov)
    {
        var mb = _mailboxes.GetOrAdd(dev.Id, _ => new DeviceMailbox
        {
            EmaLatencyMs = DefaultLatencyMs(dev.Protocol)
        });

        lock (mb.Lock)
        {
            mb.Device = dev;
            mb.Provider = prov;
            if (!mb.WorkerStarted)
            {
                mb.WorkerStarted = true;
                _ = Task.Run(() => RunMailboxWorkerAsync(mb, _cts.Token));
            }
        }
        return mb;
    }

    private async Task RunMailboxWorkerAsync(DeviceMailbox mb, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await mb.Signal.WaitAsync(ct);
            }
            catch (OperationCanceledException) { break; }

            while (!ct.IsCancellationRequested)
            {
                UniversalLightDevice? dev;
                ILightingProvider? prov;
                int r, g, b, delayMs, dim;
                bool force;

                lock (mb.Lock)
                {
                    if (!mb.HasPending) break;
                    dev = mb.Device;
                    prov = mb.Provider;
                    r = mb.PendingR;
                    g = mb.PendingG;
                    b = mb.PendingB;
                    dim = mb.PendingDim;
                    force = mb.PendingForce;
                    delayMs = mb.PendingDelayMs;
                    mb.PendingForce = false;
                    mb.HasPending = false;
                }

                if (dev == null || prov == null) break;

                // Optional micro-alignment delay on instant static switches so wired/MSI snaps with slower BLE
                if (delayMs > 0)
                {
                    try { await Task.Delay(delayMs, ct); } catch { break; }
                }

                // Respect per-transport pacing to prevent BLE adapter buffer bloat
                int activeBleCount = _settings.State.Devices.Count(d => d.Enabled && IsBle(d.Protocol));
                int minIntervalMs = IsBle(dev.Protocol)
                    ? (activeBleCount > 3 ? 75 : 50)
                    : (dev.Protocol == "msi" ? 33 : 35);

                long elapsedSinceLast = _clock.ElapsedMilliseconds - mb.LastSendTickMs;
                if (!force && (IsBle(dev.Protocol) || elapsedSinceLast < minIntervalMs))
                {
                    // BLE şeritler ortak saat dilimini bekler; böylece hepsi aynı anda aynı kareyi gönderir.
                    int wait = IsBle(dev.Protocol)
                        ? (int)(minIntervalMs - _clock.ElapsedMilliseconds % minIntervalMs)
                        : (int)(minIntervalMs - elapsedSinceLast);
                    if (wait > 0) { try { await Task.Delay(wait, ct); } catch { break; } }
                    // Grab freshest color if updated during pacing wait
                    lock (mb.Lock)
                    {
                        if (mb.HasPending)
                        {
                            r = mb.PendingR; g = mb.PendingG; b = mb.PendingB; dim = mb.PendingDim;
                            force = force || mb.PendingForce;
                            mb.PendingForce = false;
                            mb.HasPending = false;
                        }
                    }
                }

                // Yalnızca birebir aynı renk atlanır; küçük adımları yutmak yavaş geçişleri basamaklandırıyordu.
                if (!force && dim == mb.SentDim && r == mb.LastSentR && g == mb.LastSentG && b == mb.LastSentB) continue;

                bool powerOn;
                lock (mb.Lock) { powerOn = mb.NeedPowerOn; mb.NeedPowerOn = false; }
                if (powerOn)
                {
                    bool on = false;
                    try { on = await prov.SendPowerAsync(dev, true).WaitAsync(TimeSpan.FromMilliseconds(1000), ct); } catch { }
                    DiagLog.Write($"Power on {dev.Name}: {(on ? "ok" : "FAILED")}");
                    if (!on) lock (mb.Lock) mb.NeedPowerOn = true;
                    try { await Task.Delay(60, ct); } catch { break; }
                    mb.SentDim = -1;
                }
                // Kısma açılırken önce yeni renk gider; yoksa eski renk bir an tam parlak görünür.
                bool dimAfterColor = mb.SentDim >= 0 && dim > mb.SentDim;
                if (dim != mb.SentDim && !dimAfterColor)
                {
                    try { if (await prov.SendBrightnessAsync(dev, dim).WaitAsync(TimeSpan.FromMilliseconds(600), ct)) mb.SentDim = dim; } catch { }
                }

                long tStart = _clock.ElapsedMilliseconds;
                bool ok = false;
                try { ok = await prov.SendColorAsync(dev, r, g, b, force).WaitAsync(TimeSpan.FromMilliseconds(600), ct); }
                catch { ok = false; }
                if (ok && dimAfterColor)
                {
                    try { if (await prov.SendBrightnessAsync(dev, dim).WaitAsync(TimeSpan.FromMilliseconds(600), ct)) mb.SentDim = dim; } catch { }
                }
                long tookMs = Math.Clamp(_clock.ElapsedMilliseconds - tStart, 2, 250);

                // Aralık gönderimin başından sayılır; MSI çağrısı ~25 ms sürdüğünden sondan saymak fanları saniyede 13 renge düşürüyordu.
                mb.LastSendTickMs = tStart;
                if (ok)
                {
                    mb.LastSentR = r; mb.LastSentG = g; mb.LastSentB = b;
                    // BLE hardware apply time adds ~25ms radio/MCU decode overhead on top of WinRT write
                    double effectiveSample = IsBle(dev.Protocol) ? Math.Max(45.0, tookMs + 25.0) : tookMs;
                    mb.EmaLatencyMs = mb.EmaLatencyMs * 0.78 + effectiveSample * 0.22;
                    dev.MeasuredLatencyMs = Math.Round(mb.EmaLatencyMs, 0);
                }
            }
        }
    }

    private void Tick(bool force)
    {
        if (_disposed) return;

        var devices = _settings.State.Devices.Where(d => d.Enabled).OrderBy(d => d.ZoneOrder).ToList();
        bool needScreen = _settings.State.SyncAll
            ? (devices.Count > 0 && _settings.State.GlobalState.Power && _settings.State.GlobalState.Effect == ScreenEffect)
            : devices.Any(d => d.State.Power && d.State.Effect == ScreenEffect);
        _screen.Update(needScreen, _settings.State.ScreenMonitor);
        if (_screen.ProtectedContent != _wasProtected)
        {
            _wasProtected = _screen.ProtectedContent;
            DiagLog.Write($"Screen protected content: {_wasProtected}");
            UpdateAudioState();
        }
        if (devices.Count == 0) return;

        double masterSec = _clock.Elapsed.TotalSeconds;
        double maxTemp = SmoothTemp(Math.Max(_monitor.Latest.CpuTempC ?? 42, _monitor.Latest.GpuTempC ?? 42), masterSec);
        bool autoSync = _settings.State.AutoSync;

        // Determine slowest connected device latency for instant-change alignment
        double maxActiveLatencyMs = 0;
        foreach (var d in devices)
        {
            var prov = FindProvider(d.Protocol);
            if (prov != null && prov.IsConnected(d))
            {
                double lat = _mailboxes.TryGetValue(d.Id, out var m) ? m.EmaLatencyMs : DefaultLatencyMs(d.Protocol);
                if (lat > maxActiveLatencyMs) maxActiveLatencyMs = lat;
            }
        }

        // BLE şeritler ortak gecikmeyle hesaplanır: küçük ölçüm farkları iki şeridi farklı kareye düşürmesin.
        double bleLatencyMs = devices.Where(d => IsBle(d.Protocol))
            .Select(d => _mailboxes.TryGetValue(d.Id, out var m) ? m.EmaLatencyMs : DefaultLatencyMs(d.Protocol))
            .DefaultIfEmpty(0).Average();

        var frames = new List<LiveDeviceFrame>(devices.Count);
        int count = devices.Count;
        // Aynı gruptaki ışıklar aynı fazda yanar; Dalga Yayılımı yalnızca gruplar arasında kayar.
        var groups = devices.Select(d => d.GroupId).Distinct().ToList();

        for (int i = 0; i < count; i++)
        {
            var dev = devices[i];
            var prov = FindProvider(dev.Protocol);
            var st = _settings.State.SyncAll ? _settings.State.GlobalState : dev.State;
            if (dev.UseOwnColors) st = WithOwnColors(st, dev);

            double measuredMs = _mailboxes.TryGetValue(dev.Id, out var existingMb)
                ? existingMb.EmaLatencyMs
                : DefaultLatencyMs(dev.Protocol);
            dev.MeasuredLatencyMs = Math.Round(measuredMs, 0);

            double normPos = groups.Count <= 1 ? 0.0 : groups.IndexOf(dev.GroupId) / (double)(groups.Count - 1);
            double spread = Math.Clamp(st.WaveSpread, 0, 100) / 100.0;
            double phaseOffset = normPos * spread;

            // Predictive lead-time: slow devices receive the frame slightly ahead in time
            // so all devices physically display the exact same phase simultaneously
            double totalLeadMs = autoSync
                ? ((IsBle(dev.Protocol) ? bleLatencyMs : measuredMs) + dev.LatencyOffsetMs)
                : dev.LatencyOffsetMs;
            double evalSec = masterSec + (totalLeadMs / 1000.0);

            bool isScreen = st.Power && st.Effect == ScreenEffect;
            var screenRgb = isScreen ? SmoothScreenColor(dev, st) : null;
            if (isScreen && screenRgb == null)
            {
                // İlk ekran karesi henüz gelmedi: ışık eski renginde kalsın, sahte renk gönderilmesin.
                frames.Add(new LiveDeviceFrame { Id = dev.Id, Hex = dev.LiveHex, Connected = dev.Connected, MeasuredLatencyMs = (int)Math.Round(measuredMs) });
                continue;
            }

            var color = EvaluateEffect(st, evalSec, phaseOffset, maxTemp, screenRgb ?? default);
            // MELK şeritte kısmanın çoğu cihaza bırakılır; renk 17 yerine ~170 kademeyle gider.
            bool animated = !isScreen && st.Effect is not ("static" or "daylight" or "thermal");
            int dim = dev.Protocol == "ble_melk" && !animated ? Math.Clamp((int)Math.Ceiling(LedLevel(st.Brightness, isScreen) * 100), 10, 100) : 100;
            (double R, double G, double B) rawRgb = Scale(ToLed(color, st.Brightness, isScreen, animated), 100.0 / dim);
            // MSI'ın kendi parlaklık kademesi yalnız hareketli efektte sonuna açılır; diğerlerinde kullanıcının ayarı kalır.
            if (dev.Protocol == "msi" && !animated) dim = 10;
            int r = Math.Clamp((int)Math.Round(rawRgb.R * Math.Clamp(dev.CalR, 0.2, 1.5)), 0, 255);
            int g = Math.Clamp((int)Math.Round(rawRgb.G * Math.Clamp(dev.CalG, 0.2, 1.5)), 0, 255);
            int b = Math.Clamp((int)Math.Round(rawRgb.B * Math.Clamp(dev.CalB, 0.2, 1.5)), 0, 255);

            bool connected = prov?.IsConnected(dev) ?? false;
            dev.Connected = connected;
            // Arayüz LED'e giden kısılmış PWM değerini değil, gözün gördüğü rengi gösterir.
            dev.LiveHex = (isScreen
                ? new RgbColor((int)ScreenColorAnalyzer.LedToSrgb(color.R), (int)ScreenColorAnalyzer.LedToSrgb(color.G), (int)ScreenColorAnalyzer.LedToSrgb(color.B))
                : new RgbColor((int)Math.Round(color.R), (int)Math.Round(color.G), (int)Math.Round(color.B))).ToHex();
            frames.Add(new LiveDeviceFrame
            {
                Id = dev.Id,
                Hex = dev.LiveHex,
                Connected = connected,
                MeasuredLatencyMs = (int)Math.Round(measuredMs)
            });

            if (prov == null) continue;

            var mb = GetOrCreateMailbox(dev, prov);

            // On instant color changes (static / picker / preset switch), micro-delay faster devices
            // so MSI/wired and Bluetooth strips visually flip color at the exact same instant
            int instantAlignDelay = (force && autoSync && maxActiveLatencyMs > measuredMs + 8)
                ? (int)Math.Clamp(Math.Round(maxActiveLatencyMs - measuredMs), 0, 95)
                : 0;

            bool shouldSignal = false;
            lock (mb.Lock)
            {
                // A device that just (re)connected or was overridden by another app (MSI Center pause/resume)
                // must be re-sent even if its last sent color equals the target. Periodic refresh also heals
                // strips that power up late / lose state, so nothing stays on a stale color after boot.
                bool reconnected = connected && !mb.WasConnected;
                mb.WasConnected = connected;
                // Kumandadan, telefondan ya da eski sürümden kapatılmış şerit yalnızca renkle açılmaz.
                if (st.Power && connected && (reconnected || !mb.WasPowered) && HasPowerSwitch(dev.Protocol)) mb.NeedPowerOn = true;
                mb.WasPowered = st.Power;
                bool refreshDue = connected && (_clock.ElapsedMilliseconds - mb.LastSendTickMs) > RefreshIntervalMs(dev.Protocol);
                bool mustSend = force || reconnected || refreshDue;

                if (mustSend || mb.PendingR != r || mb.PendingG != g || mb.PendingB != b || mb.PendingDim != dim || mb.LastSentR != r || mb.LastSentG != g || mb.LastSentB != b)
                {
                    mb.PendingR = r;
                    mb.PendingG = g;
                    mb.PendingB = b;
                    mb.PendingDim = dim;
                    mb.PendingForce = mb.PendingForce || mustSend;
                    mb.PendingDelayMs = isScreen ? 0 : instantAlignDelay;
                    mb.HasPending = true;
                    shouldSignal = true;
                }
            }

            if (shouldSignal && mb.Signal.CurrentCount == 0)
            {
                try { mb.Signal.Release(); } catch { }
            }
        }

        // Arayüz önizlemesi için saniyede ~30 kare yeter.
        if (force || (_frameNo++ & 1) == 0) FramePublished?.Invoke(frames);
    }

    private ILightingProvider? FindProvider(string protocol) =>
        _providers.FirstOrDefault(p => p.HandlesProtocol(protocol));

    /// <summary>Sensör saniyede bir basamaklı okunur; Sıcaklık efektinin rengi yavaşça kaysın.</summary>
    private double SmoothTemp(double target, double nowSec)
    {
        double dt = nowSec - _lastTempSec;
        _lastTempSec = nowSec;
        _smoothTempC = double.IsNaN(_smoothTempC) ? target : _smoothTempC + (target - _smoothTempC) * (1 - Math.Exp(-Math.Max(0, dt) / 2.0));
        return _smoothTempC;
    }

    private static bool HasPowerSwitch(string protocol) => IsBle(protocol) || protocol is "wled" or "govee_lan";

    private static long RefreshIntervalMs(string protocol) => protocol == "msi" ? 3000 : 5000;

    private static LightingParams WithOwnColors(LightingParams st, UniversalLightDevice dev) => new()
    {
        Power = st.Power, Effect = st.Effect, Brightness = st.Brightness, Speed = st.Speed,
        WaveSpread = st.WaveSpread, Kelvin = st.Kelvin,
        PrimaryHex = string.IsNullOrEmpty(dev.OwnPrimaryHex) ? st.PrimaryHex : dev.OwnPrimaryHex,
        SecondaryHex = string.IsNullOrEmpty(dev.OwnSecondaryHex) ? st.SecondaryHex : dev.OwnSecondaryHex,
        TertiaryHex = string.IsNullOrEmpty(dev.OwnTertiaryHex) ? st.TertiaryHex : dev.OwnTertiaryHex
    };

    /// <summary>Efektin sRGB rengi (Ekran Uyumu'nda doğrusal LED düzeyi); parlaklık burada uygulanmaz.</summary>
    public (double R, double G, double B) EvaluateEffect(LightingParams st, double sec, double pos, double maxTempC,
        (double R, double G, double B) screen = default)
    {
        if (!st.Power || st.Brightness <= 0) return (0, 0, 0);

        var c1 = RgbColor.FromHex(st.PrimaryHex);
        var c2 = RgbColor.FromHex(st.SecondaryHex);
        var c3 = RgbColor.FromHex(st.TertiaryHex);

        double speed = 0.25 + (Math.Clamp(st.Speed, 1, 100) / 100.0) * 2.5;
        double t = sec * speed;
        double ph = t - pos * 1.4;

        return st.Effect switch
        {
            "static" => (c1.R, c1.G, c1.B),
            "breathing" => Scale((c1.R, c1.G, c1.B), Fade(0.5 + 0.5 * Math.Sin(ph * 1.6))),
            "rainbow_wave" => Hsv((ph * 55.0 + pos * 180.0) % 360.0, 1.0, 1.0),
            "rainbow_cycle" => Hsv((t * 36.0) % 360.0, 0.95, 1.0),
            "fire" => EvalFire(ph),
            "aurora" => Lerp(
                Lerp((18, 224, 155), (32, 148, 240), 0.5 + 0.5 * Math.Sin(ph * 0.85)),
                (126, 201, 159),
                0.35 + 0.35 * Math.Sin(ph * 1.55)),
            "sunset" => Lerp(
                Lerp((238, 100, 48), (236, 169, 70), 0.5 + 0.5 * Math.Sin(ph * 0.7)),
                (205, 76, 110),
                0.28 + 0.28 * Math.Sin(ph * 0.42)),
            "ocean" => Lerp((8, 72, 158), (94, 199, 212), 0.5 + 0.5 * Math.Sin(ph * 0.95)),
            "dual_fade" => Lerp((c1.R, c1.G, c1.B), (c2.R, c2.G, c2.B), 0.5 + 0.5 * Math.Sin(ph * 1.2)),
            "tri_palette" => EvalTri((c1.R, c1.G, c1.B), (c2.R, c2.G, c2.B), (c3.R, c3.G, c3.B), ph * 0.55),
            "comet" => EvalComet((c1.R, c1.G, c1.B), t, pos),
            "twinkle" => EvalTwinkle((c1.R, c1.G, c1.B), (c2.R, c2.G, c2.B), t, pos),
            "heartbeat" => EvalHeartbeat((c1.R, c1.G, c1.B), ph),
            "strobe" => Math.Sin(t * 9.0) > 0.35 ? (c1.R, c1.G, c1.B) : (0, 0, 0),
            "police" => Math.Sin(t * 7.0 + pos * Math.PI) >= 0 ? (255, 22, 22) : (24, 96, 255),
            "matrix" => Scale((28, 220, 112), 0.14 + 0.86 * Math.Pow(0.5 + 0.5 * Math.Sin(ph * 3.1 + pos * 4.2), 4)),
            "cinema" => Scale((236, 152, 74), 0.62 + 0.08 * Math.Sin(t * 0.45)),
            "daylight" => KelvinToRgb(Math.Clamp(st.Kelvin, 2700, 6500)),
            "storm" => EvalStorm(t, pos),
            "lava" => Lerp((145, 24, 8), (255, 110, 22), 0.5 + 0.5 * Math.Sin(ph * 0.65 + Math.Sin(ph * 1.3))),
            "candy" => EvalTri((235, 146, 166), (236, 169, 70), (94, 199, 212), ph * 0.7),
            "thermal" => EvalThermal(maxTempC),
            "audio_pulse" => Lerp(
                Scale((c1.R, c1.G, c1.B), 0.12 + 0.88 * _audioLevel),
                (c2.R, c2.G, c2.B),
                Math.Clamp((_audioLevel - 0.45) * 1.7, 0, 1)),
            ScreenEffect => screen,
            _ => (c1.R, c1.G, c1.B)
        };
    }

    public static (double R, double G, double B) ToLed((double R, double G, double B) color, int brightness, bool alreadyLinear, bool animated = false)
    {
        var (r, g, b) = alreadyLinear ? color : ScreenColorAnalyzer.SrgbToLed(color.R, color.G, color.B);
        double bright = LedLevel(brightness, alreadyLinear, animated);
        return (r * bright, g * bright, b * bright);
    }

    /// <summary>
    /// Gerçek şeritlerde gözle denendi: hareketli geçiş %34'te pürüzsüz, %20 ve altında kademeli
    /// (8 bit LED'in kademe sayısı yetmiyor). Bu yüzden hareketli efektlerin tabanı yüksektir.
    /// </summary>
    private const double AnimatedFloor = 0.34;

    private static double LedLevel(int brightness, bool alreadyLinear, bool animated = false)
    {
        double bright = Math.Clamp(brightness, 0, 100) / 100.0;
        // Çok düşük PWM'de 8 bit adımlar göze basamaklı görünür; ekran efektinde alt uç biraz yukarı alınır.
        // Diğer efektlerde taban, üç kanala birden uygulanır: kısık ışıkta ton kaymaz (kehribar zeytin yeşiline dönmez).
        if (alreadyLinear) return Math.Pow(bright, 0.75);
        double floor = animated ? AnimatedFloor : 0.06;
        return bright > 0 ? floor + (1 - floor) * bright : 0;
    }

    /// <summary>
    /// Windows'un varsayılan ~15 ms'lik saati kare aralıklarını 47-63 ms arasında oynatıyor, fanları yavaşlatıyordu.
    /// Windows 11 pencere gizliyken hassas saati yok sayar; güç kısıtlaması da bu yüzden kapatılır.
    /// </summary>
    private static void UsePreciseClock()
    {
        try
        {
            timeBeginPeriod(1);
            // ControlMask: EXECUTION_SPEED (1) | IGNORE_TIMER_RESOLUTION (4); StateMask 0 = ikisi de kapalı.
            var state = new PowerThrottlingState { Version = 1, ControlMask = 1 | 4, StateMask = 0 };
            bool ok = SetProcessInformation(GetCurrentProcess(), 4, ref state, Marshal.SizeOf<PowerThrottlingState>());
            if (!ok) DiagLog.Write($"Timer throttling opt-out failed: {Marshal.GetLastWin32Error()}");
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState { public uint Version, ControlMask, StateMask; }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottlingState info, int size);

    /// <summary>Göz parlaklığı doğrusal algılamaz; bu eğride her adım gözde eşit büyüklükte görünür.</summary>
    private static double Fade(double x) => Math.Pow(0.3 + 0.7 * x, 2.2);

    private static (double, double, double) EvalFire(double ph)
    {
        double f = 0.62 + 0.24 * Math.Sin(ph * 4.1) + 0.14 * Math.Sin(ph * 9.3 + 1.1);
        return Lerp((195, 32, 6), (245, 154, 42), Math.Clamp(f, 0.2, 1.0));
    }

    private static (double, double, double) EvalComet((double R, double G, double B) c, double t, double pos)
    {
        double head = (t * 0.65) % 1.0;
        double d = Math.Abs(head - pos);
        d = Math.Min(d, 1.0 - d);
        double intensity = Math.Exp(-d * d * 26.0);
        return Scale(c, Fade(intensity));
    }

    private static (double, double, double) EvalTwinkle((double R, double G, double B) c1, (double R, double G, double B) c2, double t, double pos)
    {
        double v = Math.Pow(Math.Max(0, Math.Sin(t * 2.2 + pos * 17.3) * Math.Cos(t * 1.3 + pos * 9.7)), 2);
        return Lerp(Scale(c2, 0.16), c1, v);
    }

    private static (double, double, double) EvalHeartbeat((double R, double G, double B) c, double ph)
    {
        double cyc = ((ph * 0.9) % 1.0 + 1.0) % 1.0;
        double p1 = Math.Exp(-Math.Pow((cyc - 0.15) / 0.055, 2));
        double p2 = 0.72 * Math.Exp(-Math.Pow((cyc - 0.30) / 0.06, 2));
        return Scale(c, Fade(Math.Clamp(p1 + p2, 0, 1)));
    }

    private static (double, double, double) EvalStorm(double t, double pos)
    {
        double bolt = Math.Sin(t * 13.7 + pos * 5.0) * Math.Sin(t * 7.1 + pos * 11.3);
        return bolt > 0.88 ? (220, 238, 255) : Lerp((14, 24, 48), (44, 72, 118), 0.5 + 0.5 * Math.Sin(t * 0.8 + pos));
    }

    private static (double, double, double) EvalTri((double R, double G, double B) a, (double R, double G, double B) b, (double R, double G, double B) c, double t)
    {
        double u = ((t % 3.0) + 3.0) % 3.0;
        if (u < 1.0) return Lerp(a, b, u);
        if (u < 2.0) return Lerp(b, c, u - 1.0);
        return Lerp(c, a, u - 2.0);
    }

    private static (double, double, double) EvalThermal(double tempC)
    {
        if (tempC <= 35) return (94, 201, 159);
        if (tempC <= 60) return Lerp((94, 201, 159), (236, 169, 70), (tempC - 35.0) / 25.0);
        if (tempC <= 85) return Lerp((236, 169, 70), (232, 85, 68), (tempC - 60.0) / 25.0);
        return (232, 60, 48);
    }

    private static (double, double, double) KelvinToRgb(double k)
    {
        double temp = k / 100.0;
        double r = temp <= 66 ? 255 : 329.698727446 * Math.Pow(temp - 60, -0.1332047592);
        double g = temp <= 66 ? 99.4708025861 * Math.Log(temp) - 161.1195681661 : 288.1221695283 * Math.Pow(temp - 60, -0.0755148492);
        double b = temp >= 66 ? 255 : (temp <= 19 ? 0 : 138.5177312231 * Math.Log(temp - 10) - 305.0447927307);
        return (Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
    }

    private static (double, double, double) Scale((double R, double G, double B) c, double f) =>
        (c.R * f, c.G * f, c.B * f);

    private static (double, double, double) Lerp((double R, double G, double B) a, (double R, double G, double B) b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return (a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
    }

    private static (double, double, double) Hsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return ((r + m) * 255, (g + m) * 255, (b + m) * 255);
    }

    public void Dispose()
    {
        _disposed = true;
        _cts.Cancel();
        _tickTimer.Dispose();
        _screen.Dispose();
        StopAudio();
    }
}
