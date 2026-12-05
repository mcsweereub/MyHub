using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using MyHub.Models;

namespace MyHub.Services;

public static class ConfigService
{
#if DEBUG
    // Debug builds can point at a scratch folder for testing. Release builds always use %APPDATA%.
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("MYHUB_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyHub");
#else
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyHub");
#endif

    public static string FilePath => Path.Combine(DataDir, "config.json");

    /// <summary>Machine-local data (module logs, embedded browser profile): %LOCALAPPDATA%\MyHub.</summary>
    public static string LocalDataDir { get; } =
#if DEBUG
        Environment.GetEnvironmentVariable("MYHUB_DATA") is { Length: > 0 } scratch ? Path.Combine(scratch, "local") :
#endif
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyHub");

    public static HubConfig Current { get; private set; } = new();

    /// <summary>Raised whenever the app list (or launch stats) change.</summary>
    public static event Action? AppsChanged;

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    static DispatcherTimer? _saveTimer;

    public static bool IsLoaded { get; private set; }

    /// <summary>Real configs are a few KB; anything bigger than this is refused rather than parsed.</summary>
    public const long MaxConfigBytes = 10 * 1024 * 1024;

    public static void Load()
    {
        IsLoaded = true;
        try
        {
            if (File.Exists(FilePath))
            {
                if (new FileInfo(FilePath).Length > MaxConfigBytes) throw new InvalidDataException("Config too large");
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
        cfg.Modules ??= new();
        cfg.Claude ??= new();
        cfg.Notifications ??= new();
        cfg.Notifications.QuietModules ??= new();
        cfg.Backup ??= new();
        cfg.Backup.Keep = Math.Clamp(cfg.Backup.Keep, 1, 100);
        cfg.ModuleIdleStopMinutes = Math.Clamp(cfg.ModuleIdleStopMinutes, 0, 24 * 60);
        cfg.DashboardColumns = Math.Clamp(cfg.DashboardColumns, 2, 10);
        cfg.DashboardSideSpace = double.IsFinite(cfg.DashboardSideSpace) ? Math.Clamp(cfg.DashboardSideSpace, 0, 0.3) : 0;
        cfg.DashboardMaxScale = double.IsFinite(cfg.DashboardMaxScale) ? Math.Clamp(cfg.DashboardMaxScale, 0.8, 2.2) : 1.25;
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
