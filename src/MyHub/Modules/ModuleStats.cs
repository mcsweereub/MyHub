using System.IO;
using System.Text.Json;
using MyHub.Services;

namespace MyHub.Modules;

/// <summary>One start attempt of a module, kept for the health page.</summary>
public sealed record StartRecord(DateTime At, bool Ok, double Seconds, string? Reason, bool Retried);

/// <summary>
/// Start history per module (last 30 starts each), saved in %LOCALAPPDATA%\MyHub\module-stats.json.
/// Machine-local on purpose: start times depend on this PC, so they aren't part of settings backups.
/// </summary>
public static class ModuleStats
{
    const int Keep = 30;
    static Dictionary<string, List<StartRecord>>? _all;
    static string FilePath => Path.Combine(ConfigService.LocalDataDir, "module-stats.json");

    public static event Action? Changed;

    static Dictionary<string, List<StartRecord>> All
    {
        get
        {
            if (_all != null) return _all;
            try
            {
                _all = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<Dictionary<string, List<StartRecord>>>(File.ReadAllText(FilePath))
                    : null;
            }
            catch { }
            return _all ??= new();
        }
    }

    public static IReadOnlyList<StartRecord> For(string id) =>
        All.TryGetValue(id, out var l) ? l : Array.Empty<StartRecord>();

    public static void Record(string id, StartRecord r)
    {
        if (!All.TryGetValue(id, out var list)) All[id] = list = new();
        list.Add(r);
        if (list.Count > Keep) list.RemoveRange(0, list.Count - Keep);
        try
        {
            Directory.CreateDirectory(ConfigService.LocalDataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(All));
            File.Move(tmp, FilePath, true);
        }
        catch { }
        Changed?.Invoke();
    }

    /// <summary>Median seconds of the recent successful starts, or null.</summary>
    public static double? TypicalSeconds(string id)
    {
        var ok = For(id).Where(r => r.Ok).TakeLast(10).Select(r => r.Seconds).OrderBy(s => s).ToList();
        return ok.Count == 0 ? null : ok[ok.Count / 2];
    }
}
