using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using MyHub.Interop;
using MyHub.Modules;

namespace MyHub.Services;

/// <summary>
/// Checks free memory every 20 seconds. When it falls below 1.5 GB, it reports which programs use the most
/// and which modules are running, so MyHub can suggest what to close. Programs and modules start slowly
/// (or time out) when Windows is short of memory.
/// </summary>
public static class MemoryWatch
{
    public const long LowMb = 1536;
    const long RecoverMb = LowMb + 512;

    public sealed record Report(long FreeMb, long TotalMb, IReadOnlyList<(string Name, long Mb)> TopApps, IReadOnlyList<(ModuleHost Host, long Mb)> Modules);

    static DispatcherTimer? _timer;
    static bool _low;
    static DateTime _snoozedUntil;

    /// <summary>Raised with a report while memory is low (null once it has recovered or is snoozed).</summary>
    public static event Action<Report?>? Changed;

    public static void Start()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        Check();
    }

    /// <summary>Hide the warning for a while.</summary>
    public static void Snooze(TimeSpan span)
    {
        _snoozedUntil = DateTime.Now + span;
        Changed?.Invoke(null);
    }

    public static (long FreeMb, long TotalMb)? Now()
    {
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        return Native.GlobalMemoryStatusEx(ref m) ? ((long)(m.ullAvailPhys >> 20), (long)(m.ullTotalPhys >> 20)) : null;
    }

    public static void Check()
    {
        if (Now() is not { } mem) return;
        bool wasLow = _low;
        _low = mem.FreeMb < LowMb || (_low && mem.FreeMb < RecoverMb);
        if (!_low)
        {
            if (wasLow) Changed?.Invoke(null);
            return;
        }
        var report = Build(mem.FreeMb, mem.TotalMb);
        if (!wasLow)
            NotificationCenter.Post("Your PC is low on memory",
                $"{mem.FreeMb:N0} MB free of {mem.TotalMb:N0} MB. Biggest users: {string.Join(", ", report.TopApps.Take(3).Select(a => $"{a.Name} ({Gb(a.Mb)})"))}.",
                popup: false);
        if (DateTime.Now < _snoozedUntil) return;
        Changed?.Invoke(report);
    }

    static Report Build(long free, long total)
    {
        var groups = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id is 0 or 4) continue;
                var name = p.ProcessName;
                groups[name] = groups.GetValueOrDefault(name) + p.WorkingSet64;
            }
            catch { }
            finally { p.Dispose(); }
        }
        // Programs Windows needs aren't worth suggesting.
        foreach (var sys in new[] { "Memory Compression", "System", "Registry", "Idle", "dwm", "csrss", "svchost", "MsMpEng", "lsass", "explorer", "MyHub" })
            groups.Remove(sys);
        var top = groups.OrderByDescending(g => g.Value).Take(5).Select(g => (Friendly(g.Key), g.Value >> 20)).ToList();
        var modules = ModuleManager.All.Where(h => h.State == ModuleState.Running)
            .Select(h => (h, h.MemoryMb() ?? 0)).OrderByDescending(x => x.Item2).ToList();
        return new Report(free, total, top, modules);
    }

    static string Friendly(string process) => process.ToLowerInvariant() switch
    {
        "code" => "VS Code",
        "msedge" => "Edge",
        "chrome" => "Chrome",
        "firefox" => "Firefox",
        "msedgewebview2" => "Edge WebView (app pages)",
        "teams" or "ms-teams" => "Teams",
        "outlook" or "olk" => "Outlook",
        "devenv" => "Visual Studio",
        "dotnet" => ".NET (builds and tools)",
        "python" => "Python",
        "node" => "Node.js",
        "claude" => "Claude Code",
        _ => process,
    };

    public static string Gb(long mb) => mb >= 1024 ? $"{mb / 1024.0:0.#} GB" : $"{mb} MB";
}
