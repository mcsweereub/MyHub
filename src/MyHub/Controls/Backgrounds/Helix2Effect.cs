using System.Windows;
using System.Windows.Media;

namespace MyHub.Controls.Backgrounds;

/// <summary>
/// Helix 2.0: the double helix seen in perspective, coming toward you. It starts small and faint in the
/// bottom-left distance and grows wider, brighter and closer toward the top right, with a cloud of
/// loose dots orbiting the spiral for texture. Points still part gently around the mouse.
/// </summary>
public sealed class Helix2Effect : BgEffect
{
    const int PerStrand = 260, RungEvery = 6, Cloud = 650, Dust = 50;
    const double Turns = 4.2, MouseRadius = 150;
    const int Strands = PerStrand * 2;
    const int N = Strands + Cloud + Dust;

    readonly Vector[] _off = new Vector[N], _vel = new Vector[N];
    readonly Point[] _pos = new Point[N];
    readonly double[] _alpha = new double[N], _size = new double[N];

    // Texture cloud: where along the spiral, which way round, how far out, and a little drift.
    readonly double[] _cu = new double[Cloud], _cPhase = new double[Cloud], _cRadius = new double[Cloud], _cDrift = new double[Cloud], _cBright = new double[Cloud];
    readonly Point[] _dustHome = new Point[Dust];
    readonly double[] _dustPhase = new double[Dust];

    // Rungs get thicker as they come closer: three pen weights per opacity step.
    Pen[][] _rungs = Array.Empty<Pen[]>();

    // Texture particles each get a random colour from a set of hues (brushes pre-made per opacity step).
    const int Hues = 12;
    readonly int[] _cHue = new int[Cloud];
    Brush[][] _hueBrushes = Array.Empty<Brush[]>();

    public Helix2Effect()
    {
        var r = new Random(23);
        for (int i = 0; i < Cloud; i++)
        {
            _cu[i] = Math.Pow(r.NextDouble(), 0.8); // a few more toward the near end, where there's more room
            _cPhase[i] = r.NextDouble() * Math.PI * 2;
            // Mostly near the strands, some further out: a soft halo rather than a ring.
            double g = (r.NextDouble() + r.NextDouble() + r.NextDouble()) / 3;
            _cRadius[i] = 0.35 + g * 1.5;
            _cDrift[i] = (r.NextDouble() - 0.5) * 0.6;
            _cBright[i] = 0.4 + r.NextDouble() * 0.6;
            _cHue[i] = r.Next(Hues);
        }
        for (int i = 0; i < Dust; i++) { _dustHome[i] = new Point(r.NextDouble(), r.NextDouble()); _dustPhase[i] = r.NextDouble() * Math.PI * 2; }
    }

    protected override void OnPalette()
    {
        _rungs = new Pen[3][];
        double[] widths = { 0.8, 1.4, 2.2 };
        for (int t = 0; t < 3; t++)
        {
            _rungs[t] = new Pen[Palette.Steps];
            for (int i = 0; i < Palette.Steps; i++) _rungs[t][i] = Palette.Frozen(new Pen(P.A[i], widths[t]));
        }

        // Evenly spread hues; bright and soft on dark themes, deeper on light ones so they still show.
        double s = P.Dark ? 0.55 : 0.75, v = P.Dark ? 1.0 : 0.72;
        _hueBrushes = new Brush[Hues][];
        for (int h = 0; h < Hues; h++)
        {
            var c = FromHsv(h / (double)Hues, s, v);
            _hueBrushes[h] = new Brush[Palette.Steps];
            for (int i = 0; i < Palette.Steps; i++)
                _hueBrushes[h][i] = Palette.Frozen(new SolidColorBrush(Palette.WithA(c, (byte)(255 * (i + 1) / Palette.Steps))));
        }
    }

    static Color FromHsv(double h, double s, double v)
    {
        int i = (int)(h * 6) % 6;
        double f = h * 6 - Math.Floor(h * 6), p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
        var (r, g, b) = i switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    /// <summary>Perspective along the spiral: 0 = far (bottom left), 1 = near (top right).</summary>
    static double Scale(double u) => 0.3 + 2.25 * Math.Pow(u, 1.5);

    // How high the near end aims (share of the height), worked out per window size.
    double _endY = 0;

    /// <summary>Where the middle of the spiral's bright near end sits: two-thirds of the way up.</summary>
    const double MiddleAt = 1 / 3.0;

    /// <summary>The middle of the biggest bright loop (the strands fade out soon after).</summary>
    const double NearEnd = 0.8;

    Point Axis(double u) => Axis(u, _endY);

    Point Axis(double u, double endY)
    {
        // Far end compressed, near end stretched, like a road running toward the camera.
        double e = Math.Pow(u, 1.45);
        var a = new Point(W * 0.02, H * 1.02);
        var b = new Point(W * 1.08, H * endY);
        // A gentle curve so it sweeps rather than runs dead straight.
        double bow = Math.Sin(u * Math.PI) * H * 0.08;
        return new Point(a.X + (b.X - a.X) * e - bow * 0.3, a.Y + (b.Y - a.Y) * e + bow);
    }

    /// <summary>
    /// Tilts the spiral (keeping its far end in the bottom left) so the centre line of its bright near end
    /// sits at <see cref="MiddleAt"/>, whatever the window's shape.
    /// </summary>
    protected override void OnResize()
    {
        if (W <= 0 || H <= 0) return;
        // Axis(u).Y is a.Y + (endY·H − a.Y)·e + bow, so solve that for endY directly.
        double e = Math.Pow(NearEnd, 1.45), aY = H * 1.02, bow = Math.Sin(NearEnd * Math.PI) * H * 0.08;
        _endY = ((H * MiddleAt - bow - aY) / e + aY) / H;
    }

    protected override void Step(double dt)
    {
        double baseR = Math.Min(W, H) * 0.135;
        double spin = T * 0.32;
        // Direction across the axis (the axis runs up and to the right).
        var dir = Axis(0.6) - Axis(0.5);
        dir.Normalize();
        var across = new Vector(-dir.Y, dir.X);

        for (int strand = 0; strand < 2; strand++)
            for (int i = 0; i < PerStrand; i++)
            {
                double u = i / (double)(PerStrand - 1);
                double sc = Scale(u);
                double theta = Math.Pow(u, 1.2) * Turns * Math.PI * 2 + spin + strand * Math.PI;
                double r = baseR * sc * (0.9 + 0.1 * Math.Sin(u * 6 + T * 0.5));
                double z = Math.Cos(theta);
                int k = strand * PerStrand + i;
                Move(k, Axis(u) + across * (Math.Sin(theta) * r), dt, out double fade);
                double edge = Math.Min(1, Math.Min(u * 10, (1 - u) * 6));
                _alpha[k] = (0.22 + 0.62 * (z + 1) / 2) * (0.35 + 0.65 * u) * edge * fade;
                _size[k] = (0.9 + 1.9 * (z + 1) / 2) * sc;
            }

        for (int i = 0; i < Cloud; i++)
        {
            double u = Math.Clamp(_cu[i] + Math.Sin(T * 0.05 + _cPhase[i]) * 0.004, 0, 1);
            double sc = Scale(u);
            // Orbits the spiral a little slower than the strands, so the texture shimmers past them.
            double theta = _cPhase[i] + spin * (0.75 + _cDrift[i]);
            double r = baseR * sc * _cRadius[i];
            double z = Math.Cos(theta);
            int k = Strands + i;
            var home = Axis(u) + across * (Math.Sin(theta) * r) + dir * (_cDrift[i] * baseR * sc * 0.8);
            Move(k, home, dt, out double fade);
            double twinkle = 0.75 + 0.25 * Math.Sin(T * (0.6 + _cBright[i]) + _cPhase[i] * 3);
            _alpha[k] = (0.2 + 0.5 * (z + 1) / 2) * _cBright[i] * twinkle * (0.4 + 0.6 * u) * Math.Min(1, u * 8) * fade;
            _size[k] = (0.6 + 1.1 * _cBright[i]) * sc * (0.75 + 0.25 * (z + 1) / 2);
        }

        for (int i = 0; i < Dust; i++)
        {
            double ph = _dustPhase[i];
            int k = Strands + Cloud + i;
            Move(k, new Point((_dustHome[i].X + 0.015 * Math.Sin(T * 0.15 + ph)) * W, (_dustHome[i].Y + 0.02 * Math.Cos(T * 0.12 + ph * 1.3)) * H), dt, out double fade);
            _alpha[k] = (0.1 + 0.1 * Math.Sin(T * 0.8 + ph)) * fade;
            _size[k] = 0.9;
        }
    }

    void Move(int k, Point home, double dt, out double fade)
    {
        fade = 1;
        var p = home + _off[k];
        if (Mouse is { } m)
        {
            var d = p - m;
            double dist = d.Length;
            if (dist < MouseRadius && dist > 0.01)
            {
                double f = 1 - dist / MouseRadius;
                var outward = d / dist;
                _vel[k] += (outward + new Vector(-outward.Y, outward.X) * 0.35) * (f * f * 1000 * dt);
                fade = 1 - 0.45 * f;
            }
        }
        _vel[k] += -_off[k] * (14 * dt);
        _vel[k] *= Math.Pow(0.04, dt);
        _off[k] += _vel[k] * dt;
        _pos[k] = home + _off[k];
    }

    public override void Render(DrawingContext dc, double strength)
    {
        if (_rungs.Length == 0) return;
        // Far to near, so the close (bigger, brighter) parts draw on top.
        for (int i = 0; i < PerStrand; i += RungEvery)
        {
            double a = Math.Min(_alpha[i], _alpha[PerStrand + i]) * 0.32 * strength;
            if (!Palette.Visible(a)) continue;
            double u = i / (double)(PerStrand - 1);
            int tier = u < 0.45 ? 0 : u < 0.8 ? 1 : 2;
            dc.DrawLine(_rungs[tier][Palette.Lvl(a)], _pos[i], _pos[PerStrand + i]);
        }
        for (int k = Strands; k < N; k++)
        {
            double a = _alpha[k] * strength;
            if (!Palette.Visible(a)) continue;
            var brush = k >= Strands + Cloud ? P.T[Palette.Lvl(a)] : _hueBrushes[_cHue[k - Strands]][Palette.Lvl(a)];
            dc.DrawEllipse(brush, null, _pos[k], _size[k], _size[k]);
        }
        for (int i = 0; i < PerStrand; i++)
            for (int strand = 0; strand < 2; strand++)
            {
                int k = strand * PerStrand + i;
                double a = _alpha[k] * strength;
                if (!Palette.Visible(a)) continue;
                dc.DrawEllipse((strand == 0 ? P.A : P.B)[Palette.Lvl(a)], null, _pos[k], _size[k], _size[k]);
            }
    }
}
