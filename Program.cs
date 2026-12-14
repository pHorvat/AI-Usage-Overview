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
        if (args is ["--apply-update", var executable, var staged, var pid, var sha256])
        {
            if (!ReleaseUpdater.IsUpdateHelper() || !int.TryParse(pid, out var oldPid) || oldPid <= 0) return 1;
            return ReleaseUpdater.Apply(executable, staged, oldPid, sha256);
        }
        if (args is ["--render-previews", var directory])
        {
            try { PreviewRenderer.Render(directory); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        EventWaitHandle? ready = null;
        if (args is ["--update-ready", var updateId] &&
            (!Guid.TryParseExact(updateId, "N", out _) || !EventWaitHandle.TryOpenExisting(ReleaseUpdater.ReadyEventName(updateId), out ready)))
            return 1;
        using var updateReady = ready;
        var smoke = args is ["--smoke-test", _];
        using var identity = WindowsIdentity.GetCurrent();
        var instanceName = "Local\\AIUsageOverview-" + identity.User?.Value + (smoke ? "-smoke" : "");
        using var mutex = new Mutex(true, instanceName, out var first);
        if (!first)
        {
            if (updateReady is not null) return 1;
            if (smoke) return 0;
            // Don't keep the old instance's lock alive while displaying a notice.
            mutex.Dispose();
            if (!InstanceActivation.TryShow(instanceName))
                MessageBox.Show("AI Usage Overview is already running but didn't respond. Check the tray near the clock. " +
                    "To switch builds, exit the running copy from its tray menu, then open this one again.",
                    "AI Usage Overview", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        try
        {
            using var context = new UsageApplicationContext(smoke ? args[1] : null);
            if (args is ["--show-claude"]) context.ConfigureClaude();
            using var activation = smoke ? null : new InstanceActivation(instanceName, context.RequestActivation);
            var uiFailed = false;
            ThreadExceptionEventHandler handler = async (_, e) =>
            {
                uiFailed = true;
                Diagnostics.Write("ui-error", e.Exception);
                await context.ExitAsync();
            };
            EventHandler? signalReady = null;
            if (updateReady is not null)
            {
                signalReady = (_, _) =>
                {
                    Application.Idle -= signalReady;
                    if (!uiFailed) updateReady.Set();
                };
                Application.Idle += signalReady;
            }
            Application.ThreadException += handler;
            try { Application.Run(context); }
            finally
            {
                Application.Idle -= signalReady;
                Application.ThreadException -= handler;
            }
            if (uiFailed) return 1;
            return 0;
        }
        catch (Exception error)
        {
            Diagnostics.Write("application", error);
            if (smoke) File.AppendAllText(args[1], "error=" + error.GetType().Name + "\n" + error.StackTrace + "\n");
            if (!smoke && updateReady is null) MessageBox.Show("AI Usage Overview could not start. See diagnostics.log in %LocalAppData%\\AIUsageOverview.",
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
