using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIUsageOverview;

internal sealed record ClaudeReport(DateTimeOffset ReportedAt, IReadOnlyList<AllowanceWindow> Windows)
{
    public DateTimeOffset SeenAt { get; init; } = ReportedAt;
    public bool IsExpired(DateTimeOffset now) => now - ReportedAt > TimeSpan.FromDays(7);
    public bool IsStale(DateTimeOffset now) => now - ReportedAt >= TimeSpan.FromMinutes(20);
    public IEnumerable<AllowanceWindow> ActiveWindows(DateTimeOffset now) =>
        Windows.Where(window => window.Reading.ResetsAt is not { } reset || reset > now);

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
            return new(Name, ProviderStatus.Waiting, "Waiting for Claude Code activity.", [], "five_hour",
                ConnectLabel: "Set up Claude Code", CanConnect: true, Accent: UsageAccent.Orange);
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
            var report = ClaudeReport.Read(setup.ReportPath, DateTimeOffset.UtcNow);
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
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            if (_report is null) return;
            _report = null;
            _history.Clear();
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

    public string CheckExport(DateTimeOffset now)
    {
        const string SendPrompt = "Send a prompt in a signed-in Claude Code session, then check again.";
        try
        {
            var report = ClaudeReport.Read(ReportPath, now);
            var age = UsageText.Age(report.ReportedAt, now);
            if (report.SeenAt > report.ReportedAt && now - report.SeenAt < TimeSpan.FromMinutes(3))
                return $"The helper ran {UsageText.Age(report.SeenAt, now)}. Quota last changed {age}. {SendPrompt}";
            if (report.IsExpired(now) || !report.ActiveWindows(now).Any())
                return $"The local report is readable, but its allowance has expired. {SendPrompt}";
            if (report.IsStale(now))
                return $"The local report is readable. Last reported {age}. {SendPrompt}";
            return $"The local usage report is readable. Last reported {age}.";
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            if (!File.Exists(ScriptPath))
                return "No local export helper was found. Use Set up Claude Code in Settings.";
            try
            {
                var (settings, _) = ReadSettings();
                return settings["statusLine"] switch
                {
                    null => $"No report or user-level status line was found. Check whether the active status line runs the export helper. {SendPrompt}",
                    { } status when IsOwned(status) => $"The user-level export is configured. No local report was found. {SendPrompt}",
                    _ => $"A custom user-level status line was found. Check that the active command passes its input to the export helper. {SendPrompt}"
                };
            }
            catch (Exception settingsError) when (settingsError is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                return "The export helper exists. Claude Code’s user-level settings could not be read.";
            }
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            return $"The local usage report contains invalid or unsupported data. {SendPrompt}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "The local usage report could not be opened. Check again or verify that the app can read its local data folder.";
        }
    }

    public bool IsInstalled => File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe")) ||
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd")) ||
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => directory.Trim('"'))
            .Any(directory => File.Exists(Path.Combine(directory, "claude.exe")) || File.Exists(Path.Combine(directory, "claude.cmd")));

    public bool HasCustomStatusLine()
    {
        var (settings, _) = ReadSettings();
        return settings["statusLine"] is { } status && !IsOwned(status);
    }

    public void Install()
    {
        var (settings, original) = ReadSettings();
        if (settings["statusLine"] is { } status && !IsOwned(status))
            throw new InvalidOperationException("Claude Code already has a custom status line.");
        InstallScript();
        if (JsonNode.DeepEquals(settings["statusLine"], OwnedStatusLine())) return;
        settings["statusLine"] = OwnedStatusLine();
        SaveSettings(settings, original);
    }

    public void InstallScript()
    {
        Directory.CreateDirectory(_dataDirectory);
        using var input = typeof(ClaudeSetup).Assembly.GetManifestResourceStream("ClaudeStatusLine.ps1")
            ?? throw new InvalidOperationException("The Claude Code helper was not packaged.");
        using var reader = new StreamReader(input);
        AtomicWrite(ScriptPath, reader.ReadToEnd());
    }

    public void Disconnect()
    {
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
