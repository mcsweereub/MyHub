using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyHub.Interop;
using MyHub.Models;

namespace MyHub.Services;

public static class IconService
{
    public const int DefaultSize = 96;
    static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico" };

    public static ImageSource? GetIcon(AppEntry app, int size = DefaultSize)
    {
        var key = $"{app.IconPath}|{app.Path}|{size}";
        if (Cache.TryGetValue(key, out var cached)) return cached;

        ImageSource? img = null;
        // PathSafety.IsRemote is checked before File.Exists: probing a UNC path makes Windows
        // authenticate to that server, leaking the user's NTLM hash without any click.
        if (!string.IsNullOrWhiteSpace(app.IconPath) && !PathSafety.IsRemote(app.IconPath) && File.Exists(app.IconPath))
        {
            img = ImageExts.Contains(Path.GetExtension(app.IconPath).ToLowerInvariant())
                ? LoadImageFile(app.IconPath, size)
                : GetShellIcon(app.IconPath, size);
        }
        img ??= GetShellIcon(app.Path, size);
        Cache[key] = img;
        return img;
    }

    static ImageSource? LoadImageFile(string path, int size)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.UriSource = new Uri(path);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = size;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    /// <summary>Gets the icon Windows shows for a file, folder, shortcut or shell:AppsFolder item.</summary>
    public static ImageSource? GetShellIcon(string? path, int size = DefaultSize)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        // Only the Apps folder namespace is allowed: other shell: locations can point at the network.
        string? parsing = path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            ? (path.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase) ? path : null)
            : PathUtil.Resolve(path);
        if (parsing == null) return null;

        IntPtr hbmp = IntPtr.Zero;
        try
        {
            var iid = typeof(Native.IShellItemImageFactory).GUID;
            if (Native.SHCreateItemFromParsingName(parsing, IntPtr.Zero, ref iid, out var factory) != 0 || factory == null)
                return null;
            try
            {
                var sz = new Native.SIZE { cx = size, cy = size };
                if (factory.GetImage(sz, Native.SIIGBF_ICONONLY, out hbmp) != 0 || hbmp == IntPtr.Zero)
                    return null;
            }
            finally { Marshal.ReleaseComObject(factory); }
            return FromHBitmap(hbmp);
        }
        catch { return null; }
        finally
        {
            if (hbmp != IntPtr.Zero) Native.DeleteObject(hbmp);
        }
    }

    /// <summary>Copies a 32bpp DIB keeping its alpha channel (CreateBitmapSourceFromHBitmap drops it).</summary>
    static BitmapSource? FromHBitmap(IntPtr hbmp)
    {
        int got = Native.GetObject(hbmp, Marshal.SizeOf<Native.DIBSECTION>(), out var ds);
        var bm = ds.dsBm;
        if (got == 0 || bm.bmBitsPixel != 32 || bm.bmBits == IntPtr.Zero)
        {
            var fallback = Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            fallback.Freeze();
            return fallback;
        }

        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight), stride = bm.bmWidthBytes;
        var raw = new byte[h * stride];
        Marshal.Copy(bm.bmBits, raw, 0, raw.Length);

        // Shell DIBs are bottom-up: flip so row 0 is the top.
        var buf = new byte[raw.Length];
        for (int y = 0; y < h; y++)
            Buffer.BlockCopy(raw, (h - 1 - y) * stride, buf, y * stride, stride);

        bool anyAlpha = false;
        for (int i = 3; i < buf.Length; i += 4) if (buf[i] != 0) { anyAlpha = true; break; }
        if (!anyAlpha) for (int i = 3; i < buf.Length; i += 4) buf[i] = 255;

        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, buf, stride);
        src.Freeze();
        return src;
    }
}

public static class PathUtil
{
    /// <summary>True for web addresses and URI schemes like "ms-settings:" or "mailto:" (not drive paths).</summary>
    public static bool IsUrl(string p) => p.Contains("://") || (p.IndexOf(':') > 1 && !p.Contains('\\'));

    /// <summary>
    /// Turns "notepad" / "%windir%\x.exe" / "C:\..." into a full existing path, or null.
    /// Network paths are never touched unless <paramref name="allowRemote"/> is set, which is
    /// only done for actions the user explicitly asked for (launching, opening a location).
    /// </summary>
    public static string? Resolve(string? path, bool allowRemote = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (IsUrl(p)) return null;
        if (!allowRemote && PathSafety.IsRemote(p)) return null;
        try
        {
            if (Path.IsPathRooted(p)) return File.Exists(p) || Directory.Exists(p) ? p : null;

            var dirs = new List<string> { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) };
            dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
            foreach (var d in dirs)
            {
                if (!allowRemote && PathSafety.IsRemote(d)) continue;
                foreach (var candidate in new[] { p, p + ".exe" })
                {
                    var full = Path.Combine(d.Trim(), candidate);
                    if (File.Exists(full)) return full;
                }
            }
        }
        catch { }
        return null;
    }
}
