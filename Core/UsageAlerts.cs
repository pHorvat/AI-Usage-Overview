namespace AIUsageOverview;

internal sealed record AlertOptions(bool Enabled = true, bool Predictions = true, bool Resets = true,
    int Low = 20, int Critical = 10, DateTimeOffset? MutedUntil = null);

internal sealed class UsageAlerts
{
    private sealed class State(DateTimeOffset session, int cycle)
    {
        public DateTimeOffset Session => session;
        public int Cycle => cycle;
        public bool Low, Critical, Prediction;
        public DateTimeOffset? Last;
    }

    private readonly Dictionary<(string, string), State> _states = new();

    public IEnumerable<string> Check(ProviderView view, AlertOptions options, DateTimeOffset now)
    {
        if (view.Stale || view.Status != ProviderStatus.Ready) yield break;
        foreach (var window in view.Windows)
        {
            if (window.Trend is not { } trend || !trend.Fresh(now)) continue;
            var key = (view.Name, window.Id);
            _states.TryGetValue(key, out var state);
            var reset = state != null && state.Session == trend.SessionStart && state.Cycle != trend.Cycle;
            if (state == null || state.Session != trend.SessionStart || reset)
                _states[key] = state = new(trend.SessionStart, trend.Cycle);
            if (!options.Enabled || options.MutedUntil > now) continue;
            var label = $"{view.Name} · {UsageText.Window(window.Reading)}";
            var left = window.Reading.Remaining;
            var cooldown = now - state.Last < TimeSpan.FromMinutes(30);
            string? message = null;
            // A critical crossing takes priority even during the lower severity cooldown.
            if (left <= options.Critical && !state.Critical)
            {
                state.Low = state.Critical = true;
                message = $"Critical · {left}% left";
            }
            else if (reset && options.Resets)
                message = $"Allowance reset · {left}% left";
            else if (!cooldown && left <= options.Low && !state.Low)
            {
                state.Low = true;
                message = $"Low allowance · {left}% left";
            }
            else if (!cooldown && !state.Prediction && !state.Critical && options.Predictions &&
                trend.Forecast(now) is { Reduction: not null, Confidence: "Medium" or "High" } forecast)
            {
                state.Prediction = true;
                message = forecast.Guidance;
            }
            if (message is null) continue;
            state.Last = now;
            yield return $"{label}\n{message}";
        }
    }
}
