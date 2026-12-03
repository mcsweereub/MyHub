using System.Windows;
using System.Windows.Media;

namespace MyHub.Controls.Backgrounds;

/// <summary>A slowly turning double helix of glowing points with faint rungs and drifting dust; points part around the mouse.</summary>
public sealed class HelixEffect : BgEffect
{
    const int PerStrand = 150, RungEvery = 5, Dust = 70;
    const double Turns = 3.2, MouseRadius = 130;
    const int N = PerStrand * 2 + Dust;

    readonly Vector[] _off = new Vector[N], _vel = new Vector[N];
    readonly Point[] _pos = new Point[N], _dustHome = new Point[Dust];
    readonly double[] _alpha = new double[N], _size = new double[N], _dustPhase = new double[Dust];

    public HelixEffect()
    {
        var rnd = new Random(11);
        for (int i = 0; i < Dust; i++) { _dustHome[i] = new Point(rnd.NextDouble(), rnd.NextDouble()); _dustPhase[i] = rnd.NextDouble() * Math.PI * 2; }
    }

    protected override void Step(double dt)
    {
        double len = Math.Sqrt(W * W + H * H) * 0.95, radius = Math.Min(H, W) * 0.17;
        double tilt = -Math.Atan2(H, W) * 0.55, ct = Math.Cos(tilt), st = Math.Sin(tilt);
        var centre = new Point(W * 0.55, H * 0.52);
        double spin = T * 0.35;

        for (int strand = 0; strand < 2; strand++)
            for (int i = 0; i < PerStrand; i++)
            {
                double u = i / (double)(PerStrand - 1);
                double theta = u * Turns * Math.PI * 2 + spin + strand * Math.PI;
                double s = (u - 0.5) * len;
                double y = Math.Sin(theta) * radius * (0.85 + 0.15 * Math.Sin(u * 5 + T * 0.6));
                double z = Math.Cos(theta);
                int k = strand * PerStrand + i;
                double edge = Math.Min(1, Math.Min(u, 1 - u) * 8);
                Move(k, new Point(centre.X + s * ct - y * st, centre.Y + s * st + y * ct), dt, out double fade);
                _alpha[k] = (0.25 + 0.6 * (z + 1) / 2) * edge * fade;
                _size[k] = 1.1 + 2.2 * (z + 1) / 2;
            }

        for (int i = 0; i < Dust; i++)
        {
            double ph = _dustPhase[i];
            int k = PerStrand * 2 + i;
            Move(k, new Point((_dustHome[i].X + 0.015 * Math.Sin(T * 0.15 + ph)) * W, (_dustHome[i].Y + 0.02 * Math.Cos(T * 0.12 + ph * 1.3)) * H), dt, out double fade);
            _alpha[k] = (0.12 + 0.12 * Math.Sin(T * 0.8 + ph)) * fade;
            _size[k] = 1.0;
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
        for (int i = 0; i < PerStrand; i += RungEvery)
        {
            double a = Math.Min(_alpha[i], _alpha[PerStrand + i]) * 0.35 * strength;
            if (Palette.Visible(a)) dc.DrawLine(P.PA[Palette.Lvl(a)], _pos[i], _pos[PerStrand + i]);
        }
        for (int k = 0; k < N; k++)
        {
            double a = _alpha[k] * strength;
            if (!Palette.Visible(a)) continue;
            var brush = k >= PerStrand && k < PerStrand * 2 ? P.B[Palette.Lvl(a)] : P.A[Palette.Lvl(a)];
            dc.DrawEllipse(brush, null, _pos[k], _size[k], _size[k]);
        }
    }
}
