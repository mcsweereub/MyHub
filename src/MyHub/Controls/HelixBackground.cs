using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace MyHub.Controls;

/// <summary>
/// Generated animated background: a slowly turning double helix of glowing points with faint rungs,
/// plus drifting dust. Points near the mouse are pushed aside and fade a little, then spring back,
/// so it reacts gently without getting in the way. Colours come from the theme's accent and text.
/// Draws nothing (and costs nothing) when the mode is "none"; pauses while the window is hidden
/// or minimised, and stays still when Windows animations are turned off.
/// </summary>
public class HelixBackground : FrameworkElement
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(string), typeof(HelixBackground), new PropertyMetadata("none", (d, _) => ((HelixBackground)d).UpdateRunning()));
    public static readonly DependencyProperty StrengthProperty = DependencyProperty.Register(
        nameof(Strength), typeof(double), typeof(HelixBackground), new FrameworkPropertyMetadata(0.6, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PrimaryProperty = DependencyProperty.Register(
        nameof(Primary), typeof(Brush), typeof(HelixBackground), new PropertyMetadata(null, (d, _) => ((HelixBackground)d).RebuildPalette()));
    public static readonly DependencyProperty SecondaryProperty = DependencyProperty.Register(
        nameof(Secondary), typeof(Brush), typeof(HelixBackground), new PropertyMetadata(null, (d, _) => ((HelixBackground)d).RebuildPalette()));

    public string Mode { get => (string)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public double Strength { get => (double)GetValue(StrengthProperty); set => SetValue(StrengthProperty, value); }
    public Brush? Primary { get => (Brush?)GetValue(PrimaryProperty); set => SetValue(PrimaryProperty, value); }
    public Brush? Secondary { get => (Brush?)GetValue(SecondaryProperty); set => SetValue(SecondaryProperty, value); }

    const int PointsPerStrand = 150;
    const int RungEvery = 5;
    const int DustCount = 70;
    const double Turns = 3.2;
    const double MouseRadius = 130;

    // Per-point displacement from its home position and velocity (strand A, strand B, dust).
    readonly Vector[] _off = new Vector[PointsPerStrand * 2 + DustCount];
    readonly Vector[] _vel = new Vector[PointsPerStrand * 2 + DustCount];
    readonly Point[] _dustHome = new Point[DustCount];
    readonly double[] _dustPhase = new double[DustCount];
    readonly Point[] _pos = new Point[PointsPerStrand * 2 + DustCount];
    readonly double[] _alpha = new double[PointsPerStrand * 2 + DustCount];
    readonly double[] _size = new double[PointsPerStrand * 2 + DustCount];

    // Brushes pre-made at 24 opacity steps so each frame allocates nothing.
    const int Steps = 24;
    Brush[] _a = Array.Empty<Brush>(), _b = Array.Empty<Brush>();
    Pen[] _rung = Array.Empty<Pen>();

    bool _running;
    TimeSpan _lastFrame;
    double _t;
    Point? _mouse;

    public HelixBackground()
    {
        IsHitTestVisible = false;
        SetResourceReference(PrimaryProperty, "AccentBrush");
        SetResourceReference(SecondaryProperty, "TextBrush");
        SetResourceReference(ModeProperty, "BgEffect");
        SetResourceReference(StrengthProperty, "BgEffectStrength");
        var rnd = new Random(11);
        for (int i = 0; i < DustCount; i++)
        {
            _dustHome[i] = new Point(rnd.NextDouble(), rnd.NextDouble());
            _dustPhase[i] = rnd.NextDouble() * Math.PI * 2;
        }
        IsVisibleChanged += (_, _) => UpdateRunning();
        Loaded += (_, _) => UpdateRunning();
        Unloaded += (_, _) => Stop();
    }

    bool Active => Mode == "helix";

#if DEBUG
    /// <summary>Capture tool: pretend the mouse is here.</summary>
    internal Point? TestMouse { get; set; }
#endif

    void UpdateRunning()
    {
        if (Active && IsVisible && IsLoaded) Start(); else Stop();
        InvalidateVisual();
    }

    void Start()
    {
        if (_running) return;
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void RebuildPalette()
    {
        Color Col(Brush? b, Color fallback) => b is SolidColorBrush s ? s.Color : fallback;
        var a = Col(Primary, Color.FromRgb(0x7C, 0x8C, 0xFF));
        var t = Col(Secondary, Colors.White);
        // Second strand: the accent pulled halfway toward the text colour.
        var b = Color.FromRgb((byte)((a.R + t.R) / 2), (byte)((a.G + t.G) / 2), (byte)((a.B + t.B) / 2));
        _a = new Brush[Steps]; _b = new Brush[Steps]; _rung = new Pen[Steps];
        for (int i = 0; i < Steps; i++)
        {
            byte al = (byte)(255 * (i + 1) / Steps);
            _a[i] = Frozen(new SolidColorBrush(Color.FromArgb(al, a.R, a.G, a.B)));
            _b[i] = Frozen(new SolidColorBrush(Color.FromArgb(al, b.R, b.G, b.B)));
            var p = new Pen(new SolidColorBrush(Color.FromArgb(al, a.R, a.G, a.B)), 1);
            p.Freeze();
            _rung[i] = p;
        }
        InvalidateVisual();
    }

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        var win = Window.GetWindow(this);
        if (win == null || win.WindowState == WindowState.Minimized) return;
        // ~40 fps while the window is active, ~15 fps in the background.
        double minGap = win.IsActive ? 1000.0 / 40 : 1000.0 / 15;
        if ((now - _lastFrame).TotalMilliseconds < minGap) return;
        double dt = Math.Min(0.1, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;

        if (SystemParameters.ClientAreaAnimation) _t += dt; // respect "show animations" off
        _mouse = win.IsMouseOver ? Mouse.GetPosition(this) : null;
#if DEBUG
        if (TestMouse is { } tm) _mouse = tm;
#endif
        Step(dt);
        InvalidateVisual();
    }

    /// <summary>Computes home positions, applies the mouse push and spring-back.</summary>
    void Step(double dt)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 10 || h < 10) return;

        double len = Math.Sqrt(w * w + h * h) * 0.95;
        double radius = Math.Min(h, w) * 0.17;
        double tilt = -Math.Atan2(h, w) * 0.55; // rises gently left to right
        double ct = Math.Cos(tilt), st = Math.Sin(tilt);
        var centre = new Point(w * 0.55, h * 0.52);
        double spin = _t * 0.35;

        for (int strand = 0; strand < 2; strand++)
        {
            for (int i = 0; i < PointsPerStrand; i++)
            {
                double u = i / (double)(PointsPerStrand - 1);
                double theta = u * Turns * Math.PI * 2 + spin + strand * Math.PI;
                double s = (u - 0.5) * len;
                // A slow breathing wave along the axis keeps it from looking mechanical.
                double y = Math.Sin(theta) * radius * (0.85 + 0.15 * Math.Sin(u * 5 + _t * 0.6));
                double z = Math.Cos(theta); // -1 back .. 1 front
                var home = new Point(centre.X + s * ct - y * st, centre.Y + s * st + y * ct);
                int k = strand * PointsPerStrand + i;
                double edge = Math.Min(1, Math.Min(u, 1 - u) * 8); // fade the ends
                Move(k, home, dt, out double fade);
                _alpha[k] = (0.25 + 0.6 * (z + 1) / 2) * edge * fade;
                _size[k] = 1.1 + 2.2 * (z + 1) / 2;
            }
        }

        for (int i = 0; i < DustCount; i++)
        {
            double ph = _dustPhase[i];
            var home = new Point(
                (_dustHome[i].X + 0.015 * Math.Sin(_t * 0.15 + ph)) * w,
                (_dustHome[i].Y + 0.02 * Math.Cos(_t * 0.12 + ph * 1.3)) * h);
            int k = PointsPerStrand * 2 + i;
            Move(k, home, dt, out double fade);
            _alpha[k] = (0.12 + 0.12 * Math.Sin(_t * 0.8 + ph)) * fade;
            _size[k] = 1.0;
        }
    }

    void Move(int k, Point home, double dt, out double fade)
    {
        fade = 1;
        var p = home + _off[k];
        if (_mouse is { } m)
        {
            var d = p - m;
            double dist = d.Length;
            if (dist < MouseRadius && dist > 0.01)
            {
                double f = 1 - dist / MouseRadius;
                // Mostly outward with a slight swirl, so points scatter softly rather than leave a hole.
                var outward = d / dist;
                var swirl = new Vector(-outward.Y, outward.X) * 0.35;
                _vel[k] += (outward + swirl) * (f * f * 1000 * dt);
                fade = 1 - 0.45 * f; // dissipate: fade the closest points a little
            }
        }
        // Spring back home with damping.
        _vel[k] += -_off[k] * (14 * dt);
        _vel[k] *= Math.Pow(0.04, dt);
        _off[k] += _vel[k] * dt;
        _pos[k] = home + _off[k];
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!Active || _a.Length == 0) return;
        if (!_running && _pos[0] == default) Step(0); // first paint before any frame
        double strength = Math.Clamp(Strength, 0, 1);
        int Lvl(double a) => Math.Clamp((int)(a * strength * Steps), 0, Steps - 1);

        // Rungs between the strands (drawn first, faint).
        for (int i = 0; i < PointsPerStrand; i += RungEvery)
        {
            int ia = i, ib = PointsPerStrand + i;
            double a = Math.Min(_alpha[ia], _alpha[ib]) * 0.35;
            if (a * strength < 0.02) continue;
            dc.DrawLine(_rung[Lvl(a)], _pos[ia], _pos[ib]);
        }

        for (int k = 0; k < _pos.Length; k++)
        {
            double a = _alpha[k];
            if (a * strength < 0.02) continue;
            var brush = k >= PointsPerStrand && k < PointsPerStrand * 2 ? _b[Lvl(a)] : _a[Lvl(a)];
            dc.DrawEllipse(brush, null, _pos[k], _size[k], _size[k]);
        }
    }
}
