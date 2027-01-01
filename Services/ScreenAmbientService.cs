using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using KromNod.Models;

namespace KromNod.Services;

/// <summary>
/// "Ekran Uyumu" efektinin kaynağı: seçili ekranı kendi iş parçacığında ~30 Hz yakalar, bölge renklerini yayımlar.
/// Efekt kapalıyken hiç çalışmaz.
/// </summary>
public sealed class ScreenAmbientService : IDisposable
{
    private const int FrameIntervalMs = 33;
    private const int GdiWidth = 128, GdiHeight = 72;

    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private string _device = "";
    private volatile (double R, double G, double B)[]? _colors;
    private volatile bool _protected;

    /// <summary>Ekranın çoğu korumalı yayın (Prime, Netflix vb.) olduğu için siyah okunuyor; renk bilgisi yok.</summary>
    public bool ProtectedContent => _protected;

    /// <summary>Efektin çalışma durumunu ve kaynak ekranı ayarlar; değişiklik yoksa hiçbir şey yapmaz.</summary>
    public void Update(bool needed, string preferredDevice)
    {
        lock (_lock)
        {
            if (!needed)
            {
                StopLocked();
                return;
            }
            string device = ResolveDevice(preferredDevice);
            if (_cts != null && device == _device) return;

            StopLocked();
            _device = device;
            var cts = _cts = new CancellationTokenSource();
            new Thread(() => Run(device, cts.Token)) { IsBackground = true, Name = "KromNod.Screen" }.Start();
        }
    }

    /// <summary>İlk kare gelene kadar null döner.</summary>
    public (double R, double G, double B)? GetColor(string zone)
    {
        var colors = _colors;
        if (colors == null) return null;
        int i = Array.IndexOf(ScreenColorAnalyzer.Zones, zone);
        return colors[Math.Max(0, i)];
    }

    public static List<ScreenInfo> ListScreens() =>
        System.Windows.Forms.Screen.AllScreens
            .OrderBy(s => s.Bounds.X)
            .Select(s =>
            {
                var (w, h) = PhysicalSize(s);
                return new ScreenInfo { Id = s.DeviceName, Number = s.DeviceName.Replace(@"\\.\DISPLAY", ""), Width = w, Height = h, Primary = s.Primary };
            })
            .ToList();

    private static string ResolveDevice(string preferred)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        var match = screens.FirstOrDefault(s => s.DeviceName == preferred) ?? screens.FirstOrDefault(s => s.Primary);
        return match?.DeviceName ?? @"\\.\DISPLAY1";
    }

    private void StopLocked()
    {
        _cts?.Cancel();
        _cts = null;
        _colors = null;
        _protected = false;
    }

    private static bool IsMostlyBlack(ReadOnlySpan<byte> px, int w, int h, int stride)
    {
        int black = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = y * stride + x * 4;
                if (px[o] <= 8 && px[o + 1] <= 8 && px[o + 2] <= 8) black++;
            }
        return black * 2 > w * h;
    }

    private void Publish((double R, double G, double B)[] colors, CancellationToken ct, bool isProtected = false)
    {
        lock (_lock)
        {
            if (ct.IsCancellationRequested) return;
            _colors = colors;
            _protected = isProtected;
        }
    }

    private void Run(string device, CancellationToken ct)
    {
        var analyzer = new ScreenColorAnalyzer();
        string lastMode = "";
        while (!ct.IsCancellationRequested)
        {
            string mode;
            try
            {
                using var dup = DesktopDuplicator.TryCreate(device);
                mode = dup != null ? "dxgi" : "gdi";
                if (mode != lastMode) DiagLog.Write($"Screen capture {device}: {mode}");
                lastMode = mode;
                if (dup != null) RunDuplication(dup, analyzer, ct);
                else RunGdi(device, analyzer, ct);
            }
            catch (Exception ex)
            {
                if (lastMode != "error") DiagLog.Write($"Screen capture {device}: {ex.GetType().Name} {ex.Message}");
                lastMode = "error";
            }
            // Kilit ekranı, çözünürlük değişimi ya da tam ekran geçişinde bağlantı düşer; kısa bekleyip yeniden kurulur.
            ct.WaitHandle.WaitOne(300);
        }
    }

    private void RunDuplication(DesktopDuplicator dup, ScreenColorAnalyzer analyzer, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        // Windows yeni bağlantıda ilk kareyi çoğu zaman simsiyah verir. Işık boşuna sönmesin diye siyah kare
        // kısa süre bekletilir; ekran gerçekten siyahsa süre dolunca yayımlanır.
        (double R, double G, double B)[]? heldBlack = null;
        bool heldProtected = false;
        while (!ct.IsCancellationRequested)
        {
            long start = sw.ElapsedMilliseconds;
            var result = dup.Capture(200, (px, w, h, stride, rot) =>
            {
                var colors = analyzer.Analyze(px, w, h, stride, rot);
                bool isProtected = dup.ProtectedMasked && IsMostlyBlack(px, w, h, stride);
                if (start < 400 && colors.All(c => c == (0, 0, 0))) (heldBlack, heldProtected) = (colors, isProtected);
                else { heldBlack = null; Publish(colors, ct, isProtected); }
            });
            if (result == DesktopDuplicator.FrameResult.Lost)
            {
                DiagLog.Write($"Screen capture lost after {sw.ElapsedMilliseconds} ms, reconnecting");
                return;
            }
            if (heldBlack != null && sw.ElapsedMilliseconds >= 400)
            {
                Publish(heldBlack, ct, heldProtected);
                heldBlack = null;
            }
            int rest = FrameIntervalMs - (int)(sw.ElapsedMilliseconds - start);
            if (rest > 0) ct.WaitHandle.WaitOne(rest);
        }
    }

    /// <summary>Desktop Duplication yoksa yedek yol; 10 saniyede bir hızlı yolu yeniden dener.</summary>
    private unsafe void RunGdi(string device, ScreenColorAnalyzer analyzer, CancellationToken ct)
    {
        using var bmp = new Bitmap(GdiWidth, GdiHeight, PixelFormat.Format32bppRgb);
        var sw = Stopwatch.StartNew();
        while (!ct.IsCancellationRequested && sw.ElapsedMilliseconds < 10_000)
        {
            var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == device);
            if (screen == null) return;
            var b = screen.Bounds;
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr src = GetDC(IntPtr.Zero), dst = g.GetHdc();
                try
                {
                    SetStretchBltMode(dst, 4); // HALFTONE: küçültürken tüm pikselleri ortalar
                    if (!StretchBlt(dst, 0, 0, GdiWidth, GdiHeight, src, b.X, b.Y, b.Width, b.Height, 0x00CC0020)) return;
                }
                finally
                {
                    g.ReleaseHdc(dst);
                    ReleaseDC(IntPtr.Zero, src);
                }
            }
            var data = bmp.LockBits(new Rectangle(0, 0, GdiWidth, GdiHeight), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try { Publish(analyzer.Analyze(new ReadOnlySpan<byte>((void*)data.Scan0, data.Stride * GdiHeight), GdiWidth, GdiHeight, data.Stride), ct); }
            finally { bmp.UnlockBits(data); }
            ct.WaitHandle.WaitOne(66);
        }
    }

    private static (int W, int H) PhysicalSize(System.Windows.Forms.Screen s)
    {
        // DEVMODEW: dmSize @68, dmPelsWidth @172, dmPelsHeight @176. Screen.Bounds DPI ölçeğinden etkilenebilir.
        var dm = new byte[220];
        BitConverter.TryWriteBytes(dm.AsSpan(68), (ushort)dm.Length);
        return EnumDisplaySettingsW(s.DeviceName, -1, dm)
            ? (BitConverter.ToInt32(dm, 172), BitConverter.ToInt32(dm, 176))
            : (s.Bounds.Width, s.Bounds.Height);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string device, int mode, [In, Out] byte[] devMode);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);

    public void Dispose()
    {
        lock (_lock) StopLocked();
    }
}
