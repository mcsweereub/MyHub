using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MyHub.Interop;

/// <summary>
/// MyHub's notification-area icon, used to show Windows notifications (balloons appear as toasts on
/// Windows 10/11). Added the first time a notification is shown, removed when MyHub closes.
/// </summary>
public static class TrayIcon
{
    const int Id = 1;
    const int CallbackMessage = 0x8000 + 0x51; // WM_APP + n
    const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    const int NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    const int NIIF_USER = 0x4, NIIF_LARGE_ICON = 0x20, NIIF_NOSOUND = 0x10;
    const int NIN_BALLOONUSERCLICK = 0x405, WM_LBUTTONUP = 0x202, WM_CONTEXTMENU = 0x7B;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern bool Shell_NotifyIconW(int message, ref NOTIFYICONDATAW data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint ExtractIconExW(string file, int index, out IntPtr large, out IntPtr small, uint count);

    static HwndSource? _source;
    static IntPtr _small, _large;
    static bool _added;

    /// <summary>Clicking a notification or the icon.</summary>
    public static event Action? Clicked;

    static NOTIFYICONDATAW Data(int flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _source!.Handle,
        uID = Id,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _small,
        szTip = "MyHub",
        szInfo = "",
        szInfoTitle = "",
    };

    static bool Ensure()
    {
        if (_added) return true;
        if (Application.Current?.MainWindow is not { } w) return false;
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return false;
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(Hook);
        if (_source == null) return false;
        if (_small == IntPtr.Zero && Environment.ProcessPath is { } exe) ExtractIconExW(exe, 0, out _large, out _small, 1);
        var d = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        if (!Shell_NotifyIconW(NIM_ADD, ref d)) return false;
        d.uVersion = 4;
        Shell_NotifyIconW(NIM_SETVERSION, ref d);
        _added = true;
        return true;
    }

    public static void Show(string title, string text)
    {
        if (!Ensure()) return;
        var d = Data(NIF_INFO | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        d.szInfoTitle = Trim(title, 63);
        d.szInfo = Trim(string.IsNullOrWhiteSpace(text) ? " " : text, 255);
        d.dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON | NIIF_NOSOUND;
        d.hBalloonIcon = _large;
        Shell_NotifyIconW(NIM_MODIFY, ref d);
    }

    public static void Remove()
    {
        if (!_added) return;
        var d = Data(0);
        Shell_NotifyIconW(NIM_DELETE, ref d);
        _added = false;
    }

    static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != CallbackMessage) return IntPtr.Zero;
        int ev = (int)(lParam.ToInt64() & 0xFFFF);
        if (ev is NIN_BALLOONUSERCLICK or WM_LBUTTONUP or WM_CONTEXTMENU)
        {
            handled = true;
            Clicked?.Invoke();
        }
        return IntPtr.Zero;
    }
}
