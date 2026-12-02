using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using MyHub.Helpers;
using MyHub.Models;

namespace MyHub.Services;

public static class Launcher
{
    public static bool IsShellApp(AppEntry app) =>
        app.Path.StartsWith("shell:AppsFolder", StringComparison.OrdinalIgnoreCase);

    public static void Launch(AppEntry app, bool forceAdmin = false)
    {
        try
        {
            var psi = new ProcessStartInfo { UseShellExecute = true };
            if (IsShellApp(app))
            {
                psi.FileName = "explorer.exe";
                psi.Arguments = app.Path;
            }
            else
            {
                psi.FileName = Environment.ExpandEnvironmentVariables(app.Path.Trim().Trim('"'));
                psi.Arguments = app.Arguments ?? "";
                var resolved = PathUtil.Resolve(app.Path);
                if (!string.IsNullOrWhiteSpace(app.WorkingDirectory))
                    psi.WorkingDirectory = Environment.ExpandEnvironmentVariables(app.WorkingDirectory);
                else if (resolved != null && File.Exists(resolved))
                    psi.WorkingDirectory = Path.GetDirectoryName(resolved) ?? "";
                if (forceAdmin || app.RunAsAdmin) psi.Verb = "runas";
            }

            Process.Start(psi);
            app.LaunchCount++;
            app.LastLaunched = DateTime.Now;
            ConfigService.NotifyAppsChanged();

            if (ConfigService.Current.MinimizeOnLaunch && Application.Current.MainWindow is { } w)
                w.WindowState = WindowState.Minimized;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // User cancelled the UAC prompt.
        }
        catch (Exception ex)
        {
            HubDialog.Alert(null, $"Couldn't open {app.Name}", ex.Message);
        }
    }

    public static bool CanOpenLocation(AppEntry app) => PathUtil.Resolve(app.Path) != null;

    public static void OpenLocation(AppEntry app)
    {
        var p = PathUtil.Resolve(app.Path);
        if (p == null) return;
        if (File.Exists(p)) Process.Start("explorer.exe", $"/select,\"{p}\"");
        else Process.Start("explorer.exe", $"\"{p}\"");
    }

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { HubDialog.Alert(null, "Couldn't open", ex.Message); }
    }
}
