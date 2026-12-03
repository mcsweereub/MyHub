using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MyHub.Controls.Backgrounds;

/// <summary>Slow columns of faint symbols drifting down, parting around the mouse.</summary>
public sealed class GlyphRainEffect : BgEffect
{
    const string Chars = "+×÷=<>∆∑∫λπφΩ01·:◇○≈∞";
    const double CellW = 22, CellH = 20, MouseRadius = 120;
    const int Fades = 10;
    // Glyph images pre-rendered per colour and opacity step, so a frame is just DrawImage calls.
    BitmapSource[,] _glyphA = new BitmapSource[0, 0], _glyphB = new BitmapSource[0, 0];
    int _cols, _rows;
    double[] _head = Array.Empty<double>(), _speed = Array.Empty<double>(), _len = Array.Empty<double>(), _wait = Array.Empty<double>(), _part = Array.Empty<double>();
    byte[] _cells = Array.Empty<byte>();

    public override int Fps => 24;

    protected override void OnPalette()
    {
        _glyphA = Bake(P.Accent);
        _glyphB = Bake(P.Mix);
    }

    static BitmapSource[,] Bake(Color c)
    {
        var face = new Typeface(new FontFamily("Cascadia Mono, Consolas, Segoe UI Symbol"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var result = new BitmapSource[Chars.Length, Fades];
        for (int f = 0; f < Fades; f++)
        {
            var brush = Palette.Frozen(new SolidColorBrush(Palette.WithA(c, (byte)(255 * (f + 1) / Fades))));
            for (int g = 0; g < Chars.Length; g++)
            {
                var text = new FormattedText(Chars[g].ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 14, brush, 2.0);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen()) dc.DrawText(text, new Point((CellW - text.Width) / 2, (CellH - text.Height) / 2));
                var rtb = new RenderTargetBitmap((int)(CellW * 2), (int)(CellH * 2), 192, 192, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                result[g, f] = rtb;
            }
        }
        return result;
    }

    protected override void OnResize()
    {
        _cols = (int)(W / CellW) + 1;
        _rows = (int)(H / CellH) + 1;
        _head = new double[_cols]; _speed = new double[_cols]; _len = new double[_cols]; _wait = new double[_cols]; _part = new double[_cols * _rows];
        _cells = new byte[_cols * _rows];
        for (int i = 0; i < _cells.Length; i++) _cells[i] = (byte)Rnd.Next(Chars.Length);
        for (int c = 0; c < _cols; c++) { Reset(c); _head[c] = Rnd.NextDouble() * (_rows + _len[c]); }
    }

    void Reset(int c)
    {
        _head[c] = -1;
        _speed[c] = 1.6 + Rnd.NextDouble() * 3.2;
        _len[c] = 6 + Rnd.Next(12);
        _wait[c] = Rnd.NextDouble() * 9; // not every column is falling at once
    }

    protected override void Step(double dt)
    {
        for (int c = 0; c < _cols; c++)
        {
            if (_wait[c] > 0) { _wait[c] -= dt; continue; }
            _head[c] += _speed[c] * dt;
            if (_head[c] - _len[c] > _rows) Reset(c);
        }
        // A few symbols change each frame so the columns shimmer.
        if (dt > 0)
            for (int i = 0; i < _cells.Length / 60 + 1; i++) _cells[Rnd.Next(_cells.Length)] = (byte)Rnd.Next(Chars.Length);
        // Sideways parting near the mouse, eased so it flows rather than snaps.
        double k = 1 - Math.Pow(0.01, dt);
        for (int c = 0; c < _cols; c++)
            for (int r = 0; r < _rows; r++)
            {
                int i = r * _cols + c;
                double target = 0;
                if (Mouse is { } m)
                {
                    double dx = c * CellW + CellW / 2 - m.X, dy = r * CellH + CellH / 2 - m.Y, d = Math.Sqrt(dx * dx + dy * dy);
                    if (d < MouseRadius) target = Math.Sign(dx == 0 ? 1 : dx) * (1 - d / MouseRadius) * 30;
                }
                _part[i] += (target - _part[i]) * k;
            }
    }

    public override void Render(DrawingContext dc, double strength)
    {
        if (_glyphA.Length == 0) return;
        for (int c = 0; c < _cols; c++)
        {
            if (_wait[c] > 0) continue;
            int head = (int)_head[c];
            for (int t = 0; t < _len[c]; t++)
            {
                int r = head - t;
                if (r < 0 || r >= _rows) continue;
                double a = Math.Pow(1 - t / _len[c], 1.6) * (t == 0 ? 0.85 : 0.5) * strength;
                int f = Math.Clamp((int)(a * Fades), 0, Fades - 1);
                if (a < 0.04) continue;
                int i = r * _cols + c;
                var img = (t == 0 ? _glyphA : _glyphB)[_cells[i], f];
                dc.DrawImage(img, new Rect(c * CellW + _part[i], r * CellH, CellW, CellH));
            }
        }
    }
}

/// <summary>
/// Follows the Weather widget's current conditions: rain streaks, drifting snow, stars on clear nights,
/// floating motes on clear days, soft clouds or fog, and the odd lightning flash in storms.
/// Rain and snow swerve around the mouse like an umbrella. Without a Weather widget it uses the time of day.
/// </summary>
public sealed class WeatherEffect : BgEffect
{
    enum Kind { Day, Night, Clouds, Fog, Rain, Snow, Storm }
    const int Max = 520;
    const double Umbrella = 120;
    readonly double[] _x = new double[Max], _y = new double[Max], _v = new double[Max], _s = new double[Max], _ph = new double[Max];
    Kind _kind = (Kind)(-1);
    int _count;
    double _intensity = 1, _wind, _flash, _nextFlash = 4, _shoot = -1, _shootX, _shootY;
    Brush? _cloud;

    public override int Fps => 40;

    protected override void OnPalette()
    {
        var g = new RadialGradientBrush();
        var c = Palette.Lerp(P.Text, P.Bg, 0.35);
        g.GradientStops.Add(new GradientStop(Palette.WithA(c, 60), 0));
        g.GradientStops.Add(new GradientStop(Palette.WithA(c, 25), 0.5));
        g.GradientStops.Add(new GradientStop(Palette.WithA(c, 0), 1));
        _cloud = Palette.Frozen(g);
    }

    static (Kind, double) Classify(int? code, bool isDay) => code switch
    {
        null => (DateTime.Now.Hour is >= 7 and < 19 ? Kind.Day : Kind.Night, 1),
        0 or 1 => (isDay ? Kind.Day : Kind.Night, 1),
        2 or 3 => (Kind.Clouds, code == 3 ? 1 : 0.6),
        45 or 48 => (Kind.Fog, 1),
        >= 51 and <= 57 => (Kind.Rain, 0.35),
        61 or 80 => (Kind.Rain, 0.6),
        63 or 66 or 81 => (Kind.Rain, 0.85),
        65 or 67 or 82 => (Kind.Rain, 1),
        71 or 77 or 85 => (Kind.Snow, 0.5),
        73 => (Kind.Snow, 0.75),
        75 or 86 => (Kind.Snow, 1),
        >= 95 => (Kind.Storm, 1),
        _ => (Kind.Clouds, 0.6),
    };

    protected override void OnResize() => _kind = (Kind)(-1);

    void Setup(Kind kind, double intensity)
    {
        _kind = kind; _intensity = intensity;
        _count = kind switch
        {
            Kind.Rain => (int)(Max * (0.25 + 0.6 * intensity)),
            Kind.Storm => Max,
            Kind.Snow => (int)(Max * (0.3 + 0.5 * intensity)),
            Kind.Night => 240,
            Kind.Day => 70,
            Kind.Clouds => (int)(6 + 6 * intensity),
            Kind.Fog => 14,
            _ => 0,
        };
        for (int i = 0; i < _count; i++) Spawn(i, true);
    }

    void Spawn(int i, bool anywhere)
    {
        _x[i] = Rnd.NextDouble() * (W + 200) - 100;
        _y[i] = anywhere ? Rnd.NextDouble() * H : -20 - Rnd.NextDouble() * 60;
        _ph[i] = Rnd.NextDouble() * Math.PI * 2;
        switch (_kind)
        {
            case Kind.Rain or Kind.Storm: _v[i] = 700 + Rnd.NextDouble() * 400; _s[i] = 10 + Rnd.NextDouble() * 12; break;
            case Kind.Snow: _v[i] = 25 + Rnd.NextDouble() * 35; _s[i] = 1 + Rnd.NextDouble() * 2.2; break;
            case Kind.Night: _v[i] = 0; _s[i] = 0.5 + Math.Pow(Rnd.NextDouble(), 3) * 1.6; break;
            case Kind.Day: _v[i] = 6 + Rnd.NextDouble() * 10; _s[i] = 1 + Rnd.NextDouble() * 2.5; if (!anywhere) _y[i] = H + 10; break;
            case Kind.Clouds or Kind.Fog:
                _v[i] = 6 + Rnd.NextDouble() * 10;
                _s[i] = (_kind == Kind.Fog ? 0.35 : 0.18 + Rnd.NextDouble() * 0.16) * Math.Max(W, H);
                _y[i] = _kind == Kind.Fog ? H * (0.45 + Rnd.NextDouble() * 0.6) : H * Rnd.NextDouble() * 0.6;
                if (!anywhere) _x[i] = -_s[i];
                break;
        }
    }

    protected override void Step(double dt)
    {
        var (kind, intensity) = Classify(WeatherNow.Code, WeatherNow.IsDay);
        if (kind != _kind || Math.Abs(intensity - _intensity) > 0.01) Setup(kind, intensity);
        _wind = Math.Clamp(WeatherNow.WindKmh / 60, 0, 0.6);

        for (int i = 0; i < _count; i++)
        {
            switch (_kind)
            {
                case Kind.Rain or Kind.Storm:
                    _y[i] += _v[i] * dt;
                    _x[i] += _v[i] * (_wind + 0.08) * dt + Deflect(i) * dt * 900;
                    if (_y[i] > H + 20) Spawn(i, false);
                    break;
                case Kind.Snow:
                    _y[i] += _v[i] * dt;
                    _x[i] += (Math.Sin(T * 0.8 + _ph[i]) * 14 + _wind * 60) * dt + Deflect(i) * dt * 160;
                    if (_y[i] > H + 10) Spawn(i, false);
                    break;
                case Kind.Day:
                    _y[i] -= _v[i] * dt;
                    _x[i] += Math.Sin(T * 0.3 + _ph[i]) * 6 * dt;
                    if (_y[i] < -10) Spawn(i, false);
                    break;
                case Kind.Clouds or Kind.Fog:
                    _x[i] += _v[i] * (1 + _wind * 3) * dt;
                    if (_x[i] - _s[i] > W) Spawn(i, false);
                    break;
            }
        }

        if (_kind == Kind.Storm)
        {
            if (T > _nextFlash) { _flash = 1; _nextFlash = T + 5 + Rnd.NextDouble() * 9; }
            _flash *= Math.Pow(0.004, dt);
        }
        else _flash = 0;

        if (_kind == Kind.Night)
        {
            if (_shoot < 0 && Rnd.NextDouble() < dt / 12) { _shoot = 0; _shootX = Rnd.NextDouble() * W * 0.8; _shootY = Rnd.NextDouble() * H * 0.4; }
            if (_shoot >= 0 && (_shoot += dt) > 0.9) _shoot = -1;
        }
    }

    /// <summary>Sideways push away from the mouse, as if it were an umbrella.</summary>
    double Deflect(int i)
    {
        if (Mouse is not { } m) return 0;
        double dx = _x[i] - m.X, dy = _y[i] - m.Y;
        if (dy > 20 || dy < -Umbrella * 1.4 || Math.Abs(dx) > Umbrella) return 0;
        return Math.Sign(dx == 0 ? 1 : dx) * (1 - Math.Abs(dx) / Umbrella);
    }

    public override void Render(DrawingContext dc, double strength)
    {
        switch (_kind)
        {
            case Kind.Rain or Kind.Storm:
            {
                var pen = P.PT[Palette.Lvl((0.3 + 0.2 * _intensity) * strength)];
                var penA = P.PA[Palette.Lvl(0.45 * strength)];
                double slant = _wind + 0.08;
                for (int i = 0; i < _count; i++)
                {
                    var p = new Point(_x[i], _y[i]);
                    dc.DrawLine(i % 9 == 0 ? penA : pen, p, new Point(p.X - _s[i] * slant, p.Y - _s[i]));
                }
                if (_flash > 0.02)
                    dc.DrawRectangle(P.T[Palette.Lvl(_flash * 0.12 * strength)], null, new Rect(0, 0, W, H));
                break;
            }
            case Kind.Snow:
                for (int i = 0; i < _count; i++)
                {
                    double a = (0.35 + 0.4 * (_s[i] / 3.2)) * strength;
                    dc.DrawEllipse((i % 6 == 0 ? P.A : P.T)[Palette.Lvl(a)], null, new Point(_x[i], _y[i]), _s[i], _s[i]);
                }
                break;
            case Kind.Night:
                for (int i = 0; i < _count; i++)
                {
                    double a = (0.35 + 0.55 * (0.5 + 0.5 * Math.Sin(T * (0.6 + _ph[i] * 0.3) + _ph[i] * 5))) * strength * (0.6 + _s[i] / 2.1);
                    if (Palette.Visible(a)) dc.DrawEllipse((i % 11 == 0 ? P.A : P.T)[Palette.Lvl(a)], null, new Point(_x[i], _y[i]), _s[i], _s[i]);
                }
                if (_shoot >= 0)
                {
                    double t = _shoot / 0.9, len = 120;
                    var head = new Point(_shootX + t * 380, _shootY + t * 150);
                    var tail = new Point(head.X - len * 0.93, head.Y - len * 0.37);
                    dc.DrawLine(P.PT[Palette.Lvl((1 - t) * 0.7 * strength)], tail, head);
                }
                break;
            case Kind.Day:
                for (int i = 0; i < _count; i++)
                {
                    double a = (0.18 + 0.22 * Math.Sin(T * 0.9 + _ph[i])) * strength;
                    if (Palette.Visible(a)) dc.DrawEllipse((i % 3 == 0 ? P.A : P.B)[Palette.Lvl(a)], null, new Point(_x[i], _y[i]), _s[i], _s[i]);
                }
                break;
            case Kind.Clouds or Kind.Fog:
                if (_cloud == null) break;
                dc.PushOpacity(strength * (_kind == Kind.Fog ? 1 : 0.8));
                for (int i = 0; i < _count; i++)
                    dc.DrawEllipse(_cloud, null, new Point(_x[i], _y[i]), _s[i], _s[i] * 0.42);
                dc.Pop();
                break;
        }
    }
}
