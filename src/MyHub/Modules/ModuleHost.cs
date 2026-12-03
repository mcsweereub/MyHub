using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using MyHub.Interop;
using MyHub.Models;
using MyHub.Services;

namespace MyHub.Modules;

public enum ModuleState { Stopped, Starting, Running, Failed }

/// <summary>
/// Runs one module's backend following hub contract v1: a stable loopback port, a fresh random
/// session token per start (passed in the environment, never on the command line), a health check
/// before the UI is shown, and the whole process tree stopped when the module or MyHub stops.
/// </summary>
public sealed class ModuleHost
{
    const int TailLines = 40;
    const long MaxLogBytes = 2 * 1024 * 1024;

    public ModuleEntry Entry { get; }
    public ModuleManifest? Manifest { get; private set; }
    public ModuleState State { get; private set; } = ModuleState.Stopped;
    public string Message { get; private set; } = "";
    public int Port { get; private set; }
    /// <summary>The Claude model passed to the running backend (HUB_CLAUDE_MODEL), or null.</summary>
    public string? StartedModel { get; private set; }

    /// <summary>The current session token. Only ever kept in memory.</summary>
    public string Token { get; private set; } = "";

    public event Action? StateChanged;

    Process? _proc;
    StreamWriter? _log;
    readonly object _logLock = new();
    readonly Queue<string> _tail = new();
    int _generation;

    public ModuleHost(ModuleEntry entry) => Entry = entry;

    public string Origin => $"http://127.0.0.1:{Port}";
    public string LogPath => Path.Combine(ModuleManager.LogDir, Entry.Id + ".log");

    /// <summary>The page to show: the token is only ever placed in the URL fragment (validated in the manifest).</summary>
    public Uri? PageUri => State == ModuleState.Running && Manifest != null
        ? new Uri(Origin + Manifest.UiPath.Replace("{token}", Token).Replace("{port}", Port.ToString()))
        : null;

    public bool IsOwnOrigin(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1" && uri.Port == Port && Port > 0;

    /// <param name="approve">Asked when the manifest differs from the one the user approved.</param>
    public async Task StartAsync(Func<ModuleManifest, bool> approve)
    {
        if (State is ModuleState.Starting or ModuleState.Running) return;
        int gen = ++_generation;
        SetState(ModuleState.Starting, "Starting…");
        try
        {
            var m = ModuleManifest.Load(Entry.Folder);
            if (m.Id != Entry.Id)
                throw new InvalidDataException($"The manifest's id changed from \"{Entry.Id}\" to \"{m.Id}\". Remove the module and add it again.");
            if (!string.Equals(m.Hash, Entry.ApprovedHash, StringComparison.OrdinalIgnoreCase))
            {
                if (!approve(m))
                {
                    SetState(ModuleState.Failed, "Not started: its manifest changed and you didn't approve the new version.");
                    return;
                }
                Entry.ApprovedHash = m.Hash;
            }
            Entry.Name = m.Name;
            Entry.Icon = m.Icon;
            Manifest = m;

            Port = PickPort(Entry.Port);
            if (Entry.Port != Port) Entry.Port = Port;
            ConfigService.Save();
            Token = NewToken();

            var psi = new ProcessStartInfo(ResolveExecutable(m))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = m.ProjectFolder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            // ArgumentList quotes each part: no shell, no command-line injection.
            foreach (var a in m.Command.Skip(1)) psi.ArgumentList.Add(Fill(a));
            foreach (var k in new[] { "HUB_TOKEN", "HUB_ORIGIN", "HUB_PORT" }) psi.Environment.Remove(k);
            foreach (var (k, v) in m.Env) psi.Environment[k] = Fill(v, allowToken: true);
            // The Claude model you gave this module in MyHub, for its own AI features (absent = its own setting).
            StartedModel = Claude.ClaudeModels.ForModule(Entry.Id);
            psi.Environment.Remove(Claude.ClaudeModels.EnvVar);
            if (StartedModel != null) psi.Environment[Claude.ClaudeModels.EnvVar] = StartedModel;
            psi.Environment.TryAdd("PYTHONUNBUFFERED", "1");

            OpenLog(m);
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => WriteLog(e.Data);
            proc.ErrorDataReceived += (_, e) => WriteLog(e.Data);
            proc.Exited += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => OnExited(proc, gen));
            proc.Start();
            JobObject.Add(proc);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _proc = proc;

            await WaitUntilHealthy(m, proc, gen);
            if (gen != _generation) return; // stopped while starting
            SetState(ModuleState.Running, "");
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            KillProcess();
            SetState(ModuleState.Failed, ex.Message);
        }
    }

    public void Stop()
    {
        _generation++;
        KillProcess();
        Token = "";
        SetState(ModuleState.Stopped, "");
    }

    public async Task RestartAsync(Func<ModuleManifest, bool> approve)
    {
        Stop();
        await StartAsync(approve);
    }

    void OnExited(Process proc, int gen)
    {
        if (proc != _proc || gen != _generation) return;
        int code = SafeExitCode(proc);
        CloseLog();
        if (State == ModuleState.Running)
            SetState(ModuleState.Failed, $"The backend stopped unexpectedly (exit code {code}).{TailText()}");
    }

    async Task WaitUntilHealthy(ModuleManifest m, Process proc, int gen)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(3),
            MaxResponseContentBufferSize = 64 * 1024,
        };
        var deadline = DateTime.UtcNow.AddSeconds(m.StartupTimeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            if (gen != _generation) return;
            if (proc.HasExited)
                throw new InvalidOperationException($"The backend exited during startup (exit code {SafeExitCode(proc)}).{TailText()}");
            try
            {
                using var resp = await http.GetAsync(Origin + m.HealthPath);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    var root = doc.RootElement;
                    if (root.TryGetProperty("status", out var s) && s.GetString() == "ok")
                    {
                        // Make sure it's our backend answering, not some other program on the port.
                        if (root.TryGetProperty("app", out var app) && app.GetString() != m.Id)
                            throw new InvalidOperationException($"Another program (\"{app.GetString()}\") answered on port {Port}.");
                        return;
                    }
                }
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            catch (JsonException) { }
            await Task.Delay(400);
        }
        throw new TimeoutException($"The backend didn't become ready within {m.StartupTimeoutSeconds} seconds.{TailText()}");
    }

    string Fill(string s, bool allowToken = false)
    {
        s = s.Replace("{port}", Port.ToString())
             // The module's page is served by its own backend (same origin), so no extra origin is allowed.
             .Replace("{origin}", "");
        return allowToken ? s.Replace("{token}", Token) : s;
    }

    static string ResolveExecutable(ModuleManifest m)
    {
        var cmd = m.Command[0];
        if (m.Kind == "python-uv")
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return PathUtil.Resolve("uv.exe")
                   ?? new[] { Path.Combine(home, ".local", "bin", "uv.exe"), Path.Combine(home, ".cargo", "bin", "uv.exe") }.FirstOrDefault(File.Exists)
                   ?? throw new FileNotFoundException("uv isn't installed. Get it from https://docs.astral.sh/uv/ and try again.");
        }

        if (cmd.Contains('\\') || cmd.Contains('/'))
        {
            // A path in the manifest must point inside the module's own folder.
            var full = Path.GetFullPath(Path.Combine(m.ProjectFolder, cmd));
            var root = m.ModuleFolder.TrimEnd('\\') + "\\";
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The backend program must be inside the module's folder.");
            return File.Exists(full) ? full : throw new FileNotFoundException($"The backend program {full} doesn't exist.");
        }
        return PathUtil.Resolve(cmd) ?? throw new FileNotFoundException($"Couldn't find \"{cmd}\" on this computer.");
    }

    static int PickPort(int? preferred)
    {
        var taken = ModuleManager.PortsInUse();
        if (preferred is >= 1024 and <= 65535 && !taken.Contains(preferred.Value) && IsFree(preferred.Value))
            return preferred.Value;
        for (int i = 0; i < 20; i++)
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            if (!taken.Contains(p)) return p;
        }
        throw new InvalidOperationException("Couldn't find a free port.");
    }

    static bool IsFree(int port)
    {
        try
        {
            var l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch (SocketException) { return false; }
    }

    static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    void KillProcess()
    {
        var p = _proc;
        _proc = null;
        if (p != null)
        {
            try { if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(3000); } } catch { }
            p.Dispose();
        }
        CloseLog();
    }

    static int SafeExitCode(Process p)
    {
        try { return p.ExitCode; } catch { return -1; }
    }

    void SetState(ModuleState s, string message)
    {
        State = s;
        Message = message;
        StateChanged?.Invoke();
    }

    // ---------- log ----------

    void OpenLog(ModuleManifest m)
    {
        lock (_logLock)
        {
            _tail.Clear();
            try
            {
                Directory.CreateDirectory(ModuleManager.LogDir);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxLogBytes) File.Delete(LogPath);
                _log = new StreamWriter(new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                _log.WriteLine($"==== {DateTime.Now:u} starting {m.Name}: {m.CommandDisplay} (port {Port}, folder {m.ProjectFolder})");
            }
            catch { _log = null; }
        }
    }

    void WriteLog(string? line)
    {
        if (line == null) return;
        lock (_logLock)
        {
            _tail.Enqueue(line);
            while (_tail.Count > TailLines) _tail.Dequeue();
            try { _log?.WriteLine(line); } catch { }
        }
    }

    void CloseLog()
    {
        lock (_logLock)
        {
            try { _log?.Dispose(); } catch { }
            _log = null;
        }
    }

    string TailText()
    {
        lock (_logLock)
        {
            var last = _tail.Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(6).ToList();
            return last.Count == 0 ? "" : "\n\nLast output:\n" + string.Join("\n", last);
        }
    }
}
