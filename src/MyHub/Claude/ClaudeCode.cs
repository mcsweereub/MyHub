using System.IO;
using System.Text.Json;
using MyHub.Modules;
using MyHub.Services;

namespace MyHub.Claude;

/// <summary>
/// Finds and launches your installed Claude Code (so it uses your own Claude login, not an API key),
/// wired to MyHub's tools through an MCP server entry that points back at this exe.
/// </summary>
public static class ClaudeCode
{
    /// <summary>The claude executable: your setting, then PATH, the native installer, npm, and the VS Code extension.</summary>
    public static string? FindExe()
    {
        var configured = ConfigService.Current.Claude.ExePath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured) && !PathSafety.IsRemote(configured)) return configured;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                foreach (var name in new[] { "claude.exe", "claude.cmd" })
                {
                    var p = Path.Combine(dir.Trim(), name);
                    if (File.Exists(p) && !PathSafety.IsRemote(p)) return p;
                }
            }
            catch { }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var p in new[]
        {
            Path.Combine(home, ".local", "bin", "claude.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd"),
        })
            if (File.Exists(p)) return p;

        // The VS Code extension ships its own claude.exe; take the newest installed version.
        try
        {
            var ext = Path.Combine(home, ".vscode", "extensions");
            var best = Directory.Exists(ext)
                ? Directory.GetDirectories(ext, "anthropic.claude-code-*")
                    .Select(d => (Dir: d, Ver: ParseVersion(Path.GetFileName(d))))
                    .OrderByDescending(x => x.Ver)
                    .Select(x => Path.Combine(x.Dir, "resources", "native-binary", "claude.exe"))
                    .FirstOrDefault(File.Exists)
                : null;
            if (best != null) return best;
        }
        catch { }
        return null;
    }

    static Version ParseVersion(string folderName)
    {
        // anthropic.claude-code-2.1.334-win32-x64
        var parts = folderName.Split('-');
        foreach (var p in parts)
            if (Version.TryParse(p, out var v)) return v;
        return new Version(0, 0);
    }

    public static string WorkingFolder
    {
        get
        {
            var f = ConfigService.Current.Claude.WorkingFolder;
            if (!string.IsNullOrWhiteSpace(f) && Directory.Exists(f) && !PathSafety.IsRemote(f)) return f;
            return Directory.Exists(@"C:\Code") ? @"C:\Code" : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
    }

    static string Dir => Path.Combine(ConfigService.LocalDataDir, "claude");

    /// <summary>MCP config that starts "MyHub.exe --mcp-bridge", which relays to this running MyHub.</summary>
    static string WriteMcpConfig()
    {
        Directory.CreateDirectory(Dir);
        var path = Path.Combine(Dir, "mcp.json");
        var json = JsonSerializer.Serialize(new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["myhub"] = new { command = Environment.ProcessPath ?? "MyHub.exe", args = new[] { "--mcp-bridge" } },
            },
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
        return path;
    }

    const string SystemNote =
        "You are running inside MyHub, the user's personal desktop hub, as its built-in chat. " +
        "The `myhub` MCP tools reach the user's hub modules: their own local apps with HTTP APIs, such as Finigan " +
        "(personal finance from bank statements). Call module_info before using a module to learn what it does and where " +
        "its source is, then module_request to call its API. MyHub starts modules and handles their access tokens for you. " +
        "Before anything that writes data to a module (importing statements, changing categories or budgets), show the user " +
        "what you will send and wait for their go-ahead. Financial documents are private: only ever send them to the user's " +
        "own local modules through these tools. If a module only accepts CSV or OFX and the user gives a PDF statement, read " +
        "the PDF and convert the transactions to CSV yourself, then check the import preview with the user. " +
        "Use open_in_hub to show the user the result in MyHub.";

    /// <summary>
    /// Environment changes for the chat's Claude Code: removes variables inherited from another Claude Code
    /// or VS Code session (if MyHub was started from one). Left in, they make the chat run as that
    /// session's child: it doesn't save its own setup and asks the first-run questions every time.
    /// ANTHROPIC_API_KEY is removed too, so the chat always uses your Claude account login.
    /// </summary>
    public static Dictionary<string, string?> CleanEnvironment()
    {
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            var k = (string)e.Key;
            if (k.Equals("CLAUDECODE", StringComparison.OrdinalIgnoreCase) || k.Equals("CLAUDE_PID", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("CLAUDE_CODE_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("CLAUDE_AGENT_SDK", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("VSCODE_", StringComparison.OrdinalIgnoreCase) || k.Equals("MCP_CONNECTION_NONBLOCKING", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase) || k.Equals("TERM_PROGRAM_VERSION", StringComparison.OrdinalIgnoreCase))
                env[k] = null;
        }
        return env;
    }

    /// <summary>Whether Claude Code has a saved conversation for this folder (~/.claude/projects/&lt;folder&gt;/*.jsonl).</summary>
    static bool HasConversation(string folder)
    {
        try
        {
            var configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrWhiteSpace(configDir))
                configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            // Claude Code names the folder after the path with every non-alphanumeric character as '-'.
            var name = new string(Path.GetFullPath(folder).TrimEnd('\\').Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());
            var dir = Path.Combine(configDir, "projects", name);
            return Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.jsonl").Any();
        }
        catch { return false; }
    }

    /// <summary>Executable and arguments for a chat session.</summary>
    public static (string Exe, List<string> Args)? BuildLaunch(bool continueLast, string? model = null)
    {
        if (FindExe() is not { } exe) return null;
        // No --add-dir for module folders: Claude Code asks to trust each one again on every start.
        // module_info tells Claude where a module's source is, and it asks before reading there.
        var args = new List<string> { "--mcp-config", WriteMcpConfig(), "--append-system-prompt", SystemNote };
        if (ClaudeModels.IsValid(model)) { args.Add("--model"); args.Add(model!); }
        // --continue with nothing to continue makes Claude Code exit with an error.
        if (continueLast && HasConversation(WorkingFolder)) args.Add("--continue");

        // .cmd shims (npm installs) need cmd.exe to run.
        if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            args.InsertRange(0, new[] { "/d", "/s", "/c", exe });
            exe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        }
        return (exe, args);
    }
}
