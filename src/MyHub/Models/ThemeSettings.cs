namespace MyHub.Models;

public class ThemeSettings
{
    public string Name { get; set; } = "Midnight";
    public string Background { get; set; } = "#0E1014";
    public string Surface { get; set; } = "#171A21";
    public string SurfaceAlt { get; set; } = "#20242E";
    public string Line { get; set; } = "#2A2F3B";
    public string Text { get; set; } = "#E9EBF1";
    public string SubText { get; set; } = "#8A91A5";
    public string Accent { get; set; } = "#7C8CFF";

    public double CornerRadius { get; set; } = 14;
    public double SurfaceOpacity { get; set; } = 1.0;
    public string FontFamily { get; set; } = "Segoe UI";
    public string? BackgroundImage { get; set; }
    public double BackgroundImageOpacity { get; set; } = 0.35;
    /// <summary>Animated generated background: "none" or a key from BackgroundEffects.All (helix, aurora…).</summary>
    public string BackgroundEffect { get; set; } = "none";
    public double BackgroundEffectStrength { get; set; } = 0.6;

    public ThemeSettings Clone() => (ThemeSettings)MemberwiseClone();

    /// <summary>Copies the palette only, keeping font, radius and background image.</summary>
    public void CopyColorsFrom(ThemeSettings o)
    {
        Name = o.Name;
        Background = o.Background;
        Surface = o.Surface;
        SurfaceAlt = o.SurfaceAlt;
        Line = o.Line;
        Text = o.Text;
        SubText = o.SubText;
        Accent = o.Accent;
    }
}

public static class ThemePresets
{
    static ThemeSettings P(string name, string bg, string surface, string alt, string line,
                           string text, string sub, string accent) => new()
    {
        Name = name, Background = bg, Surface = surface, SurfaceAlt = alt, Line = line,
        Text = text, SubText = sub, Accent = accent,
    };

    public static readonly IReadOnlyList<ThemeSettings> All = new[]
    {
        P("Midnight", "#0E1014", "#171A21", "#20242E", "#2A2F3B", "#E9EBF1", "#8A91A5", "#7C8CFF"),
        P("Daylight", "#F3F4F7", "#FFFFFF", "#ECEEF2", "#DDE0E7", "#1B1F29", "#646B7D", "#3D63F2"),
        P("Forest",   "#0D1411", "#141E19", "#1B2822", "#26362E", "#E3EFE8", "#86A193", "#4FD18B"),
        P("Sunset",   "#1A1014", "#24161C", "#2F1D25", "#3C2630", "#F6E9EC", "#B2909A", "#FF8A5C"),
        P("Ocean",    "#0A1220", "#101B2E", "#16243B", "#1F3150", "#E4EDFA", "#8399B8", "#38BDF8"),
        P("Graphite", "#161616", "#1F1F1F", "#292929", "#333333", "#EDEDED", "#9A9A9A", "#E5E5E5"),
        P("Rose",     "#FBF5F6", "#FFFFFF", "#F5EBED", "#EBDADE", "#2A1D21", "#7D676D", "#E0517A"),
        P("Grape",    "#120E1A", "#1A1525", "#231C31", "#2E2540", "#EEE8F8", "#9B8FB3", "#B57CFF"),
    };
}
