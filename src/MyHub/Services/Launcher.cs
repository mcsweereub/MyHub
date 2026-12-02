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
                // The id is passed to explorer as one quoted argument; a quote inside it could
                // smuggle extra explorer switches in, so refuse it outright.
                if (app.Path.Contains('"')) throw new InvalidOperationException("This app's target isn't valid.");
                psi.FileName = "explorer.exe";
                psi.Arguments = $"\"{app.Path}\"";
            }
            else
            {
                psi.FileName = Environment.ExpandEnvironmentVariables(app.Path.Trim().Trim('"'));
                psi.Arguments = app.Arguments ?? "";
                // The user clicked to launch, so a network target is fine here.
                var resolved = PathUtil.Resolve(app.Path, allowRemote: true);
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

    // Only called from an explicit "Open file location" click, so network paths are allowed.
    public static bool CanOpenLocation(AppEntry app) => PathUtil.Resolve(app.Path, allowRemote: true) != null;

    public static void OpenLocation(AppEntry app)
    {
        var p = PathUtil.Resolve(app.Path, allowRemote: true);
        if (p == null) return;
        if (File.Exists(p)) Process.Start("explorer.exe", $"/select,\"{p}\"");
        else Process.Start("explorer.exe", $"\"{p}\"");
    }

    /// <summary>Opens a web page in the default browser. Anything other than http(s) is refused.</summary>
    public static void OpenWebPage(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            HubDialog.Alert(null, "Couldn't open", "Only web addresses (http or https) can be opened here.");
            return;
        }
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { HubDialog.Alert(null, "Couldn't open", ex.Message); }
    }
}
