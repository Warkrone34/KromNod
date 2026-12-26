using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using KromNod.Models;
using Microsoft.Win32;

namespace KromNod.Services;

/// <summary>
/// 100% driverless, read-only hardware monitor (zero kernel drivers, Defender-clean).
/// Reads NVIDIA GPU via NVML, CPU load via PerformanceCounter, and optional HWiNFO64
/// shared memory for motherboard fan RPM and CPU package temperature.
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private const int MaxHistory = 60;
    private const string HwinfoMapName = @"Global\HWiNFO_SENS_SM2";
    private const uint HwinfoSignature = 0x53695748;

    private readonly ConcurrentQueue<TelemetryHistoryPoint> _history = new();
    private PerformanceCounter? _cpuCounter;
    private bool _nvmlReady;
    private IntPtr _nvmlDevice;
    private string _gpuName = "GPU";
    private string _cpuName = "CPU";
    private System.Threading.Timer? _timer;
    private bool _disposed;

    public TelemetrySnapshot Latest { get; private set; } = new();
    public bool IsElevated { get; }
    public event Action<TelemetrySnapshot>? Updated;

    private struct NvmlMemory { public ulong Total; public ulong Free; public ulong Used; }
    private struct NvmlUtilization { public uint Gpu; public uint Memory; }

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlShutdown();
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint idx, out IntPtr dev);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetName(IntPtr dev, byte[] name, uint len);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetTemperature(IntPtr dev, int type, out uint temp);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetFanSpeed(IntPtr dev, out uint speed);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out NvmlUtilization util);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetMemoryInfo(IntPtr dev, out NvmlMemory mem);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetPowerUsage(IntPtr dev, out uint mw);

    public HardwareMonitorService()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            IsElevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { IsElevated = false; }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("ProcessorNameString") is string n && !string.IsNullOrWhiteSpace(n))
                _cpuName = n.Trim();
        }
        catch { }

        try
        {
            _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", readOnly: true);
            _ = _cpuCounter.NextValue();
        }
        catch { _cpuCounter = null; }

        try
        {
            if (nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out _nvmlDevice) == 0)
            {
                var buf = new byte[96];
                if (nvmlDeviceGetName(_nvmlDevice, buf, (uint)buf.Length) == 0)
                {
                    int len = Array.IndexOf(buf, (byte)0);
                    _gpuName = Encoding.ASCII.GetString(buf, 0, len >= 0 ? len : buf.Length).Trim();
                }
                _nvmlReady = true;
            }
        }
        catch { _nvmlReady = false; }

        SampleNow();
        _timer = new System.Threading.Timer(_ => SampleNow(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public List<TelemetryHistoryPoint> GetHistory() => _history.ToList();

    private void SampleNow()
    {
        if (_disposed) return;

        var snap = new TelemetrySnapshot
        {
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            IsElevated = IsElevated,
            CpuName = _cpuName,
            GpuName = _gpuName
        };

        if (_cpuCounter != null)
        {
            try { snap.CpuLoadPct = Math.Round(Math.Clamp(_cpuCounter.NextValue(), 0f, 100f), 1); }
            catch { }
        }

        if (_nvmlReady)
        {
            try
            {
                if (nvmlDeviceGetTemperature(_nvmlDevice, 0, out uint temp) == 0) snap.GpuTempC = temp;
                if (nvmlDeviceGetFanSpeed(_nvmlDevice, out uint fanPct) == 0)
                {
                    snap.GpuFanPct = fanPct;
                    snap.Fans.Add(new FanReading { Name = "GPU Fan", Category = "GPU", Percent = fanPct });
                }
                if (nvmlDeviceGetUtilizationRates(_nvmlDevice, out var u) == 0) snap.GpuLoadPct = u.Gpu;
                if (nvmlDeviceGetMemoryInfo(_nvmlDevice, out var m) == 0)
                {
                    snap.GpuVramUsedMb = Math.Round(m.Used / 1048576.0, 0);
                    snap.GpuVramTotalMb = Math.Round(m.Total / 1048576.0, 0);
                }
                if (nvmlDeviceGetPowerUsage(_nvmlDevice, out uint mw) == 0) snap.GpuPowerW = Math.Round(mw / 1000.0, 1);
            }
            catch { }
        }

        bool hwinfoOk = TryReadHwinfo(snap);
        if (!snap.CpuTempC.HasValue) snap.CpuTempC = TryReadWmiTemp();

        if (!hwinfoOk || !snap.Fans.Any(f => f.Category is "CPU" or "Case" or "Pump" && f.Rpm > 0))
            snap.MonitorNote = "hwinfo_hint";

        Latest = snap;

        double? cpuFan = snap.Fans.FirstOrDefault(f => f.Category == "CPU" && f.Rpm > 0)?.Rpm;
        var caseFans = snap.Fans.Where(f => f.Category == "Case" && f.Rpm > 0).ToList();
        double? caseAvg = caseFans.Count > 0 ? Math.Round(caseFans.Average(f => f.Rpm), 0) : null;

        _history.Enqueue(new TelemetryHistoryPoint
        {
            T = snap.TimestampMs,
            CpuTemp = snap.CpuTempC,
            GpuTemp = snap.GpuTempC,
            CpuFanRpm = cpuFan,
            CaseFanAvgRpm = caseAvg
        });
        while (_history.Count > MaxHistory) _history.TryDequeue(out _);

        Updated?.Invoke(snap);
    }

    private static bool TryReadHwinfo(TelemetrySnapshot snap)
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting(HwinfoMapName, MemoryMappedFileRights.Read);
            using var acc = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (acc.ReadUInt32(0) != HwinfoSignature) return false;

            uint off0 = acc.ReadUInt32(28);
            uint size = acc.ReadUInt32(32);
            uint count = acc.ReadUInt32(36);
            if (size < 300 || count == 0 || count > 4096) return false;

            byte[] buf = new byte[128];
            for (uint i = 0; i < count; i++)
            {
                long off = off0 + i * (long)size;
                if (off + size > acc.Capacity) break;
                int sType = acc.ReadInt32(off);
                if (sType != 1 && sType != 3) continue;

                acc.ReadArray(off + 12, buf, 0, 128);
                string orig = ReadAscii(buf);
                acc.ReadArray(off + 140, buf, 0, 128);
                string usr = ReadAscii(buf);
                string label = string.IsNullOrWhiteSpace(usr) ? orig : usr;
                double val = acc.ReadDouble(off + 284);
                if (double.IsNaN(val) || double.IsInfinity(val)) continue;

                if (sType == 1 && !snap.CpuTempC.HasValue &&
                    (label.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                     label.Contains("CPU Package", StringComparison.OrdinalIgnoreCase) ||
                     label.Contains("CPU Die", StringComparison.OrdinalIgnoreCase)) &&
                    val > 5 && val < 120)
                {
                    snap.CpuTempC = Math.Round(val, 1);
                }
                else if (sType == 3 && val > 0 && val < 10000 && !label.Contains("GPU", StringComparison.OrdinalIgnoreCase))
                {
                    string cat = label.Contains("PUMP", StringComparison.OrdinalIgnoreCase) || label.Contains("AIO", StringComparison.OrdinalIgnoreCase)
                        ? "Pump"
                        : (label.Contains("CPU", StringComparison.OrdinalIgnoreCase) ? "CPU" : "Case");
                    snap.Fans.Add(new FanReading { Name = label, Category = cat, Rpm = Math.Round(val, 0) });
                }
            }
            return true;
        }
        catch { return false; }
    }

    private static double? TryReadWmiTemp()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            foreach (ManagementObject o in s.Get())
                if (o["Temperature"] is uint k && k > 273 && k < 400) return Math.Round(k - 273.15, 1);
        }
        catch { }
        return null;
    }

    private static string ReadAscii(byte[] b)
    {
        int n = Array.IndexOf(b, (byte)0);
        return Encoding.ASCII.GetString(b, 0, n >= 0 ? n : b.Length).Trim();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _cpuCounter?.Dispose();
        if (_nvmlReady) { try { nvmlShutdown(); } catch { } _nvmlReady = false; }
    }
}
