namespace AIUsageOverview;

internal enum ProviderStatus { Connecting, Ready, Retrying, Missing, NeedsLogin, SigningIn, LoginFailed, Waiting, Unavailable }
internal enum UsageAccent { Allowance, Orange }

internal sealed record ProviderRecovery(string Cause, string Action, string Details);

internal sealed record AllowanceWindow(string Id, UsageWindow Reading, UsageTrend? Trend = null);

internal sealed record ProviderView(
    string Name, ProviderStatus Status, string StatusText, IReadOnlyList<AllowanceWindow> Windows,
    string HeadlineId, bool Stale = false, ProviderRecovery? Recovery = null,
    string? ConnectLabel = null, bool CanConnect = false, bool CanRefresh = true,
    DateTimeOffset? ObservedAt = null, UsageAccent Accent = UsageAccent.Allowance,
    DateTimeOffset? NextRefreshAt = null)
{
    public UsageWindow? Primary => Windows.FirstOrDefault(window => window.Id == HeadlineId)?.Reading;
    public IEnumerable<UsageWindow> Details => Windows.Where(window => window.Id != HeadlineId).Select(window => window.Reading);

    public string Summary => Primary is { } primary
        ? $"{Name} · {primary.Remaining}% left{(Stale ? " (last known)" : "")}"
        : $"{Name} · {StatusText}";

}

internal interface IUsageProvider : IAsyncDisposable
{
    string Id { get; }
    string Name { get; }
    event Action? Changed;
    ProviderView View(DateTimeOffset now);
    void Refresh();
    void Tick(DateTimeOffset now);
    void Resume();
    void Connect();
    void UpdateTheme(AppTheme theme);
    void Abort();
}

// The shell owns this coordinator on the UI thread. Adapters marshal background events there.
internal sealed class UsageProviders : IAsyncDisposable
{
    private readonly Dictionary<string, IUsageProvider> _active = new(StringComparer.Ordinal);
    private readonly List<Task> _stopping = new();
    private bool _disposed;
    public event Action? Changed;
    public IEnumerable<IUsageProvider> Active => _active.Values;
    public IUsageProvider? Find(string id) => _active.GetValueOrDefault(id);

    public void Add(IUsageProvider provider)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _stopping.RemoveAll(task => task.IsCompletedSuccessfully);
        _active.Add(provider.Id, provider);
        provider.Changed += OnChanged;
    }

    public void Remove(string id)
    {
        if (!_active.Remove(id, out var provider)) return;
        provider.Changed -= OnChanged;
        _stopping.Add(provider.DisposeAsync().AsTask());
        OnChanged();
    }

    public void Refresh() { foreach (var provider in Active) provider.Refresh(); }
    public void Tick(DateTimeOffset now) { foreach (var provider in Active) provider.Tick(now); }
    public void Resume() { foreach (var provider in Active) provider.Resume(); }
    public void UpdateTheme(AppTheme theme) { foreach (var provider in Active) provider.UpdateTheme(theme); }
    public void Abort() { foreach (var provider in Active) provider.Abort(); }

    private void OnChanged() => Changed?.Invoke();

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var id in _active.Keys.ToArray()) Remove(id);
        await Task.WhenAll(_stopping);
    }
}
