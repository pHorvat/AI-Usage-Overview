using System.Text.Json.Nodes;

namespace AIUsageOverview;

internal enum StripAlignment { Left, Center, Right }

internal sealed class UserPreferences(string? path = null, string? legacyPath = null, string? previousPath = null)
{
    public const int MinimumTextSize = 100;
    public const int MaximumTextSize = 225;
    public const int TextSizeStep = 25;
    public const int MinimumStripWidth = 120;
    public const int DefaultStripWidth = 210;
    public const int MaximumStripWidth = 420;
    public const int StripWidthStep = 30;
    public const int MaximumStripYOffset = 100;
    public const int DefaultStripHoverDelay = 850;
    public const int MaximumStripHoverDelay = 5000;
    public const int StripHoverDelayStep = 50;

    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIUsageOverview");
    public static string LegacyDataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexUsageNotch");
    private readonly string _path = path ?? Path.Combine(DataDirectory, "preferences.json");
    private string FallbackPath => _path + ".local";
    private readonly string? _previousPath = previousPath ?? (path is null ? Path.Combine(DataDirectory, "settings.json") : null);
    private readonly string? _legacyPath = legacyPath ?? (path is null ? Path.Combine(LegacyDataDirectory, "settings.json") : null);
    private JsonObject _data = new();
    public bool RingEnabled { get; set; }
    public AlertOptions Alerts { get; set; } = new();
    public bool StripVisible { get; set; } = true;
    public bool StripDesktopOnly { get; set; }
    public int StripHoverDelay { get; set; } = DefaultStripHoverDelay;
    public double StripPosition { get; set; } = 0.5;
    public int StripWidth { get; set; } = DefaultStripWidth;
    public int StripYOffset { get; set; }
    public bool DarkTheme { get; set; }
    public int TextSizePercent { get; set; } = MinimumTextSize;
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }
    public HashSet<string>? EnabledProviders { get; set; }
    public HashSet<string> HiddenProviders { get; private set; } = new(StringComparer.Ordinal);
    public void Load()
    {
        try
        {
            var source = File.Exists(FallbackPath) ? FallbackPath : _path;
            var importLegacy = false;
            if (!File.Exists(source))
            {
                if (_previousPath is not null && File.Exists(_previousPath)) source = _previousPath;
                else if (_legacyPath is not null && File.Exists(_legacyPath))
                {
                    source = _legacyPath;
                    importLegacy = true;
                }
            }
            _data = JsonNode.Parse(File.ReadAllText(source)) as JsonObject ?? new();
            RingEnabled = ReadBool("taskbarUsageRingEnabled", false);
            int Threshold(string key, int fallback) =>
                _data[key] is JsonValue v && v.TryGetValue<int>(out var n) && n is >= 5 and <= 95 && n % 5 == 0 ? n : fallback;
            var low = Math.Max(10, Threshold("lowAllowance", 20));
            Alerts = new(ReadBool("alertsEnabled", true), ReadBool("predictionAlerts", true), ReadBool("resetAlerts", true),
                low, Math.Min(low - 5, Threshold("criticalAllowance", 10)),
                _data["alertsMutedUntil"] is JsonValue mute && mute.TryGetValue<string>(out var until) &&
                    DateTimeOffset.TryParse(until, out var muted) ? muted : null);
            StripVisible = ReadBool("stripVisible", true);
            StripDesktopOnly = ReadBool("stripDesktopOnly", false);
            StripYOffset = _data["stripYOffsetPx"] is JsonValue offset && offset.TryGetValue<int>(out var pixels) &&
                pixels is >= -MaximumStripYOffset and <= MaximumStripYOffset ? pixels : 0;
            StripHoverDelay = _data["stripHoverDelayMs"] is JsonValue delay && delay.TryGetValue<int>(out var milliseconds) &&
                milliseconds is >= 0 and <= MaximumStripHoverDelay ? milliseconds : DefaultStripHoverDelay;
            StripWidth = _data["stripWidth"] is JsonValue stripWidth && stripWidth.TryGetValue<int>(out var width) &&
                width is >= MinimumStripWidth and <= MaximumStripWidth && (width - MinimumStripWidth) % StripWidthStep == 0
                ? width : DefaultStripWidth;
            DarkTheme = ReadBool("darkTheme", false);
            TextSizePercent = _data["textSizePercent"] is JsonValue size && size.TryGetValue<int>(out var percent) &&
                percent is >= MinimumTextSize and <= MaximumTextSize && percent % TextSizeStep == 0
                ? percent : MinimumTextSize;
            var legacyAlignment = _data["stripAlignment"] is JsonValue value && value.TryGetValue<string>(out var name)
                && Enum.TryParse<StripAlignment>(name, true, out var alignment) && Enum.IsDefined(alignment)
                ? alignment : StripAlignment.Center;
            StripPosition = _data["stripPosition"] is JsonValue position && position.TryGetValue<double>(out var fraction)
                && double.IsFinite(fraction) && fraction is >= 0 and <= 1
                ? fraction : (double)legacyAlignment / 2;
            LastUpdateCheckUtc = _data["lastUpdateCheckUtc"] is JsonValue checkedAt && checkedAt.TryGetValue<string>(out var timestamp)
                && DateTimeOffset.TryParse(timestamp, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var parsed) ? parsed : null;
            EnabledProviders = importLegacy ? [CodexUsageProvider.ProviderId] : ReadProviders("enabledProviders");
            HiddenProviders = ReadProviders("hiddenProviders") ?? new(StringComparer.Ordinal);
            if (source != _path && source != FallbackPath) Save();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { Diagnostics.Write("settings-read", e); }
    }
    private bool ReadBool(string key, bool fallback) => _data[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
    private HashSet<string>? ReadProviders(string key) => _data[key] is JsonArray providers
        ? providers.OfType<JsonValue>().Select(value => value.TryGetValue<string>(out var id) ? id : null)
            .OfType<string>().Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal)
        : null;
    public bool Save()
    {
        string? temporary = null;
        var operation = "settings-directory";
        try
        {
            var directory = Path.GetDirectoryName(_path)!;
            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
            _data["taskbarUsageRingEnabled"] = RingEnabled;
            _data["alertsEnabled"] = Alerts.Enabled;
            _data["predictionAlerts"] = Alerts.Predictions;
            _data["resetAlerts"] = Alerts.Resets;
            _data["lowAllowance"] = Alerts.Low;
            _data["criticalAllowance"] = Alerts.Critical;
            _data["alertsMutedUntil"] = Alerts.MutedUntil?.ToString("O");
            _data["stripVisible"] = StripVisible;
            _data["stripDesktopOnly"] = StripDesktopOnly;
            _data["stripHoverDelayMs"] = StripHoverDelay;
            _data["stripPosition"] = StripPosition;
            _data["stripWidth"] = StripWidth;
            _data["stripYOffsetPx"] = StripYOffset;
            _data["darkTheme"] = DarkTheme;
            _data["textSizePercent"] = TextSizePercent;
            _data["lastUpdateCheckUtc"] = LastUpdateCheckUtc?.ToString("O");
            if (EnabledProviders is not null)
                _data["enabledProviders"] = WriteProviders(EnabledProviders);
            _data["hiddenProviders"] = WriteProviders(HiddenProviders);

            operation = "settings-write";
            var pending = _path + $".{Guid.NewGuid():N}.tmp";
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporary = pending;
                using var writer = new StreamWriter(stream);
                writer.Write(_data.ToJsonString());
            }

            operation = "settings-replace";
            // Some Windows profiles allow new files but protect an existing preferences file.
            if (File.Exists(FallbackPath)) File.Replace(temporary, FallbackPath, null);
            else if (!File.Exists(_path)) File.Move(temporary, _path);
            else
            {
                try { File.Replace(temporary, _path, null); }
                catch (UnauthorizedAccessException) { File.Move(temporary, FallbackPath); }
            }
            temporary = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Write(operation, e);
            return false;
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diagnostics.Write("settings-cleanup", e); }
            }
        }
    }
    private static JsonArray WriteProviders(HashSet<string> providers) =>
        new(providers.Order(StringComparer.Ordinal).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
}
internal static class Diagnostics
{
    public const string ClaudeUsageRefresh = "claude-usage-refresh";
    private static readonly object Gate = new();
    public static string LogPath => Path.Combine(UserPreferences.DataDirectory, "diagnostics.log");
    public static void Write(string operation, Exception? error = null)
    {
        // Fixed operation names only. Never serialize messages, paths, payloads or URLs.
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(UserPreferences.DataDirectory);
                var path = LogPath;
                if (File.Exists(path) && new FileInfo(path).Length > 128 * 1024) File.Move(path, path + ".1", true);
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {operation} {error?.GetType().Name ?? "ok"} {error?.HResult ?? 0}\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
