using System.Globalization;
using System.Text.RegularExpressions;

namespace AIUsageOverview;

// Reads the rendered /usage panel of interactive Claude Code. The layout is not a public contract.
internal static partial class ClaudeUsagePanel
{
    [GeneratedRegex(@"(\d{1,3})%\s*used")] private static partial Regex Percent();
    [GeneratedRegex(@"Resets\s+(.*?)\s*\(([^)]+)\)")] private static partial Regex Reset();
    [GeneratedRegex(@"(\d{1,2})(?::(\d{2}))?\s*(am|pm)", RegexOptions.IgnoreCase)] private static partial Regex Time();
    [GeneratedRegex(@"([A-Za-z]{3})[A-Za-z]*\.?\s+(\d{1,2})")] private static partial Regex Date();

    public static bool IsTrustDialog(string screen) =>
        screen.Contains("Quick safety check", StringComparison.Ordinal) || screen.Contains("Yes, I trust this folder", StringComparison.Ordinal);

    public static bool IsReady(string screen) =>
        screen.Contains("Current session", StringComparison.Ordinal) && screen.Contains("Current week", StringComparison.Ordinal) &&
        Percent().Count(screen) >= 2 && Reset().Count(screen) >= 2;

    public static ClaudeReport Parse(string screen, DateTimeOffset now)
    {
        int? session = null, week = null;
        string? sessionReset = null, weekReset = null, zoneName = null;
        var section = "";
        foreach (var line in screen.Split('\n'))
        {
            if (line.Contains("Current session", StringComparison.Ordinal)) section = "session";
            else if (line.Contains("Current week", StringComparison.Ordinal)) section = week is null && section != "week" ? "week" : "other";
            if (Percent().Match(line) is { Success: true } percent && int.Parse(percent.Groups[1].Value) is var used and <= 100)
            {
                if (section == "session") session ??= used;
                else if (section == "week") week ??= used;
            }
            if (Reset().Match(line) is { Success: true } reset)
            {
                zoneName ??= reset.Groups[2].Value;
                if (section == "session") sessionReset ??= reset.Groups[1].Value;
                else if (section == "week") weekReset ??= reset.Groups[1].Value;
            }
        }
        var zone = FindZone(zoneName);
        var windows = new List<AllowanceWindow>(2);
        Add("five_hour", 300, session, sessionReset);
        Add("seven_day", 10080, week, weekReset);
        if (windows.Count == 0) throw new InvalidDataException("Claude usage panel not found.");
        return new(now, windows) { Source = ClaudeSource.Live };

        void Add(string name, long duration, int? percent, string? text)
        {
            if (percent is not { } value) return;
            var resetsAt = text is null ? null : ParseReset(text, zone, now);
            windows.Add(new(name, new UsageWindow(value, resetsAt, duration) { StartsOnNextUse = name == "five_hour" && value == 0 && resetsAt is null }));
        }
    }

    private static TimeZoneInfo FindZone(string? name)
    {
        try { return name is null ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(name); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Local; }
    }

    // "12:50pm" is the next such time; "Dec 21, 10am" is the matching date within a day behind to eight days ahead.
    private static DateTimeOffset? ParseReset(string text, TimeZoneInfo zone, DateTimeOffset now)
    {
        if (Time().Match(text) is not { Success: true } time) return null;
        var hour = int.Parse(time.Groups[1].Value) % 12 + (time.Groups[3].Value.Equals("pm", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        var minute = time.Groups[2].Success ? int.Parse(time.Groups[2].Value) : 0;
        if (hour > 23 || minute > 59) return null;
        var local = TimeZoneInfo.ConvertTime(now, zone);
        if (Date().Match(text) is not { Success: true } date)
        {
            var next = At(local.Date);
            return next <= now ? At(local.Date.AddDays(1)) : next;
        }
        var month = Array.FindIndex(CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedMonthNames,
            name => name.Equals(date.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) + 1;
        var day = int.Parse(date.Groups[2].Value);
        if (month == 0) return null;
        for (var year = local.Year - 1; year <= local.Year + 1; year++)
        {
            if (day < 1 || day > DateTime.DaysInMonth(year, month)) continue;
            var candidate = At(new DateTime(year, month, day));
            if (candidate >= now.AddDays(-1) && candidate <= now.AddDays(8)) return candidate;
        }
        return null;

        DateTimeOffset At(DateTime date)
        {
            var value = date.AddHours(hour).AddMinutes(minute);
            return new(value, zone.IsInvalidTime(value) ? zone.GetUtcOffset(value.AddHours(1)) : zone.GetUtcOffset(value));
        }
    }
}
