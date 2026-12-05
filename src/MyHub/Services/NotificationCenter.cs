using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using MyHub.Interop;
using MyHub.Modules;

namespace MyHub.Services;

public sealed class HubNotification
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Module id, or empty for MyHub's own notices.</summary>
    public string ModuleId { get; set; } = "";
    public string Source { get; set; } = "MyHub";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime At { get; set; } = DateTime.Now;
    public bool Read { get; set; }
}

/// <summary>
/// One feed of notifications: MyHub's own (a module that failed, a backup that didn't work, low memory)
/// and alerts from running modules that publish them (manifest "x-notifications": {"path": "/api/…"};
/// MyHub calls it with ?after=&lt;last id&gt; and the module's token). Kept in %LOCALAPPDATA%\MyHub\notifications.json.
/// Module text is shown as plain text only.
/// </summary>
public static class NotificationCenter
{
    const int Keep = 200;
    sealed class Store
    {
        public List<HubNotification> Items { get; set; } = new();
        /// <summary>Last alert id seen per module (what ?after= sends).</summary>
        public Dictionary<string, long> LastIds { get; set; } = new();
    }

    static Store? _store;
    static DispatcherTimer? _poll;
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 512 * 1024,
    };

    static string FilePath => Path.Combine(ConfigService.LocalDataDir, "notifications.json");

    public static event Action? Changed;
    /// <summary>The user clicked a Windows notification or the tray icon.</summary>
    public static event Action? OpenRequested;

    static Store S
    {
        get
        {
            if (_store != null) return _store;
            try { _store = File.Exists(FilePath) ? JsonSerializer.Deserialize<Store>(File.ReadAllText(FilePath)) : null; } catch { }
            _store ??= new Store();
            _store.Items ??= new();
            _store.LastIds ??= new();
            return _store;
        }
    }

    public static IReadOnlyList<HubNotification> Items => S.Items;
    public static int Unread => S.Items.Count(n => !n.Read);

    public static void Start()
    {
        if (_poll != null) return;
        TrayIcon.Clicked += () => OpenRequested?.Invoke();
        ModuleHost.Failed += (h, why) =>
        {
            // You're looking at it already: the page says what happened, no pop-up needed.
            var w = Application.Current?.MainWindow;
            bool watching = w is { IsActive: true } && ModuleManager.IsShowing(h);
            Post(h.Entry.Name + " isn't running", why, popup: !watching, moduleId: h.Entry.Id);
        };
        _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _poll.Tick += async (_, _) => await PollModules();
        _poll.Start();
    }

    public static void Post(string title, string body, bool popup = true, string moduleId = "", string? source = null)
    {
        var n = new HubNotification
        {
            ModuleId = moduleId,
            Source = source ?? (moduleId.Length > 0 ? ModuleManager.Find(moduleId)?.Entry.Name ?? moduleId : "MyHub"),
            Title = Clean(title, 120),
            Body = Clean(body, 600),
        };
        Add(new[] { n });
        if (popup) Popup(n);
    }

    static void Add(IEnumerable<HubNotification> items)
    {
        S.Items.InsertRange(0, items.OrderByDescending(i => i.At));
        if (S.Items.Count > Keep) S.Items.RemoveRange(Keep, S.Items.Count - Keep);
        Save();
        Changed?.Invoke();
    }

    static void Popup(HubNotification n)
    {
        if (!ConfigService.Current.Notifications.WindowsPopups) return;
        if (n.ModuleId.Length > 0 && ConfigService.Current.Notifications.QuietModules.Contains(n.ModuleId)) return;
        TrayIcon.Show(n.Source == "MyHub" ? n.Title : $"{n.Source}: {n.Title}", n.Body);
    }

    public static void MarkAllRead()
    {
        if (S.Items.All(n => n.Read)) return;
        foreach (var n in S.Items) n.Read = true;
        Save();
        Changed?.Invoke();
    }

    public static void Clear()
    {
        S.Items.Clear();
        Save();
        Changed?.Invoke();
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigService.LocalDataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(S));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }

    static string Clean(string? s, int max)
    {
        s = new string((s ?? "").Where(c => !char.IsControl(c) || c == '\n').ToArray()).Trim();
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    // ---------- module alerts ----------

    static bool _polling;

    static async Task PollModules()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            foreach (var h in ModuleManager.All.Where(h => h.State == ModuleState.Running && h.Manifest?.NotificationsPath != null).ToList())
                await PollOne(h);
        }
        finally { _polling = false; }
    }

    static async Task PollOne(ModuleHost h)
    {
        var id = h.Entry.Id;
        bool first = !S.LastIds.TryGetValue(id, out var after);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{h.Origin}{h.Manifest!.NotificationsPath}?after={after}&limit=50");
            req.Headers.Add("X-Hub-Token", h.Token);
            using var resp = await Http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("notifications", out var list) || list.ValueKind != JsonValueKind.Array) return;

            var fresh = new List<HubNotification>();
            long max = after;
            foreach (var e in list.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out var nid) || nid <= after) continue;
                max = Math.Max(max, nid);
                var at = e.TryGetProperty("created_at", out var c) && DateTime.TryParse(c.GetString(), out var t) ? t.ToLocalTime() : DateTime.Now;
                fresh.Add(new HubNotification
                {
                    Id = $"{id}:{nid}",
                    ModuleId = id,
                    Source = h.Entry.Name,
                    Title = Clean(e.TryGetProperty("title", out var ti) ? ti.ToString() : "", 120),
                    Body = Clean(e.TryGetProperty("body", out var b) ? b.ToString() : "", 600),
                    At = at,
                    // The first time MyHub hears from a module, its older alerts come in as already read, without pop-ups.
                    Read = first,
                });
            }
            S.LastIds[id] = max;
            if (fresh.Count == 0) { Save(); return; }
            fresh.RemoveAll(f => S.Items.Any(i => i.Id == f.Id));
            Add(fresh);
            if (!first)
            {
                if (fresh.Count == 1) Popup(fresh[0]);
                else Popup(new HubNotification { ModuleId = id, Source = h.Entry.Name, Title = $"{fresh.Count} new alerts", Body = string.Join("\n", fresh.Take(3).Select(f => f.Title)) });
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { }
    }
}
