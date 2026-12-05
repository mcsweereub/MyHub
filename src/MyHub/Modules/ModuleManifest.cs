using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MyHub.Services;

namespace MyHub.Modules;

/// <summary>
/// A hub module's manifest.json (hub contract v1), parsed and validated.
/// The manifest decides what program MyHub runs, so anything unexpected is rejected rather than guessed.
/// </summary>
public sealed partial class ModuleManifest
{
    public const string FileName = "manifest.json";
    const int MaxBytes = 64 * 1024;

    /// <summary>Backend kinds that start a local program. ("url" from the contract is not supported yet.)</summary>
    static readonly string[] CommandKinds = { "python-uv", "dotnet", "exe" };

    /// <summary>Environment variables a manifest may not override.</summary>
    static readonly HashSet<string> ProtectedEnv = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATH", "PATHEXT", "COMSPEC", "SYSTEMROOT", "WINDIR", "TEMP", "TMP", "USERPROFILE",
        "APPDATA", "LOCALAPPDATA", "PROGRAMDATA", "PROGRAMFILES", "SYSTEMDRIVE",
    };

    public string Id { get; private init; } = "";
    public string Name { get; private init; } = "";
    public string Description { get; private init; } = "";
    public string Icon { get; private init; } = "";
    public string Kind { get; private init; } = "";
    public string ModuleFolder { get; private init; } = "";
    public string ProjectFolder { get; private init; } = "";
    public IReadOnlyList<string> Command { get; private init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, string> Env { get; private init; } = new Dictionary<string, string>();
    public string HealthPath { get; private init; } = "/health";
    public const int MinStartupSeconds = 60;
    public int StartupTimeoutSeconds { get; private init; } = MinStartupSeconds;
    public string UiPath { get; private init; } = "/";
    /// <summary>x-notifications.path: where MyHub reads the module's alerts, or null.</summary>
    public string? NotificationsPath { get; private init; }
    public string Hash { get; private init; } = "";

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")] private static partial Regex IdRegex();
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,63}$")] private static partial Regex EnvKeyRegex();
    [GeneratedRegex(@"^/[A-Za-z0-9/_\-.]*$")] private static partial Regex HealthRegex();

    /// <summary>Reads and validates the manifest in <paramref name="folder"/>. Throws InvalidDataException with a readable message.</summary>
    public static ModuleManifest Load(string folder)
    {
        folder = Path.GetFullPath(folder);
        if (PathSafety.IsRemote(folder)) throw new InvalidDataException("Modules must be in a folder on this computer, not a network share.");
        var file = Path.Combine(folder, FileName);
        if (!File.Exists(file)) throw new InvalidDataException($"There's no {FileName} in {folder}.");
        if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException($"{FileName} is too large.");

        var bytes = File.ReadAllBytes(file);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, MaxDepth = 16 });
        var root = doc.RootElement;

        if (Int(root, "manifestVersion") != 1) throw new InvalidDataException("Only manifestVersion 1 is supported.");

        var id = Str(root, "id");
        if (!IdRegex().IsMatch(id)) throw new InvalidDataException("The manifest's id must be lower-case letters, digits and dashes.");
        var name = Str(root, "name").Trim();
        if (name.Length is 0 or > 60) throw new InvalidDataException("The manifest needs a name (up to 60 characters).");

        var backend = Obj(root, "backend");
        var kind = Str(backend, "kind");
        if (!CommandKinds.Contains(kind))
            throw new InvalidDataException($"Backend kind \"{kind}\" isn't supported yet (supported: {string.Join(", ", CommandKinds)}).");

        // The project folder must stay inside the module folder.
        var project = Path.GetFullPath(Path.Combine(folder, Opt(backend, "project") ?? "."));
        if (!IsInside(project, folder)) throw new InvalidDataException("backend.project must be inside the module's folder.");
        if (!Directory.Exists(project)) throw new InvalidDataException($"The backend folder {project} doesn't exist.");

        if (!backend.TryGetProperty("command", out var cmdEl) || cmdEl.ValueKind != JsonValueKind.Array || cmdEl.GetArrayLength() is 0 or > 32)
            throw new InvalidDataException("backend.command must be a list of 1 to 32 strings.");
        var command = new List<string>();
        foreach (var part in cmdEl.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.String) throw new InvalidDataException("backend.command must only contain strings.");
            var s = part.GetString()!;
            if (s.Length > 512 || s.Contains('\0')) throw new InvalidDataException("A backend.command entry is invalid.");
            // The token goes in the environment only, never on a command line other processes can read.
            if (s.Contains("{token}")) throw new InvalidDataException("backend.command must not contain {token}; pass it through env.");
            command.Add(s);
        }
        if (kind == "python-uv" && !command[0].Equals("uv", StringComparison.OrdinalIgnoreCase) && !command[0].Equals("uv.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A python-uv backend's command must start with \"uv\".");

        var env = new Dictionary<string, string>();
        if (backend.TryGetProperty("env", out var envEl))
        {
            if (envEl.ValueKind != JsonValueKind.Object) throw new InvalidDataException("backend.env must be an object.");
            foreach (var p in envEl.EnumerateObject())
            {
                if (!EnvKeyRegex().IsMatch(p.Name) || ProtectedEnv.Contains(p.Name))
                    throw new InvalidDataException($"backend.env can't set \"{p.Name}\".");
                if (p.Value.ValueKind != JsonValueKind.String || p.Value.GetString()!.Length > 1024)
                    throw new InvalidDataException($"backend.env.{p.Name} must be a short string.");
                env[p.Name] = p.Value.GetString()!;
            }
        }

        var health = Opt(backend, "health") ?? "/health";
        if (!HealthRegex().IsMatch(health) || health.Contains("//") || health.Contains(".."))
            throw new InvalidDataException("backend.health must be a simple path like /health.");

        // Every module gets at least a minute: first starts (package installs, cold caches) can be slow.
        int timeout = backend.TryGetProperty("startupTimeoutSeconds", out var t) && t.TryGetInt32(out var tv) ? tv : MinStartupSeconds;
        timeout = Math.Clamp(timeout, MinStartupSeconds, 180);

        // Only the iframe (web page) UI can be shown in a desktop app; ES modules need a web hub.
        var ui = Obj(root, "ui");
        if (!ui.TryGetProperty("iframe", out var iframe) || iframe.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("MyHub shows modules as web pages, so the manifest needs ui.iframe.");
        var uiPath = Opt(iframe, "path") ?? "/";
        if (!uiPath.StartsWith('/') || uiPath.StartsWith("//") || uiPath.Contains('\\'))
            throw new InvalidDataException("ui.iframe.path must be a path on the backend, starting with /.");
        int hashPos = uiPath.IndexOf('#');
        int tokenPos = uiPath.IndexOf("{token}", StringComparison.Ordinal);
        // The token may only travel in the URL fragment, which browsers never send to a server.
        if (tokenPos >= 0 && (hashPos < 0 || tokenPos < hashPos))
            throw new InvalidDataException("ui.iframe.path may only use {token} after the #.");

        // Optional extension: an API path MyHub polls for the module's alerts (?after=<last id>). Ignored if it looks wrong.
        string? notifications = null;
        if (root.TryGetProperty("x-notifications", out var xn) && xn.ValueKind == JsonValueKind.Object && Opt(xn, "path") is { } np &&
            np.StartsWith("/api/", StringComparison.Ordinal) && HealthRegex().IsMatch(np) && !np.Contains("..") && np.Length <= 200)
            notifications = np;

        var description = (Opt(root, "description") ?? "").Trim();
        if (description.Length > 200) description = description[..200];

        return new ModuleManifest
        {
            Id = id,
            Name = name,
            Description = description,
            Icon = Opt(root, "icon") ?? "",
            Kind = kind,
            ModuleFolder = folder,
            ProjectFolder = project,
            Command = command,
            Env = env,
            HealthPath = health,
            StartupTimeoutSeconds = timeout,
            UiPath = uiPath,
            NotificationsPath = notifications,
            Hash = hash,
        };
    }

    /// <summary>The command line as the user will see it in the approval prompt.</summary>
    public string CommandDisplay => string.Join(" ", Command.Select(c => c.Contains(' ') ? $"\"{c}\"" : c));

    static bool IsInside(string path, string folder)
    {
        var f = folder.TrimEnd('\\') + "\\";
        return path.Equals(folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || path.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    static JsonElement Obj(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : throw new InvalidDataException($"The manifest is missing \"{name}\".");

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : throw new InvalidDataException($"The manifest is missing \"{name}\".");

    static string? Opt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : null;
}
