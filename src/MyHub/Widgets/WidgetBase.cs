using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MyHub.Models;
using MyHub.Services;

namespace MyHub.Widgets;

public record WidgetSize(string Key, string Label, int Cols, int Rows)
{
    public static readonly IReadOnlyList<WidgetSize> All = new[]
    {
        new WidgetSize("Small", "Small (1×1)", 1, 1),
        new WidgetSize("Wide", "Wide (2×1)", 2, 1),
        new WidgetSize("Tall", "Tall (1×2)", 1, 2),
        new WidgetSize("Large", "Large (2×2)", 2, 2),
        new WidgetSize("XWide", "Extra wide (3×1)", 3, 1),
    };

    public static WidgetSize Of(string key) => All.FirstOrDefault(s => s.Key == key) ?? All[0];
}

/// <summary>Base class for dashboard mini-apps. Widgets store their state in Config.Settings.</summary>
public abstract class WidgetBase : UserControl
{
    public WidgetConfig Config { get; set; } = null!;

    /// <summary>Whether the frame shows the widget's icon and title in its header.</summary>
    public virtual bool ShowTitle => true;

    public WidgetSize Size => WidgetSize.Of(Config.Size);
    public bool IsCompact => Size.Cols == 1 && Size.Rows == 1;

    /// <summary>Build the UI. Called once after Config is assigned.</summary>
    public abstract void Initialize();

    /// <summary>Called after the user changes the widget's size.</summary>
    public virtual void OnSizeChanged() { }

    /// <summary>Stop timers and unsubscribe from events.</summary>
    public virtual void Dispose() { }

    /// <summary>Widget-specific items for the options menu.</summary>
    public virtual IEnumerable<FrameworkElement> GetMenuItems() => Array.Empty<FrameworkElement>();

    protected string Get(string key, string fallback = "") =>
        Config.Settings.TryGetValue(key, out var v) ? v : fallback;

    protected bool GetBool(string key, bool fallback = false) =>
        Config.Settings.TryGetValue(key, out var v) ? v == "true" : fallback;

    protected void Set(string key, string value, bool soon = false)
    {
        Config.Settings[key] = value;
        if (soon) ConfigService.SaveSoon(); else ConfigService.Save();
    }

    protected void SetBool(string key, bool value) => Set(key, value ? "true" : "false");

    protected Window? Owner => Helpers.Ui.OwnerOf(this);

    // ------------------------------------------------------------ cache
    // Downloaded data (forecasts, rates, photos) is cached per widget so it shows immediately on the
    // next start, and while offline. It lives in %LOCALAPPDATA% (not the roaming config, not backups).

    static string CacheDir => Path.Combine(ConfigService.LocalDataDir, "widget-cache");

    /// <summary>Path of a cache file for this widget, or null if the id is unusable as a file name.</summary>
    protected string? CachePath(string name)
    {
        if (!Regex.IsMatch(Config.Id, "^[A-Za-z0-9-]{1,64}$") || !Regex.IsMatch(name, @"^[a-z0-9-]{1,32}\.[a-z]{2,4}$")) return null;
        return Path.Combine(CacheDir, $"{Config.Id}.{name}");
    }

    protected string? ReadCache(string name = "data.json")
    {
        try { return CachePath(name) is { } p && File.Exists(p) && new FileInfo(p).Length < 4_000_000 ? File.ReadAllText(p) : null; }
        catch { return null; }
    }

    protected void WriteCache(string text, string name = "data.json")
    {
        try
        {
            if (CachePath(name) is not { } p) return;
            Directory.CreateDirectory(CacheDir);
            File.WriteAllText(p + ".tmp", text);
            File.Move(p + ".tmp", p, true);
        }
        catch { }
    }

    /// <summary>Deletes this widget's cached files (when the widget is removed).</summary>
    public void DeleteCache()
    {
        try
        {
            if (CachePath("x.json") == null || !Directory.Exists(CacheDir)) return;
            foreach (var f in Directory.GetFiles(CacheDir, Config.Id + ".*")) File.Delete(f);
        }
        catch { }
    }

    // ------------------------------------------------------------ card background

    /// <summary>A picture the frame shows behind the whole card (with a scrim so text stays readable).</summary>
    public ImageSource? CardImage { get; private set; }
    public event Action? CardImageChanged;

    protected void SetCardImage(ImageSource? image)
    {
        CardImage = image;
        CardImageChanged?.Invoke();
    }
}
