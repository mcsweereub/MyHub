using System.Windows;
using System.Windows.Media;

namespace MyHub.Controls.Backgrounds;

/// <summary>Faint particles following an invisible, slowly changing current, leaving short fading trails; the mouse stirs a swirl.</summary>
public sealed class FlowFieldEffect : BgEffect
{
    const double MouseRadius = 170;
    readonly PixelLayer _layer = new();
    double[] _x = Array.Empty<double>(), _y = Array.Empty<double>(), _life = Array.Empty<double>();

    public override int Fps => 30;

    protected override void OnResize()
    {
        _layer.Resize(W, H, W * H > 2_500_000 ? 3.5 : 3);
        int n = (int)Math.Clamp(W * H / 3200, 300, 1000);
        if (n != _x.Length) { _x = new double[n]; _y = new double[n]; _life = new double[n]; }
        for (int i = 0; i < n; i++) Respawn(i);
    }

    void Respawn(int i)
    {
        _x[i] = Rnd.NextDouble() * W;
        _y[i] = Rnd.NextDouble() * H;
        _life[i] = 3 + Rnd.NextDouble() * 7;
    }

    protected override void Step(double dt)
    {
        if (dt <= 0) return;
        _layer.Fade(232);
        double s = _layer.Scale;
        for (int i = 0; i < _x.Length; i++)
        {
            double x = _x[i], y = _y[i];
            double ang = Noise.Get(x * 0.0017, y * 0.0017, T * 0.035) * Math.PI * 2.4;
            double vx = Math.Cos(ang) * 42, vy = Math.Sin(ang) * 42;
            if (Mouse is { } m)
            {
                double dx = x - m.X, dy = y - m.Y, d = Math.Sqrt(dx * dx + dy * dy);
                if (d < MouseRadius && d > 1)
                {
                    double f = 1 - d / MouseRadius;
                    vx += (-dy / d * 1.0 + dx / d * 0.25) * f * 140;
                    vy += (dx / d * 1.0 + dy / d * 0.25) * f * 140;
                }
            }
            double nx = x + vx * dt, ny = y + vy * dt;
            _life[i] -= dt;
            double fadeIn = Math.Min(1, _life[i]);
            _layer.Line(x / s, y / s, nx / s, ny / s, i % 3 == 0 ? P.Accent : P.Mix, 0.4 * Math.Max(0, fadeIn));
            _x[i] = nx; _y[i] = ny;
            if (_life[i] <= 0 || nx < -5 || ny < -5 || nx > W + 5 || ny > H + 5) Respawn(i);
        }
    }

    public override void Render(DrawingContext dc, double strength) => _layer.Draw(dc, W, H, strength);
}

/// <summary>Soft, wide ribbons of colour waving across the top of the window; the mouse brightens the nearest curtain.</summary>
public sealed class AuroraEffect : BgEffect
{
    const int Ribbons = 3;
    readonly PixelLayer _layer = new();
    double[] _cy = Array.Empty<double>(), _th = Array.Empty<double>(), _curtain = Array.Empty<double>();
    Color[] _colors = new Color[Ribbons];

    public override int Fps => 30;

    // Accent, a near hue and the accent softened toward the text colour: stays in the theme's family.
    protected override void OnPalette() => _colors = new[] { P.Accent, Palette.Lerp(P.Accent, P.Alt, 0.5), P.Mix };

    protected override void OnResize()
    {
        _layer.Resize(W, H, 8);
        int n = _layer.Width * Ribbons;
        _cy = new double[n]; _th = new double[n]; _curtain = new double[n];
    }

    protected override void Step(double dt)
    {
        int lw = _layer.Width, lh = _layer.Height;
        double s = _layer.Scale;
        double mx = Mouse is { } m ? m.X / s : -1e9, my = Mouse is { } m2 ? m2.Y / s : -1e9;
        for (int r = 0; r < Ribbons; r++)
            for (int x = 0; x < lw; x++)
            {
                int k = r * lw + x;
                double base_ = lh * (0.18 + r * 0.11);
                _cy[k] = base_ + lh * 0.1 * Noise.Get(x * 0.012 + r * 7.3, T * 0.045 + r * 3.1);
                _th[k] = lh * (0.07 + 0.035 * Noise.Get(x * 0.02 + r * 2.1, T * 0.06 + 9));
                double c = 0.5 + 0.5 * Noise.Get(x * 0.07 + r * 5, T * 0.18 + r * 1.7);
                double dxm = (x - mx) / (lw * 0.06);
                double near = Math.Exp(-dxm * dxm) * Math.Exp(-Math.Pow((my - _cy[k]) / (lh * 0.25), 2));
                _curtain[k] = (0.35 + 0.65 * c * c) * (1 + 1.3 * near);
            }

        var px = _layer.Pixels;
        int maxY = (int)(lh * 0.8);
        var colors = _colors; var cyA = _cy; var thA = _th; var cuA = _curtain;
        // Single-threaded on purpose: the buffer is small, and spreading it over cores costs more than it saves.
        for (int y = 0; y < lh; y++)
        {
            int row = y * lw;
            if (y >= maxY) { Array.Clear(px, row, lw); continue; }
            for (int x = 0; x < lw; x++)
            {
                double rr = 0, gg = 0, bb = 0, aa = 0;
                for (int r = 0; r < Ribbons; r++)
                {
                    int k = r * lw + x;
                    double d = (y - cyA[k]) / thA[k];
                    double t = d < 0 ? -d / 2.6 : d * 1.2; // long soft tail upward, sharper lower edge
                    if (t >= 1) continue;
                    double f = (1 - t * t);
                    f = f * f * cuA[k] * 0.26;
                    var c = colors[r];
                    rr += c.R * f; gg += c.G * f; bb += c.B * f; aa += f;
                }
                if (aa <= 0.002) { px[row + x] = 0; continue; }
                double a = Math.Min(1, aa);
                double scale = a / aa; // premultiplied, normalised so overlaps don't blow out
                px[row + x] = ((uint)(a * 255) << 24) | ((uint)Math.Min(255, rr * scale) << 16) | ((uint)Math.Min(255, gg * scale) << 8) | (uint)Math.Min(255, bb * scale);
            }
        }
    }

    public override void Render(DrawingContext dc, double strength) => _layer.Draw(dc, W, H, strength);
}

/// <summary>Soft stained-glass cells whose seeds drift, so edges flow and merge; the cell under the mouse lights up.</summary>
public sealed class VoronoiEffect : BgEffect
{
    readonly PixelLayer _layer = new();
    double[] _sx = Array.Empty<double>(), _sy = Array.Empty<double>(), _tint = Array.Empty<double>(), _glow = Array.Empty<double>();
    uint[] _fill = Array.Empty<uint>();
    uint _edge;

    public override int Fps => 24;

    protected override void OnResize()
    {
        _layer.Resize(W, H, W * H > 2_500_000 ? 10 : 8);
        int n = (int)Math.Clamp(W * H / 110000, 12, 20);
        _sx = new double[n]; _sy = new double[n]; _tint = new double[n]; _glow = new double[n]; _fill = new uint[n];
        for (int i = 0; i < n; i++) { _sx[i] = Rnd.NextDouble(); _sy[i] = Rnd.NextDouble(); _tint[i] = Rnd.NextDouble(); }
    }

    protected override void Step(double dt)
    {
        int n = _sx.Length, lw = _layer.Width, lh = _layer.Height;
        int hover = -1;
        if (Mouse is { } m)
        {
            double best = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                double dx = _sx[i] * W - m.X, dy = _sy[i] * H - m.Y, d = dx * dx + dy * dy;
                if (d < best) { best = d; hover = i; }
            }
        }
        for (int i = 0; i < n; i++)
        {
            // Each seed wanders on its own slow noise path.
            _sx[i] += Noise.Get(i * 3.7, T * 0.05) * dt * 0.012;
            _sy[i] += Noise.Get(i * 3.7 + 50, T * 0.05) * dt * 0.012;
            _sx[i] = Math.Clamp(_sx[i], -0.05, 1.05);
            _sy[i] = Math.Clamp(_sy[i], -0.05, 1.05);
            _glow[i] += ((i == hover ? 1 : 0) - _glow[i]) * (1 - Math.Pow(0.02, dt));
            var c = Palette.Lerp(P.Accent, P.Mix, _tint[i]);
            _fill[i] = PixelLayer.Pack(c, 0.025 + 0.045 * _tint[i] + 0.12 * _glow[i]);
        }
        _edge = PixelLayer.Pack(P.Accent, 0.28);

        var sx = new double[n]; var sy = new double[n];
        for (int i = 0; i < n; i++) { sx[i] = _sx[i] * lw; sy[i] = _sy[i] * lh; }
        var px = _layer.Pixels;
        var fill = _fill;
        uint edge = _edge;
        for (int y = 0; y < lh; y++)
        {
            int row = y * lw;
            for (int x = 0; x < lw; x++)
            {
                double d1 = double.MaxValue, d2 = double.MaxValue;
                int i1 = 0;
                for (int i = 0; i < n; i++)
                {
                    double dx = x - sx[i], dy = y - sy[i], d = dx * dx + dy * dy;
                    if (d < d1) { d2 = d1; d1 = d; i1 = i; }
                    else if (d < d2) d2 = d;
                }
                double gap = Math.Sqrt(d2) - Math.Sqrt(d1);
                // Thin, soft edges: the buffer is scaled up, so keep them under a buffer pixel wide.
                px[row + x] = gap < 0.45 ? edge : gap < 0.9 ? Half(edge, fill[i1]) : fill[i1];
            }
        }
    }

    static uint Half(uint a, uint b) => ((a >> 1) & 0x7F7F7F7Fu) + ((b >> 1) & 0x7F7F7F7Fu);

    public override void Render(DrawingContext dc, double strength) => _layer.Draw(dc, W, H, strength);
}

/// <summary>Contour lines of a slowly shifting landscape, like a moving relief map; the mouse raises a small hill.</summary>
public sealed class TopographicEffect : BgEffect
{
    const double Step0 = 0.17;
    double Cell = 16;
    const int Levels = 11;
    double[] _f = Array.Empty<double>();
    int _cols, _rows;
    StreamGeometry? _minor, _major;
    double _hill;
    Point _hillAt;

    public override int Fps => 12;

    protected override void OnResize()
    {
        Cell = W * H > 2_500_000 ? 26 : 20; // fewer, larger cells on very big windows
        _cols = (int)(W / Cell) + 2;
        _rows = (int)(H / Cell) + 2;
        _f = new double[_cols * _rows];
    }

    protected override void Step(double dt)
    {
        // The hill grows under a resting mouse and settles back when it leaves.
        if (Mouse is { } m) { _hillAt = m; _hill += (1 - _hill) * (1 - Math.Pow(0.1, dt)); }
        else _hill *= Math.Pow(0.15, dt);
        double r2 = 150.0 * 150.0;
        for (int y = 0; y < _rows; y++)
            for (int x = 0; x < _cols; x++)
            {
                double px = x * Cell, py = y * Cell;
                double v = Noise.Get(px * 0.0021, py * 0.0021, T * 0.02) + 0.45 * Noise.Get(px * 0.005, py * 0.005, T * 0.03 + 20);
                if (_hill > 0.01)
                {
                    double dx = px - _hillAt.X, dy = py - _hillAt.Y;
                    v += 0.55 * _hill * Math.Exp(-(dx * dx + dy * dy) / r2);
                }
                _f[y * _cols + x] = v;
            }

        var minor = new StreamGeometry();
        var major = new StreamGeometry();
        using (var cm = minor.Open())
        using (var cj = major.Open())
        {
            // Only the levels between a cell's lowest and highest corner can cross it.
            for (int y = 0; y < _rows - 1; y++)
                for (int x = 0; x < _cols - 1; x++)
                {
                    double a = _f[y * _cols + x], b = _f[y * _cols + x + 1], c = _f[(y + 1) * _cols + x + 1], d = _f[(y + 1) * _cols + x];
                    double lo = Math.Min(Math.Min(a, b), Math.Min(c, d)), hi = Math.Max(Math.Max(a, b), Math.Max(c, d));
                    int l0 = Math.Max(0, (int)Math.Ceiling(lo / Step0) + Levels / 2);
                    int l1 = Math.Min(Levels - 1, (int)Math.Floor(hi / Step0) + Levels / 2);
                    for (int l = l0; l <= l1; l++)
                        Cell4(l % 4 == 1 ? cj : cm, x, y, (l - Levels / 2) * Step0);
                }
        }
        minor.Freeze();
        major.Freeze();
        _minor = minor; _major = major;
    }

    /// <summary>Marching squares for one cell and one level.</summary>
    void Cell4(StreamGeometryContext ctx, int x, int y, double iso)
    {
        double a = _f[y * _cols + x], b = _f[y * _cols + x + 1], c = _f[(y + 1) * _cols + x + 1], d = _f[(y + 1) * _cols + x];
        int idx = (a > iso ? 8 : 0) | (b > iso ? 4 : 0) | (c > iso ? 2 : 0) | (d > iso ? 1 : 0);
        if (idx is 0 or 15) return;
        double x0 = x * Cell, y0 = y * Cell;
        Point Top() => new(x0 + Cell * (iso - a) / (b - a), y0);
        Point Right() => new(x0 + Cell, y0 + Cell * (iso - b) / (c - b));
        Point Bottom() => new(x0 + Cell * (iso - d) / (c - d), y0 + Cell);
        Point Left() => new(x0, y0 + Cell * (iso - a) / (d - a));
        void Seg(Point p, Point q) { ctx.BeginFigure(p, false, false); ctx.LineTo(q, true, false); }
        switch (idx)
        {
            case 1: case 14: Seg(Left(), Bottom()); break;
            case 2: case 13: Seg(Bottom(), Right()); break;
            case 3: case 12: Seg(Left(), Right()); break;
            case 4: case 11: Seg(Top(), Right()); break;
            case 6: case 9: Seg(Top(), Bottom()); break;
            case 7: case 8: Seg(Left(), Top()); break;
            case 5: Seg(Left(), Top()); Seg(Bottom(), Right()); break;
            case 10: Seg(Top(), Right()); Seg(Left(), Bottom()); break;
        }
    }

    public override void Render(DrawingContext dc, double strength)
    {
        if (_minor != null) dc.DrawGeometry(null, P.PB[Palette.Lvl(0.22 * strength)], _minor);
        if (_major != null) dc.DrawGeometry(null, P.PA[Palette.Lvl(0.45 * strength)], _major);
    }
}
