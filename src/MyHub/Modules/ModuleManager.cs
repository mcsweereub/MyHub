using System.IO;
using System.Windows;
using MyHub.Helpers;
using MyHub.Models;
using MyHub.Services;

namespace MyHub.Modules;

/// <summary>Keeps one ModuleHost per configured module and handles adding, approving and removing modules.</summary>
public static class ModuleManager
{
    static readonly Dictionary<string, ModuleHost> Hosts = new();

    public static string LogDir => Path.Combine(ConfigService.LocalDataDir, "logs");

    /// <summary>Raised when modules are added or removed.</summary>
    public static event Action? ModulesChanged;

    public static IReadOnlyList<ModuleHost> All => ConfigService.Current.Modules.Select(Get).ToList();

    public static ModuleHost Get(ModuleEntry e)
    {
        if (!Hosts.TryGetValue(e.Id, out var h) || h.Entry != e)
        {
            h?.Stop();
            h = new ModuleHost(e);
            Hosts[e.Id] = h;
        }
        return h;
    }

    public static ModuleHost? Find(string id) =>
        ConfigService.Current.Modules.FirstOrDefault(m => m.Id == id) is { } e ? Get(e) : null;

    public static HashSet<int> PortsInUse() =>
        Hosts.Values.Where(h => h.State is ModuleState.Starting or ModuleState.Running).Select(h => h.Port).ToHashSet();

    /// <summary>Starts a module, asking for approval if its manifest changed since it was approved.</summary>
    public static Task StartAsync(ModuleHost host, Window? owner) => host.StartAsync(m => Approve(owner, m, changed: true));

    public static bool Approve(Window? owner, ModuleManifest m, bool changed)
    {
        var what = $"Whenever {m.Name} is opened, MyHub will run this program with your Windows account's access:\n\n" +
                   $"{m.CommandDisplay}\n\nin {m.ProjectFolder}\n\n" +
                   "Only approve modules from projects you trust.";
        return changed
            ? HubDialog.Confirm(owner, $"{m.Name} has changed", "Its manifest.json is different from the version you approved.\n\n" + what, "Run it")
            : HubDialog.Confirm(owner, $"Add {m.Name}?", what, "Add module");
    }

    /// <summary>Lets the user pick a module folder, validates its manifest and asks for approval.</summary>
    public static ModuleEntry? AddInteractive(Window? owner)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a module folder (it must contain manifest.json)" };
        if (dlg.ShowDialog(owner) != true) return null;
        var (entry, error) = AddFromFolder(owner, dlg.FolderName);
        if (error != null) HubDialog.Alert(owner, "That folder can't be used as a module", error);
        return entry;
    }

    /// <summary>
    /// Validates a module folder and asks the user to approve it (always a dialog: nothing is added
    /// without the user's say-so, including when Claude asks). Returns the entry, or why not.
    /// </summary>
    public static (ModuleEntry? Entry, string? Error) AddFromFolder(Window? owner, string folder)
    {
        ModuleManifest m;
        try { m = ModuleManifest.Load(folder); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return (null, ex.Message);
        }

        if (ConfigService.Current.Modules.Any(e => e.Id == m.Id))
            return (null, $"A module with the id \"{m.Id}\" is already in MyHub.");
        if (!Approve(owner, m, changed: false)) return (null, "You chose not to add it.");

        var entry = new ModuleEntry { Id = m.Id, Name = m.Name, Icon = m.Icon, Folder = m.ModuleFolder, ApprovedHash = m.Hash };
        ConfigService.Current.Modules.Add(entry);
        ConfigService.Save();
        ModulesChanged?.Invoke();
        return (entry, null);
    }

    public static void Remove(ModuleEntry entry)
    {
        if (Hosts.Remove(entry.Id, out var h)) h.Stop();
        ConfigService.Current.Modules.Remove(entry);
        ConfigService.Save();
        ModulesChanged?.Invoke();
    }

    /// <summary>Moves a module up (-1) or down (+1) in the list; the sidebar and every module list follow this order.</summary>
    public static void Move(ModuleEntry entry, int by)
    {
        var list = ConfigService.Current.Modules;
        int i = list.IndexOf(entry), j = i + by;
        if (i < 0 || j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        ConfigService.Save();
        ModulesChanged?.Invoke();
    }

    public static void StopAll()
    {
        foreach (var h in Hosts.Values) h.Stop();
    }

    /// <summary>After restoring a backup: stop everything and rebuild from the new config.</summary>
    public static void Reload()
    {
        StopAll();
        Hosts.Clear();
        ModulesChanged?.Invoke();
    }

    /// <summary>Starts modules marked "start with MyHub" (one after another, so they don't compete), and starts the idle watch.</summary>
    public static async void AutoStart(Window? owner)
    {
        StartIdleWatch();
        foreach (var e in ConfigService.Current.Modules.Where(e => e.AutoStart).ToList())
            await StartAsync(Get(e), owner);
    }

    // ---------- stopping modules nobody is using ----------

    static readonly HashSet<ModuleHost> Showing = new();
    static System.Windows.Threading.DispatcherTimer? _idleTimer;

    /// <summary>Called by a module's page as it's shown or hidden: a module on screen counts as in use.</summary>
    public static void SetShowing(ModuleHost host, bool showing)
    {
        if (showing) Showing.Add(host); else Showing.Remove(host);
        host.Touch();
    }

    public static bool IsShowing(ModuleHost host) => Showing.Contains(host);

    static void StartIdleWatch()
    {
        if (_idleTimer != null) return;
        _idleTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _idleTimer.Tick += (_, _) => StopIdle();
        _idleTimer.Start();
    }

    static void StopIdle()
    {
        int minutes = ConfigService.Current.ModuleIdleStopMinutes;
        var window = Application.Current?.MainWindow;
        bool windowShowing = window is { IsVisible: true, WindowState: not WindowState.Minimized };
        foreach (var h in Hosts.Values.ToList())
        {
            if (h.State != ModuleState.Running) continue;
            if (Showing.Contains(h) && windowShowing) { h.Touch(); continue; }
            if (minutes <= 0 || h.Entry.AutoStart) continue;
            if (DateTime.Now - h.LastUsed >= TimeSpan.FromMinutes(minutes))
                h.Stop($"Stopped after {minutes} minutes without use, to free memory. It starts again when you open it.");
        }
    }

    public static string Glyph(string? icon) => icon switch
    {
        "network" or "globe" or "web" => "",
        "chart" or "stats" => "",
        "code" => "",
        "folder" => "",
        "shield" or "security" => "",
        "lock" or "privacy" => "",
        _ => "",
    };
}
