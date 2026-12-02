using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MyHub.Interop;

/// <summary>
/// A Windows job object that MyHub holds open for its whole life. Module backends are put in it, so
/// Windows kills them (and their child processes) when MyHub exits, even if MyHub crashes.
/// BREAKAWAY_OK lets a backend deliberately start a fully independent process if it needs to.
/// </summary>
internal static class JobObject
{
    static readonly IntPtr Handle = Create();

    static IntPtr Create()
    {
        try
        {
            var h = Native.CreateJobObject(IntPtr.Zero, null);
            if (h == IntPtr.Zero) return IntPtr.Zero;
            var info = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = Native.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | Native.JOB_OBJECT_LIMIT_BREAKAWAY_OK;
            Native.SetInformationJobObject(h, Native.JobObjectExtendedLimitInformation, ref info, Marshal.SizeOf(info));
            return h; // intentionally never closed: the OS closes it when MyHub's process ends
        }
        catch { return IntPtr.Zero; }
    }

    public static bool Add(Process p)
    {
        try { return Handle != IntPtr.Zero && Native.AssignProcessToJobObject(Handle, p.Handle); }
        catch { return false; }
    }
}
