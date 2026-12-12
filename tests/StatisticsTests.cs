using AIUsageOverview;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Button = System.Windows.Controls.Button;

internal static class StatisticsTests
{
    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition) throw new Exception(expression);
    }

    private static AllowanceWindow Sample(UsageHistory history, DateTimeOffset at, int used, DateTimeOffset reset, string id = "primary")
    {
        var reading = new UsageWindow(used, reset, id == "primary" ? 300 : 10080);
        history.Observe(id, reading, at);
        return history.Attach(new(id, reading));
    }

    public static void History()
    {
        var start = DateTimeOffset.UtcNow;
        var reset = start.AddHours(5);
        var history = new UsageHistory();
        for (int i = 0; i < 6; i++) Sample(history, start.AddMinutes(i * 5), i, reset);
        var now = start.AddMinutes(30);
        var trend = Sample(history, now, 6, reset).Trend!;
        var forecast = trend.Forecast(now);
        Check(forecast.Confidence == "High" && forecast.Reduction is null && forecast.Guidance.Contains("until reset"));
        Check(trend.SessionUsed == 6 && trend.SessionRate == 12);
        Check(trend.Forecast(now, false).Pace is null);
        var burst = Sample(history, now.AddMinutes(5), 30, reset).Trend!;
        forecast = burst.Forecast(burst.Latest);
        Check(forecast.Recent > forecast.Pace && forecast.Pace > forecast.Hour && forecast.Reduction > 0);
        Check(forecast.Limit < reset && forecast.Confidence != "High");
        var idle = Sample(history, now.AddMinutes(21), 30, reset).Trend!;
        Check(idle.Forecast(idle.Latest).Pace == 0);
        var resumed = Sample(history, now.AddHours(1), 40, reset).Trend!;
        Check(resumed.Forecast(resumed.Latest).Pace is null);
        var fresh = Sample(history, reset, 2, reset.AddHours(5)).Trend!;
        Check(fresh.Points[^1].Reset && fresh.SessionUsed == 42 && fresh.Cycle == 1);
        Check(fresh.Forecast(reset).Pace is null);
        history.Clear();
        var timer = Stopwatch.StartNew();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var weekly = start.AddDays(7);
        for (int i = 0; i < 10000; i++) Sample(history, start.AddSeconds(i * 10), i / 200, weekly, "secondary");
        var last = Sample(history, start.AddSeconds(100000), 50, weekly, "secondary").Trend!;
        Console.WriteLine($"10,001 reports in {timer.ElapsedMilliseconds} ms, {(GC.GetAllocatedBytesForCurrentThread() - allocated) / 10001} bytes allocated/report, {last.Points.Count} retained");
        Check(last.Points.Count is >= 1440 and <= 1442 && last.Latest - last.Points[0].At <= TimeSpan.FromDays(1));
        Check(last.SessionUsed == 50 && last.SessionStart == start);
    }

    public static void Alerts()
    {
        var start = DateTimeOffset.UtcNow;
        var history = new UsageHistory();
        var alerts = new UsageAlerts();
        var options = new AlertOptions();
        string? Read(int minute, int used, AlertOptions? settings = null, bool stale = false)
        {
            var now = start.AddMinutes(minute);
            var window = Sample(history, now, used, start.AddMinutes(minute < 300 ? 300 : 600));
            ProviderView view = new("Codex", ProviderStatus.Ready, "", [window], "primary", stale);
            return alerts.Check(view, settings ?? options, now).SingleOrDefault();
        }
        Check(Read(0, 40) == null && Read(5, 50) == null);
        Check(Read(10, 60)!.Contains("Estimated"));
        Check(Read(15, 80) == null);
        Check(Read(40, 81)!.Contains("Low"));
        Check(Read(41, 90, options with { MutedUntil = start.AddMinutes(42) }) == null);
        Check(Read(42, 91)!.Contains("Critical"));
        Check(Read(85, 95) == null);
        Check(Read(300, 1)!.Contains("reset") && Read(301, 1) == null);
        Check(Read(302, 81, stale: true) == null);
        Check(Read(303, 82, options with { Enabled = false }) == null);
        history.Clear();
        Check(Read(304, 90)!.Contains("Critical"));
    }

    public static void Preferences()
    {
        var path = Path.GetTempFileName();
        try
        {
            var options = new AlertOptions(false, false, false, 35, 15, DateTimeOffset.UtcNow.AddHours(1));
            Check(new UserPreferences(path) { Alerts = options }.Save());
            var loaded = new UserPreferences(path);
            loaded.Load();
            Check(loaded.Alerts == options);
            File.WriteAllText(path, """{"lowAllowance":10,"criticalAllowance":95}""");
            loaded.Load();
            Check(loaded.Alerts.Critical == 5 && loaded.Alerts.Low == 10);
        }
        finally { File.Delete(path); }
    }

    public static int Layout()
    {
        var now = DateTimeOffset.UtcNow;
        using var popup = new CardPopup();
        var panel = popup.Card;
        var history = new UsageHistory();
        AllowanceWindow Window(string id, int duration)
        {
            var reset = now.AddHours(duration);
            for (int i = 0; i < 6; i++) Sample(history, now.AddMinutes(i * 5 - 30), 10 + i * 10, reset, id);
            return Sample(history, now, 70, reset, id);
        }
        ProviderView view = new("Codex", ProviderStatus.Ready, "Updated just now", [Window("primary", 3), Window("secondary", 120)], "primary", ObservedAt: now);
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var theme in new[] { AppTheme.Light, AppTheme.Night, AppTheme.Contrast })
        for (var scale = 1d; scale <= 2.25; scale += .25)
        {
            panel.Present([view, view with { Name = "Claude Code", Accent = UsageAccent.Orange }], theme, now, scale, false);
            var card = panel.FirstCard;
            var stats = panel.FirstStatistics;
            Check(stats.Visibility == Visibility.Collapsed && panel.PreferredWidth == 360);
            Click(card.ToggleStats);
            Check(panel.PreferredWidth == 720);
            Check(!stats.Overview.IsEnabled && stats.Ranges.Visibility == Visibility.Collapsed);
            var overview = (ChartRow)stats.Trends.Items[0];
            Check(overview.Headline.Contains("run out") && overview.Metrics.Count() == 4);
            Check(!((ChartRow)stats.Trends.Items[1]).Explanation.Contains("100%"));
            Check(overview.Metrics.All(metric => !metric.Value.Contains('·')));
            var overviewWidth = (int)(panel.PreferredWidth * Math.Max(1, scale * .85));
            panel.Measure(new System.Windows.Size(overviewWidth, UsagePanel.DetailsMaxHeight));
            panel.Arrange(new Rect(0, 0, overviewWidth, UsagePanel.DetailsMaxHeight));
            panel.UpdateLayout();
            if (scale == 1) Check(panel.UsageBody.ScrollableHeight == 0);
            Check(panel.UsageBody.ExtentWidth <= panel.UsageBody.ViewportWidth + 1);
            Click(stats.History);
            Check(stats.Ranges.Visibility == Visibility.Visible);
            foreach (var button in new[] { stats.OneHour, stats.Day, stats.FiveHours })
            {
                Click(button);
                var width = (int)(panel.PreferredWidth * Math.Max(1, scale * .85));
                const int height = UsagePanel.DetailsMaxHeight;
                panel.Measure(new System.Windows.Size(width, height));
                panel.Arrange(new Rect(0, 0, width, height));
                panel.UpdateLayout();
                Check(stats.Trends.Items.Count == 2 && !button.IsEnabled && stats.Trends.ActualHeight > 160);
                Check(((ChartRow)stats.Trends.Items[0]).Averages.Count() == 2);
                Check(stats.Trends.ActualWidth > width * .8);
                if (scale == 1) Check(panel.UsageBody.ScrollableHeight == 0);
                Check(panel.UsageBody.ExtentWidth <= panel.UsageBody.ViewportWidth + 1);
                Check(panel.SecondCard.TranslatePoint(new System.Windows.Point(), panel).X > width * .45);
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(panel);
            }
            Click(panel.SecondCard.ToggleStats);
            Click(card.ToggleStats);
            Check(panel.PreferredWidth == 720);
            Click(panel.SecondCard.ToggleStats);
            Check(panel.PreferredWidth == 360);
            panel.Measure(new System.Windows.Size(panel.PreferredWidth, 400));
            panel.Arrange(new Rect(0, 0, panel.PreferredWidth, 400));
            panel.UpdateLayout();
            Check(panel.SecondCard.TranslatePoint(new System.Windows.Point(), panel).Y > card.ActualHeight);
            panel.Present([view], theme, now, scale, false);
            Click(card.ToggleStats);
            Check(!stats.Overview.IsEnabled);
            panel.Present([view], theme, now, scale, false);
            Check(panel.PreferredWidth == 720);
            popup.Dismiss();
            panel.Present([view], theme, now, scale, false);
            Check(panel.PreferredWidth == 360 && stats.Visibility == Visibility.Collapsed);
            Check(card.ToggleStats.Visibility == Visibility.Visible);
            panel.Present([view], theme, now, scale, true);
            Check(card.ToggleStats.Visibility == Visibility.Collapsed);
            Check(card.PrimaryPace.Visibility == Visibility.Collapsed);
        }
        var first = Sample(new UsageHistory(), now, 26, now.AddHours(4.5));
        var learning = new ChartRow(first.Trend!, now, 1, AppTheme.Night, view);
        Check(!learning.HasHistory && !learning.Averages.Any());
        Check(PaceLabel.Create(first, view, AppTheme.Night, now)?.Text == "Learning pace");
        var fast = PaceLabel.Create(view.Windows[0], view, AppTheme.Night, now)!;
        var slowHistory = new UsageHistory();
        Sample(slowHistory, now.AddMinutes(-10), 25, now.AddHours(4));
        var slow = Sample(slowHistory, now, 26, now.AddHours(4));
        var safe = PaceLabel.Create(slow, view, AppTheme.Night, now)!;
        Check(safe.Text == "Pace 6%/hr" && safe.Explanation.Contains("should last until reset"));
        Check(fast.Explanation.Contains("run out before reset") && fast.Explanation.Contains("10%/hr"));
        Check(fast.Ink.ToString() != safe.Ink.ToString());
        Check(PaceLabel.Create(slow, view with { Stale = true }, AppTheme.Night, now) is null);
        Check(PaceLabel.Create(slow, view, AppTheme.Night, now.AddMinutes(20)) is null);
        Check(learning.Metrics.Count() == 2 && learning.Metrics.All(m => m.Value != "—"));
        var settings = new SettingsDialog(new("Show top indicator"), new("Show usage ring"), new("Open Startup folder"),
            new("Windows startup settings"), new("Refresh now"), new("Move top indicator"), new("Connect ChatGPT"),
            new("Disable Codex"), new("Disable Claude Code"), new("Exit"), "Version 2.0.9");
        var preferences = new UserPreferences();
        settings.StripYOffsetChanged += offset =>
        {
            preferences.StripYOffset = offset;
            settings.Present(preferences, 12);
        };
        settings.Present(preferences, 12);
        Click(settings.HalfStrip);
        Check(preferences.StripYOffset == -6 && !settings.HalfStrip.IsEnabled);
        Click(settings.MoveStripUp);
        Check(preferences.StripYOffset == -7);
        Click(settings.ResetStripOffset);
        Click(settings.MoveStripDown);
        Check(preferences.StripYOffset == 1 && settings.StripYOffsetValue.Text == "+1 px");
        Click(settings.ResetStripOffset);
        Check(preferences.StripYOffset == 0);
        foreach (var scale in new[] { 1d, 1.25, 1.5, 1.75, 2, 2.25 })
        foreach (var wide in new[] { true, false })
        {
            settings.UpdateTheme(AppTheme.Light, scale);
            var width = wide ? SettingsDialog.DefaultWidth * Math.Max(1, scale * .8) : 420;
            var frame = settings.Frame;
            frame.Measure(new System.Windows.Size(width, SettingsDialog.DefaultMaxHeight));
            frame.Arrange(new Rect(0, 0, width, frame.DesiredSize.Height));
            frame.UpdateLayout();
            Check((settings.StripVisible.TranslatePoint(new System.Windows.Point(), frame).X > width * .45) == wide);
            if (wide && scale == 1) Check(settings.SettingsBody.ScrollableHeight == 0);
        }
        settings.Close();
        Console.WriteLine("PASS responsive settings and statistics layouts across all text sizes");
        return 0;
    }
}
