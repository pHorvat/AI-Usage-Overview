using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AIUsageOverview;

internal static class Program
{
    private const uint SEM_FAILCRITICALERRORS = 0x0001;

    [STAThread]
    private static int Main(string[] args)
    {
        // Child processes inherit this mode, so startup failures can return without a modal Windows dialog.
        SetErrorMode(GetErrorMode() | SEM_FAILCRITICALERRORS);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        if (args is ["--render-previews", var directory])
        {
            try { PreviewRenderer.Render(directory); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        var smoke = args is ["--smoke-test", _];
        using var mutex = new Mutex(true, "Local\\CodexUsageNotch-" + WindowsIdentity.GetCurrent().User?.Value + (smoke ? "-smoke" : ""), out var first);
        if (!first) return 0;
        try
        {
            using var context = new NotchApplicationContext(smoke ? args[1] : null);
            var uiFailed = false;
            ThreadExceptionEventHandler handler = async (_, e) =>
            {
                uiFailed = true;
                Diagnostics.Write("ui-error", e.Exception);
                await context.ExitAsync();
            };
            Application.ThreadException += handler;
            try { Application.Run(context); }
            finally { Application.ThreadException -= handler; }
            if (uiFailed) return 1;
            return 0;
        }
        catch (Exception error)
        {
            Diagnostics.Write("application", error);
            if (smoke) File.AppendAllText(args[1], "error=" + error.GetType().Name + "\n" + error.StackTrace + "\n");
            if (!smoke) MessageBox.Show("AI Usage Overview could not start. See diagnostics.log in %LocalAppData%\\AIUsageOverview.",
                "AI Usage Overview", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally { mutex.ReleaseMutex(); }
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetErrorMode();

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);
}
