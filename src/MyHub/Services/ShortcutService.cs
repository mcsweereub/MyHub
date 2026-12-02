using System.IO;

namespace MyHub.Services;

/// <summary>Creates .lnk shortcuts for the Start Menu, Desktop and Startup folder.</summary>
public static class ShortcutService
{
    public static string ExePath => Environment.ProcessPath ?? "";

    public static string StartMenuLink =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "MyHub.lnk");

    public static string DesktopLink =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "MyHub.lnk");

    public static string StartupLink =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "MyHub.lnk");

    public static bool IsDevBuild =>
        ExePath.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) ||
        ExePath.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase);

    public static void Create(string linkPath, string arguments = "")
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell unavailable");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic lnk = shell.CreateShortcut(linkPath);
        lnk.TargetPath = ExePath;
        lnk.Arguments = arguments;
        lnk.WorkingDirectory = Path.GetDirectoryName(ExePath) ?? "";
        lnk.IconLocation = ExePath + ",0";
        lnk.Description = "MyHub - your apps and dashboard in one place";
        lnk.Save();
    }

    public static void Remove(string linkPath)
    {
        if (File.Exists(linkPath)) File.Delete(linkPath);
    }

    public static bool Exists(string linkPath) => File.Exists(linkPath);
}
