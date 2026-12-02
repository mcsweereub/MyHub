using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using MyHub.Models;

namespace MyHub.Services;

public static class ConfigService
{
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("MYHUB_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyHub");

    public static string FilePath => Path.Combine(DataDir, "config.json");

    public static HubConfig Current { get; private set; } = new();

    /// <summary>Raised whenever the app list (or launch stats) change.</summary>
    public static event Action? AppsChanged;

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    static DispatcherTimer? _saveTimer;

    public static bool IsLoaded { get; private set; }

    public static void Load()
    {
        IsLoaded = true;
        try
        {
            if (File.Exists(FilePath))
            {
                Current = Parse(File.ReadAllText(FilePath)) ?? Defaults.Create();
                return;
            }
        }
        catch
        {
            try { File.Copy(FilePath, Path.Combine(DataDir, "config.broken.json"), true); } catch { }
        }
        Current = Defaults.Create();
        Save();
    }

    public static HubConfig? Parse(string json)
    {
        var cfg = JsonSerializer.Deserialize<HubConfig>(json, Options);
        if (cfg == null) return null;
        cfg.Theme ??= ThemePresets.All[0].Clone();
        cfg.Apps ??= new();
        cfg.Widgets ??= new();
        cfg.CustomThemes ??= new();
        foreach (var w in cfg.Widgets) w.Settings ??= new();
        return cfg;
    }

    public static void Save()
    {
        _saveTimer?.Stop();
        try
        {
            Directory.CreateDirectory(DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Options));
            File.Move(tmp, FilePath, true);
        }
        catch { /* never crash the UI because of a save */ }
    }

    /// <summary>Debounced save for rapid changes (typing, sliders).</summary>
    public static void SaveSoon()
    {
        if (_saveTimer == null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _saveTimer.Tick += (_, _) => Save();
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public static void NotifyAppsChanged()
    {
        Save();
        AppsChanged?.Invoke();
    }

    public static void Replace(HubConfig cfg)
    {
        Current = cfg;
        Save();
    }
}
