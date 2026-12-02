using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MyHub.Controls;
using MyHub.Helpers;

namespace MyHub.Widgets;

/// <summary>
/// Exchange rates with a trend line, from Frankfurter (European Central Bank reference rates; free, no key).
/// Rates update once per working day, around 16:00 CET.
/// </summary>
public partial class CurrencyWidget : WidgetBase
{
    const string Api = "https://api.frankfurter.dev/v1/";

    static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 1024 * 1024, // a year of several pairs is ~30 KB
    };

    /// <summary>Supported codes, fetched once per run. Falls back to a format check when offline.</summary>
    static HashSet<string>? _supported;

    static readonly (int Days, string Label)[] Ranges = { (7, "1 week"), (30, "1 month"), (90, "3 months"), (365, "1 year") };

    static readonly Brush Up = Frozen(Color.FromRgb(0x2E, 0xA0, 0x43));
    static readonly Brush Down = Frozen(Color.FromRgb(0xE5, 0x53, 0x4B));

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromHours(1) };
    readonly Dictionary<string, List<(DateTime Date, double Rate)>> _series = new();
    string? _error;

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CodeRx();

    record Pair(string Base, string Quote)
    {
        public string Key => $"{Base}/{Quote}";
        public Pair Flipped => new(Quote, Base);
    }

    /// <summary>Stored pairs, validated so a tampered config can't inject URL parameters. May be empty.</summary>
    List<Pair> Pairs
    {
        get
        {
            var raw = Get("pairs", "NZD/GBP");
            if (raw.Trim().Length == 0) return new();
            var list = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(TryParsePair).OfType<Pair>().DistinctBy(p => p.Key).Take(8).ToList();
            return list.Count > 0 ? list : new() { new("NZD", "GBP") };
        }
        set => Set("pairs", string.Join(",", value.Select(p => p.Key)));
    }

    int RangeDays => int.TryParse(Get("range", "30"), out var d) && Ranges.Any(r => r.Days == d) ? d : 30;
    string RangeLabel => Ranges.First(r => r.Days == RangeDays).Label;

    static Pair? TryParsePair(string s)
    {
        var parts = s.ToUpperInvariant().Split(new[] { '/', ' ', '-', '>' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !CodeRx().IsMatch(parts[0]) || !CodeRx().IsMatch(parts[1]) || parts[0] == parts[1]) return null;
        return new(parts[0], parts[1]);
    }

    public override void Initialize()
    {
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        LoadCache();
        if (_series.Count > 0) Render(); else Content = Message("Loading rates…");
        _ = RefreshAsync();
    }

    // Cached as {"key":[["2026-12-01",0.4165],...]} so rates show instantly on start and while offline.
    void LoadCache()
    {
        try
        {
            if (ReadCache() is not { } json) return;
            using var doc = JsonDocument.Parse(json);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (TryParsePair(p.Name) == null) continue;
                _series[p.Name] = p.Value.EnumerateArray()
                    .Select(e => (DateTime.ParseExact(e[0].GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture), e[1].GetDouble()))
                    .ToList();
            }
        }
        catch { _series.Clear(); }
    }

    void SaveCache() => WriteCache(JsonSerializer.Serialize(_series.ToDictionary(
        kv => kv.Key, kv => kv.Value.Select(x => new object[] { x.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), x.Rate }).ToList())));

    async Task RefreshAsync()
    {
        var pairs = Pairs;
        if (pairs.Count == 0) { Render(); return; }
        var start = DateTime.Today.AddDays(-RangeDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        try
        {
            var fresh = new Dictionary<string, List<(DateTime, double)>>();
            // One request per base currency covers all of its quote currencies.
            foreach (var group in pairs.GroupBy(p => p.Base))
            {
                var url = $"{Api}{start}..?base={group.Key}&symbols={string.Join(",", group.Select(p => p.Quote))}";
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
                foreach (var day in doc.RootElement.GetProperty("rates").EnumerateObject())
                {
                    var date = DateTime.ParseExact(day.Name, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    foreach (var rate in day.Value.EnumerateObject())
                    {
                        var key = $"{group.Key}/{rate.Name}";
                        if (!fresh.TryGetValue(key, out var list)) fresh[key] = list = new();
                        list.Add((date, rate.Value.GetDouble()));
                    }
                }
            }
            _series.Clear();
            foreach (var (k, v) in fresh) _series[k] = v.OrderBy(x => x.Item1).ToList();
            _error = null;
            SaveCache();
        }
        catch (Exception ex)
        {
            _error = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }
                ? "One of these currencies isn't supported."
                : "Couldn't reach the exchange rate service.";
        }
        Render();
    }

    public override void OnSizeChanged() => Render();

    /// <summary>Series for a pair, limited to the selected period (the cache may hold a longer one).</summary>
    List<(DateTime Date, double Rate)>? SeriesFor(Pair p)
    {
        if (!_series.TryGetValue(p.Key, out var s)) return null;
        var from = DateTime.Today.AddDays(-RangeDays);
        var r = s.Where(x => x.Date >= from).ToList();
        return r.Count > 0 ? r : null;
    }

    void Render()
    {
        var pairs = Pairs;
        if (pairs.Count == 0)
        {
            Content = Message("No currency pairs yet.", "Add a pair", AddPair);
            return;
        }
        if (_series.Count == 0)
        {
            Content = Message(_error ?? "No rates available.", "Retry", () => _ = RefreshAsync());
            return;
        }

        var root = new DockPanel { LastChildFill = true };

        // Top: which period the trends cover, and buttons to change it.
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var chips = RangeChips();
        DockPanel.SetDock(chips, Dock.Right);
        top.Children.Add(chips);
        if (!IsCompact)
        {
            var lbl = Ui.Text($"Change over {RangeLabel}", 11.5, "SubTextBrush");
            lbl.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(lbl);
        }
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        // Footer: data date and source (and a quiet note if the last refresh failed).
        var latest = _series.Values.Where(s => s.Count > 0).Select(s => s[^1].Date).DefaultIfEmpty().Max();
        string baseFooter = (_error != null ? "Offline · " : "") + (IsCompact ? $"Rate of {latest:d MMM}" : $"ECB daily rate of {latest:d MMM}");
        var footer = Ui.Text(baseFooter, 11, "SubTextBrush");
        footer.ToolTip = "European Central Bank reference rates, updated each working day around 16:00 CET.";
        footer.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        if (IsCompact)
        {
            root.Children.Add(CompactView(pairs[0]));
            Content = root;
            return;
        }

        if (Size.Rows >= 2)
        {
            var conv = Converter(pairs[0]);
            DockPanel.SetDock(conv, Dock.Bottom);
            root.Children.Add(conv);
        }

        // Rows share all the free height; the ones that don't fit are counted in the footer.
        var rows = new FillRowsPanel { MinRowHeight = 46, MaxRowHeight = 110 };
        foreach (var p in pairs) rows.Children.Add(PairRow(p));
        rows.HiddenCountChanged += n => footer.Text = baseFooter + (n > 0 ? $" · +{n} more (enlarge to see)" : "");
        root.Children.Add(rows);
        Content = root;
    }

    /// <summary>1W / 1M / 3M / 1Y toggle.</summary>
    FrameworkElement RangeChips()
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (days, label) in Ranges)
        {
            bool on = days == RangeDays;
            var chip = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(7, 1, 7, 2),
                Margin = new Thickness(2, 0, 0, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"Show the last {label}",
                Child = Ui.Text(Short(days), 11, on ? "OnAccentBrush" : "SubTextBrush", FontWeights.SemiBold),
            };
            if (on) chip.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            else chip.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
            int d = days;
            chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; SetRange(d); };
            sp.Children.Add(chip);
        }
        return sp;
    }

    static string Short(int days) => days switch { 7 => "1W", 30 => "1M", 90 => "3M", _ => "1Y" };

    void SetRange(int days)
    {
        if (days == RangeDays) return;
        Set("range", days.ToString(CultureInfo.InvariantCulture));
        Render(); // instant if the cache already covers it
        _ = RefreshAsync();
    }

    FrameworkElement CompactView(Pair p)
    {
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        var s = SeriesFor(p);
        if (s == null) { g.Children.Add(Ui.Text(p.Key + ": no data", 13, "SubTextBrush")); return g; }
        g.Children.Add(Ui.Text($"1 {p.Base} =", 12, "SubTextBrush"));
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(Ui.Text(FormatRate(s[^1].Rate), 28, weight: FontWeights.Light));
        var q = Ui.Text(" " + p.Quote, 14, "SubTextBrush"); q.VerticalAlignment = VerticalAlignment.Bottom; q.Margin = new Thickness(2, 0, 0, 6);
        line.Children.Add(q);
        Grid.SetRow(line, 1); g.Children.Add(line);
        var ch = ChangeText(s, 12); Grid.SetRow(ch, 2); g.Children.Add(ch);
        var spark = Sparkline(s);
        spark.MinHeight = 16; spark.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(spark, 3); g.Children.Add(spark);
        return g;
    }

    FrameworkElement PairRow(Pair p)
    {
        var g = new Grid { Background = Brushes.Transparent }; // hit-testable so hover shows the remove button
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto), MinWidth = 96 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(Ui.Text($"{p.Base} → {p.Quote}", 13, weight: FontWeights.SemiBold));
        var s = SeriesFor(p);
        if (s != null)
        {
            // Spell out what the big number means; the reverse rate is in the tooltip.
            label.Children.Add(Ui.Text($"1 {p.Base} = {FormatRate(s[^1].Rate)} {p.Quote}", 11, "SubTextBrush"));
            label.ToolTip = $"1 {p.Quote} = {FormatRate(1 / s[^1].Rate)} {p.Base}";
        }
        g.Children.Add(label);

        var remove = Ui.IconButton("", $"Remove {p.Base} → {p.Quote}", () => RemovePair(p));
        remove.Width = remove.Height = 24; remove.FontSize = 10; remove.Opacity = 0;
        remove.Margin = new Thickness(6, 0, -6, 0);
        remove.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(remove, 3); g.Children.Add(remove);
        g.MouseEnter += (_, _) => remove.Opacity = 1;
        g.MouseLeave += (_, _) => remove.Opacity = 0;

        if (s == null)
        {
            var none = Ui.Text("no data", 12, "SubTextBrush");
            none.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(none, 2); g.Children.Add(none);
            return g;
        }

        // The sparkline takes the row's full height, so taller rows show more detail.
        var spark = Sparkline(s);
        spark.VerticalAlignment = VerticalAlignment.Stretch;
        spark.Margin = new Thickness(12, 6, 12, 6);
        Grid.SetColumn(spark, 1); g.Children.Add(spark);

        var value = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var rate = Ui.Text(FormatRate(s[^1].Rate), 20, weight: FontWeights.Light);
        rate.HorizontalAlignment = HorizontalAlignment.Right;
        value.Children.Add(rate);
        var ch = ChangeText(s, 11);
        ch.HorizontalAlignment = HorizontalAlignment.Right;
        value.Children.Add(ch);
        Grid.SetColumn(value, 2); g.Children.Add(value);
        return g;
    }

    void RemovePair(Pair p)
    {
        var pairs = Pairs;
        pairs.RemoveAll(x => x.Key == p.Key);
        Pairs = pairs;
        _series.Remove(p.Key);
        SaveCache();
        Render();
    }

    /// <summary>Amount converter for the first pair, shown in tall sizes.</summary>
    FrameworkElement Converter(Pair p)
    {
        bool inverse = GetBool("convInverse");
        var from = inverse ? p.Quote : p.Base;
        var to = inverse ? p.Base : p.Quote;
        double? rate = _series.TryGetValue(p.Key, out var s) && s.Count > 0 ? (inverse ? 1 / s[^1].Rate : s[^1].Rate) : null;

        var g = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var box = new TextBox { Text = Get("convAmount", "100"), VerticalContentAlignment = VerticalAlignment.Center, Tag = from };
        var result = Ui.Text("", 15, weight: FontWeights.SemiBold);
        result.VerticalAlignment = VerticalAlignment.Center;
        result.Margin = new Thickness(4, 0, 0, 0);

        void Update()
        {
            result.Text = rate is { } r && double.TryParse(box.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var amt)
                ? $"{(amt * r).ToString("N2", CultureInfo.CurrentCulture)} {to}"
                : "—";
        }
        box.TextChanged += (_, _) => { Set("convAmount", box.Text.Length <= 20 ? box.Text : "100", soon: true); Update(); };
        Update();

        var left = new DockPanel();
        var fromLbl = Ui.Text(from, 12, "SubTextBrush"); fromLbl.VerticalAlignment = VerticalAlignment.Center; fromLbl.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(fromLbl, Dock.Left);
        left.Children.Add(fromLbl);
        left.Children.Add(box);
        g.Children.Add(left);

        var swap = Ui.IconButton("", "Swap direction", () => { SetBool("convInverse", !GetBool("convInverse")); Render(); });
        swap.Margin = new Thickness(6, 0, 6, 0);
        Grid.SetColumn(swap, 1); g.Children.Add(swap);
        Grid.SetColumn(result, 2); g.Children.Add(result);
        return g;
    }

    static TextBlock ChangeText(List<(DateTime Date, double Rate)> s, double size)
    {
        double first = s[0].Rate, last = s[^1].Rate;
        double pct = first == 0 ? 0 : (last / first - 1) * 100;
        var t = Ui.Text($"{(pct >= 0 ? "▲" : "▼")} {Math.Abs(pct):0.00}%", size, weight: FontWeights.SemiBold);
        t.Foreground = Math.Abs(pct) < 0.005 ? (Brush)Application.Current.FindResource("SubTextBrush") : pct > 0 ? Up : Down;
        t.ToolTip = $"Since {s[0].Date:d MMM yyyy}: {FormatRate(first)} → {FormatRate(last)}";
        return t;
    }

    /// <summary>A trend line scaled to its own min–max, coloured by overall direction.</summary>
    static FrameworkElement Sparkline(List<(DateTime Date, double Rate)> s)
    {
        if (s.Count < 2) return new Border();
        double min = s.Min(x => x.Rate), max = s.Max(x => x.Rate), span = max - min;
        if (span <= 0) span = 1;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (int i = 0; i < s.Count; i++)
            {
                var pt = new Point(i, (max - s[i].Rate) / span * 100);
                if (i == 0) ctx.BeginFigure(pt, false, false); else ctx.LineTo(pt, true, true);
            }
        }
        geo.Freeze();
        return new Path
        {
            Data = geo,
            Stretch = Stretch.Fill, // geometry scales to the box; the pen width stays constant
            StrokeThickness = 1.6,
            StrokeLineJoin = PenLineJoin.Round,
            Stroke = s[^1].Rate >= s[0].Rate ? Up : Down,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"Low {FormatRate(min)} · High {FormatRate(max)}",
        };
    }

    static string FormatRate(double r) => r switch
    {
        < 10 => r.ToString("0.0000", CultureInfo.CurrentCulture),
        < 1000 => r.ToString("0.00", CultureInfo.CurrentCulture),
        _ => r.ToString("N0", CultureInfo.CurrentCulture),
    };

    FrameworkElement Message(string text, string? button = null, Action? action = null)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var t = Ui.Text(text, 13, "SubTextBrush");
        t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; t.TextAlignment = TextAlignment.Center;
        sp.Children.Add(t);
        if (button != null && action != null)
        {
            var b = new Button { Content = button, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            b.Click += (_, _) => action();
            sp.Children.Add(b);
        }
        return sp;
    }

    async void AddPair()
    {
        var input = HubDialog.Prompt(Owner, "Add currency pair",
            "Enter two currency codes: the one you have, then the one to show its value in.", "", "e.g. NZD/USD");
        if (string.IsNullOrWhiteSpace(input)) return;
        if (TryParsePair(input) is not { } pair)
        {
            HubDialog.Alert(Owner, "Add currency pair", "Use two different three-letter codes, like NZD/GBP.");
            return;
        }
        var supported = await SupportedAsync();
        var bad = new[] { pair.Base, pair.Quote }.Where(c => supported != null && !supported.Contains(c)).ToList();
        if (bad.Count > 0)
        {
            HubDialog.Alert(Owner, "Add currency pair",
                $"{string.Join(" and ", bad)} isn't available. Supported: {string.Join(", ", supported!.Order())}.");
            return;
        }
        var pairs = Pairs;
        if (pairs.Any(p => p.Key == pair.Key)) return;
        pairs.Add(pair);
        Pairs = pairs;
        await RefreshAsync();
    }

    static async Task<HashSet<string>?> SupportedAsync()
    {
        if (_supported != null) return _supported;
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(Api + "currencies"));
            _supported = doc.RootElement.EnumerateObject().Select(p => p.Name).Where(c => CodeRx().IsMatch(c)).ToHashSet();
            return _supported;
        }
        catch { return null; }
    }

    void EditPairs(Func<List<Pair>, List<Pair>> change)
    {
        Pairs = change(Pairs);
        _ = RefreshAsync();
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Add currency pair…", AddPair);

        var pairs = Pairs;
        for (int i = 0; i < pairs.Count; i++)
        {
            var p = pairs[i];
            int idx = i;
            var sub = new MenuItem { Header = $"{p.Base} → {p.Quote}" };
            sub.Items.Add(Ui.Item($"Flip to {p.Quote} → {p.Base}", () => EditPairs(l =>
            {
                if (l.Any(x => x.Key == p.Flipped.Key)) l.RemoveAt(idx); else l[idx] = p.Flipped;
                return l;
            })));
            if (idx > 0)
                sub.Items.Add(Ui.Item("Move to top", () => EditPairs(l => { l.RemoveAt(idx); l.Insert(0, p); return l; })));
            sub.Items.Add(Ui.Item("Remove", () => RemovePair(p)));
            yield return sub;
        }

        var range = new MenuItem { Header = "Trend period" };
        foreach (var (days, label) in Ranges)
            range.Items.Add(Ui.Item(label, () => SetRange(days), RangeDays == days));
        yield return range;
        yield return Ui.Item("Refresh now", () => _ = RefreshAsync());
    }

    public override void Dispose() => _timer.Stop();

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}