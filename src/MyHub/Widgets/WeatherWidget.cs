using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MyHub.Helpers;

namespace MyHub.Widgets;

/// <summary>Weather from Open-Meteo (free, no API key).</summary>
public class WeatherWidget : WidgetBase
{
    static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 512 * 1024, // real responses are ~2 KB; refuse anything huge
    };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(30) };
    JsonDocument? _data;

    bool Fahrenheit => GetBool("fahrenheit");

    /// <summary>Stored coordinates, validated so a tampered config can't inject URL parameters.</summary>
    (double Lat, double Lon)? Location =>
        double.TryParse(Get("lat"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) &&
        double.TryParse(Get("lon"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) &&
        lat is >= -90 and <= 90 && lon is >= -180 and <= 180
            ? (lat, lon)
            : null;

    bool HasLocation => Location != null;

    public override void Initialize()
    {
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        if (HasLocation) _ = RefreshAsync();
        else ShowMessage("Where are you?", "Set location", SetLocation);
    }

    void ShowMessage(string text, string? button = null, Action? action = null)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var t = Ui.Text(text, 13, "SubTextBrush");
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.TextAlignment = TextAlignment.Center;
        sp.Children.Add(t);
        if (button != null && action != null)
        {
            var b = new Button { Content = button, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            b.Click += (_, _) => action();
            sp.Children.Add(b);
        }
        Content = sp;
    }

    async void SetLocation()
    {
        var city = HubDialog.Prompt(Owner, "Weather location", "Enter your town or city.", Get("place"), "e.g. Wellington");
        if (string.IsNullOrWhiteSpace(city)) return;
        ShowMessage("Finding " + city + "…");
        try
        {
            var url = $"https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&name={Uri.EscapeDataString(city.Trim())}";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
            {
                ShowMessage($"Couldn't find \"{city}\".", "Try again", SetLocation);
                return;
            }
            var r = results[0];
            string name = r.GetProperty("name").GetString() ?? city;
            if (r.TryGetProperty("country_code", out var cc)) name += ", " + cc.GetString();
            Config.Settings["place"] = name;
            Config.Settings["lat"] = r.GetProperty("latitude").GetDouble().ToString(CultureInfo.InvariantCulture);
            Set("lon", r.GetProperty("longitude").GetDouble().ToString(CultureInfo.InvariantCulture));
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowMessage("Couldn't reach the weather service.\n" + ex.Message, "Try again", SetLocation);
        }
    }

    async Task RefreshAsync()
    {
        if (Location is not { } loc) return;
        try
        {
            var url = "https://api.open-meteo.com/v1/forecast" +
                      $"?latitude={loc.Lat.ToString(CultureInfo.InvariantCulture)}&longitude={loc.Lon.ToString(CultureInfo.InvariantCulture)}" +
                      "&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m,relative_humidity_2m" +
                      "&daily=weather_code,temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=5" +
                      (Fahrenheit ? "&temperature_unit=fahrenheit&wind_speed_unit=mph" : "");
            var json = await Http.GetStringAsync(url);
            _data?.Dispose();
            _data = JsonDocument.Parse(json);
            Render();
        }
        catch (Exception ex)
        {
            if (_data == null) ShowMessage("Weather unavailable.\n" + ex.Message, "Retry", () => _ = RefreshAsync());
        }
    }

    public override void OnSizeChanged() { if (_data != null) Render(); }

    void Render()
    {
        if (_data == null) return;
        var root = _data.RootElement;
        var cur = root.GetProperty("current");
        double temp = cur.GetProperty("temperature_2m").GetDouble();
        double feels = cur.GetProperty("apparent_temperature").GetDouble();
        int code = cur.GetProperty("weather_code").GetInt32();
        double wind = cur.GetProperty("wind_speed_10m").GetDouble();
        int hum = (int)cur.GetProperty("relative_humidity_2m").GetDouble();
        var (desc, sym) = Describe(code);

        var now = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        var symbol = Ui.Text(sym, 38, "AccentBrush");
        symbol.FontFamily = Ui.SymbolFont;
        symbol.VerticalAlignment = VerticalAlignment.Center;
        symbol.Margin = new Thickness(0, 0, 10, 0);
        line.Children.Add(symbol);
        line.Children.Add(Ui.Text($"{temp:0}°", 44, weight: FontWeights.Light));
        now.Children.Add(line);
        now.Children.Add(Ui.Text(desc, 14));
        now.Children.Add(Ui.Text(Get("place"), 12, "SubTextBrush"));
        if (!IsCompact)
            now.Children.Add(Ui.Text($"Feels {feels:0}° · Wind {wind:0} {(Fahrenheit ? "mph" : "km/h")} · {hum}%", 12, "SubTextBrush"));

        UIElement content = now;
        if (!IsCompact)
        {
            var daily = root.GetProperty("daily");
            var days = new UniformGrid5();
            var dates = daily.GetProperty("time");
            for (int i = 0; i < dates.GetArrayLength() && i < 5; i++)
            {
                var date = DateTime.Parse(dates[i].GetString()!, CultureInfo.InvariantCulture);
                var (_, s) = Describe(daily.GetProperty("weather_code")[i].GetInt32());
                var col = new StackPanel { Margin = new Thickness(6, 0, 6, 0) };
                var d = Ui.Text(i == 0 ? "Today" : date.ToString("ddd"), 12, "SubTextBrush");
                var sy = Ui.Text(s, 20); sy.FontFamily = Ui.SymbolFont; sy.Margin = new Thickness(0, 4, 0, 4);
                var hi = Ui.Text($"{daily.GetProperty("temperature_2m_max")[i].GetDouble():0}°", 13, weight: FontWeights.SemiBold);
                var lo = Ui.Text($"{daily.GetProperty("temperature_2m_min")[i].GetDouble():0}°", 12, "SubTextBrush");
                foreach (var t in new[] { d, sy, hi, lo }) { t.HorizontalAlignment = HorizontalAlignment.Center; col.Children.Add(t); }
                days.Children.Add(col);
            }

            bool horizontal = Size.Rows == 1;
            var panel = new StackPanel { Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical };
            panel.Children.Add(now);
            days.Margin = horizontal ? new Thickness(24, 0, 0, 0) : new Thickness(-6, 22, 0, 0);
            days.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(days);
            content = panel;
        }

        Content = new Viewbox
        {
            Child = content,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    sealed class UniformGrid5 : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGrid5() { Rows = 1; }
    }

    static (string, string) Describe(int code) => code switch
    {
        0 => ("Clear", "☀"),
        1 => ("Mainly clear", "⛅"),
        2 => ("Partly cloudy", "⛅"),
        3 => ("Overcast", "☁"),
        45 or 48 => ("Fog", "\U0001F32B"),
        >= 51 and <= 57 => ("Drizzle", "\U0001F326"),
        >= 61 and <= 67 => ("Rain", "\U0001F327"),
        >= 71 and <= 77 => ("Snow", "❄"),
        >= 80 and <= 82 => ("Showers", "\U0001F326"),
        85 or 86 => ("Snow showers", "\U0001F328"),
        >= 95 => ("Thunderstorm", "⛈"),
        _ => ("—", "☁"),
    };

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Set location…", SetLocation);
        yield return Ui.Item("Refresh now", () => _ = RefreshAsync());
        yield return Ui.Item("Use Fahrenheit", () => { SetBool("fahrenheit", !Fahrenheit); _ = RefreshAsync(); }, Fahrenheit);
    }

    public override void Dispose()
    {
        _timer.Stop();
        _data?.Dispose();
    }
}
