using System.Runtime.InteropServices;

namespace AIUsageOverview;

internal sealed class MouseClickMonitor : IDisposable
{
    private const int LowLevelMouseHook = 14;
    private readonly HookProcedure _callback;
    private readonly Action<Point> _onClick;
    private IntPtr _hook;

    public MouseClickMonitor(Action<Point> onClick)
    {
        _onClick = onClick;
        _callback = OnMouse;
        _hook = SetWindowsHookEx(LowLevelMouseHook, _callback, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Diagnostics.Write("popup-click-monitor", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
    }

    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        // The native hook structure starts with a screen point. Only button presses are relevant.
        if (code == 0 && message.ToInt32() is 0x0201 or 0x0204 or 0x0207 or 0x020B)
            _onClick(new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, sizeof(int))));
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private delegate IntPtr HookProcedure(int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int type, HookProcedure callback, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? moduleName);
}
