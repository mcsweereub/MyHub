using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyHub.Interop;
using MyHub.Models;
using MyHub.Services;

namespace MyHub.Diagnostics;

/// <summary>
/// Developer checks. Not shown in the UI:
///   MyHub.exe --selftest &lt;dir&gt;   exercise services and write a report + sample icons
///   MyHub.exe --capture &lt;dir&gt;    render each page to PNG and exit
/// Set MYHUB_DATA to a scratch folder to keep your real settings untouched.
/// </summary>
public static class DevTools
{
    public static void SelfTest(string dir)
    {
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        void Log(string s) => sb.AppendLine(s);

        try
        {
            ConfigService.Load();
            Log($"Config: {ConfigService.FilePath} apps={ConfigService.Current.Apps.Count} widgets={ConfigService.Current.Widgets.Count}");
            ConfigService.Save();
            var reparsed = ConfigService.Parse(File.ReadAllText(ConfigService.FilePath));
            Log($"Round-trip: apps={reparsed?.Apps.Count} widgets={reparsed?.Widgets.Count}");

            ThemeService.Apply(ConfigService.Current.Theme);
            Log("Theme applied: " + ConfigService.Current.Theme.Name);

            foreach (var app in ConfigService.Current.Apps)
            {
                var icon = IconService.GetIcon(app);
                Log($"Icon {app.Name}: {(icon == null ? "none" : $"{icon.Width}x{icon.Height}")} resolve={PathUtil.Resolve(app.Path)}");
                if (icon is BitmapSource bs) SavePng(bs, Path.Combine(dir, $"icon-{Safe(app.Name)}.png"));
            }

            var scanned = AppScanner.ScanAsync().GetAwaiter().GetResult();
            Log($"Scanned apps: {scanned.Count}");
            foreach (var s in scanned.Take(15)) Log($"  {s.Name} -> {s.Path}");
            var store = scanned.FirstOrDefault(s => s.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase));
            if (store != null)
            {
                var icon = IconService.GetShellIcon(store.Path, 96);
                Log($"Shell icon {store.Name}: {(icon == null ? "none" : "ok")}");
                if (icon is BitmapSource bs) SavePng(bs, Path.Combine(dir, $"icon-shell-{Safe(store.Name)}.png"));
            }

            Native.GetSystemTimes(out var idle, out var k, out var u);
            var m = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
            Native.GlobalMemoryStatusEx(ref m);
            Log($"System: idle={idle} kernel={k} memLoad={m.dwMemoryLoad}% total={m.ullTotalPhys / 1024 / 1024} MB");
            Log("Widgets registered: " + string.Join(", ", Widgets.WidgetRegistry.All.Select(w => w.Type)));
            Log("OK");
        }
        catch (Exception ex) { Log("FAILED: " + ex); }

        File.WriteAllText(Path.Combine(dir, "selftest.txt"), sb.ToString());
    }

    public static async void Capture(MainWindow w, string dir)
    {
        Directory.CreateDirectory(dir);
        await Task.Delay(2500);
        foreach (var page in new[] { "Dashboard", "Apps", "Settings" })
        {
            w.Navigate(page);
            await Task.Delay(900);
            Render(w, Path.Combine(dir, page + ".png"));
        }

        var original = ConfigService.Current.Theme.Clone();
        ConfigService.Current.Theme.CopyColorsFrom(ThemePresets.All[1]);
        ThemeService.Apply(ConfigService.Current.Theme);
        w.Navigate("Dashboard");
        await Task.Delay(900);
        Render(w, Path.Combine(dir, "Dashboard-light.png"));
        ConfigService.Current.Theme = original;
        ThemeService.Apply(original);

        var dlg = new Views.Dialogs.AddWidgetDialog { Owner = w };
        dlg.Show();
        await Task.Delay(900);
        Render(dlg, Path.Combine(dir, "AddWidget.png"));
        dlg.Close();

        var edit = new Views.Dialogs.AppEditDialog(null) { Owner = w };
        edit.Show();
        await Task.Delay(900);
        Render(edit, Path.Combine(dir, "AppEdit.png"));
        edit.Close();

        var import = new Views.Dialogs.ImportDialog { Owner = w };
        import.Show();
        await Task.Delay(4000);
        Render(import, Path.Combine(dir, "Import.png"));
        import.Close();

        Application.Current.Shutdown();
    }

    static void Render(Window w, string file)
    {
        // Render the window's template root so content margins are included.
        if (VisualTreeHelper.GetChildrenCount(w) == 0 || VisualTreeHelper.GetChild(w, 0) is not FrameworkElement el) return;
        el.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(el.ActualWidth), (int)Math.Ceiling(el.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var ctx = bg.RenderOpen())
            ctx.DrawRectangle(w.Background, null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        rtb.Render(bg);
        rtb.Render(el);
        SavePng(rtb, file);
    }

    static void SavePng(BitmapSource src, string file)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    static string Safe(string s) => string.Concat(s.Where(char.IsLetterOrDigit));
}
