using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Size = System.Windows.Size;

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
        scenarios["normal"] = [scenarios["normal"][0] with { NextRefreshAt = now.AddMinutes(5) }];
        var waiting = new ProviderView("Claude Code", ProviderStatus.Waiting, "Waiting for Claude Code activity.", [], "five_hour",
            ConnectLabel: "Set up Claude Code", CanConnect: true, Accent: UsageAccent.Orange);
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
        using var menu = new ContextMenuStrip();
        var visibility = new ToolStripMenuItem("Show top indicator") { Checked = true };
        var ring = new ToolStripMenuItem("Tray usage ring");
        var startupFolder = new ToolStripMenuItem("Open Startup folder…");
        var startup = new ToolStripMenuItem("Windows startup settings…");
        var refresh = new ToolStripMenuItem("Refresh now");
        var move = new ToolStripMenuItem("Move top indicator…");
        var connect = new ToolStripMenuItem("Connect ChatGPT…");
        var codex = new ToolStripMenuItem("Disable Codex");
        var claude = new ToolStripMenuItem("Set up Claude Code");
        var exit = new ToolStripMenuItem("Exit");
        menu.Items.AddRange([visibility, ring, startupFolder, startup, refresh, move, connect, codex, claude, exit]);
        var version = $"Version {AppVersion.Display(typeof(PreviewRenderer).Assembly.GetName().Version)}";
        var settings = new SettingsDialog(visibility, ring, startupFolder, startup, refresh, move, connect, codex, claude, exit, version);
        var preferences = new UserPreferences();
        var diagnostics = new DiagnosticsDialog(version, ["2026-01-01 10:00:00 UTC  usage-refresh  TimeoutException  -2146233083"]);
        diagnostics.Present(scenarios["normal"][0], waiting);
        foreach (var (name, theme) in new[] { ("light", AppTheme.Light), ("dark", AppTheme.Night), ("contrast", AppTheme.Contrast) })
        foreach (var scale in new[] { 1f, 1.5f, 2f })
        foreach (var textScale in new[] { 1f, 2f, 2.25f })
        {
            var prefix = $"{name}-{scale * 100:0}-text{textScale * 100:0}";
            foreach (var (scenario, views) in scenarios)
            {
                var compact = scenario.EndsWith("-preview", StringComparison.Ordinal);
                var card = new UsagePanel();
                card.Present(views, theme, now, textScale, compact);
                Capture(card, (compact ? UsagePanel.PreviewWidth : UsagePanel.DetailsWidth) * Math.Max(1, textScale * .85), scale, $"{prefix}-{scenario}.png");
                if (scale == 1 && scenario is "normal" or "full" or "dual" or "long-duration")
                    Capture(card, 320, scale, $"{prefix}-{scenario}-narrow.png");
            }
            preferences.DarkTheme = theme.Dark;
            preferences.TextSizePercent = (int)(textScale * 100);
            settings.Present(preferences);
            settings.UpdateTheme(theme, textScale);
            Capture((FrameworkElement)settings.Content, SettingsDialog.DefaultWidth * Math.Max(1, textScale * .8), scale, $"{prefix}-settings.png");
            diagnostics.UpdateTheme(theme, textScale);
            Capture((FrameworkElement)diagnostics.Content, DiagnosticsDialog.DefaultWidth * Math.Max(1, textScale * .8), scale,
                $"{prefix}-diagnostics.png", height: DiagnosticsDialog.DefaultHeight * Math.Max(1, textScale * .8));
        }
        settings.Close();
        diagnostics.Close();
        File.WriteAllLines(Path.Combine(directory, "layout-checks.txt"), report);

        void Capture(FrameworkElement element, double width, double scale, string file, double? height = null)
        {
            element.Measure(new Size(width, height ?? double.PositiveInfinity));
            var size = new Size(width, height ?? element.DesiredSize.Height);
            element.Arrange(new Rect(size));
            element.UpdateLayout();
            var textBounds = TextBounds(element, element).Where(run => !run.Bounds.IsEmpty && run.Bounds.Width > 0 && run.Bounds.Height > 0).ToArray();
            var available = new Rect(-1, -1, size.Width + 2, size.Height + 2);
            foreach (var run in textBounds)
                if (!available.Contains(run.Bounds))
                    throw new InvalidOperationException($"Text '{run.Text}' at {run.Bounds} exceeds {available} in {file}");
            for (var i = 0; i < textBounds.Length; i++)
            for (var j = i + 1; j < textBounds.Length; j++)
            {
                var overlap = Rect.Intersect(textBounds[i].Bounds, textBounds[j].Bounds);
                if (!overlap.IsEmpty && overlap.Width > .5 && overlap.Height > .5)
                    throw new InvalidOperationException($"Text '{textBounds[i].Text}' overlaps '{textBounds[j].Text}' in {file}");
            }
            var pixels = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(size.Height * scale),
                scale * 96, scale * 96, PixelFormats.Pbgra32);
            pixels.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(pixels));
            using var stream = File.Create(Path.Combine(directory, file));
            encoder.Save(stream);
            report.Add($"PASS {file} {pixels.PixelWidth}x{pixels.PixelHeight}");
        }
    }

    private static IEnumerable<(string Text, Rect Bounds)> TextBounds(Visual visual, Visual root)
    {
        if (visual is UIElement { Visibility: not Visibility.Visible }) yield break;
        if (visual is System.Windows.Controls.TextBlock text)
        {
            var content = new TextRange(text.ContentStart, text.ContentEnd).Text;
            if (content.Length > 0)
                yield return (content, text.TransformToAncestor(root).TransformBounds(new Rect(text.RenderSize)));
        }
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(visual); index++)
        {
            if (VisualTreeHelper.GetChild(visual, index) is not Visual child) continue;
            foreach (var bounds in TextBounds(child, root)) yield return bounds;
        }
    }
}
