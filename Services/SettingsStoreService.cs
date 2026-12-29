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

        var calibratedColors = new (string Id, string Name, string Hex)[]
        {
            ("c-amber", "Kehribar", "#E07B10"),
            ("c-terra", "Terakota", "#C85A3A"),
            ("c-rose", "Gül Kurusu", "#B06270"),
            ("c-sage", "Adaçayı", "#7D9B76"),
            ("c-cash", "Kaşmir", "#CBB59B"),
            ("c-cyan", "Turkuaz", "#1FA8B8"),
            ("c-sky", "Gök Mavisi", "#4A90E2"),
            ("c-warm", "Sıcak Beyaz", "#FFD9A8"),
            ("c-bordo", "Bordo", "#8B1E3F"),
            ("c-emerald", "Zümrüt", "#189A68")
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
                else if (id is "c-bordo" or "c-emerald" && s.SavedColors.All(c => c.Id != id))
                {
                    s.SavedColors.Add(new SavedColorItem { Id = id, Name = name, Hex = hex, Source = "preset" });
                }
            }
        }

        if (s.Presets.Count == 0)
        {
            s.Presets.AddRange(new[]
            {
                new ScenePreset { Id = "pre-amber-flow", Name = "Kehribar Akış", Effect = "tri_palette", PrimaryHex = "#E07B10", SecondaryHex = "#C85A3A", TertiaryHex = "#CBB59B", Brightness = 90, Speed = 38, WaveSpread = 0 },
                new ScenePreset { Id = "pre-aurora", Name = "Kuzey Işıkları", Effect = "aurora", PrimaryHex = "#7D9B76", SecondaryHex = "#1FA8B8", TertiaryHex = "#4A90E2", Brightness = 92, Speed = 42, WaveSpread = 0 },
                new ScenePreset { Id = "pre-fire", Name = "Şömine", Effect = "fire", PrimaryHex = "#D94E16", SecondaryHex = "#E07B10", TertiaryHex = "#7A1C08", Brightness = 95, Speed = 55, WaveSpread = 0 },
                new ScenePreset { Id = "pre-cinema", Name = "Gece Sinema", Effect = "cinema", PrimaryHex = "#E07B10", SecondaryHex = "#4D260A", TertiaryHex = "#CBB59B", Brightness = 35, Speed = 25, WaveSpread = 0 },
                new ScenePreset { Id = "pre-thermal", Name = "Sıcaklık Takip", Effect = "thermal", PrimaryHex = "#189A68", SecondaryHex = "#E07B10", TertiaryHex = "#C85A3A", Brightness = 95, Speed = 50, WaveSpread = 0 },
                new ScenePreset { Id = "pre-audio", Name = "Müzik Nabzı", Effect = "audio_pulse", PrimaryHex = "#E07B10", SecondaryHex = "#1FA8B8", TertiaryHex = "#B06270", Brightness = 100, Speed = 70, WaveSpread = 0 }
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
            MakePal("pal-amber", "Kehribar & Kömür", "#E07B10", "#C85A3A", "#FFD9A8", "#B56A1E"),
            MakePal("pal-rose", "Gül Kurusu & Kaşmir", "#B06270", "#CBB59B", "#8B4A58", "#D4B8A8"),
            MakePal("pal-terra", "Sonbahar Terakota", "#C85A3A", "#E07B10", "#8F3A26", "#CBB59B"),
            MakePal("pal-sage", "Adaçayı & Krem", "#7D9B76", "#CBB59B", "#52704D", "#FFD9A8"),
            MakePal("pal-sea", "Kuzey Denizi", "#1FA8B8", "#4A90E2", "#189A68", "#7FB4E8"),
            MakePal("pal-bordo", "Gece Bordo", "#8B1E3F", "#B06270", "#E07B10", "#5C142B")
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
            foreach (var cp in curatedPalettes)
                if (s.Palettes.All(p => p.Id != cp.Id))
                    s.Palettes.Add(cp);
        }

        s.AutostartEnabled = IsAutostartRegistered();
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
