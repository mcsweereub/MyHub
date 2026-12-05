using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MyHub.Claude;
using MyHub.Helpers;
using MyHub.Interop;
using MyHub.Models;
using MyHub.Modules;
using MyHub.Services;

namespace MyHub.Views.Pages;

/// <summary>
/// Your own Claude Code (signed in with your Claude account) running inside MyHub. The real CLI runs
/// in a pseudo console and is drawn by xterm.js, themed to look like a chat card. A composer
/// underneath takes multi-line messages and file attachments (bank statements and so on), and Claude
/// reaches MyHub's modules through the "myhub" MCP tools.
/// </summary>
public sealed class ClaudeView : UserControl
{
    const string Origin = "https://myhub-chat.local/";
    static Task<CoreWebView2Environment>? _environment;

    readonly Border _card;
    readonly Grid _cardBody = new();
    readonly StackPanel _overlay = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
    readonly TextBlock _overlayTitle, _overlayText, _status;
    readonly Button _overlayButton;
    readonly TextBox _input;
    readonly TextBlock _placeholder;
    readonly WrapPanel _attachments = new();
    readonly List<string> _files = new();
    readonly Button _interrupt;
    readonly DispatcherTimer _flush;
    readonly StringBuilder _pending = new();
    readonly object _gate = new();

    readonly ModelPicker _modelPicker;
    readonly TextBlock _moduleLabel;

    WebView2? _web;
    bool _pageReady, _initialising;
    /// <summary>The module you're working on (null = the whole hub): the chat uses the model given to it.</summary>
    string? _workingOn;
    /// <summary>The model the running session was started with or last switched to ("" = default).</summary>
    string _sessionModel = "";
    PseudoConsole? _session;
    short _cols = 100, _rows = 30;
    DateTime _startedAt;
    Action? _overlayAction;

    public ClaudeView()
    {
        // Header
        var header = new DockPanel { Margin = new Thickness(24, 14, 16, 12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        _interrupt = Ui.IconButton("\uE71A", "Stop Claude's current reply (Esc)", () => _session?.Write("\x1b"));
        buttons.Children.Add(_interrupt);
        buttons.Children.Add(Ui.IconButton("\uE710", "New conversation", () => Restart(continueLast: false)));
        buttons.Children.Add(Ui.IconButton("\uE72C", "Restart Claude Code (continues the last conversation)", () => Restart(continueLast: true)));
        buttons.Children.Add(Ui.IconButton("\uE838", "Open working folder", () =>
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { ClaudeCode.WorkingFolder } })));
        header.Children.Add(buttons);

        // Module and model pickers
        var pickers = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(pickers, Dock.Right);
        _moduleLabel = Ui.Text("", 12.5);
        var moduleRow = new StackPanel { Orientation = Orientation.Horizontal };
        var moduleIcon = Ui.Glyph("", 12, "AccentBrush");
        moduleIcon.Margin = new Thickness(0, 0, 8, 0);
        moduleIcon.VerticalAlignment = VerticalAlignment.Center;
        _moduleLabel.VerticalAlignment = VerticalAlignment.Center;
        var moduleChevron = Ui.Glyph("", 9, "SubTextBrush");
        moduleChevron.Margin = new Thickness(8, 1, 0, 0);
        moduleChevron.VerticalAlignment = VerticalAlignment.Center;
        moduleRow.Children.Add(moduleIcon);
        moduleRow.Children.Add(_moduleLabel);
        moduleRow.Children.Add(moduleChevron);
        var modulePicker = new Button
        {
            Content = moduleRow, Padding = new Thickness(10, 5, 8, 5), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "What you're working on. Claude switches to the model you gave that module.",
        };
        modulePicker.Styled("GhostButton");
        modulePicker.Click += (_, _) => OpenModuleMenu(modulePicker);
        _modelPicker = new ModelPicker(
            () => _workingOn != null ? ClaudeModels.ForModule(_workingOn) ?? "" : ClaudeModels.Chat,
            id => { if (_workingOn != null) ClaudeModels.SetModule(_workingOn, id); else ClaudeModels.SetChat(id); },
            () => _workingOn != null ? $"Same as chat ({ClaudeModels.Label(ClaudeModels.Chat)})" : "Claude Code default",
            () => _workingOn != null ? $"Model for {ModuleName(_workingOn)}" : "Model for the chat")
        { ToolTip = "Switch Claude's model" };
        pickers.Children.Add(modulePicker);
        pickers.Children.Add(_modelPicker);
        header.Children.Add(pickers);
        RefreshModuleLabel();

        var icon = Ui.Glyph("\uE8BD", 16, "AccentBrush");
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 12, 0);
        header.Children.Add(icon);
        var title = Ui.Text("Claude", 18, weight: FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        _status = Ui.Text("", 12.5, "SubTextBrush");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(14, 2, 0, 0);
        header.Children.Add(_status);

        // Overlay (nothing can be drawn over a WebView2, so the browser is hidden while this shows)
        _overlayTitle = Ui.Text("", 20, weight: FontWeights.SemiBold);
        _overlayTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _overlayText = Ui.Text("", 13.5, "SubTextBrush");
        _overlayText.TextWrapping = TextWrapping.Wrap;
        _overlayText.TextTrimming = TextTrimming.None;
        _overlayText.TextAlignment = TextAlignment.Center;
        _overlayText.Margin = new Thickness(0, 10, 0, 0);
        _overlayButton = new Button { MinWidth = 120, Margin = new Thickness(0, 18, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        _overlayButton.Styled("AccentButton");
        _overlayButton.Click += (_, _) => _overlayAction?.Invoke();
        _overlay.Children.Add(_overlayTitle);
        _overlay.Children.Add(_overlayText);
        _overlay.Children.Add(_overlayButton);
        _cardBody.Children.Add(_overlay);

        // The terminal card
        _card = new Border { Margin = new Thickness(24, 0, 24, 12), ClipToBounds = true, Child = _cardBody, BorderThickness = new Thickness(1) };
        _card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        _card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        _card.SetResourceReference(Border.CornerRadiusProperty, "Radius");

        // Quick actions and your saved prompts
        var actions = _actions;
        actions.Margin = new Thickness(24, 0, 24, 8);
        BuildActions();

        // Composer
        _input = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 22, MaxHeight = 160, FontSize = 14,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalAlignment = VerticalAlignment.Center,
        };
        _input.Styled("BareTextBox");
        _input.SetResourceReference(TextBox.ForegroundProperty, "TextBrush");
        _input.SetResourceReference(TextBox.CaretBrushProperty, "TextBrush");
        _input.PreviewKeyDown += InputKeyDown;
        _placeholder = Ui.Text("Message Claude…  (Enter to send, Shift+Enter for a new line, drop files to attach)", 14, "SubTextBrush");
        _placeholder.IsHitTestVisible = false;
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        _placeholder.Margin = new Thickness(2, 0, 0, 0);
        _input.TextChanged += (_, _) => _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var inputGrid = new Grid();
        inputGrid.Children.Add(_placeholder);
        inputGrid.Children.Add(_input);

        var attach = Ui.IconButton("\uE723", "Attach files", PickFiles);
        attach.VerticalAlignment = VerticalAlignment.Bottom;
        var mic = Ui.IconButton("\uE720", "Dictate (Windows voice typing, Win+H). Click again to stop.", () => StartDictation());
        mic.VerticalAlignment = VerticalAlignment.Bottom;
        mic.Margin = new Thickness(0, 0, 0, 1);
        // No padding: the button's default padding left too little room and clipped the arrow's tip.
        var arrow = Ui.Glyph("\uE724", 14, "OnAccentBrush");
        arrow.HorizontalAlignment = HorizontalAlignment.Center;
        arrow.VerticalAlignment = VerticalAlignment.Center;
        var send = new Button
        {
            Content = arrow, ToolTip = "Send (Enter)", Width = 38, Height = 34, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 0),
        };
        send.Styled("AccentButton");
        send.Click += (_, _) => SendComposer();

        var composerRow = new DockPanel();
        DockPanel.SetDock(attach, Dock.Left);
        DockPanel.SetDock(send, Dock.Right);
        DockPanel.SetDock(mic, Dock.Right);
        composerRow.Children.Add(attach);
        composerRow.Children.Add(send);
        composerRow.Children.Add(mic);
        inputGrid.Margin = new Thickness(6, 0, 4, 0);
        composerRow.Children.Add(inputGrid);

        var composerStack = new StackPanel();
        _attachments.Visibility = Visibility.Collapsed;
        _attachments.Margin = new Thickness(4, 0, 0, 6);
        composerStack.Children.Add(_attachments);
        composerStack.Children.Add(composerRow);

        var composer = new Border { Margin = new Thickness(24, 0, 24, 18), Padding = new Thickness(8, 8, 8, 8), BorderThickness = new Thickness(1), Child = composerStack, AllowDrop = true };
        composer.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        composer.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        composer.SetResourceReference(Border.CornerRadiusProperty, "Radius");
        composer.PreviewDragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        composer.PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths);
            e.Handled = true;
        };
        _input.AllowDrop = true;
        _input.PreviewDragOver += (_, e) => { e.Effects = DragDropEffects.Copy; e.Handled = true; };
        _input.PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths);
            e.Handled = true;
        };

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(composer, Dock.Bottom);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(composer);
        root.Children.Add(actions);
        root.Children.Add(_card);
        Content = root;

        _flush = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
        _flush.Tick += (_, _) => Flush();
        ThemeService.ThemeChanged += () => Dispatcher.BeginInvoke(SendTheme);
        ClaudeModels.Changed += () => Dispatcher.BeginInvoke(() => { _modelPicker.Refresh(); ApplyModel(); });
        ModuleManager.ModulesChanged += () => Dispatcher.BeginInvoke(() =>
        {
            if (_workingOn != null && ConfigService.Current.Modules.All(m => m.Id != _workingOn)) { _workingOn = null; ApplyModel(); }
            RefreshModuleLabel();
            BuildActions();
        });
        Application.Current.Exit += (_, _) => _session?.Dispose();
        UpdateStatus();
    }

    readonly WrapPanel _actions = new();

    static readonly List<SavedPrompt> StarterPrompts = new()
    {
        new() { Name = "Summarise my spending this month", Module = "finigan",
                Text = "Using Finigan through the myhub tools, summarise my spending this month by category and point out anything unusual." },
        new() { Name = "What habits did I miss?", Module = "momentum",
                Text = "Using Momentum through the myhub tools, which of my habits did I miss or fall behind on this week? Keep it short and encouraging." },
        new() { Name = "What can you do in MyHub?",
                Text = "What can you do in MyHub? List the modules and apps you can reach and give me a few ideas." },
    };

    static List<SavedPrompt> Prompts => ConfigService.Current.Claude.SavedPrompts ??= StarterPrompts.Select(p => new SavedPrompt { Name = p.Name, Text = p.Text, Module = p.Module }).ToList();

    void BuildActions()
    {
        _actions.Children.Clear();
        _actions.Children.Add(ActionChip("", "Import a bank statement to Finigan", ImportStatement));
        if (Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "skills", "momentum")))
            _actions.Children.Add(ActionChip("", "Log habits by voice", () => StartDictation("Habit update: ")));
        foreach (var p in Prompts.ToList())
        {
            var prompt = p;
            var chip = ActionChip("", p.Name, () => SendSaved(prompt));
            chip.ToolTip = (p.Module.Length > 0 ? $"Works on {ModuleName(p.Module)}. " : "") + "Right-click to edit, move or delete.\n\n" + p.Text;
            var menu = new ContextMenu();
            menu.Items.Add(Ui.Item("Edit…", () => EditPrompt(prompt)));
            menu.Items.Add(Ui.Item("Move left", () => MovePrompt(prompt, -1)));
            menu.Items.Add(Ui.Item("Move right", () => MovePrompt(prompt, +1)));
            menu.Items.Add(Ui.Item("Delete", () => { Prompts.Remove(prompt); ConfigService.Save(); BuildActions(); }));
            chip.ContextMenu = menu;
            _actions.Children.Add(chip);
        }
        var add = ActionChip("", "Save a prompt", () => EditPrompt(null));
        add.ToolTip = "Make a one-click button for something you ask often";
        _actions.Children.Add(add);
    }

    void MovePrompt(SavedPrompt p, int by)
    {
        var list = Prompts;
        int i = list.IndexOf(p), j = i + by;
        if (i < 0 || j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        ConfigService.Save();
        BuildActions();
    }

    async void SendSaved(SavedPrompt p)
    {
        string? module = p.Module.Length > 0 && ConfigService.Current.Modules.Any(m => m.Id == p.Module) ? p.Module : null;
        if (module != _workingOn)
        {
            SetWorkingOn(module);
            // Let the /model switch finish before the prompt is typed.
            if (_session != null) await Task.Delay(700);
        }
        Send(p.Text);
    }

    void EditPrompt(SavedPrompt? existing)
    {
        var name = new TextBox { Text = existing?.Name ?? "", Tag = "Button label, e.g. Weekly spending check", Margin = new Thickness(0, 6, 0, 0) };
        var text = new TextBox
        {
            Text = existing?.Text ?? _input.Text.Trim(), Tag = "What to ask Claude", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 90, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 0),
        };
        var module = new ComboBox { Margin = new Thickness(0, 6, 0, 0) };
        module.Items.Add(new ComboBoxItem { Content = "All of MyHub", Tag = "" });
        foreach (var m in ConfigService.Current.Modules) module.Items.Add(new ComboBoxItem { Content = m.Name, Tag = m.Id });
        module.SelectedItem = module.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == (existing?.Module ?? _workingOn ?? "")) ?? module.Items[0];

        var form = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        form.Children.Add(Ui.Text("Name", 12.5, "SubTextBrush"));
        form.Children.Add(name);
        form.Children.Add(new TextBlock { Height = 10 });
        form.Children.Add(Ui.Text("Prompt", 12.5, "SubTextBrush"));
        form.Children.Add(text);
        form.Children.Add(new TextBlock { Height = 10 });
        form.Children.Add(Ui.Text("Working on (the chat switches to this module's model)", 12.5, "SubTextBrush"));
        form.Children.Add(module);

        if (!HubDialog.Form(Window.GetWindow(this), existing == null ? "Save a prompt" : "Edit prompt", "", form, "Save",
                () => name.Text.Trim().Length > 0 && text.Text.Trim().Length > 0 ? null : "Give it a name and a prompt."))
            return;
        var p = existing ?? new SavedPrompt();
        p.Name = name.Text.Trim();
        p.Text = text.Text.Trim();
        p.Module = (module.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        if (existing == null) Prompts.Add(p);
        ConfigService.Save();
        BuildActions();
    }

    static Button ActionChip(string glyph, string text, Action onClick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var g = Ui.Glyph(glyph, 12.5, "AccentBrush");
        g.Margin = new Thickness(0, 0, 8, 0);
        g.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(g);
        row.Children.Add(Ui.Text(text, 12.5));
        var b = new Button { Content = row, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
        b.Styled("GhostButton");
        b.Click += (_, _) => onClick();
        return b;
    }

    // ---------- lifecycle ----------

    /// <summary>Called when the page is shown: sets up the terminal and starts Claude Code the first time.</summary>
    public async void Activate()
    {
        if (ClaudeCode.FindExe() == null)
        {
            ShowOverlay("Claude Code wasn't found",
                "Install Claude Code (or its VS Code extension) and sign in once, or set its location in Settings → Claude.",
                "Look again", Activate);
            return;
        }
        try
        {
            await EnsureWebView();
            if (_web == null) return;
            _overlay.Visibility = Visibility.Collapsed;
            _web.Visibility = Visibility.Visible;
            // Start in the message box; clicking the terminal still lets you answer its prompts directly.
            _ = Dispatcher.BeginInvoke(() => _input.Focus(), DispatcherPriority.Input);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            ShowOverlay("Can't show the chat", "The Microsoft Edge WebView2 Runtime is needed. " + ex.Message);
        }
    }

    void StartSession(bool continueLast)
    {
        if (_session != null) return;
        var model = ClaudeModels.ChatFor(_workingOn);
        if (ClaudeCode.BuildLaunch(continueLast, model) is not { } launch)
        {
            ShowOverlay("Claude Code wasn't found", "Set its location in Settings → Claude.", "Look again", Activate);
            return;
        }
        try
        {
            var env = ClaudeCode.CleanEnvironment();
            env["COLORTERM"] = "truecolor";
            env["TERM_PROGRAM"] = "MyHub";
            var s = PseudoConsole.Start(launch.Exe, launch.Args, ClaudeCode.WorkingFolder, env, _cols, _rows);
            _startedAt = DateTime.UtcNow;
            _sessionModel = model;
            s.Output += text => { lock (_gate) _pending.Append(text); };
            s.Exited += code => Dispatcher.BeginInvoke(() => OnExited(s, code));
            _session = s;
            _flush.Start();
            UpdateStatus();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            ShowOverlay("Claude Code didn't start", ex.Message, "Try again", () => { HideOverlay(); StartSession(continueLast); });
        }
    }

    void OnExited(PseudoConsole s, int code)
    {
        if (_session != s) return;
        Flush();
        _session = null;
        s.Dispose();
        UpdateStatus();
        // Quitting straight after starting means something's wrong: say so instead of restarting on the next key.
        if (DateTime.UtcNow - _startedAt < TimeSpan.FromSeconds(10) && code != 0)
        {
            ShowOverlay("Claude Code stopped straight away", $"It exited with code {code} as it started. Check that it runs in a normal terminal (try \"claude\" in Windows Terminal), then try again.",
                "Try again", () => { HideOverlay(); Post(new { t = "clear" }); StartSession(true); });
            return;
        }
        WriteNote(code == 0 ? "Claude Code closed. Press Enter or use ⟳ to start it again." : $"Claude Code stopped with exit code {code} (its message is above). Press Enter or use ⟳ to start it again.");
        UpdateStatus();
    }

    void Restart(bool continueLast)
    {
        var old = _session;
        _session = null;
        old?.Kill();
        old?.Dispose();
        lock (_gate) _pending.Clear();
        Post(new { t = "clear" });
        if (_pageReady) StartSession(continueLast);
        UpdateStatus();
    }

    void UpdateStatus()
    {
        _status.Text = _session != null ? $"Running in {ClaudeCode.WorkingFolder}" : "Not running";
        _interrupt.IsEnabled = _session != null;
    }

    // ---------- models ----------

    static string ModuleName(string id) => ConfigService.Current.Modules.FirstOrDefault(m => m.Id == id)?.Name ?? id;

    void RefreshModuleLabel() => _moduleLabel.Text = _workingOn == null ? "All of MyHub" : ModuleName(_workingOn);

    void OpenModuleMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Working on", IsEnabled = false });
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("All of MyHub", () => SetWorkingOn(null), _workingOn == null));
        foreach (var m in ConfigService.Current.Modules)
        {
            var id = m.Id;
            var model = ClaudeModels.ForModule(id);
            menu.Items.Add(Ui.Item(model != null ? $"{m.Name}  ·  {ClaudeModels.Label(model)}" : m.Name, () => SetWorkingOn(id), _workingOn == id));
        }
        if (ConfigService.Current.Modules.Count == 0) menu.Items.Add(new MenuItem { Header = "No modules added yet", IsEnabled = false });
        menu.IsOpen = true;
    }

    void SetWorkingOn(string? moduleId)
    {
        _workingOn = moduleId;
        RefreshModuleLabel();
        _modelPicker.Refresh();
        ApplyModel();
    }

    /// <summary>Switches the running session to the model for what you're working on (with /model), if it differs.</summary>
    void ApplyModel()
    {
        var model = ClaudeModels.ChatFor(_workingOn);
        if (_session is not { } s || model == _sessionModel) return;
        _sessionModel = model;
        // Typed rather than pasted, so Claude Code treats it as a command. Ids are validated: no control characters.
        s.Write("/model " + (model.Length > 0 ? model : "default"));
        _ = Task.Delay(120).ContinueWith(_ => s.Write("\r"));
    }

    // ---------- dictation ----------

    /// <summary>Puts the cursor in the message box and opens Windows voice typing (Win+H) there.</summary>
    async void StartDictation(string? prefix = null)
    {
        if (prefix != null && !_input.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            _input.Text = prefix + _input.Text;
        _input.Focus();
        Keyboard.Focus(_input);
        _input.CaretIndex = _input.Text.Length;
        // Let the click finish and focus settle, or voice typing opens without a text box to type into.
        await Task.Delay(80);
        Native.keybd_event(Native.VK_LWIN, 0, 0, UIntPtr.Zero);
        Native.keybd_event(Native.VK_H, 0, 0, UIntPtr.Zero);
        Native.keybd_event(Native.VK_H, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
        Native.keybd_event(Native.VK_LWIN, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    void WriteNote(string text) => Post(new { t = "o", d = $"\r\n\x1b[2m{text}\x1b[0m\r\n" });

    // ---------- browser ----------

    async Task EnsureWebView()
    {
        if (_web != null || _initialising) { while (_initialising) await Task.Delay(50); return; }
        _initialising = true;
        try
        {
            var web = new WebView2 { Visibility = Visibility.Collapsed, Margin = new Thickness(1) };
            if (TryColor("SurfaceBrush") is { } bg) web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, bg.R, bg.G, bg.B);
            _cardBody.Children.Insert(0, web);
            _environment ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(ConfigService.LocalDataDir, "WebView2"));
            await web.EnsureCoreWebView2Async(await _environment);
            var core = web.CoreWebView2;
            Lockdown(core);
            core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = Serve(core.Environment, e.Request.Uri);
            core.WebMessageReceived += OnMessage;
            _web = web;
            core.Navigate(Origin + "chat.html");
        }
        finally { _initialising = false; }
    }

    static readonly Dictionary<string, string> Types = new()
    {
        [".html"] = "text/html", [".js"] = "text/javascript", [".css"] = "text/css",
    };

    static CoreWebView2WebResourceResponse Serve(CoreWebView2Environment env, string uri)
    {
        var name = Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.AbsolutePath.TrimStart('/') : "";
        var stream = name.Length > 0 && !name.Contains('/') && !name.Contains("..")
            ? Assembly.GetExecutingAssembly().GetManifestResourceStream("claude/" + name)
            : null;
        if (stream == null) return env.CreateWebResourceResponse(null, 404, "Not Found", "");
        var type = Types.GetValueOrDefault(Path.GetExtension(name), "application/octet-stream");
        return env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}; charset=utf-8\r\nCache-Control: no-store");
    }

    void Lockdown(CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreHostObjectsAllowed = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.IsZoomControlEnabled = false;
#if !DEBUG
        s.AreDevToolsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
#endif
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(Origin)) e.Cancel = true; };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenLink(e.Uri); };
        core.PermissionRequested += (_, e) =>
            e.State = e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead && e.Uri.StartsWith(Origin)
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _pageReady = false;
            ShowOverlay("The chat view stopped working", "The embedded browser crashed. Claude Code is still running.", "Reload", () => { HideOverlay(); _web?.CoreWebView2?.Reload(); });
        });
    }

    void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin)) return;
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement; } catch (JsonException) { return; }
        switch (m.TryGetProperty("t", out var t) ? t.GetString() : null)
        {
            case "ready":
                _pageReady = true;
                SendTheme();
                if (_session == null) StartSession(ConfigService.Current.Claude.ContinueLast);
                break;
            case "i":
                var d = m.GetProperty("d").GetString() ?? "";
                if (_session == null) { if (d.Contains('\r')) { Post(new { t = "clear" }); StartSession(ConfigService.Current.Claude.ContinueLast); } }
                else _session.Write(d);
                break;
            case "r":
                _cols = (short)Math.Clamp(m.GetProperty("cols").GetInt32(), 20, 500);
                _rows = (short)Math.Clamp(m.GetProperty("rows").GetInt32(), 5, 300);
                _session?.Resize(_cols, _rows);
                break;
            case "link":
                OpenLink(m.GetProperty("url").GetString() ?? "");
                break;
        }
    }

    static void OpenLink(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") Launcher.OpenWebPage(u.AbsoluteUri);
    }

    void Post(object message)
    {
        if (!_pageReady || _web?.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message)); } catch (InvalidOperationException) { }
    }

    void Flush()
    {
        if (!_pageReady) return;
        string text;
        lock (_gate)
        {
            if (_pending.Length == 0) { if (_session == null) _flush.Stop(); return; }
            text = _pending.ToString();
            _pending.Clear();
        }
        Post(new { t = "o", d = text });
    }

    // ---------- theme ----------

    static Color? TryColor(string key) => Application.Current.Resources[key] switch
    {
        SolidColorBrush b => b.Color,
        Color c => c,
        _ => null,
    };

    static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    static string Hexa(Color c, byte a) => $"#{c.R:X2}{c.G:X2}{c.B:X2}{a:X2}";

    void SendTheme()
    {
        var bg = TryColor("SurfaceBrush") ?? Color.FromRgb(30, 30, 30);
        var fg = TryColor("TextBrush") ?? Colors.White;
        var accent = TryColor("AccentBrush") ?? Color.FromRgb(0x7c, 0x9c, 0xff);
        var sub = TryColor("SubTextBrush") ?? Colors.Gray;
        if (_web != null) _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, bg.R, bg.G, bg.B);
        bool dark = (0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B) < 140;

        // Softer ANSI colours tuned for each background, so Claude Code's diffs and highlights stay readable.
        var p = dark
            ? new[] { "#3b3f4a", "#f07178", "#a6da95", "#eed49f", "#8aadf4", "#c6a0f6", "#8bd5ca", "#cad3f5",
                      "#5b6078", "#ff8a92", "#b8f0a6", "#ffe0a8", "#a3c0ff", "#dcb8ff", "#a6eee2", "#ffffff" }
            : new[] { "#4c4f69", "#d20f39", "#2f8a1e", "#b06d00", "#1e66f5", "#8839ef", "#127f8a", "#6c6f85",
                      "#7c7f93", "#e64553", "#40a02b", "#df8e1d", "#4f86f7", "#a05df2", "#179299", "#4c4f69" };
        var theme = new Dictionary<string, string>
        {
            ["background"] = Hex(bg), ["foreground"] = Hex(fg), ["cursor"] = Hex(accent), ["cursorAccent"] = Hex(bg),
            ["selectionBackground"] = Hexa(accent, 0x55),
            ["black"] = p[0], ["red"] = p[1], ["green"] = p[2], ["yellow"] = p[3], ["blue"] = p[4], ["magenta"] = p[5], ["cyan"] = p[6], ["white"] = p[7],
            ["brightBlack"] = p[8], ["brightRed"] = p[9], ["brightGreen"] = p[10], ["brightYellow"] = p[11],
            ["brightBlue"] = p[12], ["brightMagenta"] = p[13], ["brightCyan"] = p[14], ["brightWhite"] = p[15],
        };
        Post(new { t = "theme", theme, thumb = Hexa(sub, 0x66) });
    }

    // ---------- composer ----------

    void InputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            SendComposer();
        }
        else if (e.Key == Key.Escape && _session != null)
        {
            e.Handled = true;
            _session.Write("\x1b");
        }
    }

    void SendComposer()
    {
        var text = _input.Text.Trim();
        if (_files.Count > 0)
        {
            var list = string.Join("\n", _files.Select(f => "- " + f));
            text = (text.Length > 0 ? text + "\n\n" : "Have a look at these files:\n\n") + "Attached files:\n" + list;
        }
        if (text.Length == 0) return;
        if (Send(text))
        {
            _input.Clear();
            _files.Clear();
            RefreshAttachments();
        }
    }

    /// <summary>Types a message into Claude Code as one bracketed paste, then presses Enter.</summary>
    bool Send(string text)
    {
        if (_session == null)
        {
            // Start Claude Code but keep the message: it may open with a question (trust, sign-in)
            // that the message mustn't be typed into. Send it again once the prompt is showing.
            if (_pageReady)
            {
                Post(new { t = "clear" });
                StartSession(ConfigService.Current.Claude.ContinueLast);
            }
            return false;
        }
        Type(text);
        return true;
    }

    void Type(string text)
    {
        if (_session is not { } s) return;
        var clean = text.Replace("\r\n", "\n").Replace("\x1b", "");
        s.Write("\x1b[200~" + clean + "\x1b[201~");
        // Enter separately, a beat later, so it isn't swallowed as part of the paste.
        _ = Task.Delay(60).ContinueWith(_ => s.Write("\r"));
    }

    void PickFiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Attach files for Claude", Multiselect = true };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) AddFiles(dlg.FileNames);
    }

    void AddFiles(IEnumerable<string> paths)
    {
        foreach (var p in paths)
            if ((File.Exists(p) || Directory.Exists(p)) && !PathSafety.IsRemote(p) && !_files.Contains(p, StringComparer.OrdinalIgnoreCase))
                _files.Add(Path.GetFullPath(p));
        RefreshAttachments();
        _input.Focus();
    }

    void RefreshAttachments()
    {
        _attachments.Children.Clear();
        foreach (var f in _files.ToList())
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var g = Ui.Glyph("\uE8A5", 12, "SubTextBrush");
            g.VerticalAlignment = VerticalAlignment.Center;
            g.Margin = new Thickness(0, 0, 6, 0);
            row.Children.Add(g);
            var name = Ui.Text(Path.GetFileName(f), 12.5);
            name.MaxWidth = 260;
            name.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(name);
            var x = new Button { Content = Ui.Glyph("\uE711", 9, "SubTextBrush"), ToolTip = "Remove", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(4) };
            x.Styled("IconButton");
            x.Click += (_, _) => { _files.Remove(f); RefreshAttachments(); };
            row.Children.Add(x);
            var chip = new Border { Child = row, Padding = new Thickness(10, 3, 4, 3), Margin = new Thickness(0, 0, 6, 4), ToolTip = f };
            chip.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
            chip.SetResourceReference(Border.CornerRadiusProperty, "RadiusSmall");
            _attachments.Children.Add(chip);
        }
        _attachments.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ImportStatement()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose bank statements to import into Finigan",
            Filter = "Bank statements (*.csv;*.ofx;*.qfx;*.pdf;*.xlsx)|*.csv;*.ofx;*.qfx;*.pdf;*.xlsx|All files|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        AddFiles(dlg.FileNames);
        var finigan = ConfigService.Current.Modules.Any(m => m.Id.Contains("finigan", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("Finigan", StringComparison.OrdinalIgnoreCase));
        _input.Text = finigan
            ? "Import these bank statements into Finigan. Use module_info first to learn its import API, then show me the import preview (account, date range, number of transactions, anything that looks off) and wait for my OK before importing."
            : "Import these bank statements into Finigan. It isn't added to MyHub yet: find its project folder (I think it's under C:\\Code\\PersonalApps\\Finigan) and use add_module so I can approve it, then use its import API. Show me the preview and wait for my OK before importing.";
        _input.CaretIndex = _input.Text.Length;
        _input.Focus();
    }

    // ---------- overlay ----------

    void ShowOverlay(string title, string text, string? action = null, Action? onAction = null)
    {
        if (_web != null) _web.Visibility = Visibility.Collapsed;
        _overlay.Visibility = Visibility.Visible;
        _overlayTitle.Text = title;
        _overlayText.Text = text;
        _overlayButton.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        _overlayButton.Content = action;
        _overlayAction = onAction;
    }

    void HideOverlay()
    {
        _overlay.Visibility = Visibility.Collapsed;
        if (_web != null) _web.Visibility = Visibility.Visible;
    }
}
