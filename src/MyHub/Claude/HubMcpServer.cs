using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using MyHub.Modules;
using MyHub.Services;

namespace MyHub.Claude;

/// <summary>
/// MyHub's tools for Claude Code, as an MCP server (JSON-RPC 2.0, one message per line).
/// Claude Code starts "MyHub.exe --mcp-bridge", which connects here over a named pipe that only
/// this Windows account can open (<see cref="PipeOptions.CurrentUserOnly"/>). Module access tokens
/// never leave MyHub: Claude names a module and an /api/ path, MyHub makes the call.
/// Claude Code still asks you before each tool call unless you allow it.
/// </summary>
public static class HubMcpServer
{
    static readonly string UserTag = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
    public static string PipeName => $"MyHub.Mcp.{UserTag}";

    const int MaxBody = 4 * 1024 * 1024;       // a few years of CSV statements
    const int MaxResponseChars = 200_000;      // keep tool results within Claude's context

    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(3),
    };

    static bool _started;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        _ = Task.Run(AcceptLoop);
    }

    static async Task AcceptLoop()
    {
        while (true)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
            }
            catch
            {
                await Task.Delay(2000);
                continue;
            }
            _ = Task.Run(() => Serve(pipe));
        }
    }

    static async Task Serve(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            var reader = new StreamReader(pipe, new UTF8Encoding(false));
            var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            try
            {
                string? line;
                while ((line = await reader.ReadLineAsync()) != null)
                {
                    if (line.Length == 0 || line.Length > MaxBody * 2) continue;
                    var reply = await Handle(line);
                    if (reply != null) await writer.WriteLineAsync(reply.ToJsonString());
                }
            }
            catch { /* client went away */ }
        }
    }

    static async Task<JsonNode?> Handle(string line)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(line); }
        catch { return Error(null, -32700, "Parse error"); }
        if (msg is not JsonObject o) return Error(null, -32600, "Invalid request");

        var id = o["id"]?.DeepClone();
        string method = o["method"]?.GetValue<string>() ?? "";
        if (id == null) return null; // notification (e.g. notifications/initialized): no reply

        try
        {
            switch (method)
            {
                case "initialize":
                    return Result(id, new JsonObject
                    {
                        ["protocolVersion"] = o["params"]?["protocolVersion"]?.GetValue<string>() ?? "2025-06-18",
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "myhub", ["version"] = "1.0" },
                        ["instructions"] = "Tools for the user's MyHub desktop hub and its local app modules.",
                    });
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                    return Result(id, new JsonObject { ["tools"] = ToolList() });
                case "tools/call":
                    var name = o["params"]?["name"]?.GetValue<string>() ?? "";
                    var args = o["params"]?["arguments"] as JsonObject ?? new JsonObject();
                    var (text, isError) = await OnUi(() => CallTool(name, args));
                    return Result(id, new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                        ["isError"] = isError,
                    });
                default:
                    return Error(id, -32601, "Method not found: " + method);
            }
        }
        catch (Exception ex)
        {
            return Error(id, -32603, ex.Message);
        }
    }

    static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
    static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    /// <summary>Tools touch config, modules and windows, which live on the UI thread.</summary>
    static Task<T> OnUi<T>(Func<Task<T>> f) => Application.Current.Dispatcher.InvokeAsync(f).Task.Unwrap();

    // ------------------------------------------------------------ tools

    static JsonObject Schema(params (string Name, string Type, string Desc, bool Required)[] props)
    {
        var p = new JsonObject();
        var req = new JsonArray();
        foreach (var (n, t, d, r) in props)
        {
            p[n] = new JsonObject { ["type"] = t, ["description"] = d };
            if (r) req.Add(n);
        }
        return new JsonObject { ["type"] = "object", ["properties"] = p, ["required"] = req, ["additionalProperties"] = false };
    }

    static JsonArray ToolList() => new()
    {
        Tool("list_modules", "List the hub modules (the user's local apps) with their id, name, description and whether they're running.",
            Schema()),
        Tool("module_info", "Describe one module: what it does, its project folder (its source and README are readable there), and its state. Read this before calling a module's API.",
            Schema(("module_id", "string", "Module id from list_modules, e.g. \"finigan\".", true))),
        Tool("module_request",
            "Call a module's local HTTP API through MyHub, which starts the module if needed and adds its access token. " +
            "Only paths under /api/ (or /health). Returns the HTTP status and response body. Show the user what you'll send before any write.",
            Schema(("module_id", "string", "Module id, e.g. \"finigan\".", true),
                   ("method", "string", "GET, POST, PUT, PATCH or DELETE.", true),
                   ("path", "string", "Path and query, starting with /api/, e.g. /api/accounts.", true),
                   ("body", "string", "JSON request body as a string (for POST/PUT/PATCH).", false))),
        Tool("add_module", "Ask the user to add a module from a project folder that contains a manifest.json. MyHub shows its own approval dialog; nothing is added without the user approving.",
            Schema(("folder", "string", "Absolute path of the module's project folder.", true))),
        Tool("open_in_hub", "Show a page in MyHub and bring it to the front: \"dashboard\", \"apps\", \"settings\", \"claude\" or \"module:<id>\".",
            Schema(("page", "string", "Page to show.", true))),
        Tool("list_apps", "List the apps on the user's MyHub app launcher (name and category).", Schema()),
        Tool("launch_app", "Launch one of the user's MyHub apps by its exact name from list_apps.",
            Schema(("name", "string", "App name.", true))),
    };

    static JsonObject Tool(string name, string desc, JsonObject schema) =>
        new() { ["name"] = name, ["description"] = desc, ["inputSchema"] = schema };

    static string Arg(JsonObject a, string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    static async Task<(string, bool)> CallTool(string name, JsonObject a)
    {
        var owner = Application.Current.MainWindow;
        switch (name)
        {
            case "list_modules":
            {
                var list = new JsonArray();
                foreach (var h in ModuleManager.All)
                {
                    string desc = "";
                    try { desc = ModuleManifest.Load(h.Entry.Folder).Description; } catch { }
                    list.Add(new JsonObject { ["id"] = h.Entry.Id, ["name"] = h.Entry.Name, ["description"] = desc, ["state"] = h.State.ToString() });
                }
                return (list.Count == 0
                    ? "No modules are added to MyHub yet. Use add_module with a project folder that has a manifest.json."
                    : list.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), false);
            }

            case "module_info":
            {
                if (ModuleManager.Find(Arg(a, "module_id")) is not { } h) return ("No module with that id. Call list_modules.", true);
                var sb = new StringBuilder();
                sb.AppendLine($"id: {h.Entry.Id}\nname: {h.Entry.Name}\nstate: {h.State}\nproject folder: {h.Entry.Folder}");
                try { sb.AppendLine("description: " + ModuleManifest.Load(h.Entry.Folder).Description); } catch { }
                foreach (var doc in new[] { "HUB_API.md", "README.md" })
                {
                    var p = Path.Combine(h.Entry.Folder, doc);
                    if (!File.Exists(p)) continue;
                    var text = File.ReadAllText(p);
                    sb.AppendLine($"\n--- {doc} ---\n" + (text.Length > 12000 ? text[..12000] + "\n…(truncated; read the file for more)" : text));
                    break;
                }
                sb.AppendLine("\nTo find exact endpoints and request shapes, read the module's API source in its project folder.");
                return (sb.ToString(), false);
            }

            case "module_request":
                return await ModuleRequest(owner, Arg(a, "module_id"), Arg(a, "method").ToUpperInvariant(), Arg(a, "path"), Arg(a, "body"));

            case "add_module":
            {
                var folder = Arg(a, "folder");
                if (!Path.IsPathRooted(folder) || PathSafety.IsRemote(folder) || !Directory.Exists(folder))
                    return ("Give an absolute path to an existing local folder.", true);
                owner?.Activate();
                var (entry, error) = ModuleManager.AddFromFolder(owner, folder);
                return entry != null ? ($"Added module \"{entry.Id}\".", false) : (error ?? "Not added.", true);
            }

            case "open_in_hub":
            {
                var page = Arg(a, "page").Trim();
                if (owner is not MainWindow mw) return ("MyHub's window isn't available.", true);
                string target = page.ToLowerInvariant() switch
                {
                    "dashboard" => "Dashboard",
                    "apps" => "Apps",
                    "settings" => "Settings",
                    "claude" => "Claude",
                    _ when page.StartsWith("module:", StringComparison.OrdinalIgnoreCase) => "module:" + page[7..].ToLowerInvariant(),
                    _ => "",
                };
                if (target == "") return ("Unknown page.", true);
                mw.Navigate(target);
                mw.Summon();
                return ($"Showing {page} in MyHub.", false);
            }

            case "list_apps":
                return (new JsonArray(ConfigService.Current.Apps
                    .Select(x => (JsonNode)new JsonObject { ["name"] = x.Name, ["category"] = x.Category }).ToArray())
                    .ToJsonString(), false);

            case "launch_app":
            {
                var app = ConfigService.Current.Apps.FirstOrDefault(x => string.Equals(x.Name, Arg(a, "name"), StringComparison.OrdinalIgnoreCase));
                if (app == null) return ("No app with that name. Call list_apps.", true);
                Launcher.Launch(app);
                return ($"Launched {app.Name}.", false);
            }

            default:
                return ("Unknown tool: " + name, true);
        }
    }

    static async Task<(string, bool)> ModuleRequest(Window? owner, string id, string method, string path, string body)
    {
        if (ModuleManager.Find(id) is not { } h) return ("No module with that id. Call list_modules.", true);
        if (method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE")) return ("method must be GET, POST, PUT, PATCH or DELETE.", true);
        // Only the module's API: no other origin, no traversal, no scheme tricks.
        if (!(path.StartsWith("/api/", StringComparison.Ordinal) || path == "/health") || path.Contains("..") || path.Contains("://") ||
            path.Contains('\\') || path.Contains('#') || path.Any(char.IsControl))
            return ("path must start with /api/ (or be /health).", true);
        if (body.Length > MaxBody) return ($"Body is too large (max {MaxBody / 1024 / 1024} MB).", true);
        h.Touch();

        if (h.State != ModuleState.Running)
        {
            await ModuleManager.StartAsync(h, owner);
            if (h.State != ModuleState.Running) return ($"{h.Entry.Name} isn't running: {h.Message}", true);
        }

        using var req = new HttpRequestMessage(new HttpMethod(method), h.Origin + path);
        req.Headers.Add("X-Hub-Token", h.Token);
        if (body.Length > 0 && method != "GET") req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        try
        {
            using var resp = await Http.SendAsync(req);
            var text = await resp.Content.ReadAsStringAsync();
            if (text.Length > MaxResponseChars) text = text[..MaxResponseChars] + "\n…(response truncated; ask for less, e.g. with paging or a date range)";
            return ($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}\n{text}", !resp.IsSuccessStatusCode);
        }
        catch (Exception ex)
        {
            return ($"Request failed: {ex.Message}", true);
        }
    }
}
