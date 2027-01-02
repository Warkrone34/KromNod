using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using KromNod.Models;
using Microsoft.Win32;

namespace KromNod.Services;

public sealed class SettingsStoreService
{
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "KromNod";
    private const string ElevatedTaskName = "KromNodAutoStart";

    private readonly string _path;
    private readonly object _lock = new();
    private readonly JsonSerializerOptions _jsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public AppState State { get; private set; }

    public SettingsStoreService()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KromNod");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "state.json");
        State = Load();
    }

    private AppState Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize<AppState>(File.ReadAllText(_path), _jsonOpts);
                if (loaded != null) { EnsureDefaults(loaded); return loaded; }
            }
        }
        catch { }
        var fresh = new AppState();
        EnsureDefaults(fresh);
        return fresh;
    }

    private static void EnsureDefaults(AppState s)
    {
        s.GlobalState ??= new();
        s.Endpoints ??= new();
        s.Devices ??= new();
        s.SavedColors ??= new();
        s.Presets ??= new();

        // Renk listesi bir kez yenilenir; kullanıcının sonradan sildiği hazır renk geri gelmez.
        bool addNew = s.ColorSetVersion < 2;
        if (addNew) FixNamedColors(s);
        if (s.ColorSetVersion < 3)
        {
            // LED'de birbirinden ayırt edilemeyen hazır renkler kaldırılır; fanlarla şeritler aynı fazdan başlar.
            s.SavedColors.RemoveAll(c => c.Source == "preset" && c.Id is "c-mint" or "c-aqua" or "c-navy" or "c-coral" or "c-cash");
            s.GlobalState.WaveSpread = 0;
            foreach (var d in s.Devices) d.State.WaveSpread = 0;
        }
        s.ColorSetVersion = 3;
        // Bölgeleri bilinen anakartta toplu cihaz da kalmışsa aynı fana iki ayrı renk gider.
        if (s.Devices.Any(d => d.Protocol == "msi" && d.Address != "sdk"))
            s.Devices.RemoveAll(d => d.Protocol == "msi" && d.Address == "sdk");

        var calibratedColors = new (string Id, string Name, string Hex)[]
        {
            ("c-red", "Kırmızı", "#FF0000"),
            ("c-orange", "Turuncu", "#FF7A00"),
            ("c-amber", "Kehribar", "#FFBF00"),
            ("c-yellow", "Sarı", "#FFF200"),
            ("c-lime", "Limon Yeşili", "#A6FF00"),
            ("c-green", "Yeşil", "#00FF00"),
            ("c-emerald", "Zümrüt", "#50C878"),
            ("c-cyan", "Turkuaz", "#40E0D0"),
            ("c-sky", "Gök Mavisi", "#38A8FF"),
            ("c-blue", "Mavi", "#0000FF"),
            ("c-purple", "Mor", "#A000FF"),
            ("c-lilac", "Lila", "#C8A2FF"),
            ("c-magenta", "Macenta", "#FF00FF"),
            ("c-pink", "Pembe", "#FF4FA3"),
            ("c-rose", "Gül Kurusu", "#C0737A"),
            ("c-bordo", "Bordo", "#800020"),
            ("c-terra", "Terakota", "#E2725B"),
            ("c-sage", "Adaçayı", "#9CAF88"),
            ("c-warm", "Sıcak Beyaz", "#FFD9A8"),
            ("c-white", "Beyaz", "#FFFFFF")
        };

        if (s.SavedColors.Count == 0)
        {
            foreach (var (id, name, hex) in calibratedColors)
                s.SavedColors.Add(new SavedColorItem { Id = id, Name = name, Hex = hex, Source = "preset" });
        }
        else
        {
            // Migrate built-in preset swatches to true calibrated colors (never touch user-saved colors)
            foreach (var (id, name, hex) in calibratedColors)
            {
                var existing = s.SavedColors.FirstOrDefault(c => c.Id == id && c.Source == "preset");
                if (existing != null)
                {
                    existing.Name = name;
                    existing.Hex = hex;
                }
                else if (addNew)
                {
                    s.SavedColors.Add(new SavedColorItem { Id = id, Name = name, Hex = hex, Source = "preset" });
                }
            }
        }

        if (s.Presets.Count == 0)
        {
            s.Presets.AddRange(new[]
            {
                new ScenePreset { Id = "pre-amber-flow", Name = "Kehribar Akış", Effect = "tri_palette", PrimaryHex = "#FFBF00", SecondaryHex = "#E2725B", TertiaryHex = "#CBB59B", Brightness = 90, Speed = 38, WaveSpread = 0 },
                new ScenePreset { Id = "pre-aurora", Name = "Kuzey Işıkları", Effect = "aurora", PrimaryHex = "#7D9B76", SecondaryHex = "#1FA8B8", TertiaryHex = "#4A90E2", Brightness = 92, Speed = 42, WaveSpread = 0 },
                new ScenePreset { Id = "pre-fire", Name = "Şömine", Effect = "fire", PrimaryHex = "#D94E16", SecondaryHex = "#FFBF00", TertiaryHex = "#7A1C08", Brightness = 95, Speed = 55, WaveSpread = 0 },
                new ScenePreset { Id = "pre-cinema", Name = "Gece Sinema", Effect = "cinema", PrimaryHex = "#FFBF00", SecondaryHex = "#4D260A", TertiaryHex = "#CBB59B", Brightness = 35, Speed = 25, WaveSpread = 0 },
                new ScenePreset { Id = "pre-thermal", Name = "Sıcaklık Takip", Effect = "thermal", PrimaryHex = "#189A68", SecondaryHex = "#FFBF00", TertiaryHex = "#E2725B", Brightness = 95, Speed = 50, WaveSpread = 0 },
                new ScenePreset { Id = "pre-audio", Name = "Müzik Nabzı", Effect = "audio_pulse", PrimaryHex = "#FFBF00", SecondaryHex = "#1FA8B8", TertiaryHex = "#B06270", Brightness = 100, Speed = 70, WaveSpread = 0 }
            });
        }

        s.Groups ??= new();
        s.Palettes ??= new();
        if (s.Groups.Count == 0)
        {
            s.Groups.Add(new LightGroup { Id = "g-outer" });
            s.Groups.Add(new LightGroup { Id = "g-inner" });
        }
        foreach (var d in s.Devices)
            if (string.IsNullOrEmpty(d.GroupId) || s.Groups.All(g => g.Id != d.GroupId))
                d.GroupId = DefaultGroupFor(d.Protocol);

        static ColorPalette MakePal(string id, string name, string s0, string s1, string s2, string s3) => new()
        {
            Id = id, Name = name, Source = "preset",
            Entries =
            {
                new PaletteEntry { Target = "slot:0", PrimaryHex = s0, SecondaryHex = s1, TertiaryHex = s2 },
                new PaletteEntry { Target = "slot:1", PrimaryHex = s1, SecondaryHex = s2, TertiaryHex = s3 },
                new PaletteEntry { Target = "slot:2", PrimaryHex = s2, SecondaryHex = s3, TertiaryHex = s0 },
                new PaletteEntry { Target = "slot:3", PrimaryHex = s3, SecondaryHex = s0, TertiaryHex = s1 }
            }
        };

        var curatedPalettes = new[]
        {
            MakePal("pal-amber", "Kehribar & Kömür", "#FFBF00", "#FF7A00", "#FFD9A8", "#B35900"),
            MakePal("pal-rose", "Gül Kurusu & Kaşmir", "#C0737A", "#CBB59B", "#8B4A58", "#E8C4B8"),
            MakePal("pal-terra", "Sonbahar Terakota", "#E2725B", "#FFBF00", "#A33B20", "#CBB59B"),
            MakePal("pal-sage", "Adaçayı & Krem", "#9CAF88", "#FFD9A8", "#52704D", "#CBB59B"),
            MakePal("pal-sea", "Kuzey Denizi", "#40E0D0", "#38A8FF", "#50C878", "#0050B3"),
            MakePal("pal-bordo", "Gece Bordo", "#800020", "#C0737A", "#FFBF00", "#5C142B"),
            MakePal("pal-dusk", "Gün Batımı", "#FF5A1F", "#FF4FA3", "#FFBF00", "#8000FF"),
            MakePal("pal-deep", "Derin Okyanus", "#0000FF", "#00FFFF", "#000080", "#40E0D0"),
            MakePal("pal-pine", "Çam Ormanı", "#00A84F", "#A6FF00", "#50C878", "#FFBF00"),
            MakePal("pal-arctic", "Buzul", "#00FFFF", "#FFFFFF", "#38A8FF", "#C8E8FF"),
            MakePal("pal-ember", "Ateş & Köz", "#FF0000", "#FF7A00", "#FFBF00", "#800020"),
            MakePal("pal-blossom", "Kiraz Çiçeği", "#FF4FA3", "#FFFFFF", "#C8A2FF", "#C0737A"),
            MakePal("pal-neon", "Neon Gece", "#FF00FF", "#00FFFF", "#A6FF00", "#FF7A00"),
            MakePal("pal-mix", "Gökkuşağı", "#FF0000", "#0000FF", "#00FF00", "#FFE600")
        };

        if (s.Palettes.Count == 0)
        {
            s.Palettes.AddRange(curatedPalettes);
        }
        else
        {
            // Migrate old preset palettes (keeping any user-created palettes untouched)
            foreach (var cp in curatedPalettes)
            {
                int idx = s.Palettes.FindIndex(p => p.Id == cp.Id && p.Source == "preset");
                if (idx >= 0) s.Palettes[idx] = cp;
            }
            // Also migrate legacy pal-ocean/pal-sunset/pal-forest/pal-ice if still untouched presets
            s.Palettes.RemoveAll(p => p.Source == "preset" && p.Id is "pal-ocean" or "pal-sunset" or "pal-forest" or "pal-ice");
            foreach (var cp in addNew ? curatedPalettes : [])
                if (s.Palettes.All(p => p.Id != cp.Id))
                    s.Palettes.Add(cp);
        }

        s.AutostartEnabled = IsAutostartRegistered();
    }

    /// <summary>Eski sürümde yanlış tanımlanan kehribar ve terakotayı, seçili oldukları yerlerde de düzeltir.</summary>
    private static void FixNamedColors(AppState s)
    {
        static string Fix(string hex) => hex?.ToUpperInvariant() switch { "#E07B10" => "#FFBF00", "#C85A3A" => "#E2725B", _ => hex! };
        static void FixParams(LightingParams p)
        {
            p.PrimaryHex = Fix(p.PrimaryHex); p.SecondaryHex = Fix(p.SecondaryHex); p.TertiaryHex = Fix(p.TertiaryHex);
        }
        FixParams(s.GlobalState);
        foreach (var d in s.Devices)
        {
            if (d.State != null) FixParams(d.State);
            d.OwnPrimaryHex = Fix(d.OwnPrimaryHex); d.OwnSecondaryHex = Fix(d.OwnSecondaryHex); d.OwnTertiaryHex = Fix(d.OwnTertiaryHex);
        }
        foreach (var p in s.Presets.Where(p => p.Id.StartsWith("pre-")))
        {
            p.PrimaryHex = Fix(p.PrimaryHex); p.SecondaryHex = Fix(p.SecondaryHex); p.TertiaryHex = Fix(p.TertiaryHex);
        }
    }

    public static string DefaultGroupFor(string protocol) =>
        protocol is "msi" or "openrgb" ? "g-inner" : "g-outer";

    public void Save()
    {
        lock (_lock)
        {
            try
            {
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(State, _jsonOpts));
                File.Move(tmp, _path, true);
            }
            catch { }
        }
    }

    public static bool IsProcessElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static int RunSchtasks(string arguments)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p == null) return -1;
            if (!p.WaitForExit(4000)) { try { p.Kill(); } catch { } return -1; }
            return p.ExitCode;
        }
        catch { return -1; }
    }

    public static bool IsElevatedTaskRegistered() =>
        RunSchtasks($"/query /tn \"{ElevatedTaskName}\"") == 0;

    private static bool RegisterElevatedTask(string exePath)
    {
        string? tempXml = null;
        try
        {
            string user = WindowsIdentity.GetCurrent().Name;
            string workDir = Path.GetDirectoryName(exePath) ?? "";
            string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{SecurityElement.Escape(user)}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{SecurityElement.Escape(user)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>5</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{SecurityElement.Escape(exePath)}</Command>
      <Arguments>--minimized</Arguments>
      <WorkingDirectory>{SecurityElement.Escape(workDir)}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
            tempXml = Path.Combine(Path.GetTempPath(), $"KromNodTask_{Environment.ProcessId}.xml");
            File.WriteAllText(tempXml, xml, Encoding.Unicode);
            return RunSchtasks($"/create /tn \"{ElevatedTaskName}\" /xml \"{tempXml}\" /f") == 0;
        }
        catch { return false; }
        finally
        {
            if (tempXml != null) { try { File.Delete(tempXml); } catch { } }
        }
    }

    private static void DeleteRunKey()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
            k?.DeleteValue(ValueName, false);
        }
        catch { }
    }

    public static bool IsAutostartRegistered()
    {
        if (IsElevatedTaskRegistered()) return true;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return k?.GetValue(ValueName) is string v && !string.IsNullOrWhiteSpace(v);
        }
        catch { return false; }
    }

    /// <summary>
    /// When running elevated and autostart is enabled, automatically upgrades HKCU\Run
    /// to an elevated Task Scheduler logon entry so future reboots require zero UAC prompts.
    /// </summary>
    public void EnsureElevatedAutostartIfApplicable()
    {
        if (!State.AutostartEnabled || !IsProcessElevated()) return;
        if (Environment.ProcessPath is not { } exe) return;
        if (RegisterElevatedTask(exe))
            DeleteRunKey();
    }

    public bool SetAutostart(bool enable)
    {
        try
        {
            if (enable && Environment.ProcessPath is { } exe)
            {
                if (IsProcessElevated() && RegisterElevatedTask(exe))
                {
                    DeleteRunKey();
                }
                else
                {
                    using var k = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey, true);
                    k.SetValue(ValueName, $"\"{exe}\" --minimized");
                }
            }
            else
            {
                DeleteRunKey();
                RunSchtasks($"/delete /tn \"{ElevatedTaskName}\" /f");
            }
            State.AutostartEnabled = enable;
            Save();
            return true;
        }
        catch { return false; }
    }
}
