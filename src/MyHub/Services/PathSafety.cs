using System.IO;

namespace MyHub.Services;

/// <summary>
/// Guards against touching network locations in the background. Any file access to a UNC path
/// (\\server\share), a file:// URI with a host, or a mapped network drive makes Windows try to
/// sign in to that server, which hands it the user's NTLM hash. Icons, previews and background
/// images are loaded automatically, so they must only ever read local files.
/// </summary>
public static class PathSafety
{
    public static bool IsRemote(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));

        // \\server\share, //server/share, \\?\UNC\..., \\.\ device paths
        if (p.StartsWith(@"\\") || p.StartsWith("//")) return true;

        if (p.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(p, UriKind.Absolute, out var uri)) return true;   // can't tell: treat as unsafe
            if (uri.IsUnc || !string.IsNullOrEmpty(uri.Host)) return true;
            p = uri.LocalPath;
        }

        // Mapped network drive (Z:\ -> \\server\share)
        if (p.Length >= 2 && p[1] == ':' && char.IsLetter(p[0]))
        {
            try { return new DriveInfo(p[..1]).DriveType == DriveType.Network; }
            catch { return true; }
        }
        return false;
    }
}
