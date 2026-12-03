using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MyHub.Helpers;

namespace MyHub.Widgets;

/// <summary>
/// Two places side by side (New Zealand and the UK by default): local times, the gap between them,
/// and a 24-hour strip showing when both are awake, so you can see good times to call.
/// Daylight saving is handled by Windows' time zone data.
/// </summary>
public class WorldTimeWidget : WidgetBase
{
    static readonly (string Id, string City, string Tz)[] Cities =
    {
        ("nz", "Auckland", "New Zealand Standard Time"), ("uk", "London", "GMT Standard Time"),
        ("syd", "Sydney", "AUS Eastern Standard Time"), ("ny", "New York", "Eastern Standard Time"),
        ("la", "Los Angeles", "Pacific Standard Time"), ("par", "Paris", "Romance Standard Time"),
        ("dxb", "Dubai", "Arabian Standard Time"), ("sgp", "Singapore", "Singapore Standard Time"),
        ("tyo", "Tokyo", "Tokyo Standard Time"), ("chc", "Christchurch", "New Zealand Standard Time"),
    };

    const int WakeFrom = 8, WakeTo = 22; // hours both people are reasonably up

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(20) };

    (string Id, string City, TimeZoneInfo Zone) A => Pick("a", "nz");
    (string Id, string City, TimeZoneInfo Zone) B => Pick("b", "uk");

    (string, string, TimeZoneInfo) Pick(string key, string fallback)
    {
        var c = Cities.FirstOrDefault(x => x.Id == Get(key, fallback));
        if (c.Id == null) c = Cities.First(x => x.Id == fallback);
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(c.Tz); } catch (TimeZoneNotFoundException) { tz = TimeZoneInfo.Local; }
        return (c.Id, c.City, tz);
    }

    public override void Initialize()
    {
        _timer.Tick += (_, _) => Render();
        _timer.Start();
        Render();
    }

    void Render()
    {
        var utc = DateTime.UtcNow;
        var a = A; var b = B;
        var ta = TimeZoneInfo.ConvertTimeFromUtc(utc, a.Zone);
        var tb = TimeZoneInfo.ConvertTimeFromUtc(utc, b.Zone);
        double gap = (a.Zone.GetUtcOffset(utc) - b.Zone.GetUtcOffset(utc)).TotalHours;

        var root = new DockPanel();
        string gapText = gap == 0 ? "Same time" : $"{(gap > 0 ? a.City : b.City)} is {Math.Abs(gap):0.#} h ahead";
        var overlap = Overlap(utc, a.Zone, b.Zone);
        root.Children.Add(WidgetKit.Footer(gapText + (overlap ?? "")));

        if (!IsCompact)
        {
            var strip = new HourStrip(utc, a.Zone, b.Zone, a.City, b.City) { Height = 34, Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(strip, Dock.Bottom);
            root.Children.Add(strip);
        }

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(Clock(a.City, ta, HorizontalAlignment.Left));
        var arrow = Ui.Glyph("", 14, "SubTextBrush");
        arrow.VerticalAlignment = VerticalAlignment.Center;
        arrow.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetColumn(arrow, 1);
        g.Children.Add(arrow);
        var cb = Clock(b.City, tb, HorizontalAlignment.Right);
        Grid.SetColumn(cb, 2);
        g.Children.Add(cb);
        root.Children.Add(new Viewbox { Child = g, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Center });
        Content = root;
    }

    static FrameworkElement Clock(string city, DateTime t, HorizontalAlignment align)
    {
        bool awake = t.Hour >= WakeFrom && t.Hour < WakeTo;
        bool day = t.Hour >= 7 && t.Hour < 19;
        var sp = new StackPanel { HorizontalAlignment = align, MinWidth = 110 };
        var top = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = align };
        var icon = Ui.Glyph(day ? "" : "", 12, awake ? "AccentBrush" : "SubTextBrush");
        icon.Margin = new Thickness(0, 0, 6, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(icon);
        top.Children.Add(Ui.Text(city, 13, "SubTextBrush", FontWeights.SemiBold));
        sp.Children.Add(top);
        var time = Ui.Text(t.ToString("HH:mm"), 34, weight: FontWeights.Light);
        time.HorizontalAlignment = align;
        sp.Children.Add(time);
        var date = Ui.Text(t.ToString("ddd d MMM") + (awake ? "" : " · asleep?"), 11.5, "SubTextBrush");
        date.HorizontalAlignment = align;
        sp.Children.Add(date);
        return sp;
    }

    /// <summary>Next stretch when both are between WakeFrom and WakeTo, described in both local times.</summary>
    static string? Overlap(DateTime utc, TimeZoneInfo a, TimeZoneInfo b)
    {
        var start = new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);
        DateTime? from = null;
        for (int i = 0; i < 48; i++)
        {
            var t = start.AddHours(i);
            bool both = Awake(TimeZoneInfo.ConvertTimeFromUtc(t, a)) && Awake(TimeZoneInfo.ConvertTimeFromUtc(t, b));
            if (both && from == null) from = t;
            if (!both && from != null)
            {
                var fa = TimeZoneInfo.ConvertTimeFromUtc(from.Value, b);
                var ta = TimeZoneInfo.ConvertTimeFromUtc(t, b);
                var fn = TimeZoneInfo.ConvertTimeFromUtc(from.Value, a);
                var tn = TimeZoneInfo.ConvertTimeFromUtc(t, a);
                return from.Value <= utc
                    ? $" · good to call now, until {ta:HH:mm} / {tn:HH:mm}"
                    : $" · next good time {fa:HH:mm}–{ta:HH:mm} / {fn:HH:mm}–{tn:HH:mm}";
            }
        }
        return from != null ? " · good to call now" : null;
    }

    static bool Awake(DateTime t) => t.Hour >= WakeFrom && t.Hour < WakeTo;

    public override void OnSizeChanged() => Render();

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        var left = new MenuItem { Header = "Left place" };
        var right = new MenuItem { Header = "Right place" };
        foreach (var c in Cities)
        {
            var id = c.Id;
            left.Items.Add(Ui.Item(c.City, () => { Set("a", id); Render(); }, A.Id == id));
            right.Items.Add(Ui.Item(c.City, () => { Set("b", id); Render(); }, B.Id == id));
        }
        yield return left;
        yield return right;
        yield return Ui.Item("Swap sides", () => { var a = A.Id; Set("a", B.Id); Set("b", a); Render(); });
    }

    public override void Dispose() => _timer.Stop();

    /// <summary>The next 24 hours as two rows of hour cells (awake hours tinted) with a "now" marker.</summary>
    sealed class HourStrip : FrameworkElement
    {
        readonly DateTime _utc;
        readonly TimeZoneInfo _a, _b;
        readonly string _na, _nb;

        public HourStrip(DateTime utc, TimeZoneInfo a, TimeZoneInfo b, string na, string nb)
        { _utc = utc; _a = a; _b = b; _na = na; _nb = nb; ToolTip = $"Next 24 hours: top {na}, bottom {nb}. Tinted hours are {WakeFrom}:00–{WakeTo}:00; bright where both are."; }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 40) return;
            var accent = (SolidColorBrush)FindResource("AccentBrush");
            var alt = (Brush)FindResource("SurfaceAltBrush");
            var soft = new SolidColorBrush(Color.FromArgb(90, accent.Color.R, accent.Color.G, accent.Color.B));
            var sub = (Brush)FindResource("SubTextBrush");
            var start = new DateTime(_utc.Year, _utc.Month, _utc.Day, _utc.Hour, 0, 0, DateTimeKind.Utc);
            double cw = w / 24, rh = (h - 4) / 2;
            for (int i = 0; i < 24; i++)
            {
                var t = start.AddHours(i);
                var la = TimeZoneInfo.ConvertTimeFromUtc(t, _a);
                var lb = TimeZoneInfo.ConvertTimeFromUtc(t, _b);
                bool both = Awake(la) && Awake(lb);
                dc.DrawRoundedRectangle(both ? accent : Awake(la) ? soft : alt, null, new Rect(i * cw + 0.5, 0, cw - 1, rh), 2, 2);
                dc.DrawRoundedRectangle(both ? accent : Awake(lb) ? soft : alt, null, new Rect(i * cw + 0.5, rh + 4, cw - 1, rh), 2, 2);
            }
            double nowX = (_utc - start).TotalHours * cw;
            dc.DrawLine(new Pen((Brush)FindResource("TextBrush"), 1.5), new Point(nowX, -2), new Point(nowX, h + 2));
        }
    }
}
