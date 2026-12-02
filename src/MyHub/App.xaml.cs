using System.IO;
using System.Windows;
using MyHub.Diagnostics;
using MyHub.Helpers;
using MyHub.Services;

namespace MyHub;

public partial class App : Application
{
    const string MutexName = "MyHub.SingleInstance.v1";
    const string ShowEventName = "MyHub.ShowWindow.v1";

    Mutex? _mutex;
    EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;

        if (args.Contains("--selftest"))
        {
            DevTools.SelfTest(ArgAfter(args, "--selftest") ?? Path.GetTempPath());
            Shutdown();
            return;
        }

        string? captureDir = ArgAfter(args, "--capture");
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

        var window = new MainWindow();
        MainWindow = window;
        if (args.Contains("--minimized")) window.WindowState = WindowState.Minimized;
        window.Show();

        if (captureDir != null) DevTools.Capture(window, captureDir);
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
            File.AppendAllText(Path.Combine(ConfigService.DataDir, "error.log"), $"[{DateTime.Now:u}] {ex}\n\n");
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ConfigService.IsLoaded) ConfigService.Save();
        base.OnExit(e);
    }
}
