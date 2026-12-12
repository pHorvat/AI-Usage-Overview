using System.Windows;
using System.Windows.Media;
using Pen = System.Windows.Media.Pen;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;

namespace AIUsageOverview;

internal sealed record UsageMetric(string Label, string Value);

internal sealed class ChartRow(UsageTrend trend, DateTimeOffset now, int hours, AppTheme theme, ProviderView view)
{
    public UsageTrend Trend => trend;
    public bool ShowHistory { get; init; }
    public DateTimeOffset Now => now;
    public int Hours => hours;
    public AppTheme Theme => theme;
    public UsageForecast Forecast { get; } = trend.Forecast(now, !view.Stale && view.Status == ProviderStatus.Ready);
    public string Title => UsageText.Window(trend.Reading);
    public string Remaining => $"{trend.Reading.Remaining}% left";
    public string Used => $"{trend.Reading.UsedPercent}% used";
    public bool HasHistory => trend.Points.Count(p => p.At <= now && (now - p.At).TotalHours <= hours) >= 2;
    private string Horizon => hours switch { 1 => "20m", 5 => "1h 40m", _ => "8h" };
    public string Axis => $"Last {hours}h · 0–100% used" +
        (Forecast.Pace > 0 || Forecast.Safe > 0 ? $" · Next {Horizon}" : "") +
        (Forecast.Pace > 0 ? "\nDashed forecast" : "") +
        (Forecast.Safe > 0 ? (Forecast.Pace > 0 ? " · " : "\n") + "Dotted safe pace" : "") +
        (trend.Points.Any(p => p.Reset && (now - p.At).TotalHours <= hours) ? "\nVertical ticks = resets" : "");
    public IEnumerable<UsageMetric> Metrics
    {
        get
        {
            if (Forecast.Pace is double pace)
                yield return new("Current pace", UsageForecast.Rate(pace));
            if (Forecast.Safe is > 0)
                yield return new("Safe pace until reset", UsageForecast.Rate(Forecast.Safe));
            yield return new("Used this session", $"{trend.SessionUsed}%");
            if (Forecast.Confidence != "—")
                yield return new("Forecast confidence", Forecast.Confidence);
        }
    }

    public IEnumerable<UsageMetric> Averages
    {
        get
        {
            var elapsed = (trend.Latest - trend.PaceStart).TotalMinutes;
            if (elapsed >= 15 && Forecast.Recent.HasValue)
                yield return new("15-minute average", UsageForecast.Rate(Forecast.Recent));
            if (elapsed >= 60 && Forecast.Hour.HasValue)
                yield return new("1-hour average", UsageForecast.Rate(Forecast.Hour));
            if (trend.SessionRate.HasValue && (trend.Latest - trend.SessionStart).TotalMinutes >= 5)
                yield return new("Session average", UsageForecast.Rate(trend.SessionRate));
        }
    }

    public string Headline => Forecast.Limit is { } limit
        ? $"Likely to run out by {LocalTime(limit)}"
        : Forecast.Guidance;

    private string LocalTime(DateTimeOffset time) => time.ToLocalTime().ToString(
        time.ToLocalTime().Date == now.ToLocalTime().Date ? "t" : "g");

    public string Explanation
    {
        get
        {
            if (view.Stale || view.Status != ProviderStatus.Ready || !trend.Fresh(now))
                return "These figures reflect the last report.";
            if (Forecast.Reduction is int cut)
                return $"Reduce usage by {UsageForecast.FormatReduction(cut)} to last until reset.";
            if (Forecast.Pace is null && trend.Reading.Remaining > 0)
                return "A forecast needs at least 5 minutes of readings and an increase in usage.";
            if (trend.Reading.ResetsAt is { } reset)
                return $"Allowance resets at {LocalTime(reset)}.";
            return "Reset time unavailable.";
        }
    }
    public Brush Ink => DesktopTheme.Brush(theme.HighContrast ? theme.Foreground :
        Forecast.Reduction.HasValue || trend.Reading.Remaining == 0 ? theme.Accent(0) :
        Forecast.Pace > 0 && Forecast.Safe.HasValue ? theme.Accent(100) : theme.Foreground);
}

internal sealed class UsageChart : FrameworkElement
{
    public UsageChart() => DataContextChanged += (_, _) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        if (DataContext is not ChartRow row || ActualWidth < 6) return;
        var forecast = row.Forecast;
        var trend = row.Trend;
        var future = forecast.Pace > 0 || forecast.Safe > 0;
        var width = ActualWidth - 6;
        var present = future ? width * .75 : width;
        var height = ActualHeight - 6;
        double X(DateTimeOffset at) => 3 + present * (1 + (at - row.Now).TotalHours / row.Hours);
        double Y(double used) => 3 + height * (1 - used / 100);
        var grid = new Pen(DesktopTheme.Brush(row.Theme.Border), 1);
        var ink = DesktopTheme.Brush(row.Theme.Foreground);
        var accent = DesktopTheme.Brush(row.Theme.Accent(100));
        var history = new Pen(ink, 2);
        foreach (var level in new[] { 0, 50, 100 })
            dc.DrawLine(grid, new(3, Y(level)), new(3 + width, Y(level)));
        if (future) dc.DrawLine(grid, new(3 + present, 0), new(3 + present, ActualHeight));
        Point? previous = null;
        foreach (var sample in trend.Points)
        {
            var x = X(sample.At);
            if (x < 3 || x > 3 + present) continue;
            var point = new Point(x, Y(sample.Used));
            if (sample.Reset) dc.DrawLine(new Pen(accent, 2), new(x, 0), new(x, ActualHeight));
            if (!sample.Gap && previous is Point start) dc.DrawLine(history, start, point);
            else dc.DrawEllipse(ink, null, point, 2, 2);
            previous = point;
        }
        if (previous is not Point last) return;
        void Project(double? rate, Brush brush, DashStyle style)
        {
            if (rate is not > 0) return;
            var hours = Math.Min((row.Now - trend.Latest).TotalHours + row.Hours / 3d, trend.Reading.Remaining / rate.Value);
            if (trend.Reading.ResetsAt is { } reset) hours = Math.Min(hours, (reset - trend.Latest).TotalHours);
            var end = new Point(last.X + present * hours / row.Hours, Y(trend.Reading.UsedPercent + rate.Value * hours));
            dc.DrawLine(new Pen(brush, 2) { DashStyle = style }, last, end);
        }
        Project(forecast.Safe, accent, DashStyles.Dot);
        Project(forecast.Pace, row.Ink, DashStyles.Dash);
        dc.DrawEllipse(ink, null, last, 3, 3);
    }
}
