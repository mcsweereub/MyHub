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
        var clock = Stopwatch.StartNew();
        SetState(ModuleState.Starting, "Starting…");
        Touch();
        OpenLog();
        for (int attempt = 1; ; attempt++)
        {
        string step = "reading the manifest";
        try
        {
            var m = ModuleManifest.Load(Entry.Folder);
            if (m.Id != Entry.Id)
                throw new InvalidDataException($"The manifest's id changed from \"{Entry.Id}\" to \"{m.Id}\". Remove the module and add it again.");
            if (!string.Equals(m.Hash, Entry.ApprovedHash, StringComparison.OrdinalIgnoreCase))
            {
                if (!approve(m))
                {
                    Hub("Not started: the manifest changed and the new version wasn't approved.");
                    CloseLog();
                    SetState(ModuleState.Failed, "Not started: its manifest changed and you didn't approve the new version.");
                    return;
                }
                Entry.ApprovedHash = m.Hash;
            }
            Entry.Name = m.Name;
            Entry.Icon = m.Icon;
            Manifest = m;

            step = "choosing a port";
            Port = PickPort(Entry.Port);
            if (Entry.Port != Port)
            {
                Hub(Entry.Port is { } old ? $"Port {old} wasn't free, so using {Port}." : $"Using port {Port}.");
                Entry.Port = Port;
            }
            ConfigService.Save();
            Token = NewToken();

            step = "finding the backend program";
            var exe = ResolveExecutable(m);
            var psi = new ProcessStartInfo(exe)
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
            // Where the module may note its Claude usage (one JSON line per call) for MyHub's usage meter.
            psi.Environment[Claude.ClaudeUsage.EnvVar] = Claude.ClaudeUsage.FileFor(Entry.Id);

            // Never the values: the environment holds the session token.
            Hub($"Program: {exe}");
            Hub($"Command: {m.CommandDisplay}");
            Hub($"Folder:  {m.ProjectFolder}");
            Hub($"Port {Port}, health check {m.HealthPath}, waiting up to {m.StartupTimeoutSeconds} s");
            Hub($"Environment set: {string.Join(", ", m.Env.Keys.Concat(StartedModel != null ? [Claude.ClaudeModels.EnvVar] : []))}");

            step = "starting the backend program";
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => WriteLog(e.Data);
            proc.ErrorDataReceived += (_, e) => WriteLog(e.Data, "err");
            proc.Exited += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => OnExited(proc, gen));
            Hub($"Memory: {MemoryText()}");
            // Off the UI thread: when the PC is short of memory or a virus scanner checks the
            // program, starting it can take minutes, and MyHub must not freeze meanwhile.
            var launch = Stopwatch.StartNew();
            try
            {
                await Task.Run(() =>
                {
                    proc.Start();
                    JobObject.Add(proc);
                });
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new InvalidOperationException($"Windows couldn't start {exe}: {ex.Message}", ex);
            }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            if (gen != _generation) { try { proc.Kill(entireProcessTree: true); } catch { } proc.Dispose(); return; }
            _proc = proc;
            Hub($"Started process {proc.Id}: Windows took {launch.Elapsed.TotalSeconds:0.0} s to launch it" +
                (launch.Elapsed.TotalSeconds >= 10 ? " (very slow: the PC is probably short of memory, or a virus scanner held it up)" : "") +
                "; waiting for it to answer.");

            step = "waiting for the backend to answer";
            await WaitUntilHealthy(m, proc, gen, clock);
            if (gen != _generation) return; // stopped while starting
            Hub($"Ready after {clock.Elapsed.TotalSeconds:0.0} s{(attempt > 1 ? " (second try)" : "")}.");
            ModuleStats.Record(Entry.Id, new StartRecord(DateTime.Now, true, Math.Round(clock.Elapsed.TotalSeconds, 1), null, attempt > 1));
            Touch();
            SetState(ModuleState.Running, "");
            return;
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            Hub($"START FAILED while {step}, after {clock.Elapsed.TotalSeconds:0.0} s: {ex.GetType().Name}: {ex.Message}");
            Hub($"Memory now: {MemoryText()}");
            if (ex is not (InvalidDataException or FileNotFoundException or TimeoutException or InvalidOperationException))
                Hub(ex.ToString());
            // A bad manifest or a missing program won't fix itself; a slow or crashed start often does.
            bool retry = attempt == 1 && ex is not (InvalidDataException or FileNotFoundException);
            KillProcess(closeLog: !retry);
            if (retry)
            {
                var why = ex.Message.Split('\n')[0];
                Hub("Trying once more…");
                SetState(ModuleState.Starting, $"The first try failed ({why}). Trying once more…");
                await Task.Delay(1500);
                if (gen != _generation) return;
                continue;
            }
            ModuleStats.Record(Entry.Id, new StartRecord(DateTime.Now, false, Math.Round(clock.Elapsed.TotalSeconds, 1), ex.Message.Split('\n')[0], attempt > 1));
            SetState(ModuleState.Failed, ex.Message + (attempt > 1 ? "\n\nMyHub tried twice." : "") + "\n\nOpen the log for the full details.");
            Failed?.Invoke(this, ex.Message.Split('\n')[0]);
            return;
        }
        }
    }

    /// <summary>A module failed to start (after its retry) or stopped unexpectedly: (host, short reason).</summary>
    public static event Action<ModuleHost, string>? Failed;

    /// <summary>When the module was last opened, called through Claude, or started.</summary>
    public DateTime LastUsed { get; private set; } = DateTime.Now;

    public void Touch() => LastUsed = DateTime.Now;

    /// <summary>Memory (working set) of the backend and the processes it started, in MB; null when not running.</summary>
    public long? MemoryMb()
    {
        if (_proc is not { } p) return null;
        try
        {
            if (p.HasExited) return null;
            long total = 0;
            foreach (var pid in ProcessTree(p.Id))
            {
                try { using var q = Process.GetProcessById(pid); total += q.WorkingSet64; } catch { }
            }
            return total / (1024 * 1024);
        }
        catch { return null; }
    }

    public void Stop(string reason = "Stopped from MyHub.")
    {
        _generation++;
        if (_proc != null) Hub(reason);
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
        if (State == ModuleState.Running)
        {
            Hub($"The backend exited by itself with code {code}{ExitCodeMeaning(code)}.");
            CloseLog();
            SetState(ModuleState.Failed, $"The backend stopped unexpectedly (exit code {code}{ExitCodeMeaning(code)}).{TailText()}\n\nOpen the log for the full details.");
            Failed?.Invoke(this, $"It stopped unexpectedly (exit code {code}{ExitCodeMeaning(code)}).");
        }
        else CloseLog();
    }

    async Task WaitUntilHealthy(ModuleManifest m, Process proc, int gen, Stopwatch clock)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(3),
            MaxResponseContentBufferSize = 64 * 1024,
        };
        var limit = TimeSpan.FromSeconds(m.StartupTimeoutSeconds);
        var waitStart = clock.Elapsed;
        string last = "", lastLogged = "";
        var nextReport = TimeSpan.FromSeconds(10);
        while (clock.Elapsed - waitStart < limit)
        {
            if (gen != _generation) return;
            if (proc.HasExited)
            {
                int code = SafeExitCode(proc);
                throw new InvalidOperationException(
                    $"The backend exited during startup (exit code {code}{ExitCodeMeaning(code)}) after {clock.Elapsed.TotalSeconds:0} s." +
                    (OutputLines == 0 ? " It printed nothing first." : "") + TailText());
            }
            try
            {
                using var resp = await http.GetAsync(Origin + m.HealthPath);
                var body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode) last = $"{m.HealthPath} answered HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}";
                else
                {
                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;
                    var status = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("status", out var s) ? s.ToString() : null;
                    if (status == "ok")
                    {
                        // Make sure it's our backend answering, not some other program on the port.
                        if (root.TryGetProperty("app", out var app) && app.GetString() != m.Id)
                            throw new InvalidOperationException($"Another program (\"{app.GetString()}\") answered on port {Port}.{PortOwner(proc)}");
                        return;
                    }
                    last = $"{m.HealthPath} answered, but status was {(status == null ? "missing" : $"\"{Short(status)}\"")} instead of \"ok\"";
                }
            }
            catch (HttpRequestException ex) when (ex.InnerException is SocketException se)
            {
                last = se.SocketErrorCode == SocketError.ConnectionRefused
                    ? $"nothing is accepting connections on port {Port} yet"
                    : $"connection failed ({se.SocketErrorCode})";
            }
            catch (HttpRequestException ex) { last = $"request failed: {ex.Message}"; }
            catch (TaskCanceledException) { last = $"{m.HealthPath} didn't answer within 3 s"; }
            catch (JsonException) { last = $"{m.HealthPath} answered with something that isn't JSON"; }

            if (last != lastLogged) { Hub($"Health check: {last}."); lastLogged = last; }
            var waited = clock.Elapsed - waitStart;
            if (waited >= nextReport)
            {
                Hub($"Still waiting after {waited.TotalSeconds:0} s: process {proc.Id} is running, {OutputLines} lines of output so far.");
                nextReport += TimeSpan.FromSeconds(10);
            }
            var progress = $"Waiting for the backend to answer ({waited.TotalSeconds:0} of {m.StartupTimeoutSeconds} s).\nLast check: {last}.";
            if (progress != Message) SetState(ModuleState.Starting, progress);
            await Task.Delay(400);
        }
        throw new TimeoutException(
            $"The backend didn't become ready within {m.StartupTimeoutSeconds} seconds.\nLast check: {last}.{PortOwner(proc)}" +
            (OutputLines == 0 ? "\nIt printed nothing, so it may be stuck before its own code runs (for example installing packages)." : "") +
            LowMemoryHint() + TailText());
    }

    /// <summary>Who is listening on the module's port, to tell "never opened it" from "someone else has it".</summary>
    string PortOwner(Process proc)
    {
        try
        {
            var pids = Widgets.TcpTable.Listeners().Where(l => l.Port == Port).Select(l => l.Pid).Distinct().ToList();
            if (pids.Count == 0) return $"\nNothing is listening on port {Port}: the backend never opened it.";
            var ours = ProcessTree(proc.Id);
            if (pids.Any(ours.Contains)) return $"\nThe backend is listening on port {Port} but its health check isn't answering \"ok\".";
            var names = pids.Select(p => { try { using var o = Process.GetProcessById(p); return $"{o.ProcessName} (PID {p})"; } catch { return $"PID {p}"; } });
            return $"\nPort {Port} is held by another program: {string.Join(", ", names)}. Close it, or remove and re-add the module to get a new port.";
        }
        catch { return ""; }
    }

    /// <summary>The process and its descendants (uv starts python, which may start workers).</summary>
    static HashSet<int> ProcessTree(int root)
    {
        var tree = new HashSet<int> { root };
        try
        {
            var parents = Native.ParentProcessIds();
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var (pid, parent) in parents)
                    if (tree.Contains(parent) && tree.Add(pid)) grew = true;
            }
        }
        catch { }
        return tree;
    }

    static string ExitCodeMeaning(int code) => code switch
    {
        -1073741515 => ", a required DLL is missing",
        -1073741819 => ", it crashed (access violation)",
        -1073741510 => ", it was interrupted (Ctrl+C)",
        -1073740791 => ", it crashed (stack buffer overrun)",
        -1073741571 => ", it crashed (stack overflow)",
        -1 => "",
        1 => ", usually an error printed above",
        2 => ", usually a bad command or missing file",
        _ => "",
    };

    const ulong LowMemoryMb = 1536;

    static (ulong FreeMb, ulong TotalMb, uint Load)? Memory()
    {
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        return Native.GlobalMemoryStatusEx(ref m) ? (m.ullAvailPhys >> 20, m.ullTotalPhys >> 20, m.dwMemoryLoad) : null;
    }

    static string MemoryText() => Memory() is { } m
        ? $"{m.FreeMb:N0} MB free of {m.TotalMb:N0} MB ({m.Load}% used)" +
          (m.FreeMb < LowMemoryMb ? " - low: programs start slowly when Windows is short of memory" : "")
        : "unknown";

    static string LowMemoryHint() => Memory() is { } m && m.FreeMb < LowMemoryMb
        ? $"\nYour PC is low on memory ({m.FreeMb:N0} MB free), which makes programs start slowly. Closing some apps should help."
        : "";

    static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s;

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

    void KillProcess(bool closeLog = true)
    {
        var p = _proc;
        _proc = null;
        if (p != null)
        {
            try { if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(3000); } } catch { }
            p.Dispose();
        }
        if (closeLog) CloseLog();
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

    /// <summary>Lines the backend has printed since this start.</summary>
    int OutputLines { get { lock (_logLock) return _outputLines; } }
    int _outputLines;

    void OpenLog()
    {
        lock (_logLock)
        {
            _tail.Clear();
            _outputLines = 0;
            try { _log?.Dispose(); } catch { }
            try
            {
                Directory.CreateDirectory(ModuleManager.LogDir);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxLogBytes) File.Delete(LogPath);
                _log = new StreamWriter(new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                _log.WriteLine();
                _log.WriteLine($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} starting {Entry.Name} ({Entry.Id}) from {Entry.Folder}");
            }
            catch { _log = null; }
        }
    }

    /// <summary>A line from MyHub itself (not the backend), so the log explains what the hub saw.</summary>
    void Hub(string text)
    {
        lock (_logLock)
        {
            try { _log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [hub] {text}"); } catch { }
        }
    }

    void WriteLog(string? line, string stream = "out")
    {
        if (line == null) return;
        lock (_logLock)
        {
            _outputLines++;
            _tail.Enqueue(line);
            while (_tail.Count > TailLines) _tail.Dequeue();
            try { _log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [{stream}] {line}"); } catch { }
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
