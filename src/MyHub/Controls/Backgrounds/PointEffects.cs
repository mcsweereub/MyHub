using System.Windows;
using System.Windows.Media;

namespace MyHub.Controls.Backgrounds;

/// <summary>Drifting points joined by faint lines when close; the mouse gently gathers nearby points and links to them.</summary>
public sealed class ConstellationEffect : BgEffect
{
    const double Link = 130, MouseRadius = 190;
    Point[] _p = Array.Empty<Point>();
    Vector[] _v = Array.Empty<Vector>();
    double[] _size = Array.Empty<double>();

    protected override void OnResize()
    {
        int n = (int)Math.Clamp(W * H / 11000, 50, 200);
        if (n == _p.Length) return;
        _p = new Point[n]; _v = new Vector[n]; _size = new double[n];
        for (int i = 0; i < n; i++)
        {
            _p[i] = new Point(Rnd.NextDouble() * W, Rnd.NextDouble() * H);
            double a = Rnd.NextDouble() * Math.PI * 2, s = 6 + Rnd.NextDouble() * 10;
            _v[i] = new Vector(Math.Cos(a) * s, Math.Sin(a) * s);
            _size[i] = 1.2 + Rnd.NextDouble() * 1.3;
        }
    }

    protected override void Step(double dt)
    {
        for (int i = 0; i < _p.Length; i++)
        {
            ref var v = ref _v[i];
            if (Mouse is { } m)
            {
                var d = m - _p[i];
                double dist = d.Length;
                if (dist < MouseRadius && dist > 20) v += d / dist * ((1 - dist / MouseRadius) * 60 * dt);
            }
            // Ease back toward a gentle cruising speed.
            double sp = v.Length;
            if (sp > 16) v *= 1 - Math.Min(1, (sp - 16) / sp * dt * 1.5);
            var p = _p[i] + v * dt;
            if (p.X < -20) p.X = W + 20; else if (p.X > W + 20) p.X = -20;
            if (p.Y < -20) p.Y = H + 20; else if (p.Y > H + 20) p.Y = -20;
            _p[i] = p;
        }
    }

    public override void Render(DrawingContext dc, double strength)
    {
        int n = _p.Length;
        double l2 = Link * Link;
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                double dx = _p[i].X - _p[j].X;
                if (dx > Link || dx < -Link) continue;
                double dy = _p[i].Y - _p[j].Y, d2 = dx * dx + dy * dy;
                if (d2 > l2) continue;
                double a = (1 - Math.Sqrt(d2) / Link) * 0.38 * strength;
                if (Palette.Visible(a)) dc.DrawLine(P.PB[Palette.Lvl(a)], _p[i], _p[j]);
            }
        if (Mouse is { } m)
            for (int i = 0; i < n; i++)
            {
                double f = Near(_p[i], MouseRadius);
                if (f > 0) dc.DrawLine(P.PA[Palette.Lvl(f * 0.55 * strength)], m, _p[i]);
            }
        for (int i = 0; i < n; i++)
        {
            double a = (0.55 + 0.35 * Math.Sin(T * 0.7 + i)) * strength;
            dc.DrawEllipse((i % 4 == 0 ? P.A : P.B)[Palette.Lvl(a)], null, _p[i], _size[i], _size[i]);
        }
    }
}

/// <summary>Rings of small bodies circling a soft glow, like a quiet orrery; the mouse tilts the system.</summary>
public sealed class OrbitsEffect : BgEffect
{
    record struct Body(int Ring, double Angle, double Size);
    static readonly double[] RingFractions = { 0.2, 0.32, 0.45, 0.6, 0.78, 1.0 };
    readonly List<Body> _bodies = new();
    double _incl = 1.15, _rot = -0.32;
    Brush? _glow;

    public OrbitsEffect()
    {
        var r = new Random(5);
        for (int ring = 0; ring < RingFractions.Length; ring++)
        {
            int count = 1 + ring % 3 + (ring == 4 ? 3 : 0);
            for (int i = 0; i < count; i++) _bodies.Add(new Body(ring, r.NextDouble() * Math.PI * 2, 1.6 + r.NextDouble() * (ring == 3 ? 3 : 1.6)));
        }
    }

    protected override void OnPalette()
    {
        var g = new RadialGradientBrush();
        g.GradientStops.Add(new GradientStop(Palette.WithA(P.Accent, 120), 0));
        g.GradientStops.Add(new GradientStop(Palette.WithA(P.Accent, 30), 0.35));
        g.GradientStops.Add(new GradientStop(Palette.WithA(P.Accent, 0), 1));
        _glow = Palette.Frozen(g);
    }

    Point Centre => new(W * 0.68, H * 0.52);
    double Radius => Math.Min(W * 0.45, H * 0.62);

    protected override void Step(double dt)
    {
        double tIncl = 1.15, tRot = -0.32;
        if (Mouse is { } m)
        {
            tIncl += Math.Clamp((m.Y - Centre.Y) / H, -0.5, 0.5) * 0.5;
            tRot += Math.Clamp((m.X - Centre.X) / W, -0.5, 0.5) * 0.35;
        }
        double k = 1 - Math.Pow(0.2, dt);
        _incl += (tIncl - _incl) * k;
        _rot += (tRot - _rot) * k;
        for (int i = 0; i < _bodies.Count; i++)
        {
            var b = _bodies[i];
            double r = RingFractions[b.Ring];
            _bodies[i] = b with { Angle = b.Angle + dt * 0.22 / Math.Pow(r, 1.5) * (b.Ring % 2 == 0 ? 1 : 0.8) };
        }
    }

    Point Project(double r, double angle, out double depth)
    {
        double x = Math.Cos(angle) * r, y = Math.Sin(angle) * r * Math.Cos(_incl);
        depth = Math.Sin(angle);
        double c = Math.Cos(_rot), s = Math.Sin(_rot);
        return new Point(Centre.X + x * c - y * s, Centre.Y + x * s + y * c);
    }

    public override void Render(DrawingContext dc, double strength)
    {
        var c = Centre;
        double R = Radius;
        if (_glow != null)
        {
            dc.PushOpacity(strength);
            dc.DrawEllipse(_glow, null, c, R * 0.22, R * 0.22);
            dc.Pop();
        }
        dc.PushTransform(new RotateTransform(_rot * 180 / Math.PI, c.X, c.Y));
        foreach (var f in RingFractions)
            dc.DrawEllipse(null, P.PT[Palette.Lvl(0.12 * strength)], c, R * f, R * f * Math.Cos(_incl));
        dc.Pop();
        foreach (var b in _bodies)
        {
            double r = R * RingFractions[b.Ring];
            for (int tr = 4; tr >= 0; tr--)
            {
                var p = Project(r, b.Angle - tr * 0.035, out double depth);
                double a = (0.55 + 0.35 * depth) * (1 - tr / 5.0) * strength;
                double size = b.Size * (0.8 + 0.25 * depth) * (tr == 0 ? 1 : 0.6);
                if (Palette.Visible(a)) dc.DrawEllipse((b.Ring % 2 == 0 ? P.A : P.B)[Palette.Lvl(a)], null, p, size, size);
            }
        }
    }
}

/// <summary>A slow drift forward through faint stars; the mouse nudges the heading.</summary>
public sealed class StarfieldEffect : BgEffect
{
    const int N = 380;
    readonly double[] _x = new double[N], _y = new double[N], _z = new double[N];
    readonly Point[] _prev = new Point[N];
    Point _focus;

    public StarfieldEffect()
    {
        for (int i = 0; i < N; i++) Spawn(i, Rnd.NextDouble());
    }

    void Spawn(int i, double z)
    {
        _x[i] = Rnd.NextDouble() * 2 - 1;
        _y[i] = Rnd.NextDouble() * 2 - 1;
        _z[i] = 0.05 + z * 0.95;
        _prev[i] = default;
    }

    protected override void OnResize() => _focus = new Point(W / 2, H / 2);

    protected override void Step(double dt)
    {
        var target = new Point(W / 2, H / 2);
        if (Mouse is { } m) target += (m - target) * 0.18;
        _focus += (target - _focus) * (1 - Math.Pow(0.3, dt));
        for (int i = 0; i < N; i++)
        {
            _prev[i] = Proj(i);
            _z[i] -= dt * 0.07;
            if (_z[i] < 0.04) Spawn(i, 1);
            var p = Proj(i);
            if (p.X < -50 || p.X > W + 50 || p.Y < -50 || p.Y > H + 50) Spawn(i, 1);
        }
    }

    Point Proj(int i)
    {
        double s = Math.Max(W, H) * 0.5;
        return new Point(_focus.X + _x[i] / _z[i] * s * 0.5, _focus.Y + _y[i] / _z[i] * s * 0.5);
    }

    public override void Render(DrawingContext dc, double strength)
    {
        for (int i = 0; i < N; i++)
        {
            double near = 1 - _z[i];
            double a = (0.18 + 0.82 * Math.Pow(near, 1.2)) * strength;
            if (!Palette.Visible(a)) continue;
            var p = Proj(i);
            if (_z[i] < 0.35 && _prev[i] != default)
                dc.DrawLine(P.PT[Palette.Lvl(a * 0.7)], _prev[i], p);
            double size = 0.6 + near * near * 2;
            dc.DrawEllipse((i % 7 == 0 ? P.A : P.T)[Palette.Lvl(a)], null, p, size, size);
        }
    }
}

/// <summary>A fine, still dot grid; moving the mouse sends soft ripples through it like touching water.</summary>
public sealed class RippleGridEffect : BgEffect
{
    const double Spacing = 32, Speed = 240, Band = 70, Life = 3.6;
    record struct Ripple(double X, double Y, double Born, double Amp);
    readonly List<Ripple> _ripples = new();
    readonly Brush?[] _tiles = new Brush?[Palette.Steps];
    Point _lastSpawn;
    double _lastSpawnT, _nextIdle = 2;
    int _cols, _rows;
    double[] _dx = Array.Empty<double>(), _dy = Array.Empty<double>(), _glow = Array.Empty<double>();
    readonly List<int> _touched = new();
    bool[] _isTouched = Array.Empty<bool>();

    protected override void OnPalette() => Array.Clear(_tiles);

    protected override void OnResize()
    {
        _cols = (int)(W / Spacing) + 2;
        _rows = (int)(H / Spacing) + 2;
        _dx = new double[_cols * _rows]; _dy = new double[_cols * _rows]; _glow = new double[_cols * _rows];
        _isTouched = new bool[_cols * _rows];
        _touched.Clear();
    }

    /// <summary>The still grid is one tiled brush (drawn by the GPU), cached per opacity step.</summary>
    Brush Tile(int lvl)
    {
        if (_tiles[lvl] is { } b) return b;
        var dot = new GeometryDrawing(P.T[lvl], null, new EllipseGeometry(new Point(Spacing / 2, Spacing / 2), 1, 1));
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, Spacing, Spacing))));
        group.Children.Add(dot);
        var brush = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, Spacing, Spacing), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };
        return _tiles[lvl] = Palette.Frozen(brush);
    }

    protected override void Step(double dt)
    {
        if (Mouse is { } m && (m - _lastSpawn).Length > 55 && T - _lastSpawnT > 0.12)
        {
            Spawn(m.X, m.Y, 1);
            _lastSpawn = m;
        }
        if (T > _nextIdle && dt > 0)
        {
            Spawn(Rnd.NextDouble() * W, Rnd.NextDouble() * H, 0.55);
            _nextIdle = T + 5 + Rnd.NextDouble() * 4;
        }
        _ripples.RemoveAll(r => T - r.Born > Life);

        foreach (var i in _touched) { _dx[i] = _dy[i] = _glow[i] = 0; _isTouched[i] = false; }
        _touched.Clear();
        foreach (var r in _ripples)
        {
            double age = T - r.Born, R = age * Speed, env = r.Amp * (1 - age / Life);
            double outer = R + Band, inner = Math.Max(0, R - Band);
            int c0 = Math.Max(0, (int)((r.X - outer) / Spacing)), c1 = Math.Min(_cols - 1, (int)((r.X + outer) / Spacing) + 1);
            int r0 = Math.Max(0, (int)((r.Y - outer) / Spacing)), r1 = Math.Min(_rows - 1, (int)((r.Y + outer) / Spacing) + 1);
            for (int y = r0; y <= r1; y++)
                for (int x = c0; x <= c1; x++)
                {
                    double px = x * Spacing + Spacing / 2, py = y * Spacing + Spacing / 2;
                    double ddx = px - r.X, ddy = py - r.Y, d = Math.Sqrt(ddx * ddx + ddy * ddy);
                    if (d < inner || d > outer || d < 0.01) continue;
                    double u = (d - R) / Band;
                    double wave = Math.Sin(u * Math.PI) * env * (1 - Math.Abs(u));
                    int i = y * _cols + x;
                    if (!_isTouched[i]) { _isTouched[i] = true; _touched.Add(i); }
                    _dx[i] += ddx / d * wave * 7;
                    _dy[i] += ddy / d * wave * 7;
                    _glow[i] += Math.Abs(wave);
                }
        }
    }

    void Spawn(double x, double y, double amp)
    {
        if (_ripples.Count >= 14) _ripples.RemoveAt(0);
        _ripples.Add(new Ripple(x, y, T, amp));
        _lastSpawnT = T;
    }

    public override void Render(DrawingContext dc, double strength)
    {
        dc.DrawRectangle(Tile(Palette.Lvl(0.26 * strength)), null, new Rect(0, 0, W, H));
        foreach (var i in _touched)
        {
            double g = Math.Min(1, _glow[i]);
            double a = g * 0.9 * strength;
            if (!Palette.Visible(a)) continue;
            int x = i % _cols, y = i / _cols;
            var p = new Point(x * Spacing + Spacing / 2 + _dx[i], y * Spacing + Spacing / 2 + _dy[i]);
            dc.DrawEllipse(P.A[Palette.Lvl(a)], null, p, 1.1 + g * 1.4, 1.1 + g * 1.4);
        }
    }
}
