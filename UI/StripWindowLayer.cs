using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AIUsageOverview;

internal static class StripWindowLayer
{
    public const int ExtendedStyle = 0x00080000; // WS_EX_LAYERED
    private const byte UseSourceAlpha = 1; // AC_SRC_ALPHA
    private const uint BlendWithAlpha = 2; // ULW_ALPHA

    public static void Update(IntPtr window, Bitmap frame)
    {
        var source = CreateCompatibleDC(IntPtr.Zero);
        if (source == IntPtr.Zero) throw new Win32Exception();
        var bitmap = IntPtr.Zero;
        try
        {
            bitmap = frame.GetHbitmap(Color.FromArgb(0));
            var previous = SelectObject(source, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) throw new Win32Exception();
            try
            {
                var size = frame.Size;
                var origin = Point.Empty;
                var blend = new BlendFunction { Operation = 0, Flags = 0, Opacity = 255, AlphaFormat = UseSourceAlpha };
                if (!UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size, source, ref origin, 0, ref blend, BlendWithAlpha))
                    throw new Win32Exception();
            }
            finally { SelectObject(source, previous); }
        }
        finally
        {
            DeleteDC(source);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte Operation;
        public byte Flags;
        public byte Opacity;
        public byte AlphaFormat;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr targetDc, IntPtr location, ref Size size,
        IntPtr sourceDc, ref Point sourceLocation, uint colorKey, ref BlendFunction blend, uint flags);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr item);
}
