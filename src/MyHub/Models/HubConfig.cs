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
    public List<ModuleEntry> Modules { get; set; } = new();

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

/// <summary>A hub module the user added: a project folder containing a manifest.json (hub contract v1).</summary>
public class ModuleEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>Port reused between launches so the module's page keeps its saved settings (localStorage is per origin).</summary>
    public int? Port { get; set; }
    /// <summary>SHA-256 of the manifest the user approved. If the manifest changes, MyHub asks again before running it.</summary>
    public string ApprovedHash { get; set; } = "";
    public bool AutoStart { get; set; }
}

public class WidgetConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = "";
    public string Size { get; set; } = "Small";
    public Dictionary<string, string> Settings { get; set; } = new();
}
