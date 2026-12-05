using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MyHub.Controls;
using MyHub.Helpers;
using MyHub.Modules;
using MyHub.Services;

namespace MyHub.Widgets;

/// <summary>The best current flight deals from the Dealer module. Click a deal to open Dealer.</summary>
public class DealsWidget : WidgetBase
{
    const string ModuleId = "dealer";
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(20) };
    ModuleHost? _host;
    string? _json, _error;
    DateTime _at;

    string Show => Get("show", "top");

    public override void Initialize()
    {
        _json = ReadCache();
        if (CachePath("data.json") is { } p && System.IO.File.Exists(p)) _at = System.IO.File.GetLastWriteTime(p);
        ModuleManager.ModulesChanged += Hook;
        Hook();
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
    }

    void Hook()
    {
        var h = ModuleManager.Find(ModuleId);
        if (h == _host) { Render(); return; }
        if (_host != null) _host.StateChanged -= OnState;
        _host = h;
        if (_host != null) _host.StateChanged += OnState;
        Render();
        _ = RefreshAsync();
    }

    void OnState() => Dispatcher.BeginInvoke(() =>
    {
        Render();
        if (_host?.State == ModuleState.Running) _ = RefreshAsync();
    });

    async Task RefreshAsync()
    {
        if (_host?.State != ModuleState.Running) return;
        try
        {
            _json = await ModuleApi.GetAsync(_host, $"/api/deals?show={Show}&sort=score&limit=30");
            _at = DateTime.Now;
            _error = null;
            WriteCache(_json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            _error = "Couldn't get deals from Dealer.";
        }
        Render();
    }

    record Deal(string To, string From, DateTime Depart, DateTime? Return, int? Nights, double Price, string Currency, string? Grade, double? Discount, bool New, bool Direct);

    List<Deal> Parse()
    {
        var list = new List<Deal>();
        if (_json == null) return list;
        try
        {
            using var doc = JsonDocument.Parse(_json);
            foreach (var d in doc.RootElement.GetProperty("deals").EnumerateArray())
            {
                static string? S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                static double? N(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
                if (!DateTime.TryParse(S(d, "depart_date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dep)) continue;
                DateTime? ret = DateTime.TryParse(S(d, "return_date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var r) ? r : null;
                list.Add(new Deal(S(d, "destination") ?? S(d, "destination_airport") ?? "?", S(d, "origin_airport") ?? "",
                    dep, ret, (int?)N(d, "nights"), N(d, "price") ?? 0, S(d, "currency") ?? "GBP", S(d, "grade"), N(d, "discount"),
                    S(d, "status") == "new", (int?)N(d, "transfers") == 0));
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        return list;
    }

    void Render()
    {
        if (_host == null)
        {
            Content = WidgetKit.Message("Add the Dealer module to see flight deals here.", "Add module…", () => ModuleManager.AddInteractive(Owner));
            return;
        }
        var deals = Parse();
        var root = new DockPanel();
        string state = _host.State switch
        {
            ModuleState.Running => _error ?? (_at == default ? "Loading…" : $"Dealer · {_at:HH:mm}"),
            ModuleState.Starting => "Starting Dealer…",
            _ => "Dealer is stopped" + (deals.Count > 0 ? $" · last checked {_at:ddd HH:mm}" : ""),
        };
        var footer = WidgetKit.Footer(state);
        root.Children.Add(footer);

        if (deals.Count == 0)
        {
            root.Children.Add(_host.State == ModuleState.Running
                ? WidgetKit.Message("No deals match right now.")
                : WidgetKit.Message("Start Dealer to see its latest deals.", "Start Dealer", Start));
            Content = root;
            return;
        }

        var rows = new FillRowsPanel { MinRowHeight = 42, MaxRowHeight = 64 };
        foreach (var d in deals) rows.Children.Add(Row(d));
        rows.HiddenCountChanged += n => footer.Text = state + (n > 0 ? $" · +{n} more" : "");
        root.Children.Add(rows);
        Content = root;
    }

    FrameworkElement Row(Deal d)
    {
        var g = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Open Dealer" };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        if (d.New) { var dot = WidgetKit.Dot((Brush)FindResource("AccentBrush"), 6); dot.Margin = new Thickness(0, 0, 6, 0); top.Children.Add(dot); }
        top.Children.Add(Ui.Text(d.To, 13.5, weight: FontWeights.SemiBold));
        if (!string.IsNullOrEmpty(d.From)) { var f = Ui.Text($"  from {d.From}", 11.5, "SubTextBrush"); f.VerticalAlignment = VerticalAlignment.Bottom; top.Children.Add(f); }
        left.Children.Add(top);
        string dates = d.Return is { } r
            ? $"{d.Depart:ddd d MMM} – {r:d MMM}" + (d.Nights is { } n ? $" · {n} night{(n == 1 ? "" : "s")}" : "")
            : $"{d.Depart:ddd d MMM} · one way";
        if (d.Direct) dates += " · direct";
        left.Children.Add(Ui.Text(dates, 11.5, "SubTextBrush"));
        g.Children.Add(left);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 0, 0) };
        var price = Ui.Text(WidgetKit.Money(d.Price, d.Currency), 16, d.Grade == "great" ? "AccentBrush" : "TextBrush", FontWeights.SemiBold);
        price.HorizontalAlignment = HorizontalAlignment.Right;
        right.Children.Add(price);
        if (d.Discount is > 0.01 and var disc)
        {
            // Dealer gives the discount as a fraction (0.42) or a percentage (42).
            double pct = disc <= 1 ? disc * 100 : disc;
            var t = Ui.Text($"−{pct:0}% vs usual", 11);
            t.Foreground = WidgetKit.Up;
            t.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(t);
        }
        else if (d.Grade is { } gr)
        {
            var t = Ui.Text(gr, 11, "SubTextBrush");
            t.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(t);
        }
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        g.MouseLeftButtonUp += (_, _) => (Owner as MainWindow)?.Navigate("module:" + ModuleId);
        return g;
    }

    async void Start()
    {
        if (_host != null) await ModuleManager.StartAsync(_host, Owner);
    }

    public override void OnSizeChanged() => Render();

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        foreach (var (key, label) in new[] { ("top", "Best deals only"), ("rated", "Good and great deals"), ("all", "All deals") })
        {
            var k = key;
            yield return Ui.Item(label, () => { Set("show", k); _ = RefreshAsync(); }, Show == key);
        }
        yield return Ui.Item("Refresh now", () => _ = RefreshAsync());
        yield return Ui.Item("Open Dealer", () => (Owner as MainWindow)?.Navigate("module:" + ModuleId));
    }

    public override void Dispose()
    {
        _timer.Stop();
        ModuleManager.ModulesChanged -= Hook;
        if (_host != null) _host.StateChanged -= OnState;
    }
}

/// <summary>Security at a glance from the Guardian module: overall state and the things that need attention.</summary>
public class SecurityWidget : WidgetBase
{
    const string ModuleId = "guardian";
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(5) };
    ModuleHost? _host;
    string? _json, _error;
    DateTime _at;

    public override void Initialize()
    {
        _json = ReadCache();
        if (CachePath("data.json") is { } p && System.IO.File.Exists(p)) _at = System.IO.File.GetLastWriteTime(p);
        ModuleManager.ModulesChanged += Hook;
        Hook();
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
    }

    void Hook()
    {
        var h = ModuleManager.Find(ModuleId);
        if (h == _host) { Render(); return; }
        if (_host != null) _host.StateChanged -= OnState;
        _host = h;
        if (_host != null) _host.StateChanged += OnState;
        Render();
        _ = RefreshAsync();
    }

    void OnState() => Dispatcher.BeginInvoke(() =>
    {
        Render();
        if (_host?.State == ModuleState.Running) _ = RefreshAsync();
    });

    async Task RefreshAsync()
    {
        if (_host?.State != ModuleState.Running) return;
        try
        {
            _json = await ModuleApi.GetAsync(_host, "/api/status");
            _at = DateTime.Now;
            _error = null;
            WriteCache(_json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            _error = "Couldn't reach Guardian.";
        }
        Render();
    }

    record Line(string Level, string Text);

    (string Level, List<Line> Lines) Parse()
    {
        var lines = new List<Line>();
        string level = "unknown";
        if (_json == null) return (level, lines);
        try
        {
            using var doc = JsonDocument.Parse(_json);
            var r = doc.RootElement;
            level = r.GetProperty("summary").GetProperty("level").GetString() ?? "unknown";
            static int I(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
            var files = r.GetProperty("files");
            if (I(files, "danger") > 0) lines.Add(new("bad", $"{I(files, "danger")} dangerous download(s)"));
            if (I(files, "caution") > 0) lines.Add(new("warn", $"{I(files, "caution")} download(s) to check"));
            if (I(r.GetProperty("startup"), "new") is var n and > 0) lines.Add(new("warn", $"{n} new startup item(s)"));
            var code = r.GetProperty("code");
            if (I(code, "high") > 0) lines.Add(new("warn", $"{I(code, "high")} high-risk code finding(s)"));
            if (r.TryGetProperty("security", out var sec) && sec.ValueKind == JsonValueKind.Object)
                foreach (var i in sec.GetProperty("items").EnumerateArray())
                {
                    var l = i.GetProperty("level").GetString();
                    if (l is "bad" or "warn") lines.Add(new(l, $"{i.GetProperty("title").GetString()}: {i.GetProperty("detail").GetString()}"));
                }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        lines.Sort((a, b) => (a.Level == "bad" ? 0 : 1).CompareTo(b.Level == "bad" ? 0 : 1));
        return (level, lines);
    }

    void Render()
    {
        if (_host == null)
        {
            Content = WidgetKit.Message("Add the Guardian module to see your PC's security here.", "Add module…", () => ModuleManager.AddInteractive(Owner));
            return;
        }
        var (level, lines) = Parse();
        var root = new DockPanel();
        string state = _host.State switch
        {
            ModuleState.Running => _error ?? (_at == default ? "Loading…" : $"Guardian · {_at:HH:mm}"),
            ModuleState.Starting => "Starting Guardian…",
            _ => "Guardian is stopped" + (_json != null ? $" · last checked {_at:ddd HH:mm}" : ""),
        };
        var footer = WidgetKit.Footer(state);
        root.Children.Add(footer);

        if (_json == null)
        {
            root.Children.Add(_host.State == ModuleState.Running
                ? WidgetKit.Message("Checking…")
                : WidgetKit.Message("Start Guardian to check your PC's security.", "Start Guardian", Start));
            Content = root;
            return;
        }

        var (brush, headline) = level switch
        {
            "bad" => (WidgetKit.Down, "Needs attention"),
            "warn" => (WidgetKit.Amber, "A few things to look at"),
            "ok" => (WidgetKit.Up, "All looks good"),
            _ => (WidgetKit.Grey, "Checking…"),
        };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Open Guardian" };
        var dot = WidgetKit.Dot(brush, 11);
        dot.Margin = new Thickness(0, 0, 8, 0);
        head.Children.Add(dot);
        head.Children.Add(Ui.Text(headline, 15, weight: FontWeights.SemiBold));
        head.MouseLeftButtonUp += (_, _) => (Owner as MainWindow)?.Navigate("module:" + ModuleId);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var rows = new FillRowsPanel { MinRowHeight = 22, MaxRowHeight = 30 };
        foreach (var l in lines)
        {
            var row = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = l.Text };
            var d = WidgetKit.Dot(l.Level == "bad" ? WidgetKit.Down : WidgetKit.Amber, 7);
            d.Margin = new Thickness(2, 0, 8, 0);
            row.Children.Add(d);
            var t = Ui.Text(l.Text, 12, "SubTextBrush");
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            t.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(t);
            row.MouseLeftButtonUp += (_, _) => (Owner as MainWindow)?.Navigate("module:" + ModuleId);
            rows.Children.Add(row);
        }
        rows.HiddenCountChanged += n => footer.Text = state + (n > 0 ? $" · +{n} more" : "");
        root.Children.Add(rows);
        Content = root;
    }

    async void Start()
    {
        if (_host != null) await ModuleManager.StartAsync(_host, Owner);
    }

    public override void OnSizeChanged() => Render();

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Refresh now", () => _ = RefreshAsync());
        yield return Ui.Item("Open Guardian", () => (Owner as MainWindow)?.Navigate("module:" + ModuleId));
    }

    public override void Dispose()
    {
        _timer.Stop();
        ModuleManager.ModulesChanged -= Hook;
        if (_host != null) _host.StateChanged -= OnState;
    }
}

/// <summary>Every hub module at a glance: running or not, its port, and a start/stop button.</summary>
public class ModuleStatusWidget : WidgetBase
{
    readonly List<ModuleHost> _hooked = new();

    public override void Initialize()
    {
        ModuleManager.ModulesChanged += Rebuild;
        Rebuild();
    }

    void Rebuild()
    {
        foreach (var h in _hooked) h.StateChanged -= OnState;
        _hooked.Clear();
        foreach (var h in ModuleManager.All) { h.StateChanged += OnState; _hooked.Add(h); }
        Render();
    }

    void OnState() => Dispatcher.BeginInvoke(Render);

    void Render()
    {
        var hosts = ModuleManager.All;
        if (hosts.Count == 0)
        {
            Content = WidgetKit.Message("No modules yet.", "Add module…", () => ModuleManager.AddInteractive(Owner));
            return;
        }
        var root = new DockPanel();
        int running = hosts.Count(h => h.State == ModuleState.Running);
        var footer = WidgetKit.Footer($"{running} of {hosts.Count} running");
        root.Children.Add(footer);
        var rows = new FillRowsPanel { MinRowHeight = 34, MaxRowHeight = 52 };
        foreach (var h in hosts) rows.Children.Add(Row(h));
        rows.HiddenCountChanged += n => footer.Text = $"{running} of {hosts.Count} running" + (n > 0 ? $" · +{n} more" : "");
        root.Children.Add(rows);
        Content = root;
    }

    FrameworkElement Row(ModuleHost h)
    {
        var g = new Grid { Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var (brush, status) = h.State switch
        {
            ModuleState.Running => (WidgetKit.Up, $"Running · port {h.Port}"),
            ModuleState.Starting => (WidgetKit.Amber, "Starting…"),
            ModuleState.Failed => (WidgetKit.Down, string.IsNullOrWhiteSpace(h.Message) ? "Failed" : h.Message),
            _ => (WidgetKit.Grey, "Stopped"),
        };
        var dot = WidgetKit.Dot(brush, 9);
        dot.Margin = new Thickness(2, 0, 10, 0);
        g.Children.Add(dot);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, ToolTip = $"Open {h.Entry.Name}", Background = Brushes.Transparent };
        text.Children.Add(Ui.Text(h.Entry.Name, 13.5, weight: FontWeights.SemiBold));
        var st = Ui.Text(status, 11, "SubTextBrush");
        st.ToolTip = status;
        text.Children.Add(st);
        text.MouseLeftButtonUp += (_, _) => (Owner as MainWindow)?.Navigate("module:" + h.Entry.Id);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);

        bool on = h.State is ModuleState.Running or ModuleState.Starting;
        var btn = Ui.IconButton(on ? "" : "", on ? $"Stop {h.Entry.Name}" : $"Start {h.Entry.Name}", async () =>
        {
            if (h.State is ModuleState.Running or ModuleState.Starting) h.Stop();
            else await ModuleManager.StartAsync(h, Owner);
        });
        btn.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(btn, 2);
        g.Children.Add(btn);
        return g;
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Start all", async () => { foreach (var h in ModuleManager.All.Where(h => h.State is ModuleState.Stopped or ModuleState.Failed)) await ModuleManager.StartAsync(h, Owner); });
        yield return Ui.Item("Stop all", ModuleManager.StopAll);
        yield return Ui.Item("Add module…", () => ModuleManager.AddInteractive(Owner));
    }

    public override void Dispose()
    {
        ModuleManager.ModulesChanged -= Rebuild;
        foreach (var h in _hooked) h.StateChanged -= OnState;
    }
}
