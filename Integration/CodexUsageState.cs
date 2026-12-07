using System.Text.Json;

namespace AIUsageOverview;

internal enum ConnectionStatus { Connecting, Ready, Retrying, MissingCodex, NeedsLogin, SigningIn, LoginFailed }
internal sealed record WindowUpdate(int UsedPercent, DateTimeOffset? ResetsAt, long? DurationMinutes, bool HasReset, bool HasDuration)
{
    public UsageWindow Apply(UsageWindow? old) => new(UsedPercent,
        HasReset ? ResetsAt : old?.ResetsAt, HasDuration ? DurationMinutes : old?.DurationMinutes);
}
internal sealed record UsageUpdate(WindowUpdate? Primary, WindowUpdate? Secondary, string? Plan,
    bool HasPrimary, bool HasSecondary, bool HasPlan)
{
    public UsageSnapshot Apply(UsageSnapshot? old, bool full) => new(
        HasPrimary ? Primary?.Apply(full ? null : old?.Primary) : full ? null : old?.Primary,
        HasSecondary ? Secondary?.Apply(full ? null : old?.Secondary) : full ? null : old?.Secondary,
        HasPlan && (full || Plan is not null) ? Plan : full ? null : old?.Plan);

    public static UsageUpdate Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Missing rate limits.");
        JsonElement limits;
        if (root.TryGetProperty("rateLimitsByLimitId", out var buckets) && buckets.ValueKind == JsonValueKind.Object && buckets.TryGetProperty("codex", out var codex))
            limits = codex;
        else if (!root.TryGetProperty("rateLimits", out limits))
            throw new InvalidDataException("Missing rate limits.");
        if (limits.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Missing rate limits.");
        if (limits.TryGetProperty("limitId", out var limitId) && limitId.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
            throw new InvalidDataException("Invalid limit identifier.");
        if (limits.TryGetProperty("limitId", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { } name && name != "codex")
            throw new UnsupportedLimitException();
        var primary = limits.TryGetProperty("primary", out var p);
        var secondary = limits.TryGetProperty("secondary", out var s);
        var plan = limits.TryGetProperty("planType", out var t);
        if (plan && t.ValueKind is not (JsonValueKind.Null or JsonValueKind.String)) throw new InvalidDataException("Invalid plan.");
        return new(primary ? ParseWindow(p) : null, secondary ? ParseWindow(s) : null,
            plan ? t.GetString() : null, primary, secondary, plan);
    }
    private static WindowUpdate? ParseWindow(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("usedPercent", out var used) ||
            used.ValueKind != JsonValueKind.Number || !used.TryGetInt32(out var percent) || percent is < 0 or > 100)
            throw new InvalidDataException("Invalid allowance percentage.");
        var hasReset = value.TryGetProperty("resetsAt", out var reset);
        DateTimeOffset? at = null;
        if (hasReset && reset.ValueKind != JsonValueKind.Null)
        {
            if (reset.ValueKind != JsonValueKind.Number || !reset.TryGetInt64(out var seconds) || seconds < -62135596800L || seconds > 253402300799L)
                throw new InvalidDataException("Invalid reset time.");
            at = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        var hasDuration = value.TryGetProperty("windowDurationMins", out var duration);
        long? minutes = null;
        if (hasDuration && duration.ValueKind != JsonValueKind.Null)
        {
            if (duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt64(out var n) || n <= 0) throw new InvalidDataException("Invalid window duration.");
            minutes = n;
        }
        return new(percent, at, minutes, hasReset, hasDuration);
    }
}
internal sealed class UnsupportedLimitException : Exception;
internal sealed record UsageSnapshot(UsageWindow? Primary, UsageWindow? Secondary, string? Plan);

internal sealed record UsageState(UsageSnapshot? Snapshot, ConnectionStatus Status, DateTimeOffset? UpdatedAt)
{
    public static UsageState Initial => new(null, ConnectionStatus.Connecting, null);
    public bool IsStale(DateTimeOffset now) => Snapshot is not null &&
        (Status != ConnectionStatus.Ready || UpdatedAt is null || now - UpdatedAt >= TimeSpan.FromMinutes(20));
    public string StatusText(DateTimeOffset now) => Status switch
    {
        ConnectionStatus.Connecting => "Connecting to Codex…",
        ConnectionStatus.MissingCodex => "Codex not found. Install Codex, then refresh.",
        ConnectionStatus.NeedsLogin => "Connect ChatGPT to view your allowance.",
        ConnectionStatus.SigningIn => "Finish signing in in your browser.",
        ConnectionStatus.LoginFailed => "Sign-in did not complete. Try connecting again.",
        _ when IsStale(now) => "Last known usage · " + UsageText.Age(UpdatedAt, now) + " · retrying",
        ConnectionStatus.Retrying => "Allowance request interrupted. Reconnecting to Codex automatically.",
        _ when Snapshot?.Primary is null => Snapshot?.Secondary is null ? "No allowance window supplied by Codex." : "Primary allowance unavailable.",
        _ => "Updated " + UsageText.Age(UpdatedAt, now)
    };
}
internal sealed record RecoveryInfo(string Cause, bool Trying, DateTimeOffset? NextAttempt)
{
    public string Details => "Request: account/rateLimits/read via local Codex app-server. Refresh retries now.";
    public static string CauseFor(Exception error) => error switch
    {
        TimeoutException => "Codex did not answer the allowance request in time.",
        RpcFailure { NeedsLogin: true } => "Codex reported that the ChatGPT sign-in needs attention.",
        RpcFailure => "Codex rejected the allowance request.",
        IOException => "The local Codex app-server connection was interrupted.",
        InvalidDataException => "Codex returned allowance data the app could not read.",
        _ => "The allowance request did not complete."
    };
    public string Action => Trying
        ? "Now: checking the Codex connection and requesting your allowance."
        : NextAttempt is { } at
            ? $"Next: check the Codex connection and request your allowance at {at.ToLocalTime():HH:mm:ss}."
            : "Next: check the Codex connection and request your allowance.";
}
internal sealed class RefreshSchedule(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private int _failures;
    private int _unchanged;
    private UsageSnapshot? _lastSnapshot;
    public DateTimeOffset Next { get; private set; } = DateTimeOffset.MinValue;
    public bool Due => _clock.GetUtcNow() >= Next;
    public void Succeeded(UsageSnapshot snapshot, bool onDemand = false)
    {
        _failures = 0;
        var now = _clock.GetUtcNow();
        if (onDemand && Next > now)
        {
            Changed(snapshot);
            return;
        }
        _unchanged = !onDemand && snapshot == _lastSnapshot ? Math.Min(_unchanged + 1, 4) : 0;
        _lastSnapshot = snapshot;
        int[] minutes = [1, 2, 5, 10, 15];
        Next = now.AddMinutes(minutes[_unchanged]);
        CapAtReset(snapshot, now);
    }
    public void Changed(UsageSnapshot snapshot)
    {
        if (snapshot == _lastSnapshot) return;
        _lastSnapshot = snapshot;
        _unchanged = -1;
        var now = _clock.GetUtcNow();
        if (Next > now.AddMinutes(1)) Next = now.AddMinutes(1);
        CapAtReset(snapshot, now);
    }
    private void CapAtReset(UsageSnapshot snapshot, DateTimeOffset now)
    {
        var reset = new[] { snapshot.Primary?.ResetsAt, snapshot.Secondary?.ResetsAt }
            .Where(value => value > now).Min();
        if (reset is { } at && at.AddSeconds(30) < Next) Next = at.AddSeconds(30);
    }
    public void Failed()
    {
        int[] delays = [15, 30, 60, 120, 300];
        Next = _clock.GetUtcNow().AddSeconds(delays[_failures]);
        _failures = Math.Min(_failures + 1, delays.Length - 1);
    }
    public void Now() => Next = DateTimeOffset.MinValue;
}
