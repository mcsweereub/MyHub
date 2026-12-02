using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using MyHub.Controls;
using MyHub.Helpers;

namespace MyHub.Widgets;

/// <summary>
/// Internet speed test against Cloudflare's public speed endpoints (speed.cloudflare.com, no key).
/// Measures latency, then download and upload over several parallel connections.
/// Tests only run when asked (or on an opt-in schedule) because each one uses real data.
/// </summary>
public class SpeedTestWidget : WidgetBase
{
    const string Host = "https://speed.cloudflare.com/";
    static readonly TimeSpan PhaseLength = TimeSpan.FromSeconds(8);
    static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(1.5); // ignore TCP slow start
    const int Streams = 4;
    const long DownloadCap = 250L * 1024 * 1024; // per test, so a fast line can't burn unlimited data
    const long UploadCap = 60L * 1024 * 1024;
    const int MaxHistory = 500; // a few years of daily tests; ~25 KB in the config
    const int UploadChunk = 2_000_000;

    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.None,
        MaxConnectionsPerServer = Streams + 2,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    { Timeout = TimeSpan.FromSeconds(30), DefaultRequestVersion = HttpVersion.Version11 };

    static readonly int[] AutoChoices = { 0, 1, 3, 6, 12, 24 };
    static readonly (int Days, string Label)[] ChartPeriods = { (1, "Last 24 hours"), (7, "Last 7 days"), (30, "Last 30 days"), (365, "Last year"), (0, "All tests") };

    readonly DispatcherTimer _autoTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    readonly DispatcherTimer _uiTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    CancellationTokenSource? _cts;

    // Live state while a test runs.
    string _phase = "";
    double _progress;
    double _liveMbps;
    long _bytes;
    long _lastTicks;
    readonly Queue<(double T, long B)> _samples = new();
    Stopwatch _phaseClock = new();
    SpeedDial? _dial;
    double? _curPing, _curDown, _curUp; // results of the phases finished so far
    bool _justFinished;
    ScaleTransform? _liveFill;
    string? _error;

    record Result(DateTime When, double Down, double Up, double Ping, double Jitter, string Server, long DataBytes);

    bool Running => _cts != null;
    int ChartDays => int.TryParse(Get("chartDays", "0"), out var d) && ChartPeriods.Any(p => p.Days == d) ? d : 0;
    int AutoHours => int.TryParse(Get("auto", "0"), out var h) && AutoChoices.Contains(h) ? h : 0;

    List<Result> History
    {
        get
        {
            var list = new List<Result>();
            foreach (var row in Get("history").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = row.Split(',');
                if (f.Length < 7 || !long.TryParse(f[0], out var unix)) continue;
                double D(int i) => double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= 0 and < 1e6 ? v : 0;
                long.TryParse(f[6], out var data);
                var server = f[5].Length <= 5 && f[5].All(char.IsLetter) ? f[5] : "";
                list.Add(new(DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime, D(1), D(2), D(3), D(4), server, data));
            }
            return list;
        }
    }

    void AddHistory(Result r)
    {
        var list = History;
        list.Add(r);
        Set("history", string.Join(";", list.TakeLast(MaxHistory).Select(x => string.Join(",",
            new DateTimeOffset(x.When).ToUnixTimeSeconds(),
            x.Down.ToString("0.##", CultureInfo.InvariantCulture), x.Up.ToString("0.##", CultureInfo.InvariantCulture),
            x.Ping.ToString("0.#", CultureInfo.InvariantCulture), x.Jitter.ToString("0.#", CultureInfo.InvariantCulture),
            x.Server, x.DataBytes))));
    }

    public override void Initialize()
    {
        _uiTimer.Tick += (_, _) => UpdateLive();
        _autoTimer.Tick += (_, _) => MaybeAutoRun();
        _autoTimer.Start();
        Render();
        MaybeAutoRun();
    }

    void MaybeAutoRun()
    {
        if (Running || AutoHours == 0) return;
        var last = History.LastOrDefault();
        if (last == null || DateTime.Now - last.When >= TimeSpan.FromHours(AutoHours)) _ = RunAsync();
    }

    // ---------------------------------------------------------------- test

    async Task RunAsync()
    {
        if (Running) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _error = null;
        _curPing = _curDown = _curUp = null;
        _uiTimer.Start();
        long dataUsed = 0;
        try
        {
            _phase = "Latency"; _progress = 0; _liveMbps = 0; Render();
            var (ping, jitter, server) = await MeasureLatencyAsync(ct);
            _curPing = ping;

            _phase = "Download"; _progress = 0; _liveMbps = 0; Render();
            var (down, downBytes) = await MeasurePhaseAsync(DownloadLoop, DownloadCap, ct);
            dataUsed += downBytes;
            _curDown = down;

            _phase = "Upload"; _progress = 0; _liveMbps = 0; Render();
            var (up, upBytes) = await MeasurePhaseAsync(UploadLoop, UploadCap, ct);
            dataUsed += upBytes;

            AddHistory(new(DateTime.Now, down, up, ping, jitter, server, dataUsed));
            _justFinished = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _error = ex is HttpRequestException or IOException or TaskCanceledException
                ? "Couldn't reach the speed test server. Check your connection."
                : "Speed test failed: " + ex.Message;
        }
        finally
        {
            _uiTimer.Stop();
            _cts?.Dispose();
            _cts = null;
            _phase = "";
            Render();
        }
    }

    /// <summary>Round trips of an empty request on a warm connection; median and jitter.</summary>
    static async Task<(double Ping, double Jitter, string Server)> MeasureLatencyAsync(CancellationToken ct)
    {
        var times = new List<double>();
        string server = "";
        for (int i = 0; i < 11; i++)
        {
            var sw = Stopwatch.StartNew();
            using var resp = await Http.GetAsync(Host + "__down?bytes=0", HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            sw.Stop();
            if (i == 0) // first request includes DNS/TCP/TLS setup
            {
                if (resp.Headers.TryGetValues("colo", out var colo)) server = colo.FirstOrDefault() ?? "";
                continue;
            }
            // Prefer the server's own TCP round-trip measurement (Server-Timing: cfL4;desc="...rtt=µs..."):
            // it is pure network latency. Otherwise subtract Cloudflare's processing time from our timing.
            var timing = resp.Headers.TryGetValues("Server-Timing", out var st) ? st.SelectMany(v => v.Split(',')).ToList() : new();
            if (timing.Select(TcpRttMs).FirstOrDefault(ms => ms > 0) is var rtt and > 0)
                times.Add(rtt);
            else
                times.Add(Math.Max(1, sw.Elapsed.TotalMilliseconds - timing.Select(ServerDur).DefaultIfEmpty(0).Max()));
        }
        times.Sort();
        double median = times[times.Count / 2];
        double jitter = 0;
        for (int i = 1; i < times.Count; i++) jitter += Math.Abs(times[i] - times[i - 1]);
        jitter /= Math.Max(1, times.Count - 1);
        return (median, jitter, server);
    }

    static double TcpRttMs(string entry)
    {
        var m = System.Text.RegularExpressions.Regex.Match(entry, @"[?&]rtt=(\d{1,8})(?:&|""|$)");
        return entry.TrimStart().StartsWith("cfL4", StringComparison.Ordinal) && m.Success ? long.Parse(m.Groups[1].Value) / 1000.0 : 0;
    }

    static double ServerDur(string entry)
    {
        foreach (var part in entry.Split(';', StringSplitOptions.TrimEntries))
            if (part.StartsWith("dur=", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(part.AsSpan(4), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms is >= 0 and < 5000)
                return ms;
        return 0;
    }

    /// <summary>Counts bytes that have definitely crossed the network, and when that happened.</summary>
    void AddBytes(long n)
    {
        Interlocked.Add(ref _bytes, n);
        Interlocked.Exchange(ref _lastTicks, _phaseClock.Elapsed.Ticks);
    }

    /// <summary>Runs <paramref name="loop"/> on several connections for a fixed time and returns Mbps after warm-up.</summary>
    async Task<(double Mbps, long Bytes)> MeasurePhaseAsync(Func<long, CancellationToken, Task> loop, long cap, CancellationToken outer)
    {
        Interlocked.Exchange(ref _bytes, 0);
        Interlocked.Exchange(ref _lastTicks, 0);
        lock (_samples) _samples.Clear();
        _phaseClock = Stopwatch.StartNew();
        using var phase = CancellationTokenSource.CreateLinkedTokenSource(outer);
        phase.CancelAfter(PhaseLength);

        long warmBytes = -1;
        var warm = Task.Delay(WarmUp, phase.Token).ContinueWith(_ => warmBytes = Interlocked.Read(ref _bytes),
            CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

        var workers = Enumerable.Range(0, Streams).Select(_ => Task.Run(async () =>
        {
            try { await loop(cap, phase.Token); }
            catch (Exception) when (phase.IsCancellationRequested) { } // the phase timer ended this stream
        })).ToArray();
        await Task.WhenAll(workers);
        outer.ThrowIfCancellationRequested();

        // Measure to the last counted byte, not the phase end, so an upload cut off mid-request isn't undercounted.
        var elapsed = TimeSpan.FromTicks(Interlocked.Read(ref _lastTicks));
        long total = Interlocked.Read(ref _bytes);
        if (total == 0 || elapsed <= TimeSpan.Zero) throw new HttpRequestException("No data transferred.");
        if (warmBytes < 0 || elapsed <= WarmUp) // finished (cap hit) before warm-up: use everything
            return (total * 8 / elapsed.TotalSeconds / 1e6, total);
        return ((total - warmBytes) * 8 / (elapsed - WarmUp).TotalSeconds / 1e6, total);
    }

    async Task DownloadLoop(long cap, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (!ct.IsCancellationRequested && Interlocked.Read(ref _bytes) < cap)
        {
            using var resp = await Http.GetAsync(Host + "__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            await using var s = await resp.Content.ReadAsStreamAsync(ct);
            int n;
            while ((n = await s.ReadAsync(buffer, ct)) > 0)
            {
                AddBytes(n);
                if (Interlocked.Read(ref _bytes) >= cap) return;
            }
        }
    }

    async Task UploadLoop(long cap, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && Interlocked.Read(ref _bytes) < cap)
        {
            // Counted only once the server confirms receipt: bytes handed to the socket may still be
            // sitting in Windows' send buffer, which made early versions report far too high.
            using var content = new ZeroContent(UploadChunk);
            using var resp = await Http.PostAsync(Host + "__up", content, ct);
            resp.EnsureSuccessStatusCode();
            AddBytes(UploadChunk);
        }
    }

    /// <summary>Upload body of zeros, streamed without allocating the whole body.</summary>
    sealed class ZeroContent(int length) : HttpContent
    {
        static readonly byte[] Chunk = new byte[64 * 1024];

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            int left = length;
            while (left > 0)
            {
                int n = Math.Min(left, Chunk.Length);
                await stream.WriteAsync(Chunk.AsMemory(0, n), ct);
                left -= n;
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long len) { len = length; return true; }
    }

    void UpdateLive()
    {
        if (_phase is "Download" or "Upload")
        {
            double t = _phaseClock.Elapsed.TotalSeconds;
            long b = Interlocked.Read(ref _bytes);
            lock (_samples)
            {
                _samples.Enqueue((t, b));
                while (_samples.Count > 2 && t - _samples.Peek().T > 2) _samples.Dequeue(); // ~2 s window
                var (t0, b0) = _samples.Peek();
                if (t - t0 > 0.1) _liveMbps = (b - b0) * 8 / (t - t0) / 1e6;
            }
            _progress = Math.Min(1, t / PhaseLength.TotalSeconds);
            // Update in place: rebuilding the UI every tick would swallow clicks on Stop.
            _dial?.AnimateTo(_liveMbps, 300);
        }
        if (_liveFill != null) _liveFill.ScaleX = OverallProgress;
    }

    // ---------------------------------------------------------------- UI

    public override void OnSizeChanged() => Render();

    double OverallProgress => _phase switch { "Latency" => 0.04, "Download" => 0.05 + 0.475 * _progress, _ => 0.525 + 0.475 * _progress };

    void Render()
    {
        var history = History;
        var last = history.LastOrDefault();
        _dial = null; _liveFill = null;

        var root = new DockPanel();
        var bar = BottomBar(last);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        if (Running)
        {
            var progress = ProgressBar();
            DockPanel.SetDock(progress, Dock.Bottom);
            root.Children.Add(progress);
        }

        var dial = MakeDial(last);
        if (IsCompact)
        {
            root.Children.Add(dial);
            Content = root;
            return;
        }

        var metrics = Metrics(last);
        bool chartRoom = Size.Rows >= 2 || Size.Cols >= 3;
        FrameworkElement? chart = chartRoom ? Chart(history) : null;

        if (Size.Rows == 1)
        {
            // Wide / extra wide: dial | readings | (chart)
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = chart != null ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            if (chart != null) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            metrics.Margin = new Thickness(18, 0, 0, 0);
            metrics.MinWidth = 150;
            Grid.SetColumn(metrics, 1);
            g.Children.Add(dial);
            g.Children.Add(metrics);
            if (chart != null) { chart.Margin = new Thickness(22, 0, 0, 0); Grid.SetColumn(chart, 2); g.Children.Add(chart); }
            root.Children.Add(g);
        }
        else
        {
            // Tall / large: dial and readings on top, history chart below.
            var top = new Grid { Height = Size.Cols == 1 ? 118 : 165 };
            if (Size.Cols == 1)
            {
                top.Children.Add(dial);
                metrics.Margin = new Thickness(0, 6, 0, 0);
            }
            else
            {
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                metrics.Margin = new Thickness(18, 0, 0, 0);
                Grid.SetColumn(metrics, 1);
                top.Children.Add(dial);
                top.Children.Add(metrics);
            }
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
            if (Size.Cols == 1) { DockPanel.SetDock(metrics, Dock.Top); root.Children.Add(metrics); }
            chart!.Margin = new Thickness(0, Size.Cols == 1 ? 6 : 14, 0, 4);
            root.Children.Add(chart);
        }
        Content = root;
    }

    SpeedDial MakeDial(Result? last)
    {
        var dial = new SpeedDial { HorizontalAlignment = HorizontalAlignment.Center };
        if (Running)
        {
            dial.ShowValue = _phase != "Latency";
            dial.Caption = _phase switch { "Latency" => "Measuring latency…", "Download" => "Mbps  ↓ download", _ => "Mbps  ↑ upload" };
            dial.Value = _liveMbps;
            _dial = dial;
        }
        else if (last != null)
        {
            dial.Caption = "Mbps download";
            if (_justFinished) { dial.Value = 0; dial.Loaded += (_, _) => dial.AnimateTo(last.Down, 900); _justFinished = false; }
            else dial.Value = last.Down;
        }
        else
        {
            dial.ShowValue = false;
            dial.Caption = "Ready";
        }
        return dial;
    }

    /// <summary>Download, upload and latency readings; during a test, the ones measured so far.</summary>
    StackPanel Metrics(Result? last)
    {
        double? down = Running ? _curDown : last?.Down;
        double? up = Running ? _curUp : last?.Up;
        double? ping = Running ? _curPing : last?.Ping;
        string Pending(string phase) => Running && _phase == phase ? "…" : "—";

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(MetricRow("", "Download", down is { } d ? Mbps(d) : Pending("Download"), "Mbps", Running && _phase == "Download"));
        sp.Children.Add(MetricRow("", "Upload", up is { } u ? Mbps(u) : Pending("Upload"), "Mbps", Running && _phase == "Upload"));
        var p = MetricRow("", "Latency", ping is { } pg ? pg.ToString("0") : Pending("Latency"), "ms", Running && _phase == "Latency");
        if (!Running && last != null) p.ToolTip = $"Jitter {last.Jitter:0.0} ms";
        sp.Children.Add(p);
        return sp;
    }

    static FrameworkElement MetricRow(string glyph, string label, string value, string unit, bool active)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var head = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ic = Ui.Glyph(glyph, 12, "AccentBrush"); ic.Margin = new Thickness(0, 1, 7, 0); ic.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(ic);
        head.Children.Add(Ui.Text(label, 12.5, active ? "TextBrush" : "SubTextBrush", active ? FontWeights.SemiBold : null));
        g.Children.Add(head);
        var val = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
        val.Children.Add(Ui.Text(value, 19, weight: FontWeights.Light));
        if (value is not ("—" or "…"))
        {
            var u = Ui.Text(" " + unit, 11, "SubTextBrush"); u.VerticalAlignment = VerticalAlignment.Bottom; u.Margin = new Thickness(2, 0, 0, 4);
            val.Children.Add(u);
        }
        Grid.SetColumn(val, 1);
        g.Children.Add(val);
        return g;
    }

    FrameworkElement Chart(List<Result> history)
    {
        int days = ChartDays;
        var shown = days == 0 ? history : history.Where(h => h.When >= DateTime.Now.AddDays(-days)).ToList();
        if (shown.Count == 0)
        {
            var t = Ui.Text(history.Count == 0 ? "Your results will be plotted here over time." : "No tests in this period.", 12, "SubTextBrush");
            t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None;
            t.VerticalAlignment = VerticalAlignment.Center; t.HorizontalAlignment = HorizontalAlignment.Center;
            return t;
        }
        var chart = new HistoryChart
        {
            Unit = "Mbps",
            Data = new[]
            {
                new HistoryChart.Series("Download", "AccentBrush", 2, shown.Select(h => (h.When, h.Down)).ToList()),
                new HistoryChart.Series("Upload", "SubTextBrush", 1.4, shown.Select(h => (h.When, h.Up)).ToList()),
            },
            PointTip = i => $"{shown[i].When:ddd d MMM, t}\n↓ {Mbps(shown[i].Down)} Mbps   ↑ {Mbps(shown[i].Up)} Mbps\n{shown[i].Ping:0} ms latency",
        };
        chart.ToolTip = null;
        return chart;
    }

    FrameworkElement ProgressBar()
    {
        var track = new Border { Height = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 6, 0, 0), ClipToBounds = true };
        track.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        var fill = new Border { CornerRadius = new CornerRadius(2), RenderTransformOrigin = new Point(0, 0.5), RenderTransform = _liveFill = new ScaleTransform(OverallProgress, 1) };
        fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        track.Child = fill;
        return track;
    }

    FrameworkElement BottomBar(Result? last)
    {
        var bar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        void Toggle() { if (Running) _cts?.Cancel(); else _ = RunAsync(); }
        Button button;
        if (IsCompact)
            button = Ui.IconButton(Running ? "" : "", Running ? "Stop" : "Run test", Toggle);
        else
        {
            button = new Button { Content = Running ? "Stop" : "Run test", Padding = new Thickness(12, 4, 12, 4) };
            if (!Running) button.SetResourceReference(StyleProperty, "AccentButton");
            button.Click += (_, _) => Toggle();
        }
        DockPanel.SetDock(button, Dock.Right);
        bar.Children.Add(button);

        string status = _error != null ? _error
            : Running ? $"Testing {_phase.ToLowerInvariant()}…"
            : last == null ? "Not tested yet"
            : IsCompact ? $"↑ {Mbps(last.Up)} · {last.Ping:0} ms"
            : $"{When(last.When)}{(last.Server != "" ? " · server " + last.Server : "")}";
        var st = Ui.Text(status, 11, _error != null ? "TextBrush" : "SubTextBrush");
        st.VerticalAlignment = VerticalAlignment.Center;
        if (_error != null) { st.TextWrapping = TextWrapping.Wrap; st.TextTrimming = TextTrimming.None; }
        if (last != null && !Running) st.ToolTip = $"Tested {last.When:ddd d MMM, t} · used about {last.DataBytes / 1e6:0} MB of data";
        bar.Children.Add(st);
        return bar;
    }

    static string Mbps(double v) => v < 10 ? v.ToString("0.0", CultureInfo.CurrentCulture) : v.ToString("0", CultureInfo.CurrentCulture);

    static string When(DateTime t) =>
        t.Date == DateTime.Today ? $"Today {t:t}" : t.Date == DateTime.Today.AddDays(-1) ? $"Yesterday {t:t}" : t.ToString("d MMM, t");

    void ExportCsv()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"speed-tests-{DateTime.Today:yyyy-MM-dd}.csv", Filter = "CSV file|*.csv" };
        if (dlg.ShowDialog(Owner) != true) return;
        var lines = new List<string> { "time,download_mbps,upload_mbps,latency_ms,jitter_ms,server,data_mb" };
        lines.AddRange(History.Select(h => string.Join(",",
            h.When.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            h.Down.ToString("0.##", CultureInfo.InvariantCulture), h.Up.ToString("0.##", CultureInfo.InvariantCulture),
            h.Ping.ToString("0.#", CultureInfo.InvariantCulture), h.Jitter.ToString("0.#", CultureInfo.InvariantCulture),
            h.Server, (h.DataBytes / 1e6).ToString("0", CultureInfo.InvariantCulture))));
        try { File.WriteAllLines(dlg.FileName, lines); }
        catch (Exception ex) { HubDialog.Alert(Owner, "Export failed", ex.Message); }
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item(Running ? "Stop test" : "Run test now", () => { if (Running) _cts?.Cancel(); else _ = RunAsync(); });
        var auto = new MenuItem { Header = "Test automatically" };
        foreach (var h in AutoChoices)
            auto.Items.Add(Ui.Item(h == 0 ? "Off" : h == 1 ? "Every hour" : $"Every {h} hours", () => { Set("auto", h.ToString(CultureInfo.InvariantCulture)); MaybeAutoRun(); }, AutoHours == h));
        yield return auto;
        var period = new MenuItem { Header = "Chart period" };
        foreach (var (d, label) in ChartPeriods)
            period.Items.Add(Ui.Item(label, () => { Set("chartDays", d.ToString(CultureInfo.InvariantCulture)); Render(); }, ChartDays == d));
        yield return period;
        if (History.Count > 0)
        {
            yield return Ui.Item("Export history (CSV)…", ExportCsv);
            yield return Ui.Item("Clear history", () =>
            {
                if (HubDialog.Confirm(Owner, "Clear history", "Delete all saved speed test results?", "Clear")) { Set("history", ""); Render(); }
            });
        }
    }

#if DEBUG
    internal Task TestRunAsync() => RunAsync();
    internal bool IsRunning => Running;
#endif

    public override void Dispose()
    {
        _autoTimer.Stop();
        _uiTimer.Stop();
        _cts?.Cancel();
    }
}