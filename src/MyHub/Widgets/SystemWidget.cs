using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MyHub.Helpers;
using MyHub.Interop;
using MyHub.Services;

namespace MyHub.Widgets;

public class SystemWidget : WidgetBase
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    long _idle, _kernel, _user;
    (TextBlock Value, ProgressBar Bar) _cpu, _mem, _disk;
    TextBlock _uptime = null!;
    readonly string _drive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";

    public override void Initialize()
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _cpu = Row(sp, "CPU");
        _mem = Row(sp, "Memory");
        _disk = Row(sp, "Disk " + _drive.TrimEnd('\\'));
        _uptime = Ui.Text("", 11.5, "SubTextBrush");
        sp.Children.Add(_uptime);
        Content = sp;

        Native.GetSystemTimes(out _idle, out _kernel, out _user);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

    static (TextBlock, ProgressBar) Row(Panel parent, string label)
    {
        var top = new DockPanel();
        var value = Ui.Text("–", 12, weight: FontWeights.SemiBold);
        DockPanel.SetDock(value, Dock.Right);
        top.Children.Add(value);
        top.Children.Add(Ui.Text(label, 12, "SubTextBrush"));
        var bar = new ProgressBar { Maximum = 100, Margin = new Thickness(0, 5, 0, 0) };
        bar.Styled("HubProgress");
        var s = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        s.Children.Add(top);
        s.Children.Add(bar);
        parent.Children.Add(s);
        return (value, bar);
    }

    static string Gb(double bytes) => (bytes / 1024 / 1024 / 1024).ToString(bytes >= 100L * 1024 * 1024 * 1024 ? "0" : "0.0");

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

        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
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

        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        _uptime.Text = $"Up {(int)up.TotalDays}d {up.Hours}h {up.Minutes}m";
    }

    public override void Dispose() => _timer.Stop();
}
