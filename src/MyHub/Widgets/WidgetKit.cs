using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MyHub.Helpers;
using MyHub.Modules;
using MyHub.Services;

namespace MyHub.Widgets;

/// <summary>Small building blocks shared by the newer widgets.</summary>
public static class WidgetKit
{
    public static readonly Brush Up = Frozen(Color.FromRgb(0x2E, 0xA0, 0x43));
    public static readonly Brush Down = Frozen(Color.FromRgb(0xE5, 0x53, 0x4B));
    public static readonly Brush Amber = Frozen(Color.FromRgb(0xE0, 0xA1, 0x2B));
    public static readonly Brush Grey = Frozen(Color.FromRgb(0x80, 0x80, 0x88));

    public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>For public web APIs: a generic client name, nothing about the user.</summary>
    public static readonly HttpClient Web = MakeWeb();

    static HttpClient MakeWeb()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) MyHub/1.0");
        return h;
    }

    /// <summary>A trend line scaled to its own min–max, green if it ends higher than it started, red if lower.</summary>
    public static FrameworkElement Sparkline(IReadOnlyList<double> v, string? tooltip = null)
    {
        if (v.Count < 2) return new Border();
        double min = v.Min(), max = v.Max(), span = max - min;
        if (span <= 0) span = 1;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
            for (int i = 0; i < v.Count; i++)
            {
                var pt = new Point(i, (max - v[i]) / span * 100);
                if (i == 0) ctx.BeginFigure(pt, false, false); else ctx.LineTo(pt, true, true);
            }
        geo.Freeze();
        return new Path
        {
            Data = geo, Stretch = Stretch.Fill, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round,
            Stroke = v[^1] >= v[0] ? Up : Down, VerticalAlignment = VerticalAlignment.Center, ToolTip = tooltip,
        };
    }

    /// <summary>A row of small toggle chips (like 1D / 1M / 1Y).</summary>
    public static FrameworkElement Chips(IEnumerable<(string Key, string Label, string Tip)> items, string selected, Action<string> pick)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (key, label, tip) in items)
        {
            bool on = key == selected;
            var chip = new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(2, 0, 0, 0),
                Cursor = System.Windows.Input.Cursors.Hand, ToolTip = tip,
                Child = Ui.Text(label, 11, on ? "OnAccentBrush" : "SubTextBrush", FontWeights.SemiBold),
            };
            chip.SetResourceReference(Border.BackgroundProperty, on ? "AccentBrush" : "SurfaceAltBrush");
            var k = key;
            chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; pick(k); };
            sp.Children.Add(chip);
        }
        return sp;
    }

    /// <summary>Centred message with an optional button, for empty and error states.</summary>
    public static FrameworkElement Message(string text, string? action = null, Action? onAction = null)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var t = Ui.Text(text, 13, "SubTextBrush");
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.TextAlignment = TextAlignment.Center;
        sp.Children.Add(t);
        if (action != null)
        {
            var b = new Button { Content = action, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(12, 4, 12, 4) };
            b.Click += (_, _) => onAction?.Invoke();
            sp.Children.Add(b);
        }
        return sp;
    }

    public static Ellipse Dot(Brush fill, double size = 8) =>
        new() { Width = size, Height = size, Fill = fill, VerticalAlignment = VerticalAlignment.Center };

    public static TextBlock Footer(string text)
    {
        var t = Ui.Text(text, 11, "SubTextBrush");
        t.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(t, Dock.Bottom);
        return t;
    }

    public static string Money(double v, string currency) => currency switch
    {
        "GBP" => $"£{v:N0}", "EUR" => $"€{v:N0}", "USD" => $"${v:N0}", "NZD" => $"NZ${v:N0}", _ => $"{v:N0} {currency}",
    };

    // ---------- location (shared with the Weather widget) ----------

    public record Place(double Lat, double Lon, string Name);

    /// <summary>The widget's own location if set, otherwise the Weather widget's, otherwise null.</summary>
    public static Place? LocationFor(Models.WidgetConfig own)
    {
        if (Read(own) is { } p) return p;
        foreach (var w in ConfigService.Current.Widgets.Where(w => w.Type == "weather"))
            if (Read(w) is { } wp) return wp;
        return null;
    }

    static Place? Read(Models.WidgetConfig c) =>
        c.Settings.TryGetValue("lat", out var la) && c.Settings.TryGetValue("lon", out var lo) &&
        double.TryParse(la, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) &&
        double.TryParse(lo, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) &&
        Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180
            ? new Place(lat, lon, c.Settings.GetValueOrDefault("place") ?? "")
            : null;

    /// <summary>Asks for a town and stores it on the widget (Open-Meteo geocoding, no key).</summary>
    public static async Task<bool> PickLocation(Window? owner, Models.WidgetConfig cfg)
    {
        var city = HubDialog.Prompt(owner, "Location", "Which town or city?", cfg.Settings.GetValueOrDefault("place") ?? "", "e.g. London");
        if (string.IsNullOrWhiteSpace(city)) return false;
        try
        {
            var json = await Web.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&name={Uri.EscapeDataString(city.Trim())}");
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var res) || res.GetArrayLength() == 0)
            {
                HubDialog.Alert(owner, "Location", $"Couldn't find \"{city}\".");
                return false;
            }
            var r = res[0];
            cfg.Settings["lat"] = r.GetProperty("latitude").GetDouble().ToString(CultureInfo.InvariantCulture);
            cfg.Settings["lon"] = r.GetProperty("longitude").GetDouble().ToString(CultureInfo.InvariantCulture);
            var name = r.GetProperty("name").GetString() ?? city;
            if (r.TryGetProperty("country_code", out var cc)) name += ", " + cc.GetString();
            cfg.Settings["place"] = name;
            ConfigService.SaveSoon();
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            HubDialog.Alert(owner, "Location", "Couldn't reach the location service. " + ex.Message);
            return false;
        }
    }
}

/// <summary>Calls a hub module's own API (loopback only, with its session token), for widgets.</summary>
public static class ModuleApi
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 8 * 1024 * 1024,
    };

    public static async Task<string> GetAsync(ModuleHost h, string path)
    {
        if (h.State != ModuleState.Running) throw new InvalidOperationException($"{h.Entry.Name} isn't running.");
        if (!path.StartsWith("/api/", StringComparison.Ordinal) || path.Contains("..")) throw new ArgumentException("Bad module path.");
        using var req = new HttpRequestMessage(HttpMethod.Get, h.Origin + path);
        req.Headers.Add("X-Hub-Token", h.Token);
        using var resp = await Http.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync();
    }
}
