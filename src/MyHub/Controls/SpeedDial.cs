using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MyHub.Controls;

/// <summary>
/// A speedometer: a 240° arc with a needle, on a stepped scale (0–5–10–25–50–100–250–500–1000 Mbps)
/// so slow and fast connections both get a readable sweep. Colours follow the theme.
/// </summary>
public class SpeedDial : FrameworkElement
{
    static readonly double[] Ticks = { 0, 5, 10, 25, 50, 100, 250, 500, 1000 };
    const double StartDeg = 150, SweepDeg = 240; // clockwise from lower-left to lower-right

    public static readonly DependencyProperty ValueProperty = Reg(nameof(Value), 0.0);
    public static readonly DependencyProperty CaptionProperty = Reg(nameof(Caption), "");
    public static readonly DependencyProperty ShowValueProperty = Reg(nameof(ShowValue), true);
    public static readonly DependencyProperty TrackBrushProperty = Reg<Brush?>(nameof(TrackBrush), null);
    public static readonly DependencyProperty FillBrushProperty = Reg<Brush?>(nameof(FillBrush), null);
    public static readonly DependencyProperty TextBrushProperty = Reg<Brush?>(nameof(TextBrush), null);
    public static readonly DependencyProperty SubTextBrushProperty = Reg<Brush?>(nameof(SubTextBrush), null);

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string Caption { get => (string)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
    public bool ShowValue { get => (bool)GetValue(ShowValueProperty); set => SetValue(ShowValueProperty, value); }
    public Brush? TrackBrush { get => (Brush?)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public Brush? FillBrush { get => (Brush?)GetValue(FillBrushProperty); set => SetValue(FillBrushProperty, value); }
    public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
    public Brush? SubTextBrush { get => (Brush?)GetValue(SubTextBrushProperty); set => SetValue(SubTextBrushProperty, value); }

    public SpeedDial()
    {
        SetResourceReference(TrackBrushProperty, "LineBrush");
        SetResourceReference(FillBrushProperty, "AccentBrush");
        SetResourceReference(TextBrushProperty, "TextBrush");
        SetResourceReference(SubTextBrushProperty, "SubTextBrush");
        MinHeight = 60;
    }

    /// <summary>Moves the needle smoothly to <paramref name="v"/>.</summary>
    public void AnimateTo(double v, double ms = 350) =>
        BeginAnimation(ValueProperty, new DoubleAnimation(v, TimeSpan.FromMilliseconds(ms))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

    /// <summary>Position 0..1 along the arc for a speed, piecewise-linear between ticks.</summary>
    static double Fraction(double v)
    {
        if (v <= 0 || double.IsNaN(v)) return 0;
        for (int i = 1; i < Ticks.Length; i++)
            if (v <= Ticks[i])
                return (i - 1 + (v - Ticks[i - 1]) / (Ticks[i] - Ticks[i - 1])) / (Ticks.Length - 1);
        return 1;
    }

    protected override Size MeasureOverride(Size available)
    {
        // Prefer a 1 : 0.85 box; take what we're given otherwise.
        double w = double.IsInfinity(available.Width) ? 180 : available.Width;
        double h = double.IsInfinity(available.Height) ? w * 0.85 : available.Height;
        return new Size(Math.Min(w, h / 0.85), Math.Min(h, w * 0.85));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        // The arc's height is r (above centre) + r·sin30° (below), plus room for the caption.
        double r = Math.Min(w / 2 * 0.94, h / 1.72);
        if (r < 20) return;
        double stroke = Math.Max(4, r * 0.11);
        r -= stroke / 2;
        var c = new Point(w / 2, stroke / 2 + r + (h - (r * 1.72 + stroke / 2)) / 2);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var track = new Pen(TrackBrush ?? Brushes.Gray, stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, track, Arc(c, r, StartDeg, SweepDeg));

        double f = Fraction(Value);
        if (f > 0.002)
        {
            var fill = new Pen(FillBrush ?? Brushes.SteelBlue, stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawGeometry(null, fill, Arc(c, r, StartDeg, SweepDeg * f));
        }

        // Tick labels inside the arc (skipped when the dial is too small to read them).
        if (r >= 46)
        {
            double fs = Math.Clamp(r * 0.105, 8, 12);
            for (int i = 0; i < Ticks.Length; i++)
            {
                var label = Text(Ticks[i] >= 1000 ? "1k" : Ticks[i].ToString(CultureInfo.InvariantCulture), fs, SubTextBrush, dpi);
                var p = Polar(c, r - stroke * 0.5 - fs * 1.1, StartDeg + SweepDeg * i / (Ticks.Length - 1));
                dc.DrawText(label, new Point(p.X - label.Width / 2, p.Y - label.Height / 2));
            }
        }

        // Needle.
        var tip = Polar(c, r * (r >= 46 ? 0.6 : 0.72), StartDeg + SweepDeg * f);
        var needle = new Pen(TextBrush ?? Brushes.White, Math.Max(2, r * 0.035)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(needle, c, tip);
        dc.DrawEllipse(TextBrush, null, c, r * 0.07, r * 0.07);

        // Reading and caption in the open bottom of the dial.
        if (ShowValue)
        {
            string txt = Value < 10 ? Value.ToString("0.0", CultureInfo.CurrentCulture) : Value.ToString("0", CultureInfo.CurrentCulture);
            var big = Text(txt, r * 0.34, TextBrush, dpi, FontWeights.Light);
            dc.DrawText(big, new Point(c.X - big.Width / 2, c.Y + r * 0.14));
        }
        if (Caption.Length > 0)
        {
            var cap = Text(Caption, Math.Clamp(r * 0.13, 9, 13), SubTextBrush, dpi);
            dc.DrawText(cap, new Point(c.X - cap.Width / 2, c.Y + r * 0.56));
        }
    }

    static Point Polar(Point c, double r, double deg)
    {
        double a = deg * Math.PI / 180;
        return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
    }

    static Geometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(Polar(c, r, startDeg), false, false);
            ctx.ArcTo(Polar(c, r, startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    static FormattedText Text(string s, double size, Brush? brush, double dpi, FontWeight? weight = null) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal),
            size, brush ?? Brushes.Gray, dpi);

    static DependencyProperty Reg<T>(string name, T def) =>
        DependencyProperty.Register(name, typeof(T), typeof(SpeedDial), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));
}
