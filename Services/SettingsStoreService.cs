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

        if (s.SavedColors.Count == 0)
        {
            s.SavedColors.AddRange(new[]
            {
                new SavedColorItem { Id = "c-amber", Name = "Kehribar", Hex = "#ECA946", Source = "preset" },
                new SavedColorItem { Id = "c-terra", Name = "Terakota", Hex = "#EE8568", Source = "preset" },
                new SavedColorItem { Id = "c-rose", Name = "Gül Kurusu", Hex = "#EB92A6", Source = "preset" },
                new SavedColorItem { Id = "c-sage", Name = "Adaçayı", Hex = "#7EC99F", Source = "preset" },
                new SavedColorItem { Id = "c-cash", Name = "Kaşmir", Hex = "#D8C1A2", Source = "preset" },
                new SavedColorItem { Id = "c-cyan", Name = "Turkuaz", Hex = "#5EC7D4", Source = "preset" },
                new SavedColorItem { Id = "c-sky", Name = "Gök Mavisi", Hex = "#7EB2F0", Source = "preset" },
                new SavedColorItem { Id = "c-warm", Name = "Sıcak Beyaz", Hex = "#FFE3BE", Source = "preset" }
            });
        }

        if (s.Presets.Count == 0)
        {
            s.Presets.AddRange(new[]
            {
                new ScenePreset { Id = "pre-amber-flow", Name = "Kehribar Akış", Effect = "tri_palette", PrimaryHex = "#ECA946", SecondaryHex = "#EE8568", TertiaryHex = "#D8C1A2", Brightness = 90, Speed = 38, WaveSpread = 0 },
                new ScenePreset { Id = "pre-aurora", Name = "Kuzey Işıkları", Effect = "aurora", PrimaryHex = "#7EC99F", SecondaryHex = "#5EC7D4", TertiaryHex = "#7EB2F0", Brightness = 92, Speed = 42, WaveSpread = 0 },
                new ScenePreset { Id = "pre-fire", Name = "Şömine", Effect = "fire", PrimaryHex = "#FF5A1F", SecondaryHex = "#ECA946", TertiaryHex = "#8A1C00", Brightness = 95, Speed = 55, WaveSpread = 0 },
                new ScenePreset { Id = "pre-cinema", Name = "Gece Sinema", Effect = "cinema", PrimaryHex = "#ECA946", SecondaryHex = "#4D260A", TertiaryHex = "#D8C1A2", Brightness = 35, Speed = 25, WaveSpread = 0 },
                new ScenePreset { Id = "pre-thermal", Name = "Sıcaklık Takip", Effect = "thermal", PrimaryHex = "#7EC99F", SecondaryHex = "#ECA946", TertiaryHex = "#EE8568", Brightness = 95, Speed = 50, WaveSpread = 0 },
                new ScenePreset { Id = "pre-audio", Name = "Müzik Nabzı", Effect = "audio_pulse", PrimaryHex = "#ECA946", SecondaryHex = "#5EC7D4", TertiaryHex = "#EB92A6", Brightness = 100, Speed = 70, WaveSpread = 0 }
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

        if (s.Palettes.Count == 0)
        {
            static ColorPalette P(string id, string name, string o1, string o2, string o3, string i1, string i2, string i3) => new()
            {
                Id = id, Name = name, Source = "preset",
                Entries =
                {
                    new PaletteEntry { Target = "group:g-outer", PrimaryHex = o1, SecondaryHex = o2, TertiaryHex = o3 },
                    new PaletteEntry { Target = "group:g-inner", PrimaryHex = i1, SecondaryHex = i2, TertiaryHex = i3 }
                }
            };
            s.Palettes.AddRange(new[]
            {
                P("pal-amber", "Kehribar Uyum", "#ECA946", "#EE8568", "#D8C1A2", "#EE8568", "#EB92A6", "#ECA946"),
                P("pal-ocean", "Okyanus", "#5EC7D4", "#7EB2F0", "#7EC99F", "#7EB2F0", "#5EC7D4", "#B9A6F0"),
                P("pal-sunset", "Gün Batımı", "#EE8568", "#ECA946", "#EB92A6", "#EB92A6", "#EE8568", "#ECA946"),
                P("pal-forest", "Orman", "#7EC99F", "#5EC7D4", "#D8C1A2", "#5EC7D4", "#7EC99F", "#ECA946"),
                P("pal-rose", "Gül Kurusu", "#EB92A6", "#D8C1A2", "#EE8568", "#D8C1A2", "#EB92A6", "#EE8568"),
                P("pal-ice", "Buz", "#BFE3FF", "#7EB2F0", "#5EC7D4", "#7EB2F0", "#BFE3FF", "#5EC7D4")
            });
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
