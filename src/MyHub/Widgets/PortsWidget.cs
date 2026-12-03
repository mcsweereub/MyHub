using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MyHub.Helpers;
using MyHub.Modules;
using MyHub.Services;

namespace MyHub.Widgets;

/// <summary>
/// What's serving on this PC: running Docker containers and the TCP ports programs are listening on
/// (MyHub's modules are labelled). Windows system services are left out to keep it readable.
/// </summary>
public class PortsWidget : WidgetBase
{
    record Listener(int Port, string Address, int Pid, string Process);
    record Container(string Name, string Image, string Status, string Ports);

    static readonly HashSet<string> SystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "svchost", "lsass", "wininit", "services", "spoolsv", "smss", "csrss", "winlogon",
        "System Idle Process", "Registry", "MsMpEng", "NisSrv", "SearchIndexer", "jhi_service", "WUDFHost",
    };

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    List<Listener> _ports = new();
    List<Container>? _containers;
    string? _dockerNote;
    DateTime _lastDocker;
    bool _busy;

    bool ShowSystem => GetBool("system");

    public override void Initialize()
    {
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
        Content = WidgetKit.Message("Looking…");
        _ = RefreshAsync();
    }

    async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            bool showSystem = ShowSystem;
            _ports = await Task.Run(() => ReadListeners(showSystem));
            Render(); // ports straight away; Docker can take a few seconds to answer (or not at all)
            if (DateTime.Now - _lastDocker > TimeSpan.FromSeconds(30))
            {
                _lastDocker = DateTime.Now;
                (_containers, _dockerNote) = await Task.Run(ReadDocker);
                Render();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Content = WidgetKit.Message("Couldn't read ports: " + ex.Message);
        }
        finally { _busy = false; }
    }

    // ---------- data ----------

    static List<Listener> ReadListeners(bool showSystem)
    {
        var names = new Dictionary<int, string>();
        string Name(int pid)
        {
            if (names.TryGetValue(pid, out var n)) return n;
            try { n = Process.GetProcessById(pid).ProcessName; } catch { n = pid == 4 ? "System" : $"PID {pid}"; }
            return names[pid] = n;
        }
        var list = new List<Listener>();
        foreach (var (port, addr, pid) in TcpTable.Listeners())
        {
            if (pid is 0 or 4 && !showSystem) continue;
            var name = Name(pid);
            if (!showSystem && SystemProcesses.Contains(name)) continue;
            list.Add(new Listener(port, addr, pid, name));
        }
        // One row per port: an app listening on both IPv4 and IPv6 shows once.
        return list.GroupBy(l => (l.Port, l.Pid))
                   .Select(g => g.OrderBy(l => l.Address == "local only" ? 1 : 0).First())
                   .OrderBy(l => l.Port).ToList();
    }

    static (List<Container>?, string?) ReadDocker()
    {
        try
        {
            var psi = new ProcessStartInfo("docker")
            {
                ArgumentList = { "ps", "--format", "{{.Names}}\t{{.Image}}\t{{.Status}}\t{{.Ports}}" },
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return (null, "not installed");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return (null, "not answering"); }
            if (p.ExitCode != 0) return (null, errTask.Result.Contains("daemon", StringComparison.OrdinalIgnoreCase) || errTask.Result.Contains("pipe", StringComparison.OrdinalIgnoreCase) ? "not running" : "error");
            var list = outTask.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.TrimEnd('\r').Split('\t'))
                .Where(f => f.Length >= 3)
                .Select(f => new Container(f[0], f[1], f[2], f.Length > 3 ? f[3] : ""))
                .ToList();
            return (list, null);
        }
        catch (Win32Exception) { return (null, "not installed"); }
        catch (InvalidOperationException) { return (null, "not installed"); }
    }

    // ---------- UI ----------

    void Render()
    {
        var modules = ModuleManager.All.Where(h => h.State is ModuleState.Running or ModuleState.Starting).ToDictionary(h => h.Port, h => h.Entry.Name);
        var stack = new StackPanel();

        stack.Children.Add(Section("Docker", _containers is { } c ? $"{c.Count} running" : _dockerNote ?? "…"));
        if (_containers is { Count: > 0 })
            foreach (var ct in _containers)
                stack.Children.Add(Line("", ct.Name, ShortPorts(ct.Ports), $"{ct.Image}\n{ct.Status}\n{ct.Ports}", null));

        stack.Children.Add(Section("Listening ports", $"{_ports.Count}"));
        foreach (var l in _ports)
        {
            string who = modules.TryGetValue(l.Port, out var m) ? $"{m} (module)" : l.Process;
            bool web = l.Address != "network only";
            stack.Children.Add(Line(null, $":{l.Port}", who, $"{who}\nPID {l.Pid} · {l.Address}", web ? () => Launcher.OpenWebPage($"http://localhost:{l.Port}/") : null, l.Address));
        }

        var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
        Content = sv;
    }

    static string ShortPorts(string ports)
    {
        // "0.0.0.0:5432->5432/tcp, [::]:5432->5432/tcp" → "5432→5432"
        var parts = ports.Split(',', StringSplitOptions.TrimEntries)
            .Select(p => p.Contains("->") ? p[(p.LastIndexOf(':', p.IndexOf("->")) + 1)..].Replace("->", "→").Replace("/tcp", "") : "")
            .Where(p => p.Length > 0).Distinct();
        var s = string.Join(", ", parts);
        return s.Length == 0 ? "no ports" : s;
    }

    static FrameworkElement Section(string title, string note)
    {
        var t = new TextBlock { Margin = new Thickness(0, 6, 0, 3), TextTrimming = TextTrimming.CharacterEllipsis };
        t.Inlines.Add(new System.Windows.Documents.Run(title.ToUpperInvariant()) { FontWeight = FontWeights.SemiBold, FontSize = 10.5 });
        t.Inlines.Add(new System.Windows.Documents.Run("  ·  " + note) { FontSize = 11 });
        t.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        return t;
    }

    static FrameworkElement Line(string? glyph, string left, string right, string tip, Action? open, string? badge = null)
    {
        var g = new Grid { Margin = new Thickness(0, 1, 0, 1), ToolTip = tip, Background = System.Windows.Media.Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(glyph == null ? 58 : 1, glyph == null ? GridUnitType.Pixel : GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (glyph != null) { var gl = Ui.Glyph(glyph, 12, "AccentBrush"); gl.Margin = new Thickness(0, 0, 6, 0); gl.VerticalAlignment = VerticalAlignment.Center; l.Children.Add(gl); }
        l.Children.Add(Ui.Text(left, 12.5, glyph == null ? "AccentBrush" : "TextBrush", FontWeights.SemiBold));
        g.Children.Add(l);
        var r = Ui.Text(right + (badge == "local only" ? "  · local" : ""), 12, "SubTextBrush");
        r.VerticalAlignment = VerticalAlignment.Center;
        r.HorizontalAlignment = glyph == null ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Grid.SetColumn(r, 1);
        g.Children.Add(r);
        if (open != null)
        {
            var b = Ui.IconButton("", "Open in browser", open);
            b.Padding = new Thickness(0);
            b.FontSize = 10;
            b.Width = 22; b.Height = 20; b.MinWidth = 0; b.MinHeight = 0;
            b.Visibility = Visibility.Hidden;
            Grid.SetColumn(b, 2);
            g.Children.Add(b);
            g.MouseEnter += (_, _) => b.Visibility = Visibility.Visible;
            g.MouseLeave += (_, _) => b.Visibility = Visibility.Hidden;
        }
        return g;
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Show Windows services", () => { SetBool("system", !ShowSystem); _ = RefreshAsync(); }, ShowSystem);
        yield return Ui.Item("Refresh now", () => { _lastDocker = default; _ = RefreshAsync(); });
    }

    public override void Dispose() => _timer.Stop();
}

/// <summary>Listening TCP sockets with their owning process (GetExtendedTcpTable; no admin needed).</summary>
static class TcpTable
{
    const int AF_INET = 2, AF_INET6 = 23, TCP_TABLE_OWNER_PID_LISTENER = 3;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    public static IEnumerable<(int Port, string Address, int Pid)> Listeners()
    {
        foreach (var af in new[] { AF_INET, AF_INET6 })
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, true, af, TCP_TABLE_OWNER_PID_LISTENER, 0);
            if (size <= 0) continue;
            var buf = Marshal.AllocHGlobal(size);
            var rows = new List<(int, string, int)>();
            try
            {
                if (GetExtendedTcpTable(buf, ref size, true, af, TCP_TABLE_OWNER_PID_LISTENER, 0) != 0) continue;
                int n = Marshal.ReadInt32(buf);
                int rowSize = af == AF_INET ? 24 : 56;
                for (int i = 0; i < n; i++)
                {
                    var row = buf + 4 + i * rowSize;
                    if (af == AF_INET)
                    {
                        // state, localAddr, localPort, remoteAddr, remotePort, pid
                        uint addr = (uint)Marshal.ReadInt32(row, 4);
                        int port = Port(Marshal.ReadInt32(row, 8));
                        int pid = Marshal.ReadInt32(row, 20);
                        rows.Add((port, Describe(new IPAddress(addr)), pid));
                    }
                    else
                    {
                        // localAddr[16], scope, localPort, remoteAddr[16], scope, remotePort, state, pid
                        var bytes = new byte[16];
                        Marshal.Copy(row, bytes, 0, 16);
                        int port = Port(Marshal.ReadInt32(row, 20));
                        int pid = Marshal.ReadInt32(row, 52);
                        rows.Add((port, Describe(new IPAddress(bytes)), pid));
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            foreach (var r in rows) yield return r;
        }
    }

    static int Port(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

    static string Describe(IPAddress a) =>
        IPAddress.IsLoopback(a) ? "local only" :
        a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any) ? "all networks" : "network only";
}
