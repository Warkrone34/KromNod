using System.Diagnostics;
using System.Management;

namespace KromNod.Services;

public sealed class DetectedPcLightingInfo
{
    public string MotherboardVendor { get; set; } = "";
    public string MotherboardModel { get; set; } = "";
    public bool IsMsiBoard { get; set; }
    public List<string> ActiveVendorApps { get; set; } = new();
    public bool ConflictGuardActive { get; set; }
}

/// <summary>
/// Strictly read-only motherboard &amp; running vendor RGB software detector.
/// Never stops, modifies, or interferes with MSI Center, OpenRGB, or Razer Synapse.
/// </summary>
public static class MotherboardDetectorService
{
    public static DetectedPcLightingInfo Detect()
    {
        var info = new DetectedPcLightingInfo();

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
            foreach (ManagementObject obj in searcher.Get())
            {
                info.MotherboardVendor = (obj["Manufacturer"]?.ToString() ?? "").Trim();
                info.MotherboardModel = (obj["Product"]?.ToString() ?? "").Trim();
                break;
            }
        }
        catch { }

        info.IsMsiBoard = info.MotherboardVendor.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase)
                          || info.MotherboardVendor.Contains("MSI", StringComparison.OrdinalIgnoreCase);

        try
        {
            var names = Process.GetProcesses().Select(p =>
            {
                try { return p.ProcessName; } catch { return ""; }
            }).ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (names.Contains("LEDKeeper2") || names.Contains("Mystic_Light_Service") || names.Contains("MSI_Central_Service"))
            {
                info.ActiveVendorApps.Add("MSI Mystic Light");
                info.ConflictGuardActive = true;
            }
            if (names.Contains("OpenRGB"))
                info.ActiveVendorApps.Add("OpenRGB");
            if (names.Any(n => n.Contains("Razer", StringComparison.OrdinalIgnoreCase)))
                info.ActiveVendorApps.Add("Razer Chroma");
            if (names.Any(n => n.Contains("Armoury", StringComparison.OrdinalIgnoreCase) || n.Contains("LightingService", StringComparison.OrdinalIgnoreCase)))
            {
                info.ActiveVendorApps.Add("ASUS Aura");
                info.ConflictGuardActive = true;
            }
            if (names.Any(n => n.Contains("iCUE", StringComparison.OrdinalIgnoreCase)))
            {
                info.ActiveVendorApps.Add("Corsair iCUE");
                info.ConflictGuardActive = true;
            }
        }
        catch { }

        return info;
    }
}
