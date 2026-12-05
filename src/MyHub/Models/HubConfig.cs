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
    public ClaudeSettings Claude { get; set; } = new();
    public NotificationSettings Notifications { get; set; } = new();
    public BackupSettings Backup { get; set; } = new();
    /// <summary>Stop a running module after this many minutes without use (0 = never). Modules set to start with MyHub are kept running.</summary>
    public int ModuleIdleStopMinutes { get; set; }

    public bool MinimizeOnLaunch { get; set; }
    public bool HotkeyEnabled { get; set; } = true;
    public string StartPage { get; set; } = "Dashboard";
    /// <summary>Dashboard grid width in cells; widgets scale with the window instead of reflowing.</summary>
    public int DashboardColumns { get; set; } = 5;
    /// <summary>Largest scale widgets grow to on big windows (1 = their design size).</summary>
    public double DashboardMaxScale { get; set; } = 1.25;
    /// <summary>Empty space either side of the dashboard widgets, as a fraction of the page width (0–0.3).</summary>
    public double DashboardSideSpace { get; set; }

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


/// <summary>The built-in Claude Code chat (runs your own Claude Code login; no API key).</summary>
public class ClaudeSettings
{
    /// <summary>claude.exe to run; empty = find it automatically.</summary>
    public string ExePath { get; set; } = "";
    /// <summary>Folder the chat starts in (Claude reads its CLAUDE.md); empty = C:\Code.</summary>
    public string WorkingFolder { get; set; } = "";
    /// <summary>Continue the previous conversation when the chat starts.</summary>
    public bool ContinueLast { get; set; } = true;
    /// <summary>Model for the chat (a Claude model id); empty = Claude Code's own default.</summary>
    public string Model { get; set; } = "";
    /// <summary>
    /// Model given to each module (by module id). The chat switches to it when you pick that module, and the
    /// module's backend gets it as HUB_CLAUDE_MODEL for its own AI features. Missing = the chat model in the
    /// chat, and the module's own setting in the module.
    /// </summary>
    public Dictionary<string, string> ModuleModels { get; set; } = new();
    /// <summary>Your own one-click prompts on the Claude page; null = the starter set.</summary>
    public List<SavedPrompt>? SavedPrompts { get; set; }
}

public class SavedPrompt
{
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Module to work on when it's sent (the chat switches to that module's model); empty = the whole hub.</summary>
    public string Module { get; set; } = "";
}

public class NotificationSettings
{
    /// <summary>Also pop up Windows notifications (the feed in MyHub always collects them).</summary>
    public bool WindowsPopups { get; set; } = true;
    /// <summary>Modules whose alerts go to the feed only, without a pop-up (e.g. ones that already show their own).</summary>
    public List<string> QuietModules { get; set; } = new() { "dealer" }; // Dealer shows its own Windows notifications
}

public class BackupSettings
{
    /// <summary>off, 6h, daily, 3d or weekly.</summary>
    public string Frequency { get; set; } = "daily";
    /// <summary>How many automatic backups to keep (older ones are deleted).</summary>
    public int Keep { get; set; } = 7;
    /// <summary>Where backups go; empty = the "backups" folder next to the settings.</summary>
    public string Folder { get; set; } = "";
    /// <summary>Also copy each module's data folder (.&lt;id&gt;_data in its project), skipping very large files.</summary>
    public bool IncludeModuleData { get; set; } = true;
    public DateTime? LastBackup { get; set; }
    public string? LastError { get; set; }
}