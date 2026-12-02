using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MyHub.Helpers;
using MyHub.Interop;

namespace MyHub.Widgets;

/// <summary>CPU, memory and disk, each with the programs using the most of it.</summary>
public class SystemWidget : WidgetBase
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly string _drive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
    long _idle, _kernel, _user;
    bool _sampling;

    // Previous per-process totals, to turn cumulative counters into rates.
    Dictionary<int, (long Created, long Cpu, ulong Io)> _prev = new();
    readonly Stopwatch _sinceLast = new();

    /// <summary>Friendly program names ("Google Chrome") by process name, resolved once each.</summary>
    static readonly ConcurrentDictionary<string, string> FriendlyNames = new(StringComparer.OrdinalIgnoreCase);

    record Top(string Name, double Value);
    record Snapshot(List<Top> Cpu, List<Top> Mem, List<Top> Io);

    Stat _cpu = null!, _mem = null!, _disk = null!;
    TextBlock? _uptime;
    Snapshot? _last;

    /// <summary>How many top programs to list per stat, depending on space.</summary>
    int TopCount => Size.Rows >= 2 ? 3 : 1;

    public override void Initialize()
    {
        Build();
        Native.GetSystemTimes(out _idle, out _kernel, out _user);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

    public override void OnSizeChanged() { Build(); Tick(); }

    // ------------------------------------------------------------ UI

    sealed class Stat
    {
        public TextBlock Value = null!;
        public ProgressBar Bar = null!;
        public StackPanel Tops = null!;
    }

    void Build()
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        _cpu = Row(sp, "CPU");
        _mem = Row(sp, "Memory");
        _disk = Row(sp, "Disk " + _drive.TrimEnd('\\'));
        _uptime = null;
        if (!IsCompact)
        {
            _uptime = Ui.Text("", 11, "SubTextBrush");
            _uptime.Margin = new Thickness(0, 2, 0, 0);
            sp.Children.Add(_uptime);
        }
        // Shrinks to fit if a size is tighter than expected, never grows.
        Content = new Viewbox { Child = sp, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Top };
        // Design width of the card's content area, so values right-align (the Viewbox gives unlimited width).
        sp.Width = Size.Cols * Controls.GridPackPanel.DesignUnit + (Size.Cols - 1) * 14 - 34;
        if (_last != null) ShowTops(_last);
    }

    Stat Row(Panel parent, string label)
    {
        var top = new DockPanel();
        var value = Ui.Text("–", 12, weight: FontWeights.SemiBold);
        DockPanel.SetDock(value, Dock.Right);
        top.Children.Add(value);
        top.Children.Add(Ui.Text(label, 12, "SubTextBrush"));
        var bar = new ProgressBar { Maximum = 100, Margin = new Thickness(0, 4, 0, 3) };
        bar.Styled("HubProgress");
        var tops = new StackPanel();
        var s = new StackPanel { Margin = new Thickness(0, 0, 0, IsCompact ? 5 : 9) };
        s.Children.Add(top);
        s.Children.Add(bar);
        s.Children.Add(tops);
        parent.Children.Add(s);
        return new Stat { Value = value, Bar = bar, Tops = tops };
    }

    void ShowTops(Snapshot snap)
    {
        Fill(_cpu.Tops, snap.Cpu, v => $"{v:0.#}%", "Nothing busy");
        Fill(_mem.Tops, snap.Mem, Bytes, "");
        Fill(_disk.Tops, snap.Io, v => Bytes(v) + "/s", "No disk activity");
    }

    void Fill(StackPanel panel, List<Top> tops, Func<double, string> fmt, string empty)
    {
        panel.Children.Clear();
        var shown = tops.Take(TopCount).ToList();
        if (shown.Count == 0)
        {
            if (empty.Length > 0) panel.Children.Add(Ui.Text(empty, 10.5, "SubTextBrush"));
            return;
        }
        foreach (var t in shown)
        {
            var line = new DockPanel();
            var v = Ui.Text(fmt(t.Value), 10.5, "SubTextBrush");
            DockPanel.SetDock(v, Dock.Right);
            v.Margin = new Thickness(6, 0, 0, 0);
            line.Children.Add(v);
            var n = Ui.Text(t.Name, 10.5, "TextBrush");
            n.Opacity = 0.85;
            line.Children.Add(n);
            panel.Children.Add(line);
        }
        panel.ToolTip = string.Join("\n", tops.Take(6).Select(t => $"{t.Name}   {fmt(t.Value)}"));
    }

    static string Gb(double bytes) => (bytes / 1024 / 1024 / 1024).ToString(bytes >= 100L * 1024 * 1024 * 1024 ? "0" : "0.0");

    static string Bytes(double b) => b switch
    {
        >= 1024d * 1024 * 1024 => $"{b / 1024 / 1024 / 1024:0.0} GB",
        >= 1024d * 1024 => $"{b / 1024 / 1024:0} MB",
        >= 1024 => $"{b / 1024:0} KB",
        _ => $"{b:0} B",
    };

    // ------------------------------------------------------------ sampling

    void Tick()
    {
        if (Native.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            long dIdle = idle - _idle, dTotal = (kernel - _kernel) + (user - _user);
            _idle = idle; _kernel = kernel; _user = user;
            if (dTotal > 0)
            {
                double cpu = Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
                _cpu.Bar.Value = cpu;
                _cpu.Value.Text = $"{cpu:0}%";
            }
        }

        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (Native.GlobalMemoryStatusEx(ref m))
        {
            _mem.Bar.Value = m.dwMemoryLoad;
            double used = m.ullTotalPhys - m.ullAvailPhys;
            _mem.Value.Text = IsCompact ? $"{m.dwMemoryLoad}%" : $"{Gb(used)} / {Gb(m.ullTotalPhys)} GB";
        }

        try
        {
            var d = new DriveInfo(_drive);
            double used = d.TotalSize - d.TotalFreeSpace;
            double pct = 100.0 * used / d.TotalSize;
            _disk.Bar.Value = pct;
            _disk.Value.Text = IsCompact ? $"{pct:0}%" : $"{Gb(used)} / {Gb(d.TotalSize)} GB";
        }
        catch { }

        if (_uptime != null)
        {
            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            _uptime.Text = $"Up {(int)up.TotalDays}d {up.Hours}h {up.Minutes}m";
        }

        _ = SampleProcessesAsync();
    }

    /// <summary>Walks all processes off the UI thread and groups them by program.</summary>
    async Task SampleProcessesAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            double elapsed = _sinceLast.IsRunning ? _sinceLast.Elapsed.TotalSeconds : 0;
            _sinceLast.Restart();
            var prev = _prev;
            var (snap, next) = await Task.Run(() => Sample(prev, elapsed));
            _prev = next;
            if (elapsed > 0) { _last = snap; ShowTops(snap); }
        }
        catch { }
        finally { _sampling = false; }
    }

    static (Snapshot, Dictionary<int, (long, long, ulong)>) Sample(Dictionary<int, (long Created, long Cpu, ulong Io)> prev, double elapsed)
    {
        var next = new Dictionary<int, (long, long, ulong)>();
        var cpu = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var mem = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var io = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var pidFor = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        double cores = Environment.ProcessorCount;

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == 0) continue; // System Idle Process
                    string name = p.ProcessName;
                    pidFor.TryAdd(name, p.Id);
                    mem[name] = mem.GetValueOrDefault(name) + p.WorkingSet64;

                    var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                    if (h == IntPtr.Zero) continue; // protected/system processes: memory only
                    try
                    {
                        if (!Native.GetProcessTimes(h, out var created, out _, out var k, out var u)) continue;
                        Native.GetProcessIoCounters(h, out var c);
                        ulong ioTotal = c.ReadTransferCount + c.WriteTransferCount;
                        next[p.Id] = (created, k + u, ioTotal);
                        if (elapsed > 0 && prev.TryGetValue(p.Id, out var was) && was.Created == created)
                        {
                            cpu[name] = cpu.GetValueOrDefault(name) + Math.Max(0, (k + u - was.Cpu) / (elapsed * 1e7 * cores) * 100);
                            io[name] = io.GetValueOrDefault(name) + (ioTotal >= was.Io ? (ioTotal - was.Io) / elapsed : 0);
                        }
                    }
                    finally { Native.CloseHandle(h); }
                }
                catch { /* process exited mid-walk */ }
            }
        }

        List<Top> Rank(Dictionary<string, double> d, double min) =>
            d.Where(kv => kv.Value >= min).OrderByDescending(kv => kv.Value).Take(6)
             .Select(kv => new Top(Friendly(kv.Key, pidFor.GetValueOrDefault(kv.Key)), kv.Value)).ToList();

        return (new Snapshot(Rank(cpu, 0.1), Rank(mem, 1), Rank(io, 1024)), next);
    }

    /// <summary>The program's description from its exe (e.g. "Google Chrome"), falling back to the process name.</summary>
    static string Friendly(string processName, int pid)
    {
        if (FriendlyNames.TryGetValue(processName, out var cached)) return cached;
        string result = processName;
        if (pid > 0)
        {
            var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(1024);
                    int len = sb.Capacity;
                    if (QueryFullProcessImageName(h, 0, sb, ref len))
                    {
                        var desc = FileVersionInfo.GetVersionInfo(sb.ToString()).FileDescription?.Trim();
                        if (!string.IsNullOrEmpty(desc) && desc.Length <= 40) result = desc;
                    }
                }
                catch { }
                finally { Native.CloseHandle(h); }
            }
        }
        FriendlyNames[processName] = result;
        return result;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    public override void Dispose() => _timer.Stop();
}
