using System.Drawing.Imaging;

namespace AIUsageOverview;

internal static class PreviewRenderer
{
    public static UsageState Sample => new(new(new(62, DateTimeOffset.UtcNow.AddHours(3.5), 300),
        new(10, DateTimeOffset.UtcNow.AddDays(4), 10080), "plus"), ConnectionStatus.Ready, DateTimeOffset.UtcNow);
    public static ProviderView ClaudeSample(DateTimeOffset now) => new("Claude Code", ProviderStatus.Ready, "Last reported just now",
        [new("five_hour", new(27, now.AddHours(2), 300)), new("seven_day", new(52, now.AddDays(3), 10080))],
        "five_hour", ObservedAt: now, Accent: UsageAccent.Orange);
    public static void Render(string directory)
    {
        Directory.CreateDirectory(directory);
        var now = DateTimeOffset.UtcNow;
        var states = new Dictionary<string, UsageState>
        {
            ["normal"] = Sample,
            ["empty"] = Sample with { Snapshot = new(new(100, now.AddMinutes(-1), 300), null, null) },
            ["full"] = Sample with { Snapshot = new(new(0, now.AddDays(120), 10080), new(0, null, 720), null) },
            ["stale"] = Sample with { Status = ConnectionStatus.Retrying, UpdatedAt = now.AddMinutes(-12) },
            ["retrying"] = new(null, ConnectionStatus.Retrying, null),
            ["connecting"] = UsageState.Initial,
            ["missing"] = new(null, ConnectionStatus.MissingCodex, null),
            ["login"] = new(null, ConnectionStatus.NeedsLogin, null),
            ["login-failed"] = new(null, ConnectionStatus.LoginFailed, null),
            ["signing-in"] = new(null, ConnectionStatus.SigningIn, null),
            ["no-windows"] = new(new(null, null, null), ConnectionStatus.Ready, now),
            ["secondary-only"] = new(new(null, new(25, now.AddDays(2), 10080), null), ConnectionStatus.Ready, now),
            ["long-duration"] = Sample with { Snapshot = new(new(0, now.AddYears(100), long.MaxValue), null, null) }
        };
        var scenarios = states.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<ProviderView>)
            [CodexUsageProvider.ToView(pair.Value, now, pair.Value.Status == ConnectionStatus.Retrying
                ? new RecoveryInfo("Codex did not answer the allowance request in time.", false, now.AddSeconds(15)) : null)]);
        var waiting = new ProviderView("Claude Code", ProviderStatus.Waiting, "Waiting for Claude Code activity.", [], "five_hour",
            ConnectLabel: "Set up Claude Code", CanConnect: true);
        scenarios.Add("setup", []);
        scenarios.Add("claude-only", [ClaudeSample(now)]);
        scenarios.Add("claude-waiting", [waiting]);
        scenarios.Add("dual", [scenarios["normal"][0], ClaudeSample(now)]);
        scenarios.Add("dual-waiting", [scenarios["normal"][0], waiting]);
        scenarios.Add("dual-signing-in", [scenarios["signing-in"][0], ClaudeSample(now)]);
        scenarios.Add("dual-preview", scenarios["dual"]);
        scenarios.Add("single-preview", scenarios["normal"]);
        scenarios.Add("waiting-preview", scenarios["dual-waiting"]);
        var report = new List<string>();
        foreach (var (name, theme) in new[] { ("light", AppTheme.Light), ("dark", AppTheme.Night), ("contrast", AppTheme.Contrast) })
        foreach (var scale in new[] { 1f, 1.5f, 2f })
        foreach (var textScale in new[] { 1f, 2f, 2.25f })
        foreach (var (scenario, views) in scenarios)
        {
            using var card = new UsageCard();
            card.Present(views, theme, scale, textScale, now, compact: scenario.EndsWith("-preview", StringComparison.Ordinal));
            using var image = new Bitmap(card.Width, card.Height);
            card.DrawToBitmap(image, card.ClientRectangle);
            var file = $"{name}-{scale * 100:0}-text{textScale * 100:0}-{scenario}.png";
            image.Save(Path.Combine(directory, file), ImageFormat.Png);
            if (card.TextBounds.Any(rect => !card.ClientRectangle.Contains(rect))) throw new InvalidOperationException("Text exceeds card bounds: " + file);
            for (var i = 0; i < card.TextBounds.Count; i++)
            for (var j = i + 1; j < card.TextBounds.Count; j++)
                if (card.TextBounds[i].IntersectsWith(card.TextBounds[j])) throw new InvalidOperationException("Overlapping text: " + file);
            report.Add($"PASS {file} {card.Width}x{card.Height}");
        }
        File.WriteAllLines(Path.Combine(directory, "layout-checks.txt"), report);
    }
}
