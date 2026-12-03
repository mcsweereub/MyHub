using System.IO;
using System.Security.Principal;
using System.Windows;
using MyHub.Helpers;
using MyHub.Services;

namespace MyHub;

public partial class App : Application
{
    // Session-local and tied to the user's SID, so other users and sessions can't squat on or
    // signal our instance (an unprefixed name could collide with another account's MyHub).
    static readonly string UserTag = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
    static readonly string MutexName = $@"Local\MyHub.SingleInstance.{UserTag}";
    static readonly string ShowEventName = $@"Local\MyHub.ShowWindow.{UserTag}";

    Mutex? _mutex;
    EventWaitHandle? _showEvent;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SmoothScroll.Register();
        var args = e.Args;
        string? captureDir = null;

        // Started by Claude Code as its "myhub" MCP server: relay stdin/stdout to the running MyHub.
        if (args.Contains("--mcp-bridge"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = await Claude.McpBridge.RunAsync();
            Shutdown(code);
            return;
        }

#if DEBUG
        // Developer checks; compiled out of the installed (Release) build.
        if (args.Contains("--selftest"))
        {
            Diagnostics.DevTools.SelfTest(ArgAfter(args, "--selftest") ?? Path.GetTempPath());
            Shutdown();
            return;
        }
        if (args.Contains("--moduletest"))
        {
            int i = Array.IndexOf(args, "--moduletest");
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await Diagnostics.DevTools.ModuleTestAsync(args[i + 1], args[i + 2]);
            Shutdown();
            return;
        }
        captureDir = ArgAfter(args, "--capture");
#endif

        if (captureDir == null && !EnsureSingleInstance())
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            LogError(ex.Exception);
            HubDialog.Alert(null, "Something went wrong", ex.Exception.Message);
            ex.Handled = true;
        };

        ConfigService.Load();
        ThemeService.Apply(ConfigService.Current.Theme);
        // Signing out or shutting down can end the process without a normal close: save first,
        // including any edit still waiting in the save-soon timer (notes, converter amount).
        SessionEnding += (_, _) => { if (ConfigService.IsLoaded) ConfigService.Save(); };
        if (captureDir == null) Claude.HubMcpServer.Start();

        var window = new MainWindow();
        MainWindow = window;
        if (args.Contains("--minimized")) window.WindowState = WindowState.Minimized;
        window.Show();

#if DEBUG
        if (captureDir != null) Diagnostics.DevTools.Capture(window, captureDir);
#endif
    }

    /// <summary>Only one MyHub runs; launching it again brings the existing window forward.</summary>
    bool EnsureSingleInstance()
    {
        _mutex = new Mutex(true, MutexName, out bool created);
        if (!created)
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            return false;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var listener = new Thread(() =>
        {
            while (_showEvent.WaitOne())
            {
                try { Dispatcher.Invoke(() => (MainWindow as MainWindow)?.Summon()); }
                catch { return; }
            }
        }) { IsBackground = true };
        listener.Start();
        return true;
    }

    static string? ArgAfter(string[] args, string flag)
    {
        int i = Array.IndexOf(args, flag);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    static void LogError(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(ConfigService.DataDir);
            var log = Path.Combine(ConfigService.DataDir, "error.log");
            // Keep the log bounded so a crash loop can't fill the disk.
            if (File.Exists(log) && new FileInfo(log).Length > 1024 * 1024) File.Move(log, log + ".old", true);
            File.AppendAllText(log, $"[{DateTime.Now:u}] {ex}\n\n");
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ConfigService.IsLoaded) ConfigService.Save();
        base.OnExit(e);
    }
}
