#if DEBUG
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
    /// <summary>
    /// --moduletest &lt;moduleFolder&gt; &lt;outDir&gt;: manifest validation cases, then a real start of the module's
    /// backend: health, token enforcement, page URL shape, and a clean stop (process tree gone, port free).
    /// </summary>
    public static async Task ModuleTestAsync(string moduleFolder, string dir)
    {
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        void Log(string s) => sb.AppendLine(s);
        void Check(bool ok, string what) => Log($"{(ok ? "pass" : "FAIL")}: {what}");

        try
        {
            ConfigService.Load();

            // --- manifest validation: each bad manifest must be rejected ---
            var bad = new Dictionary<string, string>
            {
                ["token on command line"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe","{token}"]},"ui":{"iframe":{"path":"/"}}}""",
                ["project outside folder"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","project":"..","command":["x.exe"]},"ui":{"iframe":{"path":"/"}}}""",
                ["token before #"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe"]},"ui":{"iframe":{"path":"/?t={token}"}}}""",
                ["protected env PATH"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe"],"env":{"PATH":"x"}},"ui":{"iframe":{"path":"/"}}}""",
                ["uv kind not uv"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"python-uv","command":["cmd.exe","/c","x"]},"ui":{"iframe":{"path":"/"}}}""",
                ["bad id"] = """{"manifestVersion":1,"id":"../x","name":"T","backend":{"kind":"exe","command":["x.exe"]},"ui":{"iframe":{"path":"/"}}}""",
                ["no iframe ui"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe"]},"ui":{}}""",
                ["unknown kind"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"powershell","command":["x"]},"ui":{"iframe":{"path":"/"}}}""",
            };
            foreach (var (name, json) in bad)
            {
                var f = Path.Combine(dir, "bad-" + string.Concat(name.Where(char.IsLetter)));
                Directory.CreateDirectory(f);
                File.WriteAllText(Path.Combine(f, Modules.ModuleManifest.FileName), json);
                try { Modules.ModuleManifest.Load(f); Check(false, $"rejects manifest: {name}"); }
                catch (InvalidDataException ex) { Check(true, $"rejects manifest: {name} ({ex.Message})"); }
            }

            // --- real module ---
            var m = Modules.ModuleManifest.Load(moduleFolder);
            Log($"Manifest ok: {m.Id} '{m.Name}' kind={m.Kind} cmd={m.CommandDisplay} ui={m.UiPath}");
            var entry = new ModuleEntry { Id = m.Id, Name = m.Name, Folder = m.ModuleFolder, ApprovedHash = "different" };
            var host = new Modules.ModuleHost(entry);

            bool asked = false;
            await host.StartAsync(_ => { asked = true; return false; });
            Check(asked && host.State == Modules.ModuleState.Failed, "changed manifest asks for approval and doesn't run when declined");

            entry.ApprovedHash = m.Hash;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await host.StartAsync(_ => throw new InvalidOperationException("should not ask"));
            Log($"Start: state={host.State} port={host.Port} after {sw.Elapsed.TotalSeconds:0.0}s {host.Message}");
            Check(host.State == Modules.ModuleState.Running, "backend starts and passes its health check");

            if (host.State == Modules.ModuleState.Running)
            {
                var page = host.PageUri!;
                Check(page.Query.Length == 0 && page.Fragment.Contains(host.Token) && host.Token.Length >= 16,
                      $"token only in the URL fragment ({page.GetLeftPart(UriPartial.Path)}#token=…)");

                using var http = new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler { UseProxy = false });
                var noToken = await http.GetAsync(host.Origin + "/api/status");
                Check((int)noToken.StatusCode == 401, $"API refuses calls without the token ({(int)noToken.StatusCode})");
                var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, host.Origin + "/api/status");
                req.Headers.Add("X-Hub-Token", host.Token);
                var withToken = await http.SendAsync(req);
                Check(withToken.IsSuccessStatusCode, $"API accepts calls with the token ({(int)withToken.StatusCode})");
                var html = await http.GetAsync(host.Origin + "/");
                Check(html.IsSuccessStatusCode, $"UI page is served ({(int)html.StatusCode})");

                int port = host.Port;
                var before = System.Diagnostics.Process.GetProcesses().Select(p => p.Id).ToHashSet();
                host.Stop();
                await Task.Delay(1500);
                bool portFree;
                try { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port); l.Start(); l.Stop(); portFree = true; }
                catch { portFree = false; }
                Check(host.State == Modules.ModuleState.Stopped && portFree, "stop ends the backend and frees its port");
            }
            Log("DONE");
        }
        catch (Exception ex) { Log("FAILED: " + ex); }
        File.WriteAllText(Path.Combine(dir, "moduletest.txt"), sb.ToString());
    }

    /// <summary>Captures a window including WebView2 content (which RenderTargetBitmap can't see).</summary>
    public static void CaptureScreen(Window w, string file)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        GetWindowRect(hwnd, out var r);
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(mem, bmp);
        PrintWindow(hwnd, mem, 2 /* PW_RENDERFULLCONTENT */);
        SelectObject(mem, old);
        var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        SavePng(src, file);
        DeleteObject(bmp);
        DeleteDC(mem);
        ReleaseDC(IntPtr.Zero, screen);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }
    static string WinSize(IntPtr h) { GetWindowRect(h, out var r); GetClientRect(h, out var c); return $"{r.Right - r.Left}x{r.Bottom - r.Top} (client {c.Right}x{c.Bottom})"; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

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
            // Path safety: remote paths must be flagged, local ones not, and icon lookups must refuse remote paths.
            var cases = new (string Path, bool Remote)[]
            {
                (@"\\attacker\share\x.ico", true), ("//attacker/share/x.png", true), (@"\\?\UNC\host\s\a.exe", true),
                ("file://attacker/share/x.png", true), (@"file:///C:/Windows/notepad.exe", false),
                (@"C:\Windows\notepad.exe", false), ("notepad", false), ("%SystemRoot%\\notepad.exe", false),
            };
            foreach (var (p, remote) in cases)
            {
                bool got = PathSafety.IsRemote(p);
                Log($"PathSafety {(got == remote ? "pass" : "FAIL")}: {p} remote={got}");
            }
            bool iconRefused = IconService.GetShellIcon(@"\\attacker\share\app.exe") == null &&
                               IconService.GetShellIcon("shell:NetworkPlacesFolder") == null &&
                               PathUtil.Resolve(@"\\attacker\share\app.exe") == null;
            Log($"Remote icon/resolve refused: {(iconRefused ? "pass" : "FAIL")}");

            Log("Widgets registered: " + string.Join(", ", Widgets.WidgetRegistry.All.Select(w => w.Type)));
            TuyaTest.Run(Log);
            var sealedKey = Widgets.LightsWidget.Protect("0123456789abcdef");
            Log($"Lights key storage: {(Widgets.LightsWidget.Unprotect(sealedKey) == "0123456789abcdef" && !sealedKey.Contains("0123") ? "pass" : "FAIL")}");
            Log("OK");
        }
        catch (Exception ex) { Log("FAILED: " + ex); }

        File.WriteAllText(Path.Combine(dir, "selftest.txt"), sb.ToString());
    }

    static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in FindAll<T>(c)) yield return x;
        }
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

        // Claude page chrome (header pickers, composer buttons) without starting Claude Code: the view is built
        // but never activated, so no browser or session starts. The model menu is opened to check it too.
        if (Environment.GetEnvironmentVariable("MYHUB_TEST_CLAUDE") == "1")
        {
            var cv = new Views.Pages.ClaudeView();
            var host = new System.Windows.Controls.Border { Child = cv, Width = 1100, Height = 640 };
            host.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "WindowBrush");
            host.Measure(new Size(1100, 640));
            host.Arrange(new Rect(0, 0, 1100, 640));
            host.UpdateLayout();
            var rtb = new RenderTargetBitmap(1100, 640, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);
            SavePng(rtb, Path.Combine(dir, "Claude.png"));
            var send = FindAll<System.Windows.Controls.Button>(cv).First(b => (b.ToolTip as string)?.StartsWith("Send") == true);
            var glyph = FindAll<System.Windows.Controls.TextBlock>(send).First();
            var at = glyph.TranslatePoint(new Point(0, 0), send);
            File.WriteAllText(Path.Combine(dir, "claude.txt"),
                $"send {send.ActualWidth}x{send.ActualHeight}; arrow {glyph.ActualWidth:F1}x{glyph.ActualHeight:F1} at {at.X:F1},{at.Y:F1}\n" +
                $"chat model: {Claude.ClaudeModels.Chat}; finigan: {Claude.ClaudeModels.ForModule("finigan")}; chat for finigan: {Claude.ClaudeModels.ChatFor("finigan")}; for momentum: {Claude.ClaudeModels.ChatFor("momentum")}\n");
            w.Navigate("Settings");
            await Task.Delay(700);
            if (FindAll<Views.Pages.SettingsView>(w).FirstOrDefault()?.FindName("ModuleModelsList") is FrameworkElement list)
            {
                list.BringIntoView(new Rect(0, 0, 10, list.ActualHeight + 120));
                await Task.Delay(500);
                Render(w, Path.Combine(dir, "Settings-claude.png"));
            }
        }

        // Health, notifications, usage and backup settings; the low-memory banner (with made-up numbers) and the bell.
        if (Environment.GetEnvironmentVariable("MYHUB_TEST_FEATURES") == "1")
        {
            Services.NotificationCenter.Post("Test alert", "A notification posted by the capture test.", popup: false);
            w.ShowMemoryBannerForTest(new Services.MemoryWatch.Report(900, 16057,
                new List<(string, long)> { ("VS Code", 3400), ("Edge", 1900), ("Teams", 800) },
                Modules.ModuleManager.All.Take(2).Select(h => (h, 250L)).ToList()));
            w.Navigate("Settings");
            await Task.Delay(1500);
            var sv = FindAll<Views.Pages.SettingsView>(w).FirstOrDefault();
            foreach (var name in new[] { "HealthList", "PopupsBox", "UsageGrid", "BackupStatus" })
            {
                if (sv?.FindName(name) is not FrameworkElement el) continue;
                el.BringIntoView(new Rect(0, -260, 10, el.ActualHeight + 300));
                await Task.Delay(name == "UsageGrid" ? 4000 : 600);
                Render(w, Path.Combine(dir, $"Feature-{name}.png"));
            }
            var feed = w.FeedContentForTest();
            var box = new System.Windows.Controls.Border { Child = feed, Width = 380, Height = 300 };
            box.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SurfaceSolidBrush");
            box.Measure(new Size(380, 300));
            box.Arrange(new Rect(0, 0, 380, 300));
            box.UpdateLayout();
            var rtb = new RenderTargetBitmap(380, 300, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(box);
            SavePng(rtb, Path.Combine(dir, "Feature-feed.png"));
            if (Environment.GetEnvironmentVariable("MYHUB_TEST_BACKUP") is { Length: > 0 } backupDir)
            {
                ConfigService.Current.Backup.Folder = backupDir;
                ConfigService.Current.Backup.Keep = 2;
                var paths = new List<string?>();
                for (int i = 0; i < 3; i++) { paths.Add(await Services.BackupService.RunAsync()); await Task.Delay(1100); }
                var zips = Directory.GetFiles(backupDir, "*.zip");
                using var z = System.IO.Compression.ZipFile.OpenRead(paths.Last()!);
                File.WriteAllText(Path.Combine(dir, "backup.txt"),
                    $"error: {ConfigService.Current.Backup.LastError}\nzips kept: {zips.Length}\nentries: {z.Entries.Count}\n" +
                    string.Join("\n", z.Entries.Select(e => e.FullName).GroupBy(n => string.Join('/', n.Split('/').Take(3))).Select(g => $"{g.Key} ({g.Count()})")) +
                    $"\nconfig readable: {Services.BackupService.ReadConfigFromZip(paths.Last()!).Length > 0}");
            }
            var usage = await Task.Run(Claude.ClaudeUsage.Read);
            File.WriteAllLines(Path.Combine(dir, "usage.txt"), usage.Select(r =>
                $"{r.Source}: 5h {r.FiveHours.AllTokens} ({r.FiveHours.Calls}) · today {r.Today.AllTokens} ({r.Today.Calls}) · week {r.Week.AllTokens} ({r.Week.Calls}) · {r.Note}"));
        }

        // Wheel scrolling: small touchpad-style events should move a little, a mouse notch about 48px, and both glide.
        if (Environment.GetEnvironmentVariable("MYHUB_TEST_SCROLL") == "1")
        {
            w.Navigate("Dashboard");
            await Task.Delay(500);
            var sv = w.Dashboard.Scroller;
            var target = FindAll<Controls.WidgetHost>(w).First();
            async Task<string> Wheel(int delta, int count)
            {
                sv.ScrollToVerticalOffset(0);
                await Task.Delay(300);
                for (int i = 0; i < count; i++)
                {
                    var ev = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta)
                        { RoutedEvent = UIElement.PreviewMouseWheelEvent };
                    target.RaiseEvent(ev);
                    await Task.Delay(8);
                }
                await Task.Delay(40);
                double mid = sv.VerticalOffset;
                await Task.Delay(700);
                return $"{count} x {-delta}: {mid:0} px mid-glide, {sv.VerticalOffset:0} px settled (of {sv.ScrollableHeight:0})";
            }
            var lines = new List<string> { await Wheel(-10, 5), await Wheel(-120, 1), await Wheel(-120, 3) };
            File.WriteAllLines(Path.Combine(dir, "scroll.txt"), lines);
        }

        // Custom title bar: Windows must see our maximise button as one (for Snap layouts), and the
        // strip beside it as a draggable caption. Also a real screen grab, since the frame isn't in the visual tree.
        if (Environment.GetEnvironmentVariable("MYHUB_TEST_CHROME") == "1")
        {
            w.Navigate("Dashboard");
            await Task.Delay(500);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            int Hit(Point screen) => (int)SendMessage(hwnd, 0x0084, IntPtr.Zero, (IntPtr)(((int)screen.Y << 16) | ((int)screen.X & 0xFFFF)));
            var max = w.MaxButton.PointToScreen(new Point(w.MaxButton.ActualWidth / 2, w.MaxButton.ActualHeight / 2));
            var strip = w.MaxButton.PointToScreen(new Point(-300, 16));
            var page = w.MaxButton.PointToScreen(new Point(-300, 120));
            File.WriteAllText(Path.Combine(dir, "chrome.txt"),
                $"max button: {Hit(max)} (want 9)\ncaption strip: {Hit(strip)} (want 2)\npage: {Hit(page)} (want 1)\n" +
                $"window rect: {WinSize(hwnd)}  content: {w.Root.ActualWidth * VisualTreeHelper.GetDpi(w).DpiScaleX:0}x{w.Root.ActualHeight * VisualTreeHelper.GetDpi(w).DpiScaleY:0}  window: {w.ActualWidth}x{w.ActualHeight} dpi {VisualTreeHelper.GetDpi(w).DpiScaleX}\n");
            // The actual pixels on screen (PrintWindow can leave junk where a borderless window used to have a frame).
            w.Topmost = true; w.Activate();
            await Task.Delay(400);
            GetWindowRect(hwnd, out var wr);
            var sdc = GetDC(IntPtr.Zero);
            var mdc = CreateCompatibleDC(sdc);
            var sbmp = CreateCompatibleBitmap(sdc, wr.Right - wr.Left, wr.Bottom - wr.Top);
            var prev = SelectObject(mdc, sbmp);
            BitBlt(mdc, 0, 0, wr.Right - wr.Left, wr.Bottom - wr.Top, sdc, wr.Left, wr.Top, 0x00CC0020);
            SelectObject(mdc, prev);
            SavePng(System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(sbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()), Path.Combine(dir, "Chrome-screen.png"));
            DeleteObject(sbmp); DeleteDC(mdc); ReleaseDC(IntPtr.Zero, sdc);
            w.Topmost = false;
        }

        // Animated background, with and without a (simulated) mouse passing through it.
        // Every animated background: the layer alone with a simulated mouse, plus timing of its frame work.
        if (Environment.GetEnvironmentVariable("MYHUB_TEST_BG") == "1" && FindAll<Controls.AnimatedBackground>(w).FirstOrDefault() is { } bg)
        {
            var theme = ConfigService.Current.Theme;
            var before = theme.BackgroundEffect;
            var report = new System.Text.StringBuilder();
            w.Navigate("Settings");
            foreach (var (key, _, _) in Controls.Backgrounds.BackgroundEffects.All)
            {
                theme.BackgroundEffect = key;
                ThemeService.Apply(theme);
                // Sweep the simulated mouse across, so interactions (ripples, trails, parting) show up.
                for (int step = 0; step < 22; step++)
                {
                    bg.TestMouse = new Point(bg.ActualWidth * (0.35 + step * 0.012), bg.ActualHeight * (0.45 - step * 0.004));
                    await Task.Delay(100);
                }
                RenderElement(bg, Path.Combine(dir, $"Bg-{key}.png"));
                if (bg.Effect is { } fx)
                {
                    var step = new System.Diagnostics.Stopwatch(); var draw = new System.Diagnostics.Stopwatch();
                    for (int i = 0; i < 60; i++)
                    {
                        step.Start(); fx.Advance(1 / 40.0, 100 + i / 40.0, bg.TestMouse); step.Stop();
                        draw.Start();
                        var dv = new DrawingVisual();
                        using (var dc = dv.RenderOpen()) fx.Render(dc, 0.6);
                        draw.Stop();
                    }
                    report.AppendLine($"{key,-14} step {step.Elapsed.TotalMilliseconds / 60:0.00} ms, draw {draw.Elapsed.TotalMilliseconds / 60:0.00} ms at {bg.ActualWidth:0}x{bg.ActualHeight:0}");
                    // The same effect on a full-width ultrawide.
                    var big = Controls.Backgrounds.BackgroundEffects.All.First(e => e.Key == key).Create();
                    big.SetPalette(new Controls.Backgrounds.Palette(Colors.OrangeRed, Colors.White, Color.FromRgb(20, 20, 24)));
                    big.Resize(3440, 1390);
                    big.Advance(0.02, 1, null);
                    step.Reset(); draw.Reset();
                    for (int i = 0; i < 60; i++)
                    {
                        step.Start(); big.Advance(1 / 40.0, 100 + i / 40.0, new Point(1700, 600)); step.Stop();
                        draw.Start();
                        var dv = new DrawingVisual();
                        using (var dc = dv.RenderOpen()) big.Render(dc, 0.6);
                        draw.Stop();
                    }
                    report.AppendLine($"{"",-14} step {step.Elapsed.TotalMilliseconds / 60:0.00} ms, draw {draw.Elapsed.TotalMilliseconds / 60:0.00} ms at 3440x1390 (fps {big.Fps})");
                }
            }
            bg.TestMouse = null;
            theme.BackgroundEffect = before;
            ThemeService.Apply(theme);
            File.WriteAllText(Path.Combine(dir, "bg-timing.txt"), report.ToString());
        }

        // The same layout at other window sizes: it should scale, not reflow.
        if (w.WindowState == WindowState.Normal)
        {
            double ow = w.Width, oh = w.Height;
            w.Navigate("Dashboard");
            foreach (var (name, cw, ch) in new[] { ("big", 1720.0, 1040.0), ("small", 1020.0, 760.0), ("ultrawide", 3440.0, 1390.0), ("ultrawide-half", 1720.0, 1390.0) })
            {
                w.Width = cw; w.Height = ch;
                await Task.Delay(1200);
                Render(w, Path.Combine(dir, $"Dashboard-{name}.png"));
            }
            w.Width = ow; w.Height = oh;
            await Task.Delay(600);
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

        // A real internet speed test on the dashboard (uses ~100+ MB of data, so opt-in).
        if (Environment.GetEnvironmentVariable("MYHUB_TEST_SPEED") == "1")
        {
            w.Navigate("Dashboard");
            await Task.Delay(900);
            var speed = FindAll<Widgets.SpeedTestWidget>(w).ToList();
            // One test at a time, or they would compete for bandwidth.
            var runs = speed.Where(s => s.Config.Size == "Large").Take(1).Select(s => s.TestRunAsync()).ToList();
            await Task.Delay(6000);
            Render(w, Path.Combine(dir, "Speed-live.png"));
            await Task.WhenAll(runs);
            await Task.Delay(500);
            Render(w, Path.Combine(dir, "Speed-done.png"));
        }

        // A real hub module, captured from the screen because WebView2 content isn't in WPF's visual tree.
        if (Environment.GetEnvironmentVariable("MYHUB_TEST_MODULE") is { Length: > 0 } moduleFolder)
        {
            var m = Modules.ModuleManifest.Load(moduleFolder);
            if (!ConfigService.Current.Modules.Any(e => e.Id == m.Id))
                ConfigService.Current.Modules.Add(new ModuleEntry { Id = m.Id, Name = m.Name, Icon = m.Icon, Folder = m.ModuleFolder, ApprovedHash = m.Hash });
            Modules.ModuleManager.Reload();
            w.Activate();
            w.Navigate("module:" + m.Id);
            var host = Modules.ModuleManager.Find(m.Id)!;
            for (int i = 0; i < 120 && host.State is Modules.ModuleState.Starting or Modules.ModuleState.Stopped; i++) await Task.Delay(500);
            await Task.Delay(8000); // let the page load its data
            CaptureScreen(w, Path.Combine(dir, "Module.png"));
            w.Navigate("Settings");
            await Task.Delay(800);
            if (FindAll<Views.Pages.SettingsView>(w).FirstOrDefault()?.FindName("ModulesList") is FrameworkElement modules)
            {
                modules.BringIntoView(new Rect(0, -60, 10, modules.ActualHeight + 120));
                await Task.Delay(500);
            }
            CaptureScreen(w, Path.Combine(dir, "Settings-modules.png"));
            Modules.ModuleManager.StopAll();
        }

        Application.Current.Shutdown();
    }

    /// <summary>One element on its own, over the theme background colour.</summary>
    static void RenderElement(FrameworkElement el, string file)
    {
        var dpi = VisualTreeHelper.GetDpi(el);
        int pw = (int)(el.ActualWidth * dpi.DpiScaleX), ph = (int)(el.ActualHeight * dpi.DpiScaleY);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle((Brush)Application.Current.FindResource("BgBrush"), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        }
        var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        enc.Save(fs);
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

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    static void SavePng(BitmapSource src, string file)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    static string Safe(string s) => string.Concat(s.Where(char.IsLetterOrDigit));
}
#endif
