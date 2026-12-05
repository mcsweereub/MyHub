using System.IO;
using System.Text.Json;
using MyHub.Services;

namespace MyHub.Claude;

/// <summary>
/// What MyHub and its modules have used of your Claude plan, read from local files only:
/// <list type="bullet">
/// <item>the chat: Claude Code's own conversation files for the chat's working folder (started from the command line, as MyHub does);</item>
/// <item>each module: a usage file MyHub names in HUB_USAGE_FILE, where the module notes one JSON line per Claude call.</item>
/// </list>
/// Claude doesn't tell apps how much of a plan's allowance is left, so this shows what was used, not what remains.
/// </summary>
public static class ClaudeUsage
{
    public const string EnvVar = "HUB_USAGE_FILE";
    const long MaxFileBytes = 20 * 1024 * 1024;

    public sealed record Totals(int Calls, long Input, long Output, long CacheRead, long CacheWrite, double? CostUsd)
    {
        public static readonly Totals Zero = new(0, 0, 0, 0, 0, null);
        public long AllTokens => Input + Output + CacheRead + CacheWrite;

        public Totals Add(long input, long output, long cacheRead, long cacheWrite, double? cost) =>
            new(Calls + 1, Input + input, Output + output, CacheRead + cacheRead, CacheWrite + cacheWrite,
                cost is { } c ? (CostUsd ?? 0) + c : CostUsd);
    }

    /// <summary>One row of the meter: a source with its totals for the last 5 hours, today and the last 7 days.</summary>
    public sealed record Row(string Source, Totals FiveHours, Totals Today, Totals Week, string? Note);

    public static string Dir => Path.Combine(ConfigService.LocalDataDir, "usage");
    public static string FileFor(string moduleId)
    {
        try { Directory.CreateDirectory(Dir); } catch { }
        return Path.Combine(Dir, moduleId + ".jsonl");
    }

    public static List<Row> Read()
    {
        var now = DateTime.Now;
        var rows = new List<Row> { Chat(now) };
        foreach (var m in ConfigService.Current.Modules)
        {
            var (five, today, week) = (Totals.Zero, Totals.Zero, Totals.Zero);
            var path = FileFor(m.Id);
            bool any = false;
            foreach (var u in ReadModuleFile(path))
            {
                any = true;
                Bucket(u.At, now, ref five, ref today, ref week, t => t.Add(u.Input, u.Output, u.CacheRead, u.CacheWrite, u.Cost));
            }
            rows.Add(new Row(m.Name, five, today, week, any ? null : "nothing reported yet"));
        }
        return rows;
    }

    static void Bucket(DateTime at, DateTime now, ref Totals five, ref Totals today, ref Totals week, Func<Totals, Totals> add)
    {
        if (at > now - TimeSpan.FromDays(7)) week = add(week);
        if (at.Date == now.Date) today = add(today);
        if (at > now - TimeSpan.FromHours(5)) five = add(five);
    }

    sealed record Use(DateTime At, long Input, long Output, long CacheRead, long CacheWrite, double? Cost);

    static IEnumerable<Use> ReadModuleFile(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > MaxFileBytes) yield break;
        string[] lines;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            lines = r.ReadToEnd().Split('\n');
        }
        catch { yield break; }
        foreach (var line in lines)
        {
            if (line.Length < 2) continue;
            Use? u = null;
            try
            {
                using var d = JsonDocument.Parse(line);
                var e = d.RootElement;
                if (!e.TryGetProperty("at", out var at) || !DateTime.TryParse(at.GetString(), out var when)) continue;
                u = new Use(when.ToLocalTime(), Long(e, "input_tokens"), Long(e, "output_tokens"),
                    Long(e, "cache_read_tokens"), Long(e, "cache_write_tokens"),
                    e.TryGetProperty("cost_usd", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : null);
            }
            catch (JsonException) { }
            catch (InvalidOperationException) { }
            if (u != null) yield return u;
        }
    }

    static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? Math.Max(0, n) : 0;

    /// <summary>Claude Code's project folder for a working folder: every character that isn't a letter or digit becomes '-'.</summary>
    static string ProjectDir(string folder) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects",
            new string(folder.TrimEnd('\\').Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-').ToArray()));

    static Row Chat(DateTime now)
    {
        var folder = ClaudeCode.WorkingFolder;
        var dir = ProjectDir(folder);
        if (!Directory.Exists(dir))
            dir = Directory.Exists(Path.GetDirectoryName(dir)) ? Directory.EnumerateDirectories(Path.GetDirectoryName(dir)!)
                .FirstOrDefault(d => string.Equals(Path.GetFileName(d), Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase)) ?? dir : dir;
        var (five, today, week) = (Totals.Zero, Totals.Zero, Totals.Zero);
        if (Directory.Exists(dir))
        {
            var seen = new HashSet<string>();
            foreach (var file in Directory.EnumerateFiles(dir, "*.jsonl"))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.LastWriteTime < now - TimeSpan.FromDays(7) || info.Length > 200 * 1024 * 1024) continue;
                    using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var r = new StreamReader(fs);
                    string? line;
                    while ((line = r.ReadLine()) != null)
                    {
                        // Cheap filters before parsing: only the chat's (command-line) replies carry usage worth counting.
                        if (!line.Contains("\"type\":\"assistant\"") || !line.Contains("\"usage\"") || !line.Contains("\"entrypoint\":\"cli\"")) continue;
                        using var d = JsonDocument.Parse(line);
                        var e = d.RootElement;
                        if (!e.TryGetProperty("message", out var msg) || !msg.TryGetProperty("usage", out var u)) continue;
                        // A reply is written once per content block with the same usage: count it once.
                        var key = (msg.TryGetProperty("id", out var id) ? id.GetString() : null) + "|" +
                                  (e.TryGetProperty("requestId", out var rq) ? rq.GetString() : null);
                        if (!seen.Add(key)) continue;
                        if (!e.TryGetProperty("timestamp", out var ts) || !DateTime.TryParse(ts.GetString(), out var at)) continue;
                        at = at.ToLocalTime();
                        long i = Long(u, "input_tokens"), o = Long(u, "output_tokens"),
                             cr = Long(u, "cache_read_input_tokens"), cw = Long(u, "cache_creation_input_tokens");
                        Bucket(at, now, ref five, ref today, ref week, t => t.Add(i, o, cr, cw, null));
                    }
                }
                catch { /* a file being written, or an unexpected line: skip it */ }
            }
        }
        return new Row("Claude chat", five, today, week, $"Claude Code sessions in {folder} started from MyHub or a terminal");
    }

    public static string Tokens(long n) => n switch
    {
        >= 1_000_000 => $"{n / 1_000_000.0:0.#}M",
        >= 1_000 => $"{n / 1_000.0:0.#}k",
        _ => n.ToString(),
    };
}
