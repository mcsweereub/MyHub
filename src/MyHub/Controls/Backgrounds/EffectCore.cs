using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MyHub.Controls.Backgrounds;

/// <summary>The animated backgrounds, in the order Settings lists them.</summary>
public static class BackgroundEffects
{
    public static readonly (string Key, string Label, Func<BgEffect> Create)[] All =
    {
        ("helix", "Double helix", () => new HelixEffect()),
        ("helix2", "Helix 2.0", () => new Helix2Effect()),
        ("constellation", "Constellation", () => new ConstellationEffect()),
        ("flow", "Flow field", () => new FlowFieldEffect()),
        ("topo", "Topographic", () => new TopographicEffect()),
        ("aurora", "Aurora", () => new AuroraEffect()),
        ("ripple", "Ripple grid", () => new RippleGridEffect()),
        ("orbits", "Orbits", () => new OrbitsEffect()),
        ("glyphs", "Falling glyphs", () => new GlyphRainEffect()),
        ("voronoi", "Voronoi cells", () => new VoronoiEffect()),
        ("weather", "Live weather", () => new WeatherEffect()),
        ("stars", "Starfield", () => new StarfieldEffect()),
    };

    public static bool IsKnown(string? key) => All.Any(e => e.Key == key);
}

/// <summary>Theme colours for effects, with brushes and pens pre-made at fixed opacity steps so frames allocate nothing.</summary>
public sealed class Palette
{
    public const int Steps = 32;
    public readonly Color Accent, Mix, Text, Bg, Alt;
    public readonly Brush[] A = new Brush[Steps], B = new Brush[Steps], T = new Brush[Steps], C = new Brush[Steps];
    public readonly Pen[] PA = new Pen[Steps], PB = new Pen[Steps], PT = new Pen[Steps];
    public readonly bool Dark;

    public Palette(Color accent, Color text, Color bg)
    {
        Accent = accent; Text = text; Bg = bg;
        Mix = Lerp(accent, text, 0.5);
        Alt = HueShift(accent, 0.12);
        Dark = (0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B) < 140;
        for (int i = 0; i < Steps; i++)
        {
            byte al = (byte)(255 * (i + 1) / Steps);
            A[i] = Frozen(new SolidColorBrush(WithA(Accent, al)));
            B[i] = Frozen(new SolidColorBrush(WithA(Mix, al)));
            T[i] = Frozen(new SolidColorBrush(WithA(Text, al)));
            C[i] = Frozen(new SolidColorBrush(WithA(Alt, al)));
            PA[i] = Frozen(new Pen(A[i], 1));
            PB[i] = Frozen(new Pen(B[i], 1));
            PT[i] = Frozen(new Pen(T[i], 1));
        }
    }

    /// <summary>Index into the step arrays for an opacity 0..1 (already multiplied by strength).</summary>
    public static int Lvl(double a) => Math.Clamp((int)(a * Steps), 0, Steps - 1);
    public static bool Visible(double a) => a >= 1.0 / Steps * 0.5;

    public static Color WithA(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
    public static Color Lerp(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static Color HueShift(Color c, double shift)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = 0, s = max == 0 ? 0 : d / max, v = max;
        if (d > 0)
            h = max == r ? ((g - b) / d + (g < b ? 6 : 0)) / 6 : max == g ? ((b - r) / d + 2) / 6 : ((r - g) / d + 4) / 6;
        if (s < 0.15) { s = 0.5; } // grey accents still get a colourful second hue
        h = (h + shift) % 1;
        int i = (int)(h * 6); double f = h * 6 - i, p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
        (r, g, b) = (i % 6) switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    public static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
}

/// <summary>
/// One animated background. The host calls Resize, then Advance and Render each frame.
/// Effects keep their state in arrays sized up front and draw with the palette's frozen brushes.
/// </summary>
public abstract class BgEffect
{
    protected double W, H;
    /// <summary>Seconds of animation so far (frozen when Windows animations are off).</summary>
    protected double T;
    /// <summary>Mouse position over the background, or null.</summary>
    protected Point? Mouse;
    protected Palette P = null!;
    protected readonly Random Rnd = new(7);

    /// <summary>Frames per second while the window is active (the host uses less in the background).</summary>
    public virtual int Fps => 40;

    public void SetPalette(Palette p) { P = p; OnPalette(); }
    protected virtual void OnPalette() { }

    public void Resize(double w, double h)
    {
        if (Math.Abs(w - W) < 0.5 && Math.Abs(h - H) < 0.5) return;
        W = w; H = h;
        OnResize();
    }
    protected virtual void OnResize() { }

    public void Advance(double dt, double t, Point? mouse)
    {
        T = t;
        Mouse = mouse;
        if (W > 10 && H > 10) Step(dt);
    }

    protected abstract void Step(double dt);
    public abstract void Render(DrawingContext dc, double strength);

    /// <summary>Mouse push/fade helper: 0 far away, 1 at the pointer.</summary>
    protected double Near(Point p, double radius)
    {
        if (Mouse is not { } m) return 0;
        double dx = p.X - m.X, dy = p.Y - m.Y, d2 = dx * dx + dy * dy;
        return d2 >= radius * radius ? 0 : 1 - Math.Sqrt(d2) / radius;
    }
}

/// <summary>
/// A low-resolution premultiplied BGRA bitmap for effects drawn per pixel (glows, trails, cells).
/// It's drawn stretched over the window with smooth scaling, so a quarter-size buffer looks soft, not blocky.
/// </summary>
public sealed class PixelLayer
{
    public int Width { get; private set; }
    public int Height { get; private set; }
    public double Scale { get; private set; } = 1;
    public uint[] Pixels = Array.Empty<uint>();
    WriteableBitmap? _bmp;

    public void Resize(double w, double h, double scale)
    {
        Scale = scale;
        int pw = Math.Max(4, (int)Math.Ceiling(w / scale)), ph = Math.Max(4, (int)Math.Ceiling(h / scale));
        if (pw == Width && ph == Height && _bmp != null) return;
        Width = pw; Height = ph;
        Pixels = new uint[pw * ph];
        _bmp = new WriteableBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32, null);
    }

    public void Clear() => Array.Clear(Pixels);

    /// <summary>Multiplies every pixel (all channels, premultiplied) by f/256: fades trails.</summary>
    public void Fade(int f)
    {
        var px = Pixels;
        for (int i = 0; i < px.Length; i++)
        {
            uint p = px[i];
            if (p == 0) continue;
            uint rb = ((p & 0x00FF00FFu) * (uint)f >> 8) & 0x00FF00FFu;
            uint ag = (((p >> 8) & 0x00FF00FFu) * (uint)f) & 0xFF00FF00u;
            px[i] = rb | ag;
        }
    }

    public static uint Pack(Color c, double a)
    {
        uint al = (uint)Math.Clamp(a * 255, 0, 255);
        return (al << 24) | ((c.R * al / 255) << 16) | ((c.G * al / 255) << 8) | (c.B * al / 255);
    }

    /// <summary>Paints colour c at opacity a over the pixel (source-over, premultiplied).</summary>
    public void Blend(int x, int y, Color c, double a)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        ref uint d = ref Pixels[y * Width + x];
        uint sa = (uint)Math.Clamp(a * 255, 0, 255);
        if (sa == 0) return;
        uint inv = 255 - sa;
        uint da = d >> 24, dr = (d >> 16) & 255, dg = (d >> 8) & 255, db = d & 255;
        uint na = sa + da * inv / 255;
        uint nr = c.R * sa / 255 + dr * inv / 255;
        uint ng = c.G * sa / 255 + dg * inv / 255;
        uint nb = c.B * sa / 255 + db * inv / 255;
        d = (na << 24) | (nr << 16) | (ng << 8) | nb;
    }

    /// <summary>Line in layer pixels (DDA), blending each step.</summary>
    public void Line(double x0, double y0, double x1, double y1, Color c, double a)
    {
        double dx = x1 - x0, dy = y1 - y0;
        int n = (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)));
        if (n > 40) return; // wrapped around an edge
        if (n == 0) { Blend((int)x0, (int)y0, c, a); return; }
        for (int i = 0; i <= n; i++) Blend((int)(x0 + dx * i / n), (int)(y0 + dy * i / n), c, a);
    }

    public void Draw(DrawingContext dc, double w, double h, double opacity)
    {
        if (_bmp == null) return;
        var px = Pixels;
        _bmp.WritePixels(new Int32Rect(0, 0, Width, Height), px, Width * 4, 0);
        dc.PushOpacity(opacity);
        dc.DrawImage(_bmp, new Rect(0, 0, Width * Scale, Height * Scale));
        dc.Pop();
    }
}

/// <summary>Classic improved Perlin noise (2D and 3D), roughly -1..1.</summary>
public static class Noise
{
    static readonly int[] Perm = Build();

    static int[] Build()
    {
        var p = Enumerable.Range(0, 256).ToArray();
        var r = new Random(1337);
        for (int i = 255; i > 0; i--) { int j = r.Next(i + 1); (p[i], p[j]) = (p[j], p[i]); }
        var perm = new int[512];
        for (int i = 0; i < 512; i++) perm[i] = p[i & 255];
        return perm;
    }

    static double Fade(double t) => t * t * t * (t * (t * 6 - 15) + 10);
    static double Lerp(double t, double a, double b) => a + t * (b - a);

    static double Grad(int hash, double x, double y, double z)
    {
        int h = hash & 15;
        double u = h < 8 ? x : y, v = h < 4 ? y : h is 12 or 14 ? x : z;
        return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v);
    }

    public static double Get(double x, double y, double z = 0)
    {
        int X = (int)Math.Floor(x) & 255, Y = (int)Math.Floor(y) & 255, Z = (int)Math.Floor(z) & 255;
        x -= Math.Floor(x); y -= Math.Floor(y); z -= Math.Floor(z);
        double u = Fade(x), v = Fade(y), w = Fade(z);
        var p = Perm;
        int A = p[X] + Y, AA = p[A] + Z, AB = p[A + 1] + Z, B = p[X + 1] + Y, BA = p[B] + Z, BB = p[B + 1] + Z;
        return Lerp(w,
            Lerp(v, Lerp(u, Grad(p[AA], x, y, z), Grad(p[BA], x - 1, y, z)), Lerp(u, Grad(p[AB], x, y - 1, z), Grad(p[BB], x - 1, y - 1, z))),
            Lerp(v, Lerp(u, Grad(p[AA + 1], x, y, z - 1), Grad(p[BA + 1], x - 1, y, z - 1)), Lerp(u, Grad(p[AB + 1], x, y - 1, z - 1), Grad(p[BB + 1], x - 1, y - 1, z - 1))));
    }
}

/// <summary>Current conditions from the Weather widget, for the live weather background.</summary>
public static class WeatherNow
{
    /// <summary>WMO weather code, or null if no Weather widget has loaded.</summary>
    public static int? Code { get; private set; }
    public static bool IsDay { get; private set; } = true;
    public static double WindKmh { get; private set; }
    public static event Action? Changed;

    public static void Set(int code, bool isDay, double windKmh)
    {
        if (Code == code && IsDay == isDay && Math.Abs(WindKmh - windKmh) < 1) return;
        Code = code; IsDay = isDay; WindKmh = windKmh;
        Changed?.Invoke();
    }
}
