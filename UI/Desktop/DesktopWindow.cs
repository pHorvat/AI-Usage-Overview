using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using IWin32Window = System.Windows.Forms.IWin32Window;

namespace AIUsageOverview;

internal static class DesktopWindow
{
    private const int ExtendedStyle = -20;
    private const int NoActivate = 0x08000000;
    private const uint NoSize = 0x0001;
    private const uint KeepZOrderAndFocus = 0x0014;

    public static IntPtr Handle(Window window) => new WindowInteropHelper(window).EnsureHandle();

    public static bool IsDesktopForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        var shell = GetShellWindow();
        if (foreground == shell || foreground == GetDesktopWindow()) return true;
        if (shell == IntPtr.Zero) return false;

        // Explorer can give focus to a separate desktop host after Show Desktop.
        GetWindowThreadProcessId(shell, out var shellProcess);
        GetWindowThreadProcessId(foreground, out var foregroundProcess);
        if (foregroundProcess == 0 || foregroundProcess != shellProcess) return false;
        var name = new StringBuilder(32);
        return GetClassName(foreground, name, name.Capacity) != 0 && name.ToString() is "Progman" or "WorkerW";
    }

    public static IWin32Window? Owner(Window? window) =>
        window is null ? null : new HandleOwner(Handle(window));

    public static void Move(Window window, System.Drawing.Point point) =>
        SetWindowPos(Handle(window), IntPtr.Zero, point.X, point.Y, 0, 0, NoSize | KeepZOrderAndFocus);

    public static void SetBounds(Window window, Rectangle bounds)
    {
        if (Bounds(window) == bounds) return;
        SetWindowPos(Handle(window), IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, KeepZOrderAndFocus);
    }

    public static void SetPassive(Window window, bool passive)
    {
        var handle = Handle(window);
        var style = GetWindowLong(handle, ExtendedStyle);
        var target = passive ? style | NoActivate : style & ~NoActivate;
        if (target != style) SetWindowLong(handle, ExtendedStyle, target);
    }

    public static double Scale(Window window) => Math.Max(96, GetDpiForWindow(Handle(window))) / 96d;

    public static Rectangle Bounds(Window window)
    {
        return GetWindowRect(Handle(window), out var rect)
            ? Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)
            : Rectangle.Empty;
    }

    private sealed record HandleOwner(IntPtr Handle) : IWin32Window;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int maximum);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}
