using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MyHub.Interop;

/// <summary>
/// Runs a console program inside a Windows pseudo console (ConPTY), the mechanism Windows Terminal
/// and VS Code use: the program sees a real interactive terminal, and we get its VT output as text
/// and send keystrokes back. The process is added to MyHub's job object, so it ends with MyHub.
/// </summary>
public sealed class PseudoConsole : IDisposable
{
    IntPtr _hpc;
    SafeFileHandle? _inWrite, _outRead;
    FileStream? _input;
    IntPtr _process, _thread;
    readonly object _gate = new();
    bool _disposed;

    /// <summary>Decoded output text (UTF-8, split sequences handled). Raised on a background thread.</summary>
    public event Action<string>? Output;
    /// <summary>Raised once when the program exits (background thread), with its exit code.</summary>
    public event Action<int>? Exited;

    public int ProcessId { get; private set; }

    public static PseudoConsole Start(string exe, IReadOnlyList<string> args, string workingDir,
                                      IDictionary<string, string?> envChanges, short cols, short rows)
    {
        var pc = new PseudoConsole();
        pc.Launch(exe, args, workingDir, envChanges, cols, rows);
        return pc;
    }

    void Launch(string exe, IReadOnlyList<string> args, string workingDir, IDictionary<string, string?> envChanges, short cols, short rows)
    {
        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        if (!CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        _inWrite = inWrite;
        _outRead = outRead;

        int hr = CreatePseudoConsole(new COORD { X = cols, Y = rows }, inRead, outWrite, 0, out _hpc);
        // ConPTY duplicated these; our copies would keep the pipes open after the program exits.
        inRead.Dispose();
        outWrite.Dispose();
        if (hr != 0) throw new Win32Exception(hr, "Couldn't create a pseudo console.");

        var si = new STARTUPINFOEX();
        si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
        IntPtr size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        si.lpAttributeList = Marshal.AllocHGlobal(size);
        try
        {
            if (!InitializeProcThreadAttributeList(si.lpAttributeList, 1, 0, ref size)) throw new Win32Exception();
            if (!UpdateProcThreadAttribute(si.lpAttributeList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, _hpc,
                    (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();

            var cmd = new StringBuilder(Quote(exe));
            foreach (var a in args) cmd.Append(' ').Append(Quote(a));
            var env = BuildEnvironment(envChanges);
            var envPtr = Marshal.StringToHGlobalUni(env);
            try
            {
                if (!CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false,
                        EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT, envPtr, workingDir, ref si, out var pi))
                    throw new Win32Exception();
                _process = pi.hProcess;
                _thread = pi.hThread;
                ProcessId = pi.dwProcessId;
            }
            finally { Marshal.FreeHGlobal(envPtr); }
        }
        finally
        {
            DeleteProcThreadAttributeList(si.lpAttributeList);
            Marshal.FreeHGlobal(si.lpAttributeList);
        }

        try { JobObject.Add(System.Diagnostics.Process.GetProcessById(ProcessId)); } catch { }

        _input = new FileStream(_inWrite, FileAccess.Write, 1);
        new Thread(ReadLoop) { IsBackground = true, Name = "PTY output" }.Start();
        new Thread(WaitLoop) { IsBackground = true, Name = "PTY wait" }.Start();
    }

    void ReadLoop()
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[16 * 1024];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        try
        {
            using var fs = new FileStream(_outRead!, FileAccess.Read, 1);
            int n;
            while ((n = fs.Read(bytes, 0, bytes.Length)) > 0)
            {
                int c = decoder.GetChars(bytes, 0, n, chars, 0);
                if (c > 0) Output?.Invoke(new string(chars, 0, c));
            }
        }
        catch { /* pipe closed */ }
    }

    void WaitLoop()
    {
        WaitForSingleObject(_process, uint.MaxValue);
        GetExitCodeProcess(_process, out var code);
        lock (_gate)
        {
            // Closing the pseudo console flushes and ends the output pipe so ReadLoop finishes.
            if (_hpc != IntPtr.Zero) { ClosePseudoConsole(_hpc); _hpc = IntPtr.Zero; }
            // This thread owns the process handle: nothing else closes it.
            CloseHandle(_process);
            _process = IntPtr.Zero;
            if (_thread != IntPtr.Zero) { CloseHandle(_thread); _thread = IntPtr.Zero; }
        }
        Exited?.Invoke((int)code);
    }

    public void Write(string text)
    {
        if (_disposed || _input == null) return;
        var b = Encoding.UTF8.GetBytes(text);
        try { lock (_gate) { _input.Write(b, 0, b.Length); _input.Flush(); } }
        catch { /* program exited */ }
    }

    public void Resize(short cols, short rows)
    {
        lock (_gate) { if (_hpc != IntPtr.Zero && cols > 0 && rows > 0) ResizePseudoConsole(_hpc, new COORD { X = cols, Y = rows }); }
    }

    public void Kill()
    {
        lock (_gate) { if (_process != IntPtr.Zero) TerminateProcess(_process, 1); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Kill();
        lock (_gate) { if (_hpc != IntPtr.Zero) { ClosePseudoConsole(_hpc); _hpc = IntPtr.Zero; } }
        try { _input?.Dispose(); } catch { }
    }

    static string BuildEnvironment(IDictionary<string, string?> changes)
    {
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            env[(string)e.Key] = (string?)e.Value ?? "";
        foreach (var (k, v) in changes)
        {
            if (v == null) env.Remove(k); else env[k] = v;
        }
        var sb = new StringBuilder();
        foreach (var (k, v) in env) sb.Append(k).Append('=').Append(v).Append('\0');
        sb.Append('\0');
        return sb.ToString();
    }

    /// <summary>Command-line quoting per the MSVC rules (backslashes before quotes doubled).</summary>
    static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
        var sb = new StringBuilder("\"");
        int bs = 0;
        foreach (char ch in arg)
        {
            if (ch == '\\') { bs++; continue; }
            if (ch == '"') { sb.Append('\\', bs * 2 + 1).Append('"'); bs = 0; continue; }
            sb.Append('\\', bs).Append(ch); bs = 0;
        }
        sb.Append('\\', bs * 2).Append('"');
        return sb.ToString();
    }

    // ------------------------------------------------------------ native

    const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
    const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

    [StructLayout(LayoutKind.Sequential)] struct COORD { public short X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)] struct STARTUPINFOEX { public STARTUPINFO StartupInfo; public IntPtr lpAttributeList; }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attrs, int size);
    [DllImport("kernel32.dll")]
    static extern int CreatePseudoConsole(COORD size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr hpc);
    [DllImport("kernel32.dll")]
    static extern int ResizePseudoConsole(IntPtr hpc, COORD size);
    [DllImport("kernel32.dll")]
    static extern void ClosePseudoConsole(IntPtr hpc);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attr, IntPtr value, IntPtr size, IntPtr prev, IntPtr retSize);
    [DllImport("kernel32.dll")]
    static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string? app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
                                     IntPtr env, string? cwd, ref STARTUPINFOEX si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")]
    static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")]
    static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);
}
