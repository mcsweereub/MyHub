using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using MyHub.Helpers;
using MyHub.Interop;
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
        PreviewKeyDown += OnPreviewKeyDown;
        ConfigService.AppsChanged += RefreshRecent;

        HintText.Text = "Ctrl+Alt+H brings MyHub to the front from anywhere.";
        RefreshRecent();
        Navigate(c.StartPage);
    }

    static bool IsOnScreen(double l, double t) =>
        l >= SystemParameters.VirtualScreenLeft - 50 && t >= SystemParameters.VirtualScreenTop - 50 &&
        l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
        t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

    public void Navigate(string page)
    {
        var target = page switch { "Apps" => NavApps, "Settings" => NavSettings, _ => NavDashboard };
        if (target.IsChecked == true) Nav_Checked(target, new RoutedEventArgs());
        else target.IsChecked = true;
    }

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (Host == null) return;
        Host.Content = (sender as RadioButton)?.Tag switch
        {
            "Apps" => AppsPage,
            "Settings" => SettingsPage,
            _ => Dashboard,
        };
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
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            if (IsActive && WindowState != WindowState.Minimized) WindowState = WindowState.Minimized;
            else Summon();
            handled = true;
        }
        return IntPtr.Zero;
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

    /// <summary>Re-reads everything after importing a settings file.</summary>
    public void ReloadAll()
    {
        ThemeService.Apply(ConfigService.Current.Theme);
        Dashboard.Build();
        AppsPage.Refresh();
        SettingsPage.LoadValues();
        RefreshRecent();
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
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) Native.UnregisterHotKey(hwnd, HotkeyId);
    }
}
