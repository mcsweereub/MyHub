using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyHub.Interop;
using MyHub.Models;

namespace MyHub.Services;

public static class ThemeService
{
    public static event Action? ThemeChanged;

    static string? _imgPath;
    static ImageSource? _img;

    public static bool TryParseColor(string? hex, out Color c)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex))
            {
                var s = hex.Trim();
                if (!s.StartsWith('#')) s = "#" + s;
                c = (Color)ColorConverter.ConvertFromString(s);
                return true;
            }
        }
        catch { }
        c = default;
        return false;
    }

    public static Color ParseColor(string? hex, Color fallback) => TryParseColor(hex, out var c) ? c : fallback;
    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    public static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
    static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    static SolidColorBrush B(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static void Apply(ThemeSettings t)
    {
        var r = Application.Current.Resources;
        var bg = ParseColor(t.Background, Colors.Black);
        var surface = ParseColor(t.Surface, Colors.Black);
        var alt = ParseColor(t.SurfaceAlt, Colors.Black);
        var line = ParseColor(t.Line, Colors.Gray);
        var text = ParseColor(t.Text, Colors.White);
        var sub = ParseColor(t.SubText, Colors.Gray);
        var accent = ParseColor(t.Accent, Colors.CornflowerBlue);
        byte surfA = (byte)Math.Round(Math.Clamp(t.SurfaceOpacity, 0.2, 1) * 255);

        r["BgColor"] = bg;
        r["TextColor"] = text;
        r["AccentColor"] = accent;
        r["BgBrush"] = B(bg);
        r["SurfaceBrush"] = B(WithAlpha(surface, surfA));
        r["SurfaceAltBrush"] = B(alt);
        r["SurfaceSolidBrush"] = B(surface); // popups: nothing behind them to show through
        r["LineBrush"] = B(line);
        r["TextBrush"] = B(text);
        r["SubTextBrush"] = B(sub);
        r["AccentBrush"] = B(accent);
        r["AccentSoftBrush"] = B(WithAlpha(accent, 0x30));
        r["HoverBrush"] = B(WithAlpha(text, 0x12));
        r["PressedBrush"] = B(WithAlpha(text, 0x22));
        r["OnAccentBrush"] = B(Luminance(accent) > 0.6 ? Color.FromRgb(0x10, 0x12, 0x16) : Colors.White);
        r["Radius"] = new CornerRadius(t.CornerRadius);
        r["RadiusSmall"] = new CornerRadius(Math.Round(t.CornerRadius * 0.6));

        try { r["HubFont"] = new FontFamily(string.IsNullOrWhiteSpace(t.FontFamily) ? "Segoe UI" : t.FontFamily); }
        catch { r["HubFont"] = new FontFamily("Segoe UI"); }

        var img = LoadImage(t.BackgroundImage);
        if (img != null) r["BgImage"] = img; else r.Remove("BgImage");
        r["BgImageOpacity"] = Math.Clamp(t.BackgroundImageOpacity, 0, 1);
        r["BgEffect"] = Controls.Backgrounds.BackgroundEffects.IsKnown(t.BackgroundEffect) ? t.BackgroundEffect : "none";
        r["BgEffectStrength"] = Math.Clamp(t.BackgroundEffectStrength, 0.1, 1);

        foreach (Window w in Application.Current.Windows) ApplyChrome(w);
        ThemeChanged?.Invoke();
    }

    static ImageSource? LoadImage(string? path)
    {
        // Loaded automatically at startup, so never follow a network path (see PathSafety).
        if (string.IsNullOrWhiteSpace(path) || PathSafety.IsRemote(path) || !File.Exists(path)) return null;
        if (path == _imgPath) return _img;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.UriSource = new Uri(path);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 2560;
            bi.EndInit();
            bi.Freeze();
            _imgPath = path;
            _img = bi;
            return bi;
        }
        catch { return null; }
    }

    /// <summary>Colours the native title bar to match the theme (Windows 11).</summary>
    public static void ApplyChrome(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        var r = Application.Current.Resources;
        var bg = r["BgColor"] is Color b ? b : Colors.Black;
        var text = r["TextColor"] is Color t ? t : Colors.White;
        try
        {
            int dark = Luminance(bg) < 0.5 ? 1 : 0;
            Native.DwmSetWindowAttribute(hwnd, 20, ref dark, 4);          // immersive dark mode
            int caption = bg.R | (bg.G << 8) | (bg.B << 16);
            Native.DwmSetWindowAttribute(hwnd, 35, ref caption, 4);       // caption colour
            int captionText = text.R | (text.G << 8) | (text.B << 16);
            Native.DwmSetWindowAttribute(hwnd, 36, ref captionText, 4);   // caption text colour
        }
        catch { }
    }

    /// <summary>Hooks a window so it gets themed chrome when created.</summary>
    public static void Attach(Window w) => w.SourceInitialized += (_, _) => ApplyChrome(w);
}
