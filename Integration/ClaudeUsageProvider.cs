using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIUsageOverview;

internal sealed record ClaudeReport(DateTimeOffset ReportedAt, IReadOnlyList<AllowanceWindow> Windows)
{
    public bool FromCache { get; init; }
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

        var result = new List<AllowanceWindow>(2);
        ReadWindow("five_hour", 300);
        ReadWindow("seven_day", 10080);
        return result.Count == 0 ? null : new(DateTimeOffset.FromUnixTimeMilliseconds(ms), result) { Account = account, FromCache = true };

        static string? AccountId(JsonElement obj) =>
            obj.TryGetProperty("accountUuid", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;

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
            result.Add(new(name, new UsageWindow((int)Math.Round(percent, MidpointRounding.AwayFromZero), reset, duration)));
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
            if (value.TryGetProperty("resetsAt", out var reset) && reset.ValueKind == JsonValueKind.Number &&
                reset.TryGetInt64(out var seconds) && seconds is >= 0 and <= 253402300799)
                resetsAt = DateTimeOffset.FromUnixTimeSeconds(seconds);
            result.Add(new(name, new UsageWindow((int)Math.Round(percent, MidpointRounding.AwayFromZero), resetsAt, duration)));
        }
    }
}

internal sealed class ClaudeUsageProvider(ClaudeSetup setup, Action connect) : IUsageProvider
{
    public const string ProviderId = "claude-code";
    public string Id => ProviderId;
    public string Name => "Claude Code";
    public event Action? Changed;
    private ClaudeReport? _report;
    private readonly UsageHistory _history = new();
    private DateTimeOffset _nextCheck;
    private bool _disposed;

    public ProviderView View(DateTimeOffset now)
    {
        if (_report is not { } report || report.IsExpired(now))
            return new(Name, ProviderStatus.Waiting, "No recent Claude usage found.", [], "five_hour",
                Accent: UsageAccent.Orange);
        var windows = report.ActiveWindows(now).ToArray();
        var age = report.SeenAt > report.ReportedAt && now - report.SeenAt < TimeSpan.FromMinutes(3)
            ? $"Connected · usage last changed {UsageText.Age(report.ReportedAt, now)}"
            : $"Last reported {UsageText.Age(report.ReportedAt, now)}";
        var status = windows.Length == 0 ? ProviderStatus.Waiting : ProviderStatus.Ready;
        return new(Name, status, windows.Length == 0 ? $"{age} · waiting for updated usage." : age,
            windows, "five_hour", report.IsStale(now), ObservedAt: report.ReportedAt, Accent: UsageAccent.Orange);
    }

    public void Refresh()
    {
        if (_disposed) return;
        _nextCheck = DateTimeOffset.UtcNow.AddSeconds(3);
        try
        {
            var report = setup.ReadLatest(DateTimeOffset.UtcNow);
            if (report is null || _report?.Account != report.Account || _report?.FromCache != report.FromCache)
            {
                var hadReport = _report is not null;
                _report = null;
                _history.Clear();
                if (report is null)
                {
                    if (hadReport) Changed?.Invoke();
                    return;
                }
            }
            if (_report is { } known && report.ReportedAt <= known.ReportedAt)
            {
                if (report.ReportedAt == known.ReportedAt && report.SeenAt > known.SeenAt)
                {
                    _report = known with { SeenAt = report.SeenAt };
                    Changed?.Invoke();
                }
                return;
            }
            foreach (var window in report.Windows)
                _history.Observe(window.Id, window.Reading, report.ReportedAt);
            _report = report with { Windows = report.Windows.Select(_history.Attach).ToArray() };
            Changed?.Invoke();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            // A corrupt or concurrently replaced local report should leave the last valid reading available.
        }
    }

    public void Tick(DateTimeOffset now) { if (now >= _nextCheck) Refresh(); }
    public void Resume() => Refresh();
    public void Connect() { if (!_disposed) connect(); }
    public void UpdateTheme(AppTheme theme) { }
    public void Abort() => _disposed = true;
    public ValueTask DisposeAsync() { Abort(); return ValueTask.CompletedTask; }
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

    public string CheckUsage(DateTimeOffset now)
    {
        try
        {
            var report = ReadLatest(now);
            if (report is null) return File.Exists(CachePath)
                ? "Claude Code has no matching account usage. Checking automatically."
                : "No local Claude Code usage file found. Checking automatically.";
            var source = report.FromCache ? "Claude Code cache" : "Legacy export";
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
