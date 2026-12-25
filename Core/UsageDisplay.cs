namespace AIUsageOverview;

internal sealed record UsageWindow(int UsedPercent, DateTimeOffset? ResetsAt, long? DurationMinutes)
{
    public bool StartsOnNextUse { get; init; }
    public int Remaining => Math.Clamp(100 - UsedPercent, 0, 100);
}

// Presence flags distinguish omitted notification fields from explicit nulls.
internal static class UsageText
{
    public static string Window(UsageWindow? window) => window?.DurationMinutes switch
    {
        null => "Allowance window",
        var n when n % 1440 == 0 => $"{n / 1440:N0}-day window",
        var n when n % 60 == 0 => $"{n / 60:N0}-hour window",
        var n => $"{n:N0}-minute window"
    };
    public static string ResetLabel(UsageWindow window, DateTimeOffset now) =>
        window.StartsOnNextUse ? "Starts with your next message" : Reset(window.ResetsAt, now);

    public static string Reset(DateTimeOffset? at, DateTimeOffset now)
    {
        if (at is null) return "Reset time unavailable";
        var remaining = at.Value - now;
        if (remaining <= TimeSpan.Zero) return "Awaiting reset update";
        if (remaining.TotalDays >= 1) return $"Resets in {(int)remaining.TotalDays}d {remaining.Hours}h";
        return remaining.TotalHours >= 1 ? $"Resets in {(int)remaining.TotalHours}h {remaining.Minutes:D2}m"
            : $"Resets in {Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))}m";
    }
    public static string Age(DateTimeOffset? at, DateTimeOffset now) => at is null ? "time unknown"
        : now - at < TimeSpan.FromMinutes(1) ? "just now"
        : now - at < TimeSpan.FromHours(1) ? $"{Math.Max(1, (int)(now - at.Value).TotalMinutes)}m ago"
        : $"{Math.Max(1, (int)(now - at.Value).TotalHours)}h ago";
}
internal static class UsageTooltip
{
    public static string Format(IReadOnlyList<ProviderView> views, DateTimeOffset now, bool hasHiddenProviders = false)
    {
        if (views.Count == 0) return hasHiddenProviders
            ? "AI Usage Overview\nOpen Settings to show a tool."
            : "AI Usage Overview\nSet up a tool to see usage.";
        if (views.Count > 1) return string.Join("\n", views.Take(2).Select(view => Fit(view.Summary, 63)));
        var single = views[0];
        var lines = new List<string> { single.Stale ? $"{single.Name} usage (last known)" : $"{single.Name} usage" };
        foreach (var window in single.Windows)
        {
            var summary = $"{UsageText.Window(window.Reading)}: {window.Reading.Remaining}% left";
            var reset = $"{summary} · {UsageText.ResetLabel(window.Reading, now)}";
            var space = 126 - string.Join("\n", lines).Length;
            if (reset.Length <= space) lines.Add(reset);
            else if (summary.Length <= space) lines.Add(summary);
        }
        if (lines.Count == 1) lines.Add(Fit(single.StatusText, 126 - lines[0].Length));
        return string.Join("\n", lines);
    }

    private static string Fit(string text, int limit) => text.Length <= limit ? text : text[..(limit - 1)] + "…";
}
