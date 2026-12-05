using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using MyHub.Helpers;
using MyHub.Interop;
using MyHub.Modules;
using MyHub.Services;
using MyHub.Views.Pages;

namespace MyHub;

public partial class MainWindow : Window
{
    const int HotkeyId = 0x4D48; // "MH"

    public DashboardView Dashboard { get; } = new();
    public AppsView AppsPage { get; } = new();
    public SettingsView SettingsPage { get; } = new();

    HwndSource? _source;
    readonly Dictionary<string, ModuleView> _moduleViews = new();
    ClaudeView? _claude;

    public MainWindow()
    {
        InitializeComponent();
        var c = ConfigService.Current;

        Width = Math.Max(MinWidth, c.WindowWidth);
        Height = Math.Max(MinHeight, c.WindowHeight);
        if (c.WindowLeft is double l && c.WindowTop is double t && IsOnScreen(l, t))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
        if (c.WindowMaximized) WindowState = WindowState.Maximized;

        SourceInitialized += (_, _) =>
        {
            ThemeService.ApplyChrome(this);
            _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _source?.AddHook(WndProc);
            SetHotkey(c.HotkeyEnabled);
        };
        Closing += OnClosing;
        StateChanged += (_, _) => UpdateMaximized();
        Loaded += (_, _) => UpdateMaximized();
        PreviewKeyDown += OnPreviewKeyDown;
        ConfigService.AppsChanged += RefreshRecent;
        ModuleManager.ModulesChanged += RefreshModules;
        Loaded += (_, _) =>
        {
            ModuleManager.AutoStart(this);
            NotificationCenter.Start();
            MemoryWatch.Start();
            BackupService.Start();
        };
        NotificationCenter.Changed += () => Dispatcher.BeginInvoke(RefreshBell);
        NotificationCenter.OpenRequested += () => Dispatcher.BeginInvoke(() => { Summon(); OpenFeed(); });
        MemoryWatch.Changed += r => Dispatcher.BeginInvoke(() => ShowMemoryBanner(r));
        RefreshBell();

        HintText.Text = "Ctrl+Alt+H brings MyHub to the front from anywhere.";
        if (IsElevated())
        {
            // Everything launched from an elevated hub inherits admin rights, usually by accident.
            HintText.Text = "⚠ MyHub is running as administrator, so every app you launch from it will too. Start it normally unless you need that.";
            HintText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "AccentBrush");
        }
        RefreshRecent();
        RefreshModules();
        Navigate(c.StartPage);
    }

    static bool IsElevated()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    static bool IsOnScreen(double l, double t) =>
        l >= SystemParameters.VirtualScreenLeft - 50 && t >= SystemParameters.VirtualScreenTop - 50 &&
        l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
        t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

    /// <summary>Shows "Dashboard", "Apps", "Settings" or "module:&lt;id&gt;".</summary>
    public void Navigate(string page)
    {
        var target = page switch
        {
            "Apps" => NavApps,
            "Settings" => NavSettings,
            "Claude" => NavClaude,
            _ when page.StartsWith("module:") => ModulesPanel.Children.OfType<RadioButton>().FirstOrDefault(r => (r.Tag as string) == page),
            _ => NavDashboard,
        } ?? NavDashboard;
        if (target.IsChecked == true) Nav_Checked(target, new RoutedEventArgs());
        else target.IsChecked = true;
    }

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (Host == null) return;
        var tag = (sender as RadioButton)?.Tag as string ?? "";
        if (tag.StartsWith("module:"))
        {
            ShowModule(tag["module:".Length..]);
            return;
        }
        if (tag == "Claude")
        {
            ShowClaude();
            return;
        }
        ModuleLayer.Visibility = Visibility.Collapsed;
        Host.Visibility = Visibility.Visible;
        Host.Content = tag switch
        {
            "Apps" => AppsPage,
            "Settings" => SettingsPage,
            _ => Dashboard,
        };
    }

    void ShowModule(string id)
    {
        if (ModuleManager.Find(id) is not { } host) { Navigate("Dashboard"); return; }
        if (!_moduleViews.TryGetValue(id, out var view))
        {
            view = new ModuleView(host);
            _moduleViews[id] = view;
            ModuleLayer.Children.Add(view);
        }
        foreach (var v in _moduleViews.Values) v.Visibility = v == view ? Visibility.Visible : Visibility.Collapsed;
        if (_claude != null) _claude.Visibility = Visibility.Collapsed;
        Host.Visibility = Visibility.Collapsed;
        ModuleLayer.Visibility = Visibility.Visible;
        view.Activate();
    }

    /// <summary>The Claude chat lives in the module layer too, so its session and scrollback survive page changes.</summary>
    void ShowClaude()
    {
        if (_claude == null)
        {
            _claude = new ClaudeView();
            ModuleLayer.Children.Add(_claude);
        }
        foreach (var v in _moduleViews.Values) v.Visibility = Visibility.Collapsed;
        _claude.Visibility = Visibility.Visible;
        Host.Visibility = Visibility.Collapsed;
        ModuleLayer.Visibility = Visibility.Visible;
        _claude.Activate();
    }

    void RefreshModules()
    {
        var current = ModulesPanel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;
        ModulesPanel.Children.Clear();
        var hosts = ModuleManager.All;

        // Drop pages of modules that were removed.
        foreach (var id in _moduleViews.Keys.Where(id => hosts.All(h => h.Entry.Id != id)).ToList())
        {
            ModuleLayer.Children.Remove(_moduleViews[id]);
            _moduleViews.Remove(id);
        }

        foreach (var host in hosts)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var glyph = Ui.Glyph(ModuleManager.Glyph(host.Entry.Icon), 16);
            glyph.Margin = new Thickness(0, 0, 14, 0);
            glyph.ClearValue(TextBlock.ForegroundProperty); // inherit the nav button's colour
            row.Children.Add(glyph);
            row.Children.Add(new TextBlock { Text = host.Entry.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 140 });
            var rb = new RadioButton { Content = row, GroupName = "Nav", Tag = "module:" + host.Entry.Id, ToolTip = host.Entry.Name };
            rb.Styled("NavButton");
            rb.Checked += Nav_Checked;
            ModulesPanel.Children.Add(rb);
        }

        var add = new Button { HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 7, 8, 7), ToolTip = "Add a hub module (a project folder with a manifest.json)" };
        var addRow = new StackPanel { Orientation = Orientation.Horizontal };
        var plus = Ui.Glyph("\uE710", 12, "SubTextBrush");
        plus.Margin = new Thickness(2, 0, 16, 0);
        plus.VerticalAlignment = VerticalAlignment.Center;
        addRow.Children.Add(plus);
        addRow.Children.Add(Ui.Text("Add module", 13, "SubTextBrush"));
        add.Content = addRow;
        add.Styled("GhostButton");
        add.Click += (_, _) =>
        {
            if (ModuleManager.AddInteractive(this) is { } entry) Navigate("module:" + entry.Id);
        };
        ModulesPanel.Children.Add(add);

        if (current != null)
        {
            if (hosts.Any(h => "module:" + h.Entry.Id == current)) Navigate(current);
            else Navigate("Dashboard");
        }
    }

    void RefreshRecent()
    {
        RecentPanel.Children.Clear();
        var recent = ConfigService.Current.Apps
            .Where(a => a.LastLaunched != null)
            .OrderByDescending(a => a.LastLaunched)
            .Take(6)
            .ToList();
        RecentHeader.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var app in recent)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Ui.AppIcon(app, 20));
            var name = Ui.Text(app.Name, 13);
            name.Margin = new Thickness(12, 0, 0, 0);
            name.VerticalAlignment = VerticalAlignment.Center;
            name.MaxWidth = 140;
            row.Children.Add(name);
            var b = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 7, 8, 7), ToolTip = app.Name };
            b.Styled("GhostButton");
            var a = app;
            b.Click += (_, _) => Launcher.Launch(a);
            RecentPanel.Children.Add(b);
        }
    }

    /// <summary>Show, restore and focus the window (second launch, hotkey).</summary>
    public void Summon()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = ConfigService.Current.WindowMaximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void SetHotkey(bool enabled)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        Native.UnregisterHotKey(hwnd, HotkeyId);
        if (enabled && !Native.RegisterHotKey(hwnd, HotkeyId, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, 0x48))
            HintText.Text = "Ctrl+Alt+H is in use by another app.";
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_HOTKEY when wParam.ToInt32() == HotkeyId:
                if (IsActive && WindowState != WindowState.Minimized) WindowState = WindowState.Minimized;
                else Summon();
                handled = true;
                break;

            // Our maximise button reports itself to Windows as a maximise button, so hovering it shows
            // Windows 11's Snap layouts. Windows then owns its mouse input, so hover and click are handled here.
            case Native.WM_NCHITTEST when OverMaxButton(lParam):
                handled = true;
                return Native.HTMAXBUTTON;
            case Native.WM_NCMOUSEMOVE:
                MaxButton.Tag = wParam.ToInt32() == Native.HTMAXBUTTON ? "hover" : null;
                break;
            case Native.WM_NCMOUSELEAVE:
                MaxButton.Tag = null;
                break;
            case Native.WM_NCLBUTTONDOWN when wParam.ToInt32() == Native.HTMAXBUTTON:
                handled = true;
                break;
            case Native.WM_NCLBUTTONUP when wParam.ToInt32() == Native.HTMAXBUTTON:
                handled = true;
                MaxButton.Tag = null;
                ToggleMaximized();
                break;
        }
        return IntPtr.Zero;
    }

    bool OverMaxButton(IntPtr lParam)
    {
        if (!MaxButton.IsVisible) return false;
        long v = lParam.ToInt64();
        var screen = new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
        try
        {
            var p = MaxButton.PointFromScreen(screen);
            return p.X >= 0 && p.Y >= 0 && p.X < MaxButton.ActualWidth && p.Y < MaxButton.ActualHeight;
        }
        catch (InvalidOperationException) { return false; }
    }

    void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void MaxButton_Click(object sender, RoutedEventArgs e) => ToggleMaximized();
    void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    void ToggleMaximized() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// A maximised borderless window hangs off every screen edge by the resize frame, so pad the
    /// content back in by that much. Also swaps the maximise/restore icon.
    /// </summary>
    void UpdateMaximized()
    {
        bool max = WindowState == WindowState.Maximized;
        MaxButton.Content = max ? "" : "";
        MaxButton.ToolTip = max ? "Restore" : "Maximise";
        if (!max) { Root.Margin = new Thickness(0); return; }
        var dpi = VisualTreeHelper.GetDpi(this);
        uint ppi = (uint)Math.Round(dpi.PixelsPerInchX);
        double px = Native.GetSystemMetricsForDpi(Native.SM_CXSIZEFRAME, ppi) + Native.GetSystemMetricsForDpi(Native.SM_CXPADDEDBORDER, ppi);
        Root.Margin = new Thickness(px / dpi.DpiScaleX);
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.F:
            case Key.K:
                Navigate("Apps");
                Dispatcher.BeginInvoke(AppsPage.FocusSearch, System.Windows.Threading.DispatcherPriority.Input);
                e.Handled = true;
                break;
            case Key.D1: Navigate("Dashboard"); e.Handled = true; break;
            case Key.D2: Navigate("Apps"); e.Handled = true; break;
            case Key.D3: Navigate("Settings"); e.Handled = true; break;
            case Key.D4: Navigate("Claude"); e.Handled = true; break;
            case Key.N: Navigate("Apps"); AppsPage.AddApp(); e.Handled = true; break;
        }
    }

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            Navigate("Apps");
            AppsPage.AddFiles(files);
        }
    }

    // ---------- notifications ----------

    System.Windows.Controls.Primitives.Popup? _feed;

    void RefreshBell()
    {
        int n = NotificationCenter.Unread;
        BellBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        BellCount.Text = n > 99 ? "99+" : n.ToString();
        BellButton.ToolTip = n > 0 ? $"Notifications ({n} new)" : "Notifications";
        if (_feed?.IsOpen == true && _feed.Child is Border b) b.Child = FeedContent();
    }

    void BellButton_Click(object sender, RoutedEventArgs e) => OpenFeed();

    /// <summary>The feed opens in a popup (its own window, so it shows above module pages).</summary>
    public void OpenFeed()
    {
        if (_feed?.IsOpen == true) { _feed.IsOpen = false; return; }
        var border = new Border { Width = 380, MaxHeight = 520, BorderThickness = new Thickness(1), Padding = new Thickness(0, 0, 0, 6) };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceSolidBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        border.SetResourceReference(Border.CornerRadiusProperty, "Radius");
        border.SetResourceReference(TextElement.FontFamilyProperty, "HubFont");
        border.Child = FeedContent();
        _feed = new System.Windows.Controls.Primitives.Popup
        {
            Child = border, PlacementTarget = BellButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Right,
            HorizontalOffset = 8, StaysOpen = false, AllowsTransparency = true,
        };
        _feed.Closed += (_, _) => NotificationCenter.MarkAllRead();
        _feed.IsOpen = true;
    }

    FrameworkElement FeedContent()
    {
        var root = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(16, 12, 10, 8) };
        var clear = new Button { Content = "Clear", Padding = new Thickness(10, 3, 10, 3), FontSize = 12 };
        clear.Styled("GhostButton");
        clear.Click += (_, _) => NotificationCenter.Clear();
        DockPanel.SetDock(clear, Dock.Right);
        head.Children.Add(clear);
        head.Children.Add(Ui.Text("Notifications", 15, weight: FontWeights.SemiBold));
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var list = new StackPanel();
        var items = NotificationCenter.Items;
        if (items.Count == 0)
        {
            var none = Ui.Text("Nothing yet. Module alerts and anything MyHub needs to tell you will show here.", 12.5, "SubTextBrush");
            none.TextWrapping = TextWrapping.Wrap;
            none.Margin = new Thickness(16, 4, 16, 12);
            list.Children.Add(none);
        }
        foreach (var n in items.Take(60))
        {
            var item = new StackPanel { Margin = new Thickness(0) };
            var top = new DockPanel();
            var when = Ui.Text(Ago(n.At), 11, "SubTextBrush");
            DockPanel.SetDock(when, Dock.Right);
            top.Children.Add(when);
            var src = Ui.Text(n.Source.ToUpperInvariant(), 10.5, n.Read ? "SubTextBrush" : "AccentBrush", FontWeights.SemiBold);
            top.Children.Add(src);
            item.Children.Add(top);
            var title = Ui.Text(n.Title, 13, weight: n.Read ? FontWeights.Normal : FontWeights.SemiBold);
            title.TextWrapping = TextWrapping.Wrap;
            title.Margin = new Thickness(0, 2, 0, 0);
            item.Children.Add(title);
            if (n.Body.Length > 0)
            {
                var body = Ui.Text(n.Body, 12, "SubTextBrush");
                body.TextWrapping = TextWrapping.Wrap;
                body.TextTrimming = TextTrimming.None;
                body.MaxHeight = 64;
                item.Children.Add(body);
            }
            var b = new Button { Content = item, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(16, 8, 16, 8) };
            b.Styled("GhostButton");
            var moduleId = n.ModuleId;
            b.ToolTip = moduleId.Length > 0 ? "Open " + n.Source : null;
            b.Click += (_, _) =>
            {
                if (moduleId.Length > 0 && ModuleManager.Find(moduleId) != null) Navigate("module:" + moduleId);
                if (_feed != null) _feed.IsOpen = false;
            };
            list.Children.Add(b);
        }
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return root;
    }

    static string Ago(DateTime at)
    {
        var d = DateTime.Now - at;
        return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago"
            : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago" : at.ToString(d.TotalDays < 6 ? "ddd HH:mm" : "d MMM");
    }

#if DEBUG
    internal void ShowMemoryBannerForTest(MemoryWatch.Report r) => ShowMemoryBanner(r);
    internal FrameworkElement FeedContentForTest() => FeedContent();
#endif

    // ---------- low memory ----------

    void ShowMemoryBanner(MemoryWatch.Report? r)
    {
        if (r == null) { MemoryBanner.Visibility = Visibility.Collapsed; return; }
        var row = new DockPanel();
        var dismiss = Ui.IconButton("", "Hide for 30 minutes", () => MemoryWatch.Snooze(TimeSpan.FromMinutes(30)));
        dismiss.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(dismiss, Dock.Right);
        row.Children.Add(dismiss);
        var icon = Ui.Glyph("", 16, "AccentBrush");
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 12, 0);
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);

        var info = new StackPanel();
        info.Children.Add(Ui.Text($"Your PC is low on memory: {MemoryWatch.Gb(r.FreeMb)} free of {MemoryWatch.Gb(r.TotalMb)}. Modules may start slowly or not at all.", 13, weight: FontWeights.SemiBold));
        var apps = Ui.Text("Using the most: " + string.Join(" · ", r.TopApps.Select(a => $"{a.Name} {MemoryWatch.Gb(a.Mb)}")) + ". Closing some of these helps most.", 12, "SubTextBrush");
        apps.TextWrapping = TextWrapping.Wrap;
        apps.Margin = new Thickness(0, 3, 0, 0);
        info.Children.Add(apps);
        if (r.Modules.Count > 0)
        {
            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var (host, mb) in r.Modules.Take(4))
            {
                var stop = new Button { Content = $"Stop {host.Entry.Name} ({MemoryWatch.Gb(mb)})", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 4, 10, 4), FontSize = 12 };
                var h = host;
                stop.Click += (_, _) => { h.Stop("Stopped from the low-memory warning."); MemoryWatch.Check(); };
                buttons.Children.Add(stop);
            }
            info.Children.Add(buttons);
        }
        row.Children.Add(info);
        MemoryBanner.Child = row;
        MemoryBanner.Visibility = Visibility.Visible;
    }

    /// <summary>Re-reads everything after importing a settings file.</summary>
    public void ReloadAll()
    {
        ThemeService.Apply(ConfigService.Current.Theme);
        Dashboard.Build();
        AppsPage.Refresh();
        SettingsPage.LoadValues();
        RefreshRecent();
        ModuleManager.Reload();
        SetHotkey(ConfigService.Current.HotkeyEnabled);
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        var c = ConfigService.Current;
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!r.IsEmpty)
        {
            c.WindowLeft = r.Left;
            c.WindowTop = r.Top;
            c.WindowWidth = r.Width;
            c.WindowHeight = r.Height;
        }
        c.WindowMaximized = WindowState == WindowState.Maximized;
        ConfigService.Save();
        Dashboard.DisposeWidgets();
        ModuleManager.StopAll();
        TrayIcon.Remove();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) Native.UnregisterHotKey(hwnd, HotkeyId);
    }
}
