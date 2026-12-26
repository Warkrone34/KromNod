using System.IO;
using System.Text.Json;
using KromNod.Models;
using Microsoft.Win32;

namespace KromNod.Services;

public sealed class SettingsStoreService
{
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "KromNod";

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
                new ScenePreset { Id = "pre-amber-flow", Name = "Kehribar Akış", Effect = "tri_palette", PrimaryHex = "#ECA946", SecondaryHex = "#EE8568", TertiaryHex = "#D8C1A2", Brightness = 90, Speed = 38, WaveSpread = 45 },
                new ScenePreset { Id = "pre-aurora", Name = "Kuzey Işıkları", Effect = "aurora", PrimaryHex = "#7EC99F", SecondaryHex = "#5EC7D4", TertiaryHex = "#7EB2F0", Brightness = 92, Speed = 42, WaveSpread = 60 },
                new ScenePreset { Id = "pre-fire", Name = "Şömine", Effect = "fire", PrimaryHex = "#FF5A1F", SecondaryHex = "#ECA946", TertiaryHex = "#8A1C00", Brightness = 95, Speed = 55, WaveSpread = 35 },
                new ScenePreset { Id = "pre-cinema", Name = "Gece Sinema", Effect = "cinema", PrimaryHex = "#ECA946", SecondaryHex = "#4D260A", TertiaryHex = "#D8C1A2", Brightness = 35, Speed = 25, WaveSpread = 0 },
                new ScenePreset { Id = "pre-thermal", Name = "Sıcaklık Takip", Effect = "thermal", PrimaryHex = "#7EC99F", SecondaryHex = "#ECA946", TertiaryHex = "#EE8568", Brightness = 95, Speed = 50, WaveSpread = 0 },
                new ScenePreset { Id = "pre-audio", Name = "Müzik Nabzı", Effect = "audio_pulse", PrimaryHex = "#ECA946", SecondaryHex = "#5EC7D4", TertiaryHex = "#EB92A6", Brightness = 100, Speed = 70, WaveSpread = 25 }
            });
        }

        s.AutostartEnabled = IsAutostartRegistered();
    }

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

    public static bool IsAutostartRegistered()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return k?.GetValue(ValueName) is string v && !string.IsNullOrWhiteSpace(v);
        }
        catch { return false; }
    }

    public bool SetAutostart(bool enable)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (enable && Environment.ProcessPath is { } exe)
                k.SetValue(ValueName, $"\"{exe}\" --minimized");
            else
                k.DeleteValue(ValueName, false);
            State.AutostartEnabled = enable;
            Save();
            return true;
        }
        catch { return false; }
    }
}
