namespace AIUsageOverview;

// The mutex decides who runs. These events only carry a request to show the UI
// and a reply once the UI thread has handled it. No command line is forwarded.
internal sealed class InstanceActivation : IDisposable
{
    private readonly EventWaitHandle _request;
    private readonly EventWaitHandle _shown;
    private readonly RegisteredWaitHandle _listener;

    public InstanceActivation(string name, Action<Action> show)
    {
        _request = new(false, EventResetMode.AutoReset, name + "-show");
        _shown = new(false, EventResetMode.ManualReset, name + "-shown");
        _listener = ThreadPool.RegisterWaitForSingleObject(_request, (_, _) => show(Acknowledge),
            null, Timeout.Infinite, executeOnlyOnce: false);
    }

    private void Acknowledge()
    {
        try { _shown.Set(); }
        catch (ObjectDisposedException) { } // Shutdown won the race with a queued request.
    }

    public static bool TryShow(string name, int timeoutMs = 3000)
    {
        // A second launch may arrive before the first has created its UI.
        // Creating the same events here leaves the request pending during startup.
        try
        {
            using var shown = new EventWaitHandle(false, EventResetMode.ManualReset, name + "-shown");
            using var request = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show");
            shown.Reset();
            request.Set();
            return shown.WaitOne(timeoutMs);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            Diagnostics.Write("instance-activation", error);
            return false;
        }
    }

    public void Dispose()
    {
        _listener.Unregister(null);
        _request.Dispose();
        _shown.Dispose();
    }
}
