using System.Collections.Immutable;

namespace AIUsageOverview;

internal readonly record struct UsagePoint(DateTimeOffset At, int Used, bool Reset = false, bool Gap = false);

internal sealed record UsageForecast(double? Recent, double? Hour, double? Pace, double? Safe,
    DateTimeOffset? Limit, string Confidence, string Guidance, int? Reduction = null)
{
    public static string FormatReduction(int reduction) => reduction == 100 ? "over 99%" : $"{reduction}%";
    public static string Rate(double? rate) => rate switch
    {
        null => "—", > 0 and < .01 => "<0.01%/hr", _ => $"{rate:0.##}%/hr"
    };
}

internal sealed record UsageTrend(DateTimeOffset Started, int InitialUsed, DateTimeOffset Latest, UsageWindow Reading,
    DateTimeOffset SessionStart, int SessionUsed, DateTimeOffset PaceStart, int PaceBaseline,
    ImmutableList<UsagePoint> Points, int Cycle)
{
    public double? SessionRate => Latest > SessionStart ? SessionUsed / (Latest - SessionStart).TotalHours : null;
    public bool Fresh(DateTimeOffset now) => now - Latest < TimeSpan.FromMinutes(20) && !(Reading.ResetsAt <= now);

    // Interpolate at the range boundary so irregular polling doesn't inflate short-term rates.
    private double? Rate(int minutes)
    {
        if (Latest <= PaceStart) return null;
        if ((Latest - PaceStart).TotalMinutes <= minutes)
            return (Reading.UsedPercent - PaceBaseline) / (Latest - PaceStart).TotalHours;
        var boundary = Latest.AddMinutes(-minutes);
        for (var i = Points.Count - 2; i >= 0; i--)
        {
            var a = Points[i];
            if (a.At > boundary) continue;
            var b = Points[i + 1];
            var used = a.Used + (b.Used - a.Used) * ((boundary - a.At) / (b.At - a.At));
            return (Reading.UsedPercent - used) * 60 / minutes;
        }
        return null;
    }

    public UsageForecast Forecast(DateTimeOffset now, bool connected = true)
    {
        var reset = Reading.ResetsAt;
        if (!connected || !Fresh(now))
            return new(null, null, null, null, null, "—", "Waiting for fresh usage");
        if (Reading.Remaining == 0)
            return new(null, null, null, 0, null, "—", "Limit reached");
        double? safe = reset is { } end ? Reading.Remaining / (end - Latest).TotalHours : null;
        var recent = Rate(15);
        var hour = Rate(60);
        var span = (Latest - PaceStart).TotalMinutes;
        if ((span < 5 && Reading.UsedPercent <= PaceBaseline) || recent is null || hour is null)
            return new(recent, hour, null, safe, null, "—", "Learning your pace");
        if (recent == 0)
            return new(recent, hour, 0, safe, null, "—", "No recent increase");

        var average = (Reading.UsedPercent - PaceBaseline) * 60 / span;
        var pace = .6 * recent.Value + .3 * hour.Value + .1 * average;
        var changes = 0;
        for (var i = Points.Count - 1; i > 0 && Points[i].At > PaceStart && (Latest - Points[i].At).TotalHours <= 1; i--)
            if (Points[i].Used > Points[i - 1].Used) changes++;
        var confidence = span >= 30 && changes >= 4 && Math.Abs(recent.Value - hour.Value) < pace * .4
            ? "High" : span >= 10 && changes >= 2 ? "Medium" : "Low";
        if (safe is double budget && pace <= budget)
            return new(recent, hour, pace, safe, null, confidence, "Likely to last until reset");
        var hoursLeft = Reading.Remaining / pace;
        if (hoursLeft >= (DateTimeOffset.MaxValue - Latest).TotalHours)
            return new(recent, hour, pace, safe, null, confidence, "Estimate unavailable");
        var limit = Latest.AddHours(hoursLeft);
        if (limit <= now)
            return new(recent, hour, pace, safe, null, confidence, "Awaiting fresh estimate");
        var local = limit.ToLocalTime();
        var when = local.Date == now.ToLocalTime().Date ? local.ToString("t") : local.ToString("g");
        var guidance = $"Estimated limit at {when}";
        int? reduction = null;
        if (reset is { } deadline && safe is double target)
        {
            var early = deadline - limit;
            reduction = (int)Math.Ceiling(100 * (1 - target / pace));
            guidance += $"\n{(int)early.TotalHours}h {early.Minutes:D2}m early · Reduce pace by {UsageForecast.FormatReduction(reduction.Value)}";
        }
        return new(recent, hour, pace, safe, limit, confidence, guidance, reduction);
    }
}

internal sealed class UsageHistory
{
    private readonly Dictionary<string, UsageTrend> _trends = new();
    public void Clear() => _trends.Clear();

    // The Claude cache carries per-fetch sub-second jitter and the panel shows minutes, while a real new window moves the reset by hours.
    private static bool SameReset(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b is null : b is { } other && (a.Value - other).Duration() < TimeSpan.FromHours(1);

    public void Observe(string id, UsageWindow? reading, DateTimeOffset at)
    {
        if (reading is null)
        {
            _trends.Remove(id);
            return;
        }
        var used = reading.UsedPercent;
        if (!_trends.TryGetValue(id, out var old) || reading.DurationMinutes != old.Reading.DurationMinutes)
        {
            _trends[id] = new(at, used, at, reading, at, 0, at, used, ImmutableList.Create(new UsagePoint(at, used)), 0);
            return;
        }
        if (at <= old.Latest) return;
        var reset = old.Reading.ResetsAt is { } prior && prior <= at && !SameReset(reading.ResetsAt, prior);
        var restart = reset || used < old.Reading.UsedPercent || !SameReset(old.Reading.ResetsAt, reading.ResetsAt) ||
            (reading.ResetsAt is null && reading.DurationMinutes is long minutes && (at - old.Started).TotalMinutes >= minutes);
        var gap = at - old.Latest >= TimeSpan.FromMinutes(20);
        var points = old.Points;
        // Keep the latest sample per minute plus the baseline and cycle boundaries.
        if (!restart && !gap && points.Count > 1 && !points[^1].Reset && !points[^1].Gap &&
            old.Latest.UtcTicks / TimeSpan.TicksPerMinute == at.UtcTicks / TimeSpan.TicksPerMinute)
            points = points.RemoveAt(points.Count - 1);
        while (points.Count > 0 && (at - points[0].At > TimeSpan.FromDays(1) || points.Count >= 1442))
            points = points.RemoveAt(0);
        points = points.Add(new(at, used, reset, gap || restart));
        var delta = reset ? used : Math.Max(0, used - old.Reading.UsedPercent);
        _trends[id] = new(restart ? at : old.Started, restart ? used : old.InitialUsed, at, reading,
            old.SessionStart, old.SessionUsed + delta, restart || gap ? at : old.PaceStart,
            restart || gap ? used : old.PaceBaseline, points, old.Cycle + (reset ? 1 : 0));
    }

    public AllowanceWindow Attach(AllowanceWindow window) =>
        window with { Trend = _trends.GetValueOrDefault(window.Id) };
}
