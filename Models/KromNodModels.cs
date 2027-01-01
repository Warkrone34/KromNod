using System.Text.Json.Serialization;

namespace KromNod.Models;

public sealed class RgbColor
{
    public int R { get; set; }
    public int G { get; set; }
    public int B { get; set; }

    public RgbColor() { }
    public RgbColor(int r, int g, int b)
    {
        R = Math.Clamp(r, 0, 255);
        G = Math.Clamp(g, 0, 255);
        B = Math.Clamp(b, 0, 255);
    }

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static RgbColor FromHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return new RgbColor(236, 169, 70);
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 6 &&
            int.TryParse(s[..2], System.Globalization.NumberStyles.HexNumber, null, out int r) &&
            int.TryParse(s[2..4], System.Globalization.NumberStyles.HexNumber, null, out int g) &&
            int.TryParse(s[4..6], System.Globalization.NumberStyles.HexNumber, null, out int b))
        {
            return new RgbColor(r, g, b);
        }
        return new RgbColor(236, 169, 70);
    }
}

public sealed class LightingParams
{
    public bool Power { get; set; } = true;
    public string Effect { get; set; } = "aurora";
    public string PrimaryHex { get; set; } = "#ECA946";
    public string SecondaryHex { get; set; } = "#5EC7D4";
    public string TertiaryHex { get; set; } = "#EE8568";
    public int Brightness { get; set; } = 90;
    public int Speed { get; set; } = 50;
    public int WaveSpread { get; set; } = 0;  // 0 = hard phase lock across all devices, 1..100 = flowing wave
    public int Kelvin { get; set; } = 4200;   // 2700..6500 for daylight effect
}

public sealed class UniversalLightDevice
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string Protocol { get; set; } = "ble_melk"; // ble_melk | ble_elk | ble_triones | ble_govee | openrgb | wled | govee_lan | adalight | razer | msi
    public string Address { get; set; } = "";          // MAC, IP, COMx, host:port, or SDK key
    public int LedCount { get; set; } = 1;
    public bool Enabled { get; set; } = true;
    public int ZoneOrder { get; set; } = 0;
    public int LatencyOffsetMs { get; set; } = 0;      // -200..+200 ms phase compensation
    public double CalR { get; set; } = 1.0;            // 0.2..1.5
    public double CalG { get; set; } = 1.0;
    public double CalB { get; set; } = 1.0;
    public string GroupId { get; set; } = "";         // g-outer | g-inner | custom group id
    public bool UseOwnColors { get; set; } = false;    // per-zone palette colors; effect/speed/phase stay globally synchronized
    public string OwnPrimaryHex { get; set; } = "";
    public string OwnSecondaryHex { get; set; } = "";
    public string OwnTertiaryHex { get; set; } = "";
    public string ScreenZone { get; set; } = "full";   // Ekran Uyumu: full | left | right | top | bottom
    public LightingParams State { get; set; } = new();

    [JsonIgnore]
    public bool Connected { get; set; }

    [JsonIgnore]
    public string LiveHex { get; set; } = "#000000";

    [JsonIgnore]
    public string StatusNote { get; set; } = "";

    [JsonIgnore]
    public double MeasuredLatencyMs { get; set; }
}

public sealed class SavedColorItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Hex { get; set; } = "#ECA946";
    public string Source { get; set; } = "user"; // user | preset | msi
}

public sealed class ScenePreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Effect { get; set; } = "static";
    public string PrimaryHex { get; set; } = "#ECA946";
    public string SecondaryHex { get; set; } = "#5EC7D4";
    public string TertiaryHex { get; set; } = "#EE8568";
    public int Brightness { get; set; } = 90;
    public int Speed { get; set; } = 50;
    public int WaveSpread { get; set; } = 35;
    public int Kelvin { get; set; } = 4200;
}

public sealed class LightGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = ""; // empty on built-in groups => UI shows localized default
}

public sealed class PaletteEntry
{
    public string Target { get; set; } = ""; // group:<id> | device:<id>
    public string PrimaryHex { get; set; } = "#ECA946";
    public string SecondaryHex { get; set; } = "#5EC7D4";
    public string TertiaryHex { get; set; } = "#EE8568";
}

public sealed class ColorPalette
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Source { get; set; } = "user"; // user | preset
    public List<PaletteEntry> Entries { get; set; } = new();
}

public sealed class ProviderEndpoints
{
    public string OpenRgbHost { get; set; } = "127.0.0.1";
    public int OpenRgbPort { get; set; } = 6742;
    public bool OpenRgbEnabled { get; set; } = false;
    public bool RazerEnabled { get; set; } = false;
}

public sealed class AppState
{
    public string ThemeMode { get; set; } = "dark";     // dark | light
    public string AccentKey { get; set; } = "KEHRIBAR"; // KEHRIBAR | TERAKOTA | GUL | ADACAYI | KASMIR | GRAFIT
    public bool AuraEnabled { get; set; } = true;
    public string Language { get; set; } = "tr";        // tr | en
    public bool AutostartEnabled { get; set; } = false;
    public bool OnboardingCompleted { get; set; } = false;
    public bool SyncAll { get; set; } = true;
    public bool AutoSync { get; set; } = true;
    public string ScreenMonitor { get; set; } = "";      // Ekran Uyumu kaynağı (\\.\DISPLAYn); boş = ana ekran
    public int ColorSetVersion { get; set; }
    public string ActivePresetId { get; set; } = "pre-amber-flow";
    public LightingParams GlobalState { get; set; } = new();
    public ProviderEndpoints Endpoints { get; set; } = new();
    public List<UniversalLightDevice> Devices { get; set; } = new();
    public List<SavedColorItem> SavedColors { get; set; } = new();
    public List<ScenePreset> Presets { get; set; } = new();
    public List<LightGroup> Groups { get; set; } = new();
    public List<ColorPalette> Palettes { get; set; } = new();
}

public sealed class DiscoveredBleItem
{
    public ulong Address { get; set; }
    public string AddressText => Address.ToString();
    public string MacDisplay => Address == 0
        ? ""
        : string.Join(":", BitConverter.GetBytes(Address).Take(6).Reverse().Select(b => b.ToString("X2")));
    public string Name { get; set; } = "BLE Device";
    public int Rssi { get; set; }
    public bool IsLikelyLed { get; set; }
    public string SuggestedProtocol { get; set; } = "ble_melk";
}

public sealed class FanReading
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "Case"; // CPU | GPU | Case | Pump
    public double Rpm { get; set; }
    public double? Percent { get; set; }
}

public sealed class TelemetrySnapshot
{
    public long TimestampMs { get; set; }
    public bool IsElevated { get; set; }
    public string CpuName { get; set; } = "CPU";
    public double? CpuTempC { get; set; }
    public double? CpuLoadPct { get; set; }
    public string GpuName { get; set; } = "GPU";
    public double? GpuTempC { get; set; }
    public double? GpuLoadPct { get; set; }
    public double? GpuFanPct { get; set; }
    public double? GpuPowerW { get; set; }
    public double? GpuVramUsedMb { get; set; }
    public double? GpuVramTotalMb { get; set; }
    public List<FanReading> Fans { get; set; } = new();
    public string? MonitorNote { get; set; }
}

public sealed class TelemetryHistoryPoint
{
    public long T { get; set; }
    public double? CpuTemp { get; set; }
    public double? GpuTemp { get; set; }
    public double? CpuFanRpm { get; set; }
    public double? CaseFanAvgRpm { get; set; }
}

public sealed class ScreenInfo
{
    public string Id { get; set; } = "";
    public string Number { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Primary { get; set; }
}

public sealed class LiveDeviceFrame
{
    public string Id { get; set; } = "";
    public string Hex { get; set; } = "#000000";
    public bool Connected { get; set; }
    public int MeasuredLatencyMs { get; set; }
}
