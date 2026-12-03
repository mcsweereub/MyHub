using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MyHub.Helpers;
using MyHub.Services;

namespace MyHub.Widgets;

/// <summary>Weather from Open-Meteo (free, no API key), over a photo of the place from Wikipedia.</summary>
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

    static readonly HttpClient Wiki = CreateWikiClient();

    static HttpClient CreateWikiClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        // Wikimedia asks API clients for a descriptive user agent (generic: no personal details).
        c.DefaultRequestHeaders.UserAgent.ParseAdd("MyHub/1.0 (personal desktop dashboard)");
        return c;
    }

    /// <summary>Background: "auto" (photo of the location), "custom" (your own image) or "none".</summary>
    string PhotoMode => Get("photo", "auto") is "custom" or "none" ? Get("photo") : "auto";

    public override void Initialize()
    {
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        if (!HasLocation) { ShowMessage("Where are you?", "Set location", SetLocation); return; }

        // Show the last forecast straight away (also when offline), then refresh.
        if (ReadCache() is { } cached)
        {
            try { _data = JsonDocument.Parse(cached); Render(); } catch { _data = null; }
        }
        _ = LoadPhotoAsync();
        _ = RefreshAsync();
    }

    // ------------------------------------------------------------ background photo

    async Task LoadPhotoAsync()
    {
        try
        {
            switch (PhotoMode)
            {
                case "none":
                    SetCardImage(null);
                    return;
                case "custom":
                    var path = Get("photoPath");
                    SetCardImage(File.Exists(path) && !PathSafety.IsRemote(path) ? Decode(await File.ReadAllBytesAsync(path)) : null);
                    return;
            }

            var place = Get("place");
            if (place.Length == 0) return;
            var cache = CachePath("photo.jpg");
            if (cache != null && File.Exists(cache) && Get("photoFor") == place)
            {
                SetCardImage(Decode(await File.ReadAllBytesAsync(cache)));
                return;
            }

            var bytes = await FindPlacePhotoAsync();
            if (bytes == null) { SetCardImage(null); return; }
            if (cache != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                await File.WriteAllBytesAsync(cache, bytes);
                Set("photoFor", place);
            }
            SetCardImage(Decode(bytes));
        }
        catch { /* no photo is fine; the card just keeps its normal background */ }
    }

    /// <summary>Lead photo of the place's Wikipedia article, skipping flags, maps and crests.</summary>
    async Task<byte[]?> FindPlacePhotoAsync()
    {
        string name = Get("place").Split(',')[0].Trim();
        var titles = new List<string> { name };
        if (Get("admin1") is { Length: > 0 } a) titles.Add($"{name}, {a}");
        if (Get("country") is { Length: > 0 } c) titles.Add($"{name}, {c}");

        foreach (var title in titles.Distinct())
        {
            using var resp = await Wiki.GetAsync("https://en.wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(title.Replace(' ', '_')));
            if (!resp.IsSuccessStatusCode) continue;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (root.TryGetProperty("type", out var type) && type.GetString() == "disambiguation") continue;
            if (!root.TryGetProperty("thumbnail", out var thumb) || thumb.GetProperty("source").GetString() is not { } src) continue;
            var lower = Uri.UnescapeDataString(src).ToLowerInvariant();
            if (new[] { "flag", "coat_of_arms", "coat of arms", "seal_of", "locator", "_map", "map_", ".svg", "logo" }.Any(lower.Contains)) continue;
            if (!Uri.TryCreate(src, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.Host.EndsWith(".wikimedia.org", StringComparison.OrdinalIgnoreCase)) continue;

            // Ask for a larger rendition than the 330px thumbnail; fall back to the thumbnail itself.
            foreach (var url in new[] { System.Text.RegularExpressions.Regex.Replace(src, @"/\d+px-", "/960px-"), src })
            {
                using var img = await Wiki.GetAsync(url);
                if (img.IsSuccessStatusCode && img.Content.Headers.ContentType?.MediaType?.StartsWith("image/") == true)
                    return await img.Content.ReadAsByteArrayAsync();
            }
        }
        return null;
    }

    static BitmapImage Decode(byte[] bytes)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = 960;
        bmp.StreamSource = new MemoryStream(bytes);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    void ChooseCustomPhoto()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.webp" };
        if (dlg.ShowDialog(Owner) != true) return;
        if (PathSafety.IsRemote(dlg.FileName)) { HubDialog.Alert(Owner, "Background", "Pick an image on this PC rather than a network share."); return; }
        Config.Settings["photoPath"] = dlg.FileName;
        Set("photo", "custom");
        _ = LoadPhotoAsync();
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
            Config.Settings["admin1"] = r.TryGetProperty("admin1", out var a1) ? a1.GetString() ?? "" : "";
            Config.Settings["country"] = r.TryGetProperty("country", out var co) ? co.GetString() ?? "" : "";
            Config.Settings["lat"] = r.GetProperty("latitude").GetDouble().ToString(CultureInfo.InvariantCulture);
            Set("lon", r.GetProperty("longitude").GetDouble().ToString(CultureInfo.InvariantCulture));
            await RefreshAsync();
            _ = LoadPhotoAsync();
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
                      "&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m,relative_humidity_2m,is_day" +
                      "&daily=weather_code,temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=5" +
                      (Fahrenheit ? "&temperature_unit=fahrenheit&wind_speed_unit=mph" : "");
            var json = await Http.GetStringAsync(url);
            _data?.Dispose();
            _data = JsonDocument.Parse(json);
            WriteCache(json);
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
        // Feeds the "Live weather" background (wind is in km/h unless the widget shows mph).
        bool isDay = !cur.TryGetProperty("is_day", out var dayProp) || dayProp.GetInt32() == 1;
        Controls.Backgrounds.WeatherNow.Set(code, isDay, Fahrenheit ? wind * 1.609 : wind);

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
        var bg = new MenuItem { Header = "Background" };
        bg.Items.Add(Ui.Item("Photo of my location", () => { Set("photo", "auto"); _ = LoadPhotoAsync(); }, PhotoMode == "auto"));
        bg.Items.Add(Ui.Item("My own picture…", ChooseCustomPhoto, PhotoMode == "custom"));
        bg.Items.Add(Ui.Item("None", () => { Set("photo", "none"); SetCardImage(null); }, PhotoMode == "none"));
        yield return bg;
    }

    public override void Dispose()
    {
        _timer.Stop();
        _data?.Dispose();
    }
}
