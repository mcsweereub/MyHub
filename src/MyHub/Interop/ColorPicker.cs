using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MyHub.Interop;

/// <summary>The native Windows colour dialog.</summary>
public static class ColorPicker
{
    static readonly int[] Custom = new int[16];

    public static Color? Pick(Window? owner, Color initial)
    {
        IntPtr custom = Marshal.AllocHGlobal(16 * 4);
        try
        {
            Marshal.Copy(Custom, 0, custom, 16);
            var cc = new Native.CHOOSECOLOR
            {
                lStructSize = Marshal.SizeOf<Native.CHOOSECOLOR>(),
                hwndOwner = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero,
                rgbResult = initial.R | (initial.G << 8) | (initial.B << 16),
                lpCustColors = custom,
                Flags = 0x1 | 0x2 | 0x100, // RGBINIT | FULLOPEN | ANYCOLOR
            };
            if (!Native.ChooseColor(ref cc)) return null;
            Marshal.Copy(custom, Custom, 0, 16);
            int v = cc.rgbResult;
            return Color.FromRgb((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));
        }
        finally { Marshal.FreeHGlobal(custom); }
    }
}
