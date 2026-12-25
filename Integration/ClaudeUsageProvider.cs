using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIUsageOverview;

internal enum ClaudeSource { Cache, Live, Legacy }

internal sealed record ClaudeReport(DateTimeOffset ReportedAt, IReadOnlyList<AllowanceWindow> Windows)
{
    public ClaudeSource Source { get; init; } = ClaudeSource.Legacy;
    public string? Account { get; init; }
    public DateTimeOffset SeenAt { get; init; } = ReportedAt;
    public bool IsExpired(DateTimeOffset now) => now - ReportedAt > TimeSpan.FromDays(7);
    public bool IsStale(DateTimeOffset now) => now - ReportedAt >= TimeSpan.FromMinutes(20);
    public IEnumerable<AllowanceWindow> ActiveWindows(DateTimeOffset now) =>
        Windows.Where(window => window.Reading.ResetsAt is not { } reset || reset > now);

    public static ClaudeReport? ReadCache(Stream stream, DateTimeOffset now, out bool hasCache)
    {
        if (stream.Length > 8 * 1024 * 1024) throw new InvalidDataException("Claude config is too large.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid Claude config.");
        hasCache = root.TryGetProperty("cachedUsageUtilization", out var cache);
        if (!hasCache || cache.ValueKind != JsonValueKind.Object) return null;

        var account = root.TryGetProperty("oauthAccount", out var auth) && auth.ValueKind == JsonValueKind.Object
            ? AccountId(auth) : null;
        if (AccountId(cache) is { } owner && owner != account) return null;
        if (!cache.TryGetProperty("fetchedAtMs", out var fetched) || fetched.ValueKind != JsonValueKind.Number ||
            !fetched.TryGetInt64(out var ms) || ms <= 0 || ms > now.AddMinutes(2).ToUnixTimeMilliseconds() ||
            !cache.TryGetProperty("utilization", out var usage) || usage.ValueKind != JsonValueKind.Object) return null;

        var result = ReadWindows(usage);
        return result.Count == 0 ? null : new(DateTimeOffset.FromUnixTimeMilliseconds(ms), result) { Account = account, Source = ClaudeSource.Cache };

        static string? AccountId(JsonElement obj) =>
            obj.TryGetProperty("accountUuid", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
    }

    // Shared by the cache and the usage endpoint, which use the same five_hour / seven_day shape.
    public static List<AllowanceWindow> ReadWindows(JsonElement usage)
    {
        var result = new List<AllowanceWindow>(2);
        ReadWindow("five_hour", 300);
        ReadWindow("seven_day", 10080);
        return result;

        void ReadWindow(string name, long duration)
        {
            if (!usage.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("utilization", out var used) || used.ValueKind != JsonValueKind.Number ||
                !used.TryGetDouble(out var percent) || percent is < 0 or > 100) return;
            DateTimeOffset? reset = null;
            if (item.TryGetProperty("resets_at", out var raw) && raw.ValueKind != JsonValueKind.Null)
            {
                if (raw.ValueKind != JsonValueKind.String || !raw.TryGetDateTimeOffset(out var value)) return;
                reset = value;
            }
            result.Add(new(name, new UsageWindow((int)Math.Round(percent, MidpointRounding.AwayFromZero), reset, duration)
            {
                StartsOnNextUse = name == "five_hour" && percent == 0 && reset is null
            }));
        }
    }

    public static ClaudeReport Read(string path, DateTimeOffset now)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Read(stream, now);
    }

    public static ClaudeReport Read(Stream stream, DateTimeOffset now)
    {
        if (stream.Length > 8192) throw new InvalidDataException("Claude report is too large.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema) ||
            schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1 ||
            !root.TryGetProperty("reportedAt", out var timestamp) || timestamp.ValueKind != JsonValueKind.String ||
            !timestamp.TryGetDateTimeOffset(out var reportedAt) || reportedAt > now.AddMinutes(2) ||
            !root.TryGetProperty("windows", out var windows) || windows.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Invalid Claude report.");
        var result = new List<AllowanceWindow>(2);
        ReadWindow("five_hour", 300);
        ReadWindow("seven_day", 10080);
        if (result.Count == 0) throw new InvalidDataException("Claude did not report an allowance window.");
        var seenAt = root.TryGetProperty("seenAt", out var seen) && seen.ValueKind == JsonValueKind.String &&
            seen.TryGetDateTimeOffset(out var value) && value >= reportedAt && value <= now.AddMinutes(2)
            ? value : reportedAt;
        return new(reportedAt, result) { SeenAt = seenAt };

        void ReadWindow(string name, long duration)
        {
            if (!windows.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object ||
                !value.TryGetProperty("used", out var used) || used.ValueKind != JsonValueKind.Number ||
                !used.TryGetDouble(out var percent) || percent is < 0 or > 100)
                return;
            DateTimeOffset? resetsAt = null;
            var hasReset = value.TryGetProperty("resetsAt", out var reset);
            if (hasReset && reset.ValueKind == JsonValueKind.Number &&
                reset.TryGetInt64(out var seconds) && seconds is >= 0 and <= 253402300799)
                resetsAt = DateTimeOffset.FromUnixTimeSeconds(seconds);
            result.Add(new(name, new UsageWindow((int)Math.Round(percent, MidpointRounding.AwayFromZero), resetsAt, duration)
            {
                StartsOnNextUse = name == "five_hour" && percent == 0 && (!hasReset || reset.ValueKind == JsonValueKind.Null)
            }));
        }
    }
}

internal sealed class ClaudeUsageProvider(ClaudeSetup setup, Action connect, Action<Action> post,
    IClaudeUsageReader? reader = null, TimeProvider? clock = null) : IUsageProvider
{
    public const string ProviderId = "claude-code";
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MinFetchInterval = TimeSpan.FromMinutes(1);
    public string Id => ProviderId;
    public string Name => "Claude Code";
    public event Action? Changed;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly RefreshSchedule _schedule = new(clock);
    private readonly IClaudeUsageReader _reader = reader ?? new ClaudeUsageProbe(setup.ProbeDirectory);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly UsageHistory _history = new();
    private ClaudeReport? _report;
    private DateTimeOffset _nextCheck;
    private Task _operation = Task.CompletedTask;
    private string? _problem;
    private DateTimeOffset _lastFetch = DateTimeOffset.MinValue;
    private bool _busy;
    private bool _live;
    private bool _failed;
    private bool _trustRequired;
    private bool _disposed;

    public ProviderView View(DateTimeOffset now)
    {
        if (_report is not { } report || report.IsExpired(now))
            return new(Name, ProviderStatus.Waiting, _problem ?? "No recent Claude usage found.", [], "five_hour",
                CanRefresh: !_busy, Accent: UsageAccent.Orange);
        var windows = report.ActiveWindows(now).ToArray();
        var stale = report.IsStale(now);
        var age = stale ? $"Last known usage · {UsageText.Age(report.ReportedAt, now)}" : $"Updated {UsageText.Age(report.ReportedAt, now)}";
        if (_problem is not null) age += " · " + _problem;
        else if (_failed) age += " · retrying";
        var status = windows.Length == 0 ? ProviderStatus.Waiting : ProviderStatus.Ready;
        return new(Name, status, windows.Length == 0 ? $"{age} · waiting for updated usage." : age,
            windows, "five_hour", stale, CanRefresh: !_busy, ObservedAt: report.ReportedAt, Accent: UsageAccent.Orange,
            NextRefreshAt: !_busy && _live && !_failed && !_trustRequired && _schedule.Next > now ? _schedule.Next : null);
    }

    public void Refresh()
    {
        if (_disposed) return;
        ReadCache();
        StartFetch(onDemand: true);
    }

    private static UsageSnapshot Snapshot(ClaudeReport report) => new(
        report.Windows.FirstOrDefault(window => window.Id == "five_hour")?.Reading,
        report.Windows.FirstOrDefault(window => window.Id == "seven_day")?.Reading, null);

    private void ReadCache()
    {
        var now = _clock.GetUtcNow();
        _nextCheck = now.AddSeconds(3);
        try { Merge(setup.ReadLatest(now)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            // A corrupt or concurrently replaced local report should leave the last valid reading available.
        }
    }

    private void Merge(ClaudeReport? report)
    {
        // Cache and live readings of one account are a single stream; only the legacy export is separate.
        // A live reading carries no account id, and a missing cache never discards it.
        if (report is null ? _report is not (null or { Source: ClaudeSource.Live }) :
            _report is { } current && (current.Account is { } known && report.Account is { } other && known != other ||
                (current.Source == ClaudeSource.Legacy) != (report.Source == ClaudeSource.Legacy)))
        {
            _report = null;
            _history.Clear();
            if (report is null) Changed?.Invoke();
        }
        if (report is null) return;
        if (_report is { } latest && report.ReportedAt <= latest.ReportedAt)
        {
            if (report.ReportedAt == latest.ReportedAt && report.SeenAt > latest.SeenAt)
            {
                _report = latest with { SeenAt = report.SeenAt };
                Changed?.Invoke();
            }
            return;
        }
        foreach (var window in report.Windows)
            _history.Observe(window.Id, window.Reading, report.ReportedAt);
        _report = report with { Windows = report.Windows.Select(_history.Attach).ToArray() };
        if (report.Source != ClaudeSource.Live) _schedule.Changed(Snapshot(report));
        Changed?.Invoke();
    }

    private void StartFetch(bool onDemand)
    {
        // After a declined trust dialog only an explicit Refresh launches Claude Code again.
        if (_busy || _disposed || (_trustRequired && !onDemand)) return;
        // A recent Claude Code cache or earlier probe makes a scheduled probe unnecessary.
        if (!onDemand && _report is { Source: ClaudeSource.Cache or ClaudeSource.Live } recent && _clock.GetUtcNow() - recent.ReportedAt < Fresh)
        {
            _schedule.Succeeded(Snapshot(recent));
            return;
        }
        // User clicks and retries must not launch Claude Code more than once a minute; a blocked click still redraws the stats.
        var now = _clock.GetUtcNow();
        if (now - _lastFetch < MinFetchInterval)
        {
            if (onDemand) Changed?.Invoke();
            return;
        }
        _lastFetch = now;
        _busy = true;
        _operation = FetchAsync(onDemand);
        Changed?.Invoke();
    }

    private async Task FetchAsync(bool onDemand)
    {
        ClaudeReport? report = null;
        Exception? error = null;
        try { report = await _reader.ReadAsync(_clock.GetUtcNow(), _shutdown.Token).ConfigureAwait(false); }
        catch (Exception failure) { error = failure; }
        post(() => Complete(report, error, onDemand));
    }

    private void Complete(ClaudeReport? report, Exception? error, bool onDemand)
    {
        _busy = false;
        if (_disposed) return;
        _trustRequired = error is ClaudeTrustRequiredException;
        _problem = error switch
        {
            ClaudeTrustRequiredException => $"Open Claude Code once in {setup.ProbeDirectory} and choose \"Yes, I trust this folder\".",
            ClaudeNotFoundException => "Claude Code was not found. Install it or add it to PATH.",
            _ => null
        };
        if (error is not null || report is null)
        {
            if (error is not null) Diagnostics.Write(Diagnostics.ClaudeUsageRefresh, error);
            _live = false;
            _failed = error is not null;
            _schedule.Failed();
        }
        else
        {
            _live = true;
            _failed = false;
            _schedule.Succeeded(Snapshot(report), onDemand);
            Merge(report);
        }
        Changed?.Invoke();
    }

    public void Tick(DateTimeOffset now)
    {
        if (_disposed) return;
        if (now >= _nextCheck) ReadCache();
        if (_schedule.Due) StartFetch(onDemand: false);
    }

    public void Resume()
    {
        if (_disposed) return;
        _schedule.Now();
        ReadCache();
        StartFetch(onDemand: false);
    }

    public void Connect() { if (!_disposed) connect(); }
    public void UpdateTheme(AppTheme theme) { }
    public void Abort()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        Abort();
        try { await _operation.ConfigureAwait(false); } catch (Exception) { }
        _shutdown.Dispose();
    }
}

internal sealed class ClaudeSetup(string? configDirectory = null, string? dataDirectory = null)
{
    private readonly string _configDirectory = configDirectory ??
        (Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"));
    private readonly string _dataDirectory = dataDirectory ?? Path.Combine(UserPreferences.DataDirectory, "claude-code");
    public string SettingsPath => Path.Combine(_configDirectory, "settings.json");
    public string ScriptPath => Path.Combine(_dataDirectory, "status-line.ps1");
    public string ProbeDirectory => _dataDirectory;
    public string ReportPath => Path.Combine(_dataDirectory, "usage.json");
    public string Command => $"powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File \"{ScriptPath}\"";

    private string CachePath
    {
        get
        {
            var local = Path.Combine(_configDirectory, ".claude.json");
            if (configDirectory is not null || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")) ||
                File.Exists(local)) return local;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json");
        }
    }

    public bool HasUsageSource => File.Exists(CachePath) || File.Exists(ReportPath);

    public ClaudeReport? ReadLatest(DateTimeOffset now)
    {
        // Prefer Claude's own account-scoped data. Older installations may only have the export.
        try
        {
            var path = CachePath;
            if (File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var report = ClaudeReport.ReadCache(stream, now, out var hasCache);
                if (hasCache) return report;
            }
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        try { return File.Exists(ReportPath) ? ClaudeReport.Read(ReportPath, now) : null; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    public string CheckUsage(DateTimeOffset now) => CheckCache(now) + " " + (ClaudeUsageProbe.IsInstalled
        ? "Claude Code found. Live usage is read from its /usage panel."
        : "Claude Code was not found on PATH, so live usage is unavailable.");

    private string CheckCache(DateTimeOffset now)
    {
        try
        {
            var report = ReadLatest(now);
            if (report is null) return File.Exists(CachePath)
                ? "Claude Code has no matching account usage. Checking automatically."
                : "No local Claude Code usage file found. Checking automatically.";
            var source = report.Source == ClaudeSource.Cache ? "Claude Code cache" : "Legacy export";
            var state = report.IsExpired(now) || !report.ActiveWindows(now).Any() ? "expired" :
                report.IsStale(now) ? "stale" : "current";
            return $"{source} is {state}. Last reported {UsageText.Age(report.ReportedAt, now)}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return "Claude Code usage could not be read. Retrying automatically.";
        }
    }

    public void Disconnect()
    {
        if (!File.Exists(ScriptPath) && !File.Exists(ReportPath)) return;
        if (Directory.Exists(_dataDirectory))
        {
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            using var mutex = new Mutex(false, $"Local\\AIUsageOverview-Claude-{sid}");
            var held = false;
            try
            {
                try { held = mutex.WaitOne(TimeSpan.FromMilliseconds(500)); }
                catch (AbandonedMutexException) { held = true; }
                if (!held) throw new IOException("Claude Code export is busy.");
                File.Delete(ScriptPath);
                File.Delete(ReportPath);
            }
            finally { if (held) mutex.ReleaseMutex(); }
        }
        var (settings, original) = ReadSettings();
        if (settings["statusLine"] is { } status && IsOwned(status))
        {
            settings.Remove("statusLine");
            SaveSettings(settings, original);
        }
    }

    private JsonObject LegacyStatusLine() => new() { ["type"] = "command", ["command"] = Command };
    private JsonObject OwnedStatusLine()
    {
        var status = LegacyStatusLine();
        status["refreshInterval"] = 60;
        return status;
    }
    private bool IsOwned(JsonNode node) => JsonNode.DeepEquals(node, OwnedStatusLine()) || JsonNode.DeepEquals(node, LegacyStatusLine());

    private (JsonObject Object, string? Original) ReadSettings()
    {
        try
        {
            var original = File.ReadAllText(SettingsPath);
            return (JsonNode.Parse(original) as JsonObject ?? throw new InvalidDataException("Invalid Claude Code settings."), original);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return (new(), null); }
    }

    private void SaveSettings(JsonObject settings, string? original)
    {
        Directory.CreateDirectory(_configDirectory);
        if (!string.Equals(ReadSettings().Original, original, StringComparison.Ordinal))
            throw new IOException("Claude Code settings changed during setup.");
        AtomicWrite(SettingsPath, settings.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default) { WriteIndented = true }));
    }

    private static void AtomicWrite(string path, string content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
