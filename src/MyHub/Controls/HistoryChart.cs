using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MyHub.Controls;

/// <summary>
/// A small time-series line chart: real time on the x axis (gaps show as gaps in time), a shared
/// y axis from zero with gridlines, hoverable points, and an optional legend. Colours follow the theme.
/// </summary>
public class HistoryChart : Canvas
{
    public record Series(string Name, string BrushKey, double Thickness, IReadOnlyList<(DateTime When, double Value)> Points);

    /// <summary>Tooltip text for the point at index i (shared across series).</summary>
    public Func<int, string>? PointTip { get; set; }
    public string Unit { get; set; } = "";
    public IReadOnlyList<Series> Data { get; set; } = Array.Empty<Series>();

    public HistoryChart()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent; // so hover works between points
        SizeChanged += (_, _) => Rebuild();
    }

    public void Rebuild()
    {
        Children.Clear();
        double w = ActualWidth, h = ActualHeight;
        var all = Data.SelectMany(s => s.Points).ToList();
        if (w < 60 || h < 40 || all.Count == 0) return;

        const double padL = 30, padB = 16, padT = 16, padR = 6;
        double pw = w - padL - padR, ph = h - padT - padB;

        double max = NiceCeiling(Math.Max(1, all.Max(p => p.Value) * 1.08));
        DateTime t0 = all.Min(p => p.When), t1 = all.Max(p => p.When);
        double span = Math.Max(1, (t1 - t0).TotalSeconds);
        double X(DateTime t) => all.Count == 1 || t1 == t0 ? padL + pw / 2 : padL + (t - t0).TotalSeconds / span * pw;
        double Y(double v) => padT + ph - v / max * ph;

        // Gridlines and y labels at 0, ½ and max.
        foreach (var v in new[] { 0, max / 2, max })
        {
            var line = new Line { X1 = padL, X2 = w - padR, Y1 = Y(v), Y2 = Y(v), StrokeThickness = 1, StrokeDashArray = v == 0 ? null : new DoubleCollection { 3, 3 } };
            line.SetResourceReference(Shape.StrokeProperty, "LineBrush");
            Children.Add(line);
            var lbl = Label(Fmt(v), 10);
            lbl.Width = padL - 6; lbl.TextAlignment = TextAlignment.Right;
            SetLeft(lbl, 0); SetTop(lbl, Y(v) - 7);
            Children.Add(lbl);
        }
        var unit = Label(Unit, 10);
        SetLeft(unit, padL); SetTop(unit, 0);
        Children.Add(unit);

        // X labels: first, last, and a middle one when there's room.
        bool sameDay = t0.Date == t1.Date;
        string TimeLabel(DateTime t) => sameDay ? t.ToString("t", CultureInfo.CurrentCulture) : (t1 - t0).TotalDays > 300 ? t.ToString("MMM yy") : t.ToString("d MMM");
        var xs = all.Count == 1 ? new[] { t0 } : pw > 260 ? new[] { t0, t0 + (t1 - t0) / 2, t1 } : new[] { t0, t1 };
        for (int i = 0; i < xs.Length; i++)
        {
            var lbl = Label(TimeLabel(xs[i]), 10);
            lbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double x = X(xs[i]) - lbl.DesiredSize.Width * (xs.Length == 1 ? 0.5 : i == 0 ? 0 : i == xs.Length - 1 ? 1 : 0.5);
            SetLeft(lbl, Math.Max(padL, x)); SetTop(lbl, h - padB + 2);
            Children.Add(lbl);
        }

        // Legend, top right.
        if (Data.Count > 1)
        {
            var legend = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var s in Data)
            {
                var dot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
                dot.SetResourceReference(Shape.FillProperty, s.BrushKey);
                legend.Children.Add(dot);
                legend.Children.Add(Label(s.Name, 10));
            }
            legend.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (legend.DesiredSize.Width + padL + 40 <= w) // skip when it would collide with the unit label
            {
                SetLeft(legend, w - padR - legend.DesiredSize.Width); SetTop(legend, 0);
                Children.Add(legend);
            }
        }

        // Lines, then points on top.
        foreach (var s in Data)
        {
            if (s.Points.Count > 1)
            {
                var pl = new Polyline { StrokeThickness = s.Thickness, StrokeLineJoin = PenLineJoin.Round };
                pl.SetResourceReference(Shape.StrokeProperty, s.BrushKey);
                foreach (var p in s.Points) pl.Points.Add(new Point(X(p.When), Y(p.Value)));
                Children.Add(pl);
            }
        }
        bool showDots = all.Count / Math.Max(1, Data.Count) <= pw / 8;
        for (int si = 0; si < Data.Count; si++)
        {
            var s = Data[si];
            for (int i = 0; i < s.Points.Count; i++)
            {
                var p = s.Points[i];
                double d = s.Thickness + 3;
                var dot = new Ellipse { Width = d, Height = d, Opacity = showDots ? 1 : 0 };
                dot.SetResourceReference(Shape.FillProperty, s.BrushKey);
                SetLeft(dot, X(p.When) - d / 2); SetTop(dot, Y(p.Value) - d / 2);
                Children.Add(dot);
                if (si == 0 && PointTip != null)
                {
                    // Generous invisible hit target for the tooltip.
                    int idx = i;
                    var hit = new Ellipse { Width = 14, Height = 14, Fill = Brushes.Transparent, ToolTip = PointTip(idx) };
                    ToolTipService.SetInitialShowDelay(hit, 50);
                    SetLeft(hit, X(p.When) - 7); SetTop(hit, Y(p.Value) - 7);
                    Children.Add(hit);
                }
            }
        }
    }

    static TextBlock Label(string s, double size)
    {
        var t = new TextBlock { Text = s, FontSize = size };
        t.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        return t;
    }

    static string Fmt(double v) => v >= 1000 ? (v / 1000).ToString("0.#", CultureInfo.CurrentCulture) + "k" : v.ToString("0.##", CultureInfo.CurrentCulture);

    /// <summary>Rounds up to 1, 2, 2.5 or 5 × 10ⁿ so the axis labels are tidy.</summary>
    static double NiceCeiling(double v)
    {
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 })
            if (v <= m * mag) return m * mag;
        return 10 * mag;
    }
}
