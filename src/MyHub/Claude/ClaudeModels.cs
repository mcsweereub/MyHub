using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MyHub.Helpers;
using MyHub.Modules;
using MyHub.Services;

namespace MyHub.Claude;

/// <summary>
/// Which Claude model the chat uses, and which model each module is given. A module's model is used by the
/// chat while you're working on that module, and passed to the module's backend as HUB_CLAUDE_MODEL.
/// </summary>
public static partial class ClaudeModels
{
    public const string EnvVar = "HUB_CLAUDE_MODEL";

    public sealed record Choice(string Id, string Label);

    public static readonly IReadOnlyList<Choice> All =
    [
        new("claude-fable-5-2", "Fable 5.2"),
        new("claude-opus-5-5", "Opus 5.5"),
        new("claude-sonnet-5-5", "Sonnet 5.5"),
        new("claude-haiku-5-5", "Haiku 5.5"),
    ];

    /// <summary>Raised after any model choice changes.</summary>
    public static event Action? Changed;

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,100}$")]
    private static partial Regex IdRx();

    /// <summary>Safe to pass on a command line and to type after /model (no spaces or control characters).</summary>
    public static bool IsValid(string? id) => !string.IsNullOrEmpty(id) && IdRx().IsMatch(id);

    public static string Label(string? id) =>
        string.IsNullOrEmpty(id) ? "Default" : All.FirstOrDefault(c => c.Id == id)?.Label ?? id;

    /// <summary>The chat's own model; empty = Claude Code's default.</summary>
    public static string Chat => IsValid(ConfigService.Current.Claude.Model) ? ConfigService.Current.Claude.Model : "";

    /// <summary>The model given to a module, or null if it has none.</summary>
    public static string? ForModule(string? moduleId) =>
        moduleId != null && ConfigService.Current.Claude.ModuleModels.TryGetValue(moduleId, out var m) && IsValid(m) ? m : null;

    /// <summary>What the chat should run while you work on a module (null = the whole hub).</summary>
    public static string ChatFor(string? moduleId) => ForModule(moduleId) ?? Chat;

    public static void SetChat(string id)
    {
        ConfigService.Current.Claude.Model = IsValid(id) ? id : "";
        ConfigService.Save();
        Changed?.Invoke();
    }

    /// <summary>Gives a module a model (empty = none) and restarts it if it's running, so its AI features use it.</summary>
    public static void SetModule(string moduleId, string id)
    {
        var map = ConfigService.Current.Claude.ModuleModels;
        if (IsValid(id)) map[moduleId] = id; else map.Remove(moduleId);
        ConfigService.Save();
        Changed?.Invoke();
        if (ModuleManager.Find(moduleId) is { State: ModuleState.Running } host && host.StartedModel != ForModule(moduleId))
            _ = host.RestartAsync(m => ModuleManager.Approve(Application.Current?.MainWindow, m, changed: true));
    }
}

/// <summary>A small button showing the current model that opens a menu of models.</summary>
public sealed class ModelPicker : Button
{
    readonly Func<string> _get;
    readonly Action<string> _set;
    readonly Func<string> _emptyLabel;
    readonly Func<string?>? _menuTitle;
    readonly TextBlock _label;

    /// <param name="get">The current model id ("" = none chosen).</param>
    /// <param name="emptyLabel">What "" is called, e.g. "Claude Code default" or "Its own setting".</param>
    /// <param name="menuTitle">Optional heading shown at the top of the menu.</param>
    public ModelPicker(Func<string> get, Action<string> set, Func<string> emptyLabel, Func<string?>? menuTitle = null)
    {
        _get = get;
        _set = set;
        _emptyLabel = emptyLabel;
        _menuTitle = menuTitle;
        this.Styled("GhostButton");
        Padding = new Thickness(10, 5, 8, 5);
        VerticalAlignment = VerticalAlignment.Center;
        _label = Ui.Text("", 12.5);
        _label.VerticalAlignment = VerticalAlignment.Center;
        var chevron = Ui.Glyph("", 9, "SubTextBrush");
        chevron.Margin = new Thickness(8, 1, 0, 0);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Ui.Glyph("", 12, "AccentBrush");
        icon.Margin = new Thickness(0, 0, 8, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(icon);
        row.Children.Add(_label);
        row.Children.Add(chevron);
        Content = row;
        Click += (_, _) => Open();
        Refresh();
    }

    public void Refresh()
    {
        var id = _get();
        _label.Text = string.IsNullOrEmpty(id) ? _emptyLabel() : ClaudeModels.Label(id);
    }

    void Open()
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.Bottom };
        if (_menuTitle?.Invoke() is { } title)
        {
            menu.Items.Add(new MenuItem { Header = title, IsEnabled = false });
            menu.Items.Add(new Separator());
        }
        var current = _get();
        menu.Items.Add(Ui.Item(_emptyLabel(), () => Pick(""), current == ""));
        foreach (var c in ClaudeModels.All) menu.Items.Add(Ui.Item(c.Label, () => Pick(c.Id), current == c.Id));
        menu.IsOpen = true;
    }

    void Pick(string id)
    {
        _set(id);
        Refresh();
    }
}
