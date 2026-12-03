using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MyHub.Helpers;

namespace MyHub.Widgets;

/// <summary>Air quality (European AQI and pollutants) and pollen for the Weather widget's location (Open-Meteo, no key).</summary>
public class AirQualityWidget : WidgetBase
{
    static readonly (string Key, string Label)[] Pollens =
    {
        ("grass_pollen", "Grass"), ("birch_pollen", "Birch"), ("alder_pollen", "Alder"),
        ("olive_pollen", "Olive"), ("mugwort_pollen", "Mugwort"), ("ragweed_pollen", "Ragweed"),
    };

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(45) };
    string? _json, _error;

    public override void Initialize()
    {
        _json = ReadCache();
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
        Render();
        _ = RefreshAsync();
    }

    async Task RefreshAsync()
    {
        if (WidgetKit.LocationFor(Config) is not { } loc) { Render(); return; }
        try
        {
            string pollen = string.Join(",", Pollens.Select(p => p.Key));
            var url = "https://air-quality-api.open-meteo.com/v1/air-quality" +
                      $"?latitude={loc.Lat.ToString(CultureInfo.InvariantCulture)}&longitude={loc.Lon.ToString(CultureInfo.InvariantCulture)}" +
                      $"&current=european_aqi,pm2_5,pm10,ozone,nitrogen_dioxide,{pollen}&hourly={pollen},european_aqi&forecast_days=1&timezone=auto";
            _json = await WidgetKit.Web.GetStringAsync(url);
            _error = null;
            WriteCache(_json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _error = "Couldn't reach the air quality service.";
        }
        Render();
    }

    static (string Label, Brush Brush) Aqi(double v) => v switch
    {
        <= 20 => ("Good", WidgetKit.Up),
        <= 40 => ("Fair", WidgetKit.Frozen(Color.FromRgb(0x7C, 0xC4, 0x4E))),
        <= 60 => ("Moderate", WidgetKit.Amber),
        <= 80 => ("Poor", WidgetKit.Frozen(Color.FromRgb(0xE5, 0x7A, 0x3B))),
        <= 100 => ("Very poor", WidgetKit.Down),
        _ => ("Extremely poor", WidgetKit.Frozen(Color.FromRgb(0x9B, 0x3D, 0xB0))),
    };

    /// <summary>Rough pollen bands in grains/m³ (grass is more potent, so it gets lower thresholds).</summary>
    static (string Label, double Fill, Brush Brush) PollenLevel(string key, double v)
    {
        double[] t = key == "grass_pollen" ? new[] { 1.0, 20, 50, 150 } : new[] { 1.0, 30, 100, 300 };
        return v < t[0] ? ("None", 0, WidgetKit.Grey)
             : v < t[1] ? ("Low", 0.25, WidgetKit.Up)
             : v < t[2] ? ("Moderate", 0.5, WidgetKit.Amber)
             : v < t[3] ? ("High", 0.75, WidgetKit.Frozen(Color.FromRgb(0xE5, 0x7A, 0x3B)))
             : ("Very high", 1, WidgetKit.Down);
    }

    void Render()
    {
        var loc = WidgetKit.LocationFor(Config);
        if (loc == null) { Content = WidgetKit.Message("Set a location (or add a Weather widget).", "Set location", SetLocation); return; }
        if (_json == null) { Content = WidgetKit.Message(_error ?? "Loading…"); return; }

        JsonElement cur, hourly;
        using var doc = JsonDocument.Parse(_json);
        try { cur = doc.RootElement.GetProperty("current"); hourly = doc.RootElement.GetProperty("hourly"); }
        catch (KeyNotFoundException) { Content = WidgetKit.Message("No air quality data here."); return; }
        static double N(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
        static double Peak(JsonElement h, string k) => h.TryGetProperty(k, out var arr)
            ? arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetDouble()).DefaultIfEmpty(double.NaN).Max() : double.NaN;

        double aqi = N(cur, "european_aqi");
        var (label, brush) = Aqi(double.IsNaN(aqi) ? 0 : aqi);

        var root = new DockPanel();
        root.Children.Add(WidgetKit.Footer(_error ?? $"{(string.IsNullOrEmpty(loc.Name) ? "Your area" : loc.Name)} · European AQI · pollen is today's peak"));

        // Headline: AQI number and band.
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var num = Ui.Text(double.IsNaN(aqi) ? "–" : aqi.ToString("0"), 34, weight: FontWeights.Light);
        num.Foreground = brush;
        num.Margin = new Thickness(0, -4, 10, 0);
        head.Children.Add(num);
        var hs = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        hs.Children.Add(Ui.Text(label, 14, weight: FontWeights.SemiBold));
        hs.Children.Add(Ui.Text($"PM2.5 {N(cur, "pm2_5"):0} · PM10 {N(cur, "pm10"):0} · O₃ {N(cur, "ozone"):0} · NO₂ {N(cur, "nitrogen_dioxide"):0} µg/m³", 11, "SubTextBrush"));
        head.Children.Add(hs);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        // Pollen: the ones in season first; in compact size only the top two.
        var pollen = Pollens.Select(p => (p.Label, p.Key, Value: Peak(hourly, p.Key)))
            .Where(p => !double.IsNaN(p.Value)).OrderByDescending(p => p.Value).ToList();
        var list = new StackPanel();
        if (pollen.Count == 0) list.Children.Add(Ui.Text("No pollen data for this area (pollen covers Europe).", 11.5, "SubTextBrush"));
        foreach (var p in pollen.Take(IsCompact ? 2 : Size.Rows > 1 ? 6 : 3))
        {
            var (pl, fill, pb) = PollenLevel(p.Key, p.Value);
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2), ToolTip = $"{p.Value:0} grains/m³" };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            row.Children.Add(Ui.Text(p.Label, 12));
            var track = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
            var bg = new Border { CornerRadius = new CornerRadius(3) };
            bg.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
            track.Children.Add(bg);
            track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = pb, HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Tag = fill });
            track.SizeChanged += (s, _) => { var t = (Grid)s; ((Border)t.Children[1]).Width = t.ActualWidth * (double)((Border)t.Children[1]).Tag; };
            Grid.SetColumn(track, 1);
            row.Children.Add(track);
            var lt = Ui.Text(pl, 11.5, "SubTextBrush");
            Grid.SetColumn(lt, 2);
            row.Children.Add(lt);
            list.Children.Add(row);
        }
        root.Children.Add(list);
        Content = root;
    }

    async void SetLocation()
    {
        if (await WidgetKit.PickLocation(Owner, Config)) await RefreshAsync();
    }

    public override void OnSizeChanged() => Render();

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Set location…", SetLocation);
        yield return Ui.Item("Refresh now", () => _ = RefreshAsync());
    }

    public override void Dispose() => _timer.Stop();
}

/// <summary>Sunrise, sunset and day length with the sun's place along an arc, worked out on the PC (no network).</summary>
public class SunWidget : WidgetBase
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(1) };

    public override void Initialize()
    {
        _timer.Tick += (_, _) => Render();
        _timer.Start();
        Render();
    }

    void Render()
    {
        var loc = WidgetKit.LocationFor(Config);
        if (loc == null) { Content = WidgetKit.Message("Set a location (or add a Weather widget).", "Set location", SetLocation); return; }

        var today = DateTime.Today;
        var (rise, set) = Sun.Times(today, loc.Lat, loc.Lon, -0.833);
        var (_, goldenStart) = Sun.Times(today, loc.Lat, loc.Lon, 6);
        var (riseTomorrow, setTomorrow) = Sun.Times(today.AddDays(1), loc.Lat, loc.Lon, -0.833);
        var now = DateTime.Now;

        var root = new DockPanel();
        if (rise == null || set == null)
        {
            bool polarDay = Sun.Altitude(now, loc.Lat, loc.Lon) > 0;
            Content = WidgetKit.Message(polarDay ? "The sun doesn't set today." : "The sun doesn't rise today.");
            return;
        }

        var dayLen = set.Value - rise.Value;
        var change = (setTomorrow - riseTomorrow) - dayLen;
        string footer = now < rise ? $"Sunrise in {Span(rise.Value - now)}"
                      : now < set ? $"{Span(set.Value - now)} of daylight left" + (goldenStart is { } g && now < g ? $" · golden hour {g:HH:mm}" : "")
                      : $"Sunrise tomorrow {riseTomorrow:HH:mm}";
        root.Children.Add(WidgetKit.Footer($"{footer} · {Span(dayLen)} of day ({(change?.TotalSeconds >= 0 ? "+" : "−")}{Math.Abs(change?.TotalMinutes ?? 0):0}m tomorrow)"));

        // Times either side of the arc.
        var times = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(times, Dock.Bottom);
        times.Children.Add(Stamp("", "Sunrise", rise.Value, HorizontalAlignment.Left));
        var st = Stamp("", "Sunset", set.Value, HorizontalAlignment.Right);
        DockPanel.SetDock(st, Dock.Right);
        times.Children.Insert(0, st);
        root.Children.Add(times);

        double frac = Math.Clamp((now - rise.Value).TotalMinutes / dayLen.TotalMinutes, -0.08, 1.08);
        root.Children.Add(new SunArc(frac, now > rise && now < set));
        Content = root;
    }

    static FrameworkElement Stamp(string glyph, string label, DateTime t, HorizontalAlignment align)
    {
        var sp = new StackPanel { HorizontalAlignment = align };
        var top = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = align };
        var g = Ui.Glyph(glyph, 13, "AccentBrush");
        g.Margin = new Thickness(0, 0, 6, 0);
        g.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(g);
        top.Children.Add(Ui.Text(t.ToString("HH:mm"), 18));
        sp.Children.Add(top);
        var l = Ui.Text(label, 11, "SubTextBrush");
        l.HorizontalAlignment = align;
        sp.Children.Add(l);
        return sp;
    }

    static string Span(TimeSpan s) => s.TotalHours >= 1 ? $"{(int)s.TotalHours}h {s.Minutes:00}m" : $"{Math.Max(0, s.Minutes)}m";

    async void SetLocation()
    {
        if (await WidgetKit.PickLocation(Owner, Config)) Render();
    }

    public override void OnSizeChanged() => Render();

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Set location…", SetLocation);
    }

    public override void Dispose() => _timer.Stop();

    /// <summary>A horizon line and the sun's path, with the sun at its current place.</summary>
    sealed class SunArc : FrameworkElement
    {
        readonly double _frac;
        readonly bool _day;
        public SunArc(double frac, bool day) { _frac = frac; _day = day; MinHeight = 30; }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 20 || h < 20) return;
            var accent = (Brush)FindResource("AccentBrush");
            var line = (Brush)FindResource("LineBrush");
            var sub = (Brush)FindResource("SubTextBrush");
            double baseY = h - 4, rx = w / 2 - 10, ry = Math.Min(h - 10, rx * 0.7);
            var c = new Point(w / 2, baseY);
            dc.DrawLine(new Pen(line, 1), new Point(0, baseY), new Point(w, baseY));

            var path = new StreamGeometry();
            using (var ctx = path.Open())
            {
                ctx.BeginFigure(new Point(c.X - rx, baseY), false, false);
                ctx.ArcTo(new Point(c.X + rx, baseY), new Size(rx, ry), 0, false, SweepDirection.Clockwise, true, false);
            }
            path.Freeze();
            dc.DrawGeometry(null, new Pen(sub, 1) { DashStyle = new DashStyle(new double[] { 2, 3 }, 0) }, path);

            // Daylight so far, solid.
            double f = Math.Clamp(_frac, 0, 1);
            double ang = Math.PI * (1 - f);
            var sun = new Point(c.X + rx * Math.Cos(ang), baseY - ry * Math.Sin(ang));
            if (f > 0)
            {
                var done = new StreamGeometry();
                using (var ctx = done.Open())
                {
                    ctx.BeginFigure(new Point(c.X - rx, baseY), false, false);
                    ctx.ArcTo(sun, new Size(rx, ry), 0, false, SweepDirection.Clockwise, true, false);
                }
                done.Freeze();
                dc.DrawGeometry(null, new Pen(accent, 2), done);
            }
            if (_day)
            {
                var glow = new RadialGradientBrush(Color.FromArgb(110, 255, 200, 80), Color.FromArgb(0, 255, 200, 80));
                dc.DrawEllipse(glow, null, sun, 16, 16);
                dc.DrawEllipse(accent, null, sun, 6, 6);
            }
            else
                dc.DrawEllipse(null, new Pen(sub, 1.5), new Point(_frac < 0 ? c.X - rx : c.X + rx, baseY), 5, 5);
        }
    }
}

/// <summary>Sunrise equation (NOAA-style approximation, within a minute or two). Times are in the PC's time zone.</summary>
static class Sun
{
    const double Rad = Math.PI / 180;

    /// <summary>When the sun's centre crosses the given altitude (−0.833° = sunrise/sunset, 6° = golden hour) on that date.</summary>
    public static (DateTime? Rise, DateTime? Set) Times(DateTime date, double lat, double lon, double altitude)
    {
        var noonUtc = new DateTime(date.Year, date.Month, date.Day, 12, 0, 0, DateTimeKind.Utc);
        double n = Math.Round((noonUtc - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays);
        double jStar = n - lon / 360;
        double m = (357.5291 + 0.98560028 * jStar) % 360;
        double cEq = 1.9148 * Math.Sin(m * Rad) + 0.02 * Math.Sin(2 * m * Rad) + 0.0003 * Math.Sin(3 * m * Rad);
        double lambda = (m + cEq + 180 + 102.9372) % 360;
        double transit = jStar + 0.0053 * Math.Sin(m * Rad) - 0.0069 * Math.Sin(2 * lambda * Rad);
        double sinDec = Math.Sin(lambda * Rad) * Math.Sin(23.4397 * Rad);
        double cosDec = Math.Cos(Math.Asin(sinDec));
        double cosW = (Math.Sin(altitude * Rad) - Math.Sin(lat * Rad) * sinDec) / (Math.Cos(lat * Rad) * cosDec);
        if (cosW is < -1 or > 1) return (null, null);
        double w = Math.Acos(cosW) / Rad;
        DateTime ToLocal(double j) => new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(j).ToLocalTime();
        return (ToLocal(transit - w / 360), ToLocal(transit + w / 360));
    }

    /// <summary>The sun's altitude in degrees right now (rough), for polar day/night.</summary>
    public static double Altitude(DateTime local, double lat, double lon)
    {
        var utc = local.ToUniversalTime();
        double d = (utc - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays;
        double g = (357.529 + 0.98560028 * d) % 360, q = (280.459 + 0.98564736 * d) % 360;
        double l = q + 1.915 * Math.Sin(g * Rad) + 0.020 * Math.Sin(2 * g * Rad);
        double dec = Math.Asin(Math.Sin(23.439 * Rad) * Math.Sin(l * Rad));
        double ra = Math.Atan2(Math.Cos(23.439 * Rad) * Math.Sin(l * Rad), Math.Cos(l * Rad)) / Rad;
        double gmst = (18.697374558 + 24.06570982441908 * d) % 24;
        double ha = (gmst * 15 + lon - ra) * Rad;
        return Math.Asin(Math.Sin(lat * Rad) * Math.Sin(dec) + Math.Cos(lat * Rad) * Math.Cos(dec) * Math.Cos(ha)) / Rad;
    }
}
