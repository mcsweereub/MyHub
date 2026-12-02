using System.Text.Json.Serialization;

namespace MyHub.Models;

public class HubConfig
{
    public int Version { get; set; } = 1;
    public string DisplayName { get; set; } = "";
    public ThemeSettings Theme { get; set; } = ThemePresets.All[0].Clone();
    public List<ThemeSettings> CustomThemes { get; set; } = new();
    public List<AppEntry> Apps { get; set; } = new();
    public List<WidgetConfig> Widgets { get; set; } = new();

    public bool MinimizeOnLaunch { get; set; }
    public bool HotkeyEnabled { get; set; } = true;
    public string StartPage { get; set; } = "Dashboard";

    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }
}

public class AppEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Program, shortcut, file, folder, URL or shell:AppsFolder\... id.</summary>
    public string Path { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
    public string Category { get; set; } = "General";
    public string? IconPath { get; set; }
    public bool RunAsAdmin { get; set; }
    public bool Favourite { get; set; }
    public int LaunchCount { get; set; }
    public DateTime? LastLaunched { get; set; }

    [JsonIgnore]
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();

    public AppEntry Clone() => (AppEntry)MemberwiseClone();
}

public class WidgetConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = "";
    public string Size { get; set; } = "Small";
    public Dictionary<string, string> Settings { get; set; } = new();
}
