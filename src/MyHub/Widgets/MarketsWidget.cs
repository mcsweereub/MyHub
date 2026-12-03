using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MyHub.Controls;
using MyHub.Helpers;

namespace MyHub.Widgets;

/// <summary>Market prices with a trend line: the S&amp;P 500 and gold by default (Yahoo Finance chart data, delayed, no key).</summary>
public class MarketsWidget : WidgetBase
{
    record Series(string Name, double Price, double Ref, string Currency, List<double> Closes, DateTime At);

    static readonly (string Key, string Label, string Range, string Interval, string Tip)[] Ranges =
    {
        ("1d", "1D", "1d", "5m", "Today"), ("1mo", "1M", "1mo", "1d", "Last month"),
        ("1y", "1Y", "1y", "1d", "Last year"), ("5y", "5Y", "5y", "1wk", "Last 5 years"),
    };

    static readonly Dictionary<string, string> Names = new()
    {
        ["^GSPC"] = "S&P 500", ["GC=F"] = "Gold", ["SI=F"] = "Silver", ["^FTSE"] = "FTSE 100", ["^IXIC"] = "Nasdaq",
        ["^DJI"] = "Dow Jones", ["BTC-USD"] = "Bitcoin", ["CL=F"] = "Crude oil", ["^NZ50"] = "NZX 50",
    };

    readonly DispatcherTimer _timer = new();
    readonly Dictionary<string, Series> _data = new();
    string? _error;

    List<string> Symbols => Get("symbols", "^GSPC,GC=F").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    string RangeKey => Ranges.Any(r => r.Key == Get("range")) ? Get("range") : "1mo";

    public override void Initialize()
    {
        LoadCache();
        _timer.Tick += (_, _) => _ = RefreshAsync();
        SetTimer();
        Render();
        _ = RefreshAsync();
    }

    void SetTimer()
    {
        _timer.Interval = RangeKey == "1d" ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(30);
        _timer.Start();
    }

    void LoadCache()
    {
        if (ReadCache() is not { } json) return;
        try
        {
            var cached = JsonSerializer.Deserialize<Dictionary<string, Series>>(json);
            if (cached != null) foreach (var (k, v) in cached) _data[k] = v;
        }
        catch (JsonException) { }
    }

    async Task RefreshAsync()
    {
        var range = Ranges.First(r => r.Key == RangeKey);
        _error = null;
        foreach (var sym in Symbols)
        {
            try
            {
                var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(sym)}?range={range.Range}&interval={range.Interval}";
                using var doc = JsonDocument.Parse(await WidgetKit.Web.GetStringAsync(url));
                var res = doc.RootElement.GetProperty("chart").GetProperty("result")[0];
                var meta = res.GetProperty("meta");
                var closes = new List<double>();
                if (res.TryGetProperty("indicators", out var ind) && ind.GetProperty("quote")[0].TryGetProperty("close", out var cl))
                    foreach (var c in cl.EnumerateArray())
                        if (c.ValueKind == JsonValueKind.Number) closes.Add(c.GetDouble());
                double price = meta.TryGetProperty("regularMarketPrice", out var rp) ? rp.GetDouble() : closes.LastOrDefault();
                // Today's change is against yesterday's close; longer ranges against the first point.
                double reference = range.Key == "1d" && meta.TryGetProperty("chartPreviousClose", out var pc) ? pc.GetDouble() : closes.FirstOrDefault(price);
                string name = Names.GetValueOrDefault(sym) ?? (meta.TryGetProperty("shortName", out var sn) ? sn.GetString() : null) ?? sym;
                _data[Key(sym)] = new Series(name, price, reference, meta.TryGetProperty("currency", out var cur) ? cur.GetString() ?? "" : "", closes, DateTime.Now);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
            {
                _error = ex is HttpRequestException or TaskCanceledException ? "Couldn't reach Yahoo Finance." : $"No data for {sym}.";
            }
        }
        WriteCache(JsonSerializer.Serialize(_data));
        Render();
    }

    string Key(string sym) => sym + "|" + RangeKey;

    void Render()
    {
        var root = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var chips = WidgetKit.Chips(Ranges.Select(r => (r.Key, r.Label, r.Tip)), RangeKey, SetRange);
        DockPanel.SetDock(chips, Dock.Right);
        header.Children.Add(chips);
        header.Children.Add(Ui.Text(RangeKey == "1d" ? "Change today" : "Change over " + Ranges.First(r => r.Key == RangeKey).Tip.ToLower().Replace("last ", ""), 12, "SubTextBrush"));
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var latest = Symbols.Select(s => _data.GetValueOrDefault(Key(s))).Where(s => s != null).Select(s => s!.At).DefaultIfEmpty().Max();
        var footer = WidgetKit.Footer(_error ?? (latest == default ? "Loading…" : $"Yahoo Finance · delayed · {latest:HH:mm}"));
        root.Children.Add(footer);

        var rows = new FillRowsPanel { MinRowHeight = 34, MaxRowHeight = 100 };
        foreach (var sym in Symbols) rows.Children.Add(Row(sym));
        rows.HiddenCountChanged += n => { if (n > 0) footer.Text += $" · +{n} more"; };
        root.Children.Add(rows);
        Content = Symbols.Count == 0 ? WidgetKit.Message("No markets yet.", "Add symbol", AddSymbol) : root;
    }

    FrameworkElement Row(string sym)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 70 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(IsCompact ? 0 : 1.2, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var s = _data.GetValueOrDefault(Key(sym));

        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(Ui.Text(s?.Name ?? Names.GetValueOrDefault(sym) ?? sym, 13.5, weight: FontWeights.SemiBold));
        name.Children.Add(Ui.Text(sym, 11, "SubTextBrush"));
        g.Children.Add(name);

        if (s != null && !IsCompact)
        {
            var spark = WidgetKit.Sparkline(s.Closes, s.Closes.Count > 1 ? $"Low {s.Closes.Min():N2} · High {s.Closes.Max():N2}" : null);
            spark.Margin = new Thickness(8, 6, 12, 6);
            Grid.SetColumn(spark, 1);
            g.Children.Add(spark);
        }

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var price = Ui.Text(s == null ? "…" : (s.Currency == "USD" ? "$" : "") + s.Price.ToString(s.Price >= 1000 ? "N0" : "N2"), 17);
        price.HorizontalAlignment = HorizontalAlignment.Right;
        right.Children.Add(price);
        if (s != null && s.Ref > 0)
        {
            double pct = (s.Price - s.Ref) / s.Ref * 100;
            var ch = Ui.Text($"{(pct >= 0 ? "▲" : "▼")} {Math.Abs(pct):0.00}%", 11.5);
            ch.Foreground = pct >= 0 ? WidgetKit.Up : WidgetKit.Down;
            ch.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(ch);
        }
        Grid.SetColumn(right, 2);
        g.Children.Add(right);

        // Hover × to remove.
        var x = new Button { Content = "", ToolTip = "Remove", Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(3), FontSize = 9 };
        x.Styled("IconButton");
        x.Click += (_, _) => Remove(sym);
        Grid.SetColumn(x, 2);
        g.Children.Add(x);
        var host = new Border { Background = System.Windows.Media.Brushes.Transparent, Child = g };
        host.MouseEnter += (_, _) => x.Visibility = Visibility.Visible;
        host.MouseLeave += (_, _) => x.Visibility = Visibility.Collapsed;
        return host;
    }

    void SetRange(string key)
    {
        Set("range", key);
        SetTimer();
        Render();
        _ = RefreshAsync();
    }

    void AddSymbol()
    {
        var s = HubDialog.Prompt(Owner, "Add a market",
            "Yahoo Finance symbol, e.g. ^FTSE (FTSE 100), ^IXIC (Nasdaq), SI=F (silver), BTC-USD, AAPL.", "", "Symbol");
        if (string.IsNullOrWhiteSpace(s)) return;
        s = s.Trim().ToUpperInvariant();
        if (s.Length > 20 || s.Any(c => !(char.IsLetterOrDigit(c) || c is '^' or '=' or '-' or '.'))) { HubDialog.Alert(Owner, "Add a market", "That doesn't look like a symbol."); return; }
        var list = Symbols;
        if (!list.Contains(s)) list.Add(s);
        Set("symbols", string.Join(",", list));
        Render();
        _ = RefreshAsync();
    }

    void Remove(string sym)
    {
        Set("symbols", string.Join(",", Symbols.Where(s => s != sym)));
        foreach (var k in _data.Keys.Where(k => k.StartsWith(sym + "|")).ToList()) _data.Remove(k);
        Render();
    }

    public override void OnSizeChanged() => Render();

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Add symbol…", AddSymbol);
        yield return Ui.Item("Refresh now", () => _ = RefreshAsync());
    }

    public override void Dispose() => _timer.Stop();
}
