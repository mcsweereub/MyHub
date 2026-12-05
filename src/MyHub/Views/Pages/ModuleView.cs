using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MyHub.Helpers;
using MyHub.Modules;
using MyHub.Services;

namespace MyHub.Views.Pages;

/// <summary>
/// Shows a hub module's web UI inside MyHub (the contract's iframe option) in an embedded
/// Edge (WebView2) view. The view is locked to the module's own loopback origin: other links open
/// in the system browser, and the page gets no access to MyHub, permissions or the file system.
/// </summary>
public sealed class ModuleView : UserControl
{
    static Task<CoreWebView2Environment>? _environment;

    readonly ModuleHost _host;
    readonly Grid _body = new();
    readonly StackPanel _overlay = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 560 };
    readonly TextBlock _status;
    readonly TextBlock _overlayTitle, _overlayText;
    readonly Button _primary, _logButton;
    readonly Button _reload, _restart, _stop;
    WebView2? _web;
    Action? _primaryAction;
    string _shownToken = "";
    bool _initialising;

    public ModuleView(ModuleHost host)
    {
        _host = host;

        // Header
        var header = new DockPanel { Margin = new Thickness(24, 14, 16, 12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        _reload = Ui.IconButton("", "Reload page", Reload);
        _restart = Ui.IconButton("", "Restart backend", () => _ = Restart());
        _stop = Ui.IconButton("", "Stop backend", () => _host.Stop());
        var log = Ui.IconButton("", "Open log", OpenLog);
        foreach (var b in new[] { _reload, _restart, _stop, log }) buttons.Children.Add(b);
        header.Children.Add(buttons);

        var icon = Ui.Glyph(ModuleManager.Glyph(host.Entry.Icon), 16, "AccentBrush");
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 12, 0);
        header.Children.Add(icon);
        var title = Ui.Text(host.Entry.Name, 18, weight: FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        _status = Ui.Text("", 12.5, "SubTextBrush");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(14, 2, 0, 0);
        header.Children.Add(_status);

        // Overlay shown while starting / stopped / failed. (Nothing can be drawn over a WebView2, so it's hidden instead.)
        _overlayTitle = Ui.Text("", 20, weight: FontWeights.SemiBold);
        _overlayTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _overlayText = Ui.Text("", 13.5, "SubTextBrush");
        _overlayText.TextWrapping = TextWrapping.Wrap;
        _overlayText.TextTrimming = TextTrimming.None;
        _overlayText.TextAlignment = TextAlignment.Center;
        _overlayText.Margin = new Thickness(0, 10, 0, 0);
        _primary = new Button { MinWidth = 120, Margin = new Thickness(0, 0, 8, 0) };
        _primary.Styled("AccentButton");
        _primary.Click += (_, _) => _primaryAction?.Invoke();
        _logButton = new Button { Content = "Open log", MinWidth = 100 };
        _logButton.Click += (_, _) => OpenLog();
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        row.Children.Add(_primary);
        row.Children.Add(_logButton);
        _overlay.Children.Add(_overlayTitle);
        _overlay.Children.Add(_overlayText);
        _overlay.Children.Add(row);
        _body.Children.Add(_overlay);

        var border = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = _body };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(border);
        Content = root;

        _host.StateChanged += () => Dispatcher.BeginInvoke(Update);
        IsVisibleChanged += (_, _) => ModuleManager.SetShowing(_host, IsVisible);
        Update();
    }

    /// <summary>Called when the user opens this module: starts the backend if it isn't running.</summary>
    public void Activate()
    {
        if (_host.State is ModuleState.Stopped) _ = Start();
    }

    async Task Start() => await ModuleManager.StartAsync(_host, Window.GetWindow(this));

    async Task Restart() => await _host.RestartAsync(m => ModuleManager.Approve(Window.GetWindow(this), m, changed: true));

    void Update()
    {
        var name = _host.Entry.Name;
        bool running = _host.State == ModuleState.Running;
        _reload.IsEnabled = running;
        _stop.IsEnabled = _host.State is ModuleState.Running or ModuleState.Starting;
        _restart.IsEnabled = _host.State != ModuleState.Starting;

        switch (_host.State)
        {
            case ModuleState.Starting:
                _status.Text = "Starting…";
                ShowOverlay($"Starting {name}…", _host.Message.StartsWith("Waiting")
                    ? _host.Message
                    : "Waiting for its backend to answer. The first start can take a little while.");
                break;
            case ModuleState.Running:
                _status.Text = $"Running on port {_host.Port}";
                _ = ShowPage();
                break;
            case ModuleState.Failed:
                _status.Text = "Not running";
                ShowOverlay($"{name} isn't running", _host.Message, "Try again", () => _ = Start());
                break;
            default:
                _status.Text = "Stopped";
                ShowOverlay($"{name} is stopped", "Its backend isn't running. Start it to use the module.", "Start", () => _ = Start());
                break;
        }
    }

    void ShowOverlay(string title, string text, string? action = null, Action? onAction = null)
    {
        if (_web != null) _web.Visibility = Visibility.Collapsed;
        _overlay.Visibility = Visibility.Visible;
        _overlayTitle.Text = title;
        _overlayText.Text = text;
        _primary.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        _primary.Content = action;
        _primaryAction = onAction;
        _logButton.Visibility = _host.State == ModuleState.Failed ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task ShowPage()
    {
        try
        {
            await EnsureWebView();
            if (_web?.CoreWebView2 == null || _host.State != ModuleState.Running) return;
            if (_shownToken != _host.Token) Reload();
            _overlay.Visibility = Visibility.Collapsed;
            _web.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            ShowOverlay("Can't show this module", "The Microsoft Edge WebView2 Runtime is needed to show modules. " + ex.Message);
        }
    }

    /// <summary>Loads the module page again. The token is re-sent in the fragment because the page removes it from the address.</summary>
    void Reload()
    {
        if (_web?.CoreWebView2 == null || _host.PageUri is not { } uri) return;
        _shownToken = _host.Token;
        _web.CoreWebView2.Navigate(uri.AbsoluteUri);
    }

    async Task EnsureWebView()
    {
        if (_web != null || _initialising) { while (_initialising) await Task.Delay(50); return; }
        _initialising = true;
        try
        {
            var web = new WebView2 { Visibility = Visibility.Collapsed };
            if (Application.Current.Resources["BgColor"] is Color bg)
                web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, bg.R, bg.G, bg.B);
            _body.Children.Insert(0, web);
            _environment ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(ConfigService.LocalDataDir, "WebView2"));
            await web.EnsureCoreWebView2Async(await _environment);
            Lockdown(web.CoreWebView2);
            _web = web;
            await ApplyTheme(web.CoreWebView2, reloaded: true);
            ThemeService.ThemeChanged += OnThemeChanged;
            Unloaded += (_, _) => ThemeService.ThemeChanged -= OnThemeChanged;
            // Hidden pages stop listening; coming back picks up any change made meanwhile.
            Loaded += (_, _) => { ThemeService.ThemeChanged -= OnThemeChanged; ThemeService.ThemeChanged += OnThemeChanged; OnThemeChanged(); };
        }
        finally { _initialising = false; }
    }

    // -- hub theme ------------------------------------------------------------------------------------
    // Module pages get MyHub's colours as CSS custom properties on <html> (--hub-bg, --hub-surface,
    // --hub-surface-alt, --hub-line, --hub-text, --hub-subtext, --hub-accent, --hub-accent-soft,
    // --hub-on-accent, --hub-radius, --hub-radius-small, --hub-font), data-hub-theme="dark|light", and a
    // "hubtheme" event on window when they change. Only colours and sizes are passed, never data. A module
    // that doesn't use them is unaffected.
    string? _themeScriptId;

    void OnThemeChanged() => Dispatcher.BeginInvoke(async () =>
    {
        if (_web?.CoreWebView2 is { } core) await ApplyTheme(core, reloaded: false);
    });

    async Task ApplyTheme(CoreWebView2 core, bool reloaded)
    {
        var script = ThemeScript();
        try
        {
            // Pages loaded from now on get it before anything is drawn (no flash of the module's own colours)...
            if (_themeScriptId != null) core.RemoveScriptToExecuteOnDocumentCreated(_themeScriptId);
            _themeScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            // ...and the page that's open now changes straight away.
            if (!reloaded) await core.ExecuteScriptAsync(script);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    static string ThemeScript()
    {
        var r = Application.Current.Resources;
        static string Hex(object? o) => o is SolidColorBrush b ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : "";
        static string Rgba(object? o) => o is SolidColorBrush b
            ? $"rgba({b.Color.R},{b.Color.G},{b.Color.B},{(b.Color.A / 255.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})" : "";
        var bg = r["BgColor"] is Color c ? c : Colors.Black;
        double radius = r["Radius"] is CornerRadius cr ? cr.TopLeft : 8;
        double small = r["RadiusSmall"] is CornerRadius cs ? cs.TopLeft : 5;
        string font = r["HubFont"] is FontFamily f ? f.Source : "Segoe UI";
        var vars = new Dictionary<string, string>
        {
            ["--hub-bg"] = $"#{bg.R:X2}{bg.G:X2}{bg.B:X2}",
            ["--hub-surface"] = Hex(r["SurfaceSolidBrush"]),
            ["--hub-surface-alt"] = Hex(r["SurfaceAltBrush"]),
            ["--hub-line"] = Hex(r["LineBrush"]),
            ["--hub-text"] = Hex(r["TextBrush"]),
            ["--hub-subtext"] = Hex(r["SubTextBrush"]),
            ["--hub-accent"] = Hex(r["AccentBrush"]),
            ["--hub-accent-soft"] = Rgba(r["AccentSoftBrush"]),
            ["--hub-on-accent"] = Hex(r["OnAccentBrush"]),
            ["--hub-radius"] = $"{radius:0}px",
            ["--hub-radius-small"] = $"{small:0}px",
            ["--hub-font"] = $"\"{font.Replace("\"", "")}\", \"Segoe UI\", system-ui, sans-serif",
        };
        string mode = ThemeService.Luminance(bg) > 0.5 ? "light" : "dark";
        string json = System.Text.Json.JsonSerializer.Serialize(new { mode, vars });
        // At document creation <html> may not exist yet, so wait for it.
        return "(()=>{const t=" + json + ";const go=()=>{const r=document.documentElement;if(!r)return false;" +
               "for(const[k,v] of Object.entries(t.vars)){if(v)r.style.setProperty(k,v);}" +
               "r.setAttribute('data-hub-theme',t.mode);window.__hubTheme=t;" +
               "try{window.dispatchEvent(new CustomEvent('hubtheme',{detail:t}));}catch(e){}return true;};" +
               "if(!go()){const o=new MutationObserver(()=>{if(go())o.disconnect();});o.observe(document,{childList:true});" +
               "document.addEventListener('DOMContentLoaded',go,{once:true});}})();";
    }

    void Lockdown(CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreHostObjectsAllowed = false;      // no bridge from the page into MyHub
        s.IsWebMessageEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
#if !DEBUG
        s.AreDevToolsEnabled = false;
#endif
        // Stay on the module's own origin; anything else goes to the system browser (http/https/mailto only).
        core.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && (_host.IsOwnOrigin(u) || e.Uri == "about:blank")) return;
            e.Cancel = true;
            OpenExternally(e.Uri);
        };
        core.FrameNavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && (_host.IsOwnOrigin(u) || e.Uri == "about:blank")) return;
            e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && _host.IsOwnOrigin(u)) core.Navigate(e.Uri);
            else OpenExternally(e.Uri);
        };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _shownToken = "";
            ShowOverlay("The page stopped working", "The embedded browser crashed. Reload to try again.", "Reload", () => _ = ShowPage());
        });
    }

    static void OpenExternally(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return;
        if (u.Scheme is "http" or "https") Launcher.OpenWebPage(u.AbsoluteUri);
        else if (u.Scheme == "mailto")
        {
            try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { }
        }
    }

    void OpenLog()
    {
        if (File.Exists(_host.LogPath)) Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { _host.LogPath } });
        else HubDialog.Alert(Window.GetWindow(this), "No log yet", "The module hasn't written a log yet.");
    }
}
