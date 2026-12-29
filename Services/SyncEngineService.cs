using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using KromNod.Models;
using KromNod.Services.Providers;
using NAudio.Wave;

namespace KromNod.Services;

/// <summary>
/// High-precision Auto-Sync RGB engine with per-device Latest-Wins mailbox dispatch:
///   - Single monotonic Stopwatch master clock (~22 Hz evaluation)
///   - Automatic real-time per-device send latency measurement (EMA)
///   - Predictive phase lead-time in animated effects (BLE receives future frame by measured latency)
///   - Micro-delay alignment on instant static/color changes so fast wired/MSI and slower BLE snap together
///   - Latest-Wins per-device worker eliminates BLE buffer bloat and guarantees final color is never dropped
/// </summary>
public sealed class SyncEngineService : IDisposable
{
    private sealed class DeviceMailbox
    {
        public readonly object Lock = new();
        public readonly SemaphoreSlim Signal = new(0, 1);
        public UniversalLightDevice? Device;
        public ILightingProvider? Provider;
        public int PendingR, PendingG, PendingB;
        public bool PendingForce;
        public int PendingDelayMs;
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

    private DateTime _lastScreenSampleUtc = DateTime.MinValue;
    private (double R, double G, double B) _screenAvg = (236, 169, 70);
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
        _tickTimer = new System.Threading.Timer(_ => Tick(false), null, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(45));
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
            d.State.Power = false;
            var prov = FindProvider(d.Protocol);
            if (prov != null && d.Enabled) _ = prov.SendPowerAsync(d, false);
        }
        _settings.Save();
        ForceSyncNow();
    }

    public void UpdateAudioState()
    {
        bool needAudio = _settings.State.SyncAll
            ? (_settings.State.GlobalState.Power && _settings.State.GlobalState.Effect == "audio_pulse")
            : _settings.State.Devices.Any(d => d.Enabled && d.State.Power && d.State.Effect == "audio_pulse");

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
        if (e.BytesRecorded < 4) return;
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

    private void SampleScreenIfNeeded(bool needed)
    {
        if (!needed) return;
        if ((DateTime.UtcNow - _lastScreenSampleUtc).TotalMilliseconds < 95) return;
        _lastScreenSampleUtc = DateTime.UtcNow;

        try
        {
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            int sw = Math.Clamp(bounds.Width / 2, 160, 960);
            int sh = Math.Clamp(bounds.Height / 2, 90, 540);
            int sx = bounds.X + (bounds.Width - sw) / 2;
            int sy = bounds.Y + (bounds.Height - sh) / 2;

            using var bmp = new Bitmap(16, 9, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(sx, sy, 0, 0, new Size(sw, sh), CopyPixelOperation.SourceCopy);
            }

            long rSum = 0, gSum = 0, bSum = 0;
            int total = 16 * 9;
            var data = bmp.LockBits(new Rectangle(0, 0, 16, 9), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                unsafe
                {
                    byte* basePtr = (byte*)data.Scan0;
                    for (int y = 0; y < 9; y++)
                    {
                        byte* row = basePtr + y * data.Stride;
                        for (int x = 0; x < 16; x++)
                        {
                            bSum += row[x * 3];
                            gSum += row[x * 3 + 1];
                            rSum += row[x * 3 + 2];
                        }
                    }
                }
            }
            finally { bmp.UnlockBits(data); }

            _screenAvg = (
                _screenAvg.R * 0.65 + (rSum / (double)total) * 0.35,
                _screenAvg.G * 0.65 + (gSum / (double)total) * 0.35,
                _screenAvg.B * 0.65 + (bSum / (double)total) * 0.35);
        }
        catch { }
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
                int r, g, b, delayMs;
                bool force;

                lock (mb.Lock)
                {
                    if (!mb.HasPending) break;
                    dev = mb.Device;
                    prov = mb.Provider;
                    r = mb.PendingR;
                    g = mb.PendingG;
                    b = mb.PendingB;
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
                    ? (activeBleCount >= 2 ? 75 : 55)
                    : (dev.Protocol == "msi" ? 50 : 35);

                long elapsedSinceLast = _clock.ElapsedMilliseconds - mb.LastSendTickMs;
                if (!force && elapsedSinceLast < minIntervalMs)
                {
                    int wait = (int)(minIntervalMs - elapsedSinceLast);
                    if (wait > 0) { try { await Task.Delay(wait, ct); } catch { break; } }
                    // Grab freshest color if updated during pacing wait
                    lock (mb.Lock)
                    {
                        if (mb.HasPending)
                        {
                            r = mb.PendingR; g = mb.PendingG; b = mb.PendingB;
                            force = force || mb.PendingForce;
                            mb.PendingForce = false;
                            mb.HasPending = false;
                        }
                    }
                }

                // Delta check: skip imperceptible 1-2 step RGB jitter on BLE during continuous animations
                int delta = Math.Abs(r - mb.LastSentR) + Math.Abs(g - mb.LastSentG) + Math.Abs(b - mb.LastSentB);
                if (!force && mb.LastSentR >= 0)
                {
                    int threshold = IsBle(dev.Protocol) ? 6 : 2;
                    if (delta < threshold) continue;
                }

                long tStart = _clock.ElapsedMilliseconds;
                bool ok = false;
                try { ok = await prov.SendColorAsync(dev, r, g, b, force).WaitAsync(TimeSpan.FromMilliseconds(600), ct); }
                catch { ok = false; }
                long tookMs = Math.Clamp(_clock.ElapsedMilliseconds - tStart, 2, 250);

                mb.LastSendTickMs = _clock.ElapsedMilliseconds;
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
        if (devices.Count == 0) return;

        double masterSec = _clock.Elapsed.TotalSeconds;
        double maxTemp = Math.Max(_monitor.Latest.CpuTempC ?? 42, _monitor.Latest.GpuTempC ?? 42);
        bool autoSync = _settings.State.AutoSync;

        bool needScreen = _settings.State.SyncAll
            ? (_settings.State.GlobalState.Power && _settings.State.GlobalState.Effect == "screen_ambient")
            : devices.Any(d => d.State.Power && d.State.Effect == "screen_ambient");
        SampleScreenIfNeeded(needScreen);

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

        var frames = new List<LiveDeviceFrame>(devices.Count);
        int count = devices.Count;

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

            double normPos = count <= 1 ? 0.0 : i / (double)(count - 1);
            double spread = Math.Clamp(st.WaveSpread, 0, 100) / 100.0;
            double phaseOffset = normPos * spread;

            // Predictive lead-time: slow devices receive the frame slightly ahead in time
            // so all devices physically display the exact same phase simultaneously
            double totalLeadMs = autoSync
                ? (measuredMs + dev.LatencyOffsetMs)
                : dev.LatencyOffsetMs;
            double evalSec = masterSec + (totalLeadMs / 1000.0);

            var rawRgb = EvaluateEffect(st, evalSec, phaseOffset, maxTemp);
            int r = Math.Clamp((int)Math.Round(rawRgb.R * Math.Clamp(dev.CalR, 0.2, 1.5)), 0, 255);
            int g = Math.Clamp((int)Math.Round(rawRgb.G * Math.Clamp(dev.CalG, 0.2, 1.5)), 0, 255);
            int b = Math.Clamp((int)Math.Round(rawRgb.B * Math.Clamp(dev.CalB, 0.2, 1.5)), 0, 255);

            bool connected = prov?.IsConnected(dev) ?? false;
            dev.Connected = connected;
            dev.LiveHex = $"#{r:X2}{g:X2}{b:X2}";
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
                bool refreshDue = connected && (_clock.ElapsedMilliseconds - mb.LastSendTickMs) > RefreshIntervalMs(dev.Protocol);
                bool mustSend = force || reconnected || refreshDue;

                if (mustSend || mb.PendingR != r || mb.PendingG != g || mb.PendingB != b || mb.LastSentR != r || mb.LastSentG != g || mb.LastSentB != b)
                {
                    mb.PendingR = r;
                    mb.PendingG = g;
                    mb.PendingB = b;
                    mb.PendingForce = mb.PendingForce || mustSend;
                    mb.PendingDelayMs = instantAlignDelay;
                    mb.HasPending = true;
                    shouldSignal = true;
                }
            }

            if (shouldSignal && mb.Signal.CurrentCount == 0)
            {
                try { mb.Signal.Release(); } catch { }
            }
        }

        FramePublished?.Invoke(frames);
    }

    private ILightingProvider? FindProvider(string protocol) =>
        _providers.FirstOrDefault(p => p.HandlesProtocol(protocol));

    private static long RefreshIntervalMs(string protocol) => protocol == "msi" ? 3000 : 5000;

    private static LightingParams WithOwnColors(LightingParams st, UniversalLightDevice dev) => new()
    {
        Power = st.Power, Effect = st.Effect, Brightness = st.Brightness, Speed = st.Speed,
        WaveSpread = st.WaveSpread, Kelvin = st.Kelvin,
        PrimaryHex = string.IsNullOrEmpty(dev.OwnPrimaryHex) ? st.PrimaryHex : dev.OwnPrimaryHex,
        SecondaryHex = string.IsNullOrEmpty(dev.OwnSecondaryHex) ? st.SecondaryHex : dev.OwnSecondaryHex,
        TertiaryHex = string.IsNullOrEmpty(dev.OwnTertiaryHex) ? st.TertiaryHex : dev.OwnTertiaryHex
    };

    public (int R, int G, int B) EvaluateEffect(LightingParams st, double sec, double pos, double maxTempC)
    {
        if (!st.Power || st.Brightness <= 0) return (0, 0, 0);

        var c1 = RgbColor.FromHex(st.PrimaryHex);
        var c2 = RgbColor.FromHex(st.SecondaryHex);
        var c3 = RgbColor.FromHex(st.TertiaryHex);

        double speed = 0.25 + (Math.Clamp(st.Speed, 1, 100) / 100.0) * 2.5;
        double t = sec * speed;
        double ph = t - pos * 1.4;
        double bright = Math.Clamp(st.Brightness, 0, 100) / 100.0;

        (double r, double g, double b) = st.Effect switch
        {
            "static" => (c1.R, c1.G, c1.B),
            "breathing" => Scale((c1.R, c1.G, c1.B), 0.10 + 0.90 * (0.5 + 0.5 * Math.Sin(ph * 1.6))),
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
            "screen_ambient" => _screenAvg,
            _ => (c1.R, c1.G, c1.B)
        };

        // Preserve hue ratio at low brightness on cheap RGB strips (avoid crushing minor channels to 0)
        double sr = r * bright;
        double sg = g * bright;
        double sb = b * bright;
        if (bright > 0.02 && bright < 0.45)
        {
            if (r > 15 && sr < 6) sr = 6;
            if (g > 15 && sg < 6) sg = 6;
            if (b > 15 && sb < 6) sb = 6;
        }

        return (
            Math.Clamp((int)Math.Round(sr), 0, 255),
            Math.Clamp((int)Math.Round(sg), 0, 255),
            Math.Clamp((int)Math.Round(sb), 0, 255)
        );
    }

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
        return Scale(c, 0.06 + 0.94 * intensity);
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
        return Scale(c, 0.08 + 0.92 * Math.Clamp(p1 + p2, 0, 1));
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
        StopAudio();
    }
}
