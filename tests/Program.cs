using AIUsageOverview;
using System.Text.Json;
using System.Threading.Channels;
using System.Diagnostics;
using System.Security.Cryptography;

internal static class Tests
{
    private sealed class ReleaseResponseHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }

    private static int _count;
    private const string Full = "{\"rateLimits\":{\"limitId\":\"codex\",\"primary\":{\"usedPercent\":62,\"windowDurationMins\":300,\"resetsAt\":1800000000},\"secondary\":{\"usedPercent\":10,\"windowDurationMins\":10080}}}";
    [STAThread]
    private static int Main(string[] args) => args is ["--test-duplicate", var id] && Guid.TryParseExact(id, "N", out _)
        ? DuplicateLaunch(id) : args.Contains("--stats-ui") ? StatisticsTests.Layout()
        : args.Contains("--ui") ? UiTests.Run(args.Contains("--skip-shell-registration"))
        : args.Contains("--live") ? LiveCheck().GetAwaiter().GetResult() : RunAll().GetAwaiter().GetResult();
    private static string TestInstanceName(string id) => "Local\\AIUsageOverview-test-" + id;

    private static int DuplicateLaunch(string id)
    {
        var name = TestInstanceName(id);
        using var mutex = new Mutex(false, name, out var first);
        return !first && InstanceActivation.TryShow(name) ? 0 : 1;
    }

    private static void CheckDuplicateLaunch()
    {
        var id = Guid.NewGuid().ToString("N");
        var name = TestInstanceName(id);
        using (var mutex = new Mutex(false, name, out var first))
        {
            Check(first);
            var requests = 0;
            using (var activation = new InstanceActivation(name, reply =>
            {
                Interlocked.Increment(ref requests);
                reply();
            }))
            {
                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                    if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                        start.ArgumentList.Add(typeof(Tests).Assembly.Location);
                    start.ArgumentList.Add("--test-duplicate");
                    start.ArgumentList.Add(id);
                    using var child = Process.Start(start)!;
                    Check(child.WaitForExit(6000) && child.ExitCode == 0 && Volatile.Read(ref requests) == attempt);
                }
                Check(!InstanceActivation.TryShow(name + "-other", 30));
            }
            Check(!InstanceActivation.TryShow(name, 30));
        }
        using var restarted = new Mutex(false, name, out var fresh);
        Check(fresh);
    }

    // Read-only: runs /usage in a hidden Claude Code console. It never accepts the folder trust prompt.
    private static async Task ClaudeLiveCheck()
    {
        try
        {
            var report = await new ClaudeUsageProbe(new ClaudeSetup().ProbeDirectory).ReadAsync(DateTimeOffset.UtcNow, default);
            Console.WriteLine($"PASS live Claude read: windows={report?.Windows.Count ?? 0}");
        }
        catch (Exception error) when (error is ClaudeNotFoundException or ClaudeTrustRequiredException)
        {
            Console.WriteLine($"SKIP live Claude read: {error.GetType().Name}");
        }
        catch (Exception error) { Console.Error.WriteLine($"Live Claude read failed: {error.GetType().Name}"); }
    }

    private static async Task<int> LiveCheck()
    {
        try
        {
            await using var client = new CodexUsageClient();
            var read = await client.ReadRateLimitsAsync(default);
            var snapshot = read.Update.Apply(null, true);
            Console.WriteLine($"PASS live read: primary={snapshot.Primary is not null}, secondary={snapshot.Secondary is not null}");
            await ClaudeLiveCheck();
            return 0;
        }
        catch (Exception error)
        {
            var reason = error is IOException ? error.Message switch
            {
                "Account changed during read." => "account changed during read",
                "Codex disconnected." => "app-server disconnected",
                "Could not start Codex." => "app-server did not start",
                _ => "other I/O error"
            } : "other error";
            Console.Error.WriteLine($"Live read failed: {error.GetType().Name} ({reason})");
            return 1;
        }
    }
    private static async Task<int> RunAll()
    {
        try
        {
            Run("duplicate launches activate the existing process and release on exit", CheckDuplicateLaunch);
            Run("bounded history, session totals and rolling rates", StatisticsTests.History);
            Run("usage alert thresholds, mute, cooldown and reset", StatisticsTests.Alerts);
            Run("notification settings round trip", StatisticsTests.Preferences);
            Run("usage forecast follows report timestamps and respects resets", () =>
            {
                var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
                var now = start.AddMinutes(10);
                var history = new UsageHistory();
                var first = new UsageWindow(60, start.AddHours(2), 300);
                var latest = first with { UsedPercent = 70 };
                history.Observe("primary", first, start);
                history.Observe("primary", latest, start.AddMinutes(2));
                UsageTrend Trend() => history.Attach(new("primary", latest)).Trend!;
                Check(Trend().Forecast(now).Pace == 300);
                history.Observe("primary", latest, now);
                history.Observe("primary", latest, now);
                history.Observe("secondary", first, now.AddMinutes(1));
                Check(Trend().Latest == now && Trend().Started == start);
                Check(Trend().Forecast(now).Pace == 60);
                Check(Trend().Forecast(now).Limit == now.AddMinutes(30));
                Check(Trend().Forecast(now.AddMinutes(20)).Pace is null);
                history.Observe("primary", latest, start.AddMinutes(30));
                Check(Trend().Forecast(start.AddMinutes(30)).Pace is null);
                history.Observe("primary", first, start.AddMinutes(31));
                Check(Trend().Started == start.AddMinutes(31));
                history.Observe("primary", latest with { ResetsAt = start.AddHours(7) }, start.AddMinutes(40));
                Check(Trend().Started == start.AddMinutes(40));
                history.Observe("primary", latest with { UsedPercent = 100 }, now.AddHours(1));
                Check(Trend().Forecast(now.AddHours(1)).Guidance.Contains("Limit reached"));
                history.Clear();
                Check(history.Attach(new("primary", latest)).Trend is null);
            });
            Run("reset jitter below an hour does not restart pace", () =>
            {
                var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
                var reset = start.AddHours(3);
                var history = new UsageHistory();
                var window = new UsageWindow(30, reset.AddMilliseconds(465), 300);
                history.Observe("claude", window, start);
                history.Observe("claude", window with { UsedPercent = 31, ResetsAt = reset }, start.AddMinutes(1));
                var latest = window with { UsedPercent = 31, ResetsAt = reset.AddMilliseconds(512) };
                history.Observe("claude", latest, start.AddMinutes(2));
                var trend = history.Attach(new("claude", latest)).Trend!;
                Check(trend.PaceStart == start && trend.Started == start && trend.Cycle == 0);
                Check(trend.Forecast(start.AddMinutes(2)).Pace is not null);
            });
            Run("full read replaces missing secondary", () =>
            {
                var old = Parse(Full).Apply(null, true);
                var next = Parse("{\"rateLimits\":{\"primary\":{\"usedPercent\":80}}}").Apply(old, true);
                Check(next.Secondary is null && next.Primary?.ResetsAt is null);
            });
            Run("partial notification preserves omitted window and metadata", () =>
            {
                var old = Parse(Full).Apply(null, true);
                var next = Parse("{\"rateLimits\":{\"primary\":{\"usedPercent\":80}}}").Apply(old, false);
                Check(next.Primary?.Remaining == 20 && next.Primary.ResetsAt == old.Primary?.ResetsAt && next.Secondary == old.Secondary);
            });
            Run("explicit null clears a window and its metadata", () =>
            {
                var old = Parse(Full).Apply(null, true);
                var next = Parse("{\"rateLimits\":{\"secondary\":null,\"primary\":{\"usedPercent\":80,\"resetsAt\":null}}}").Apply(old, false);
                Check(next.Secondary is null && next.Primary?.ResetsAt is null);
            });
            foreach (var value in new[] { "-1", "101", "1.5", "\"oops\"", "null" })
                Run("reject invalid percentage " + value, () => Throws<InvalidDataException>(() => Parse("{\"rateLimits\":{\"primary\":{\"usedPercent\":" + value + "}}}")));
            Run("reject invalid time", () => Throws<InvalidDataException>(() => Parse("{\"rateLimits\":{\"primary\":{\"usedPercent\":5,\"resetsAt\":9223372036854775807}}}")));
            Run("ignore unrelated limit", () => Throws<UnsupportedLimitException>(() => Parse("{\"rateLimits\":{\"limitId\":\"other\"}}")));
            Run("prefer the codex bucket in a multi-bucket snapshot", () =>
            {
                var update = Parse("{\"rateLimits\":{\"limitId\":\"other\"},\"rateLimitsByLimitId\":{\"codex\":{\"primary\":{\"usedPercent\":12}}}}");
                Check(update.Apply(null, true).Primary?.Remaining == 88);
            });
            Run("reject invalid limit identifier", () => Throws<InvalidDataException>(() => Parse("{\"rateLimits\":{\"limitId\":42}}")));
            Run("unavailable plan metadata in notifications preserves the known plan", () =>
            {
                var old = Parse("{\"rateLimits\":{\"planType\":\"plus\"}}").Apply(null, true);
                var update = Parse("{\"rateLimits\":{\"planType\":null}}");
                Check(update.Apply(old, false).Plan == "plus" && update.Apply(old, true).Plan is null);
            });
            Run("freshness changes without changing state", () =>
            {
                var now = DateTimeOffset.UtcNow;
                var state = new UsageState(Parse(Full).Apply(null, true), ConnectionStatus.Ready, now);
                Check(!state.IsStale(now.AddMinutes(19)) && state.IsStale(now.AddMinutes(20)));
                Check((state with { Status = ConnectionStatus.Retrying }).IsStale(now));
                Check((state with { Status = ConnectionStatus.Retrying }).StatusText(now).Contains("Last known"));
            });
            Run("countdown never invents reset", () =>
            {
                var now = DateTimeOffset.UtcNow;
                Check(UsageText.Reset(now.AddSeconds(-1), now) == "Awaiting reset update");
                Check(UsageText.Reset(null, now) == "Reset time unavailable");
                Check(UsageText.Reset(now.AddHours(3.5), now) == "Resets in 3h 30m");
                Check(UsageText.Window(new(0, null, 720)) == "12-hour window");
                Check(UsageText.Window(new(0, null, 15)) == "15-minute window");
            });
            Run("unchanged usage slows polling and a changed reading resets it", () =>
            {
                var clock = new FakeClock(); var schedule = new RefreshSchedule(clock);
                var snapshot = new UsageSnapshot(new UsageWindow(20, null, 300), null, null);
                foreach (var minutes in new[] { 1, 2, 5, 10, 15, 15 })
                { schedule.Succeeded(snapshot); Check(schedule.Next == clock.GetUtcNow().AddMinutes(minutes)); clock.Advance(TimeSpan.FromMinutes(minutes)); }
                schedule.Succeeded(snapshot);
                schedule.Changed(snapshot with { Primary = new UsageWindow(25, null, 300) });
                Check(schedule.Next == clock.GetUtcNow().AddMinutes(1));
                schedule.Succeeded(snapshot with { Primary = new UsageWindow(25, null, 300) });
                Check(schedule.Next == clock.GetUtcNow().AddMinutes(1));
                schedule.Succeeded(snapshot with { Primary = new UsageWindow(30, null, 300) });
                Check(schedule.Next == clock.GetUtcNow().AddMinutes(1));
            });
            Run("manual refresh keeps the automatic deadline and can bring it forward when usage changes", () =>
            {
                var clock = new FakeClock(); var schedule = new RefreshSchedule(clock);
                var snapshot = new UsageSnapshot(new UsageWindow(20, null, 300), null, null);
                schedule.Succeeded(snapshot, onDemand: true);
                Check(schedule.Next == clock.GetUtcNow().AddMinutes(1));
                clock.Advance(TimeSpan.FromMinutes(1));
                schedule.Succeeded(snapshot);
                var next = clock.GetUtcNow().AddMinutes(2);
                Check(schedule.Next == next);
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    clock.Advance(TimeSpan.FromSeconds(10));
                    schedule.Succeeded(snapshot, onDemand: true);
                    Check(schedule.Next == next);
                }
                clock.Advance(next - clock.GetUtcNow());
                schedule.Succeeded(snapshot);
                Check(schedule.Next == clock.GetUtcNow().AddMinutes(5));
                var changed = snapshot with { Primary = new UsageWindow(25, null, 300) };
                schedule.Succeeded(changed, onDemand: true);
                Check(schedule.Next == clock.GetUtcNow().AddMinutes(1));
                clock.Advance(TimeSpan.FromMinutes(1));
                schedule.Succeeded(changed, onDemand: true);
                Check(schedule.Next == clock.GetUtcNow().AddMinutes(1));
            });
            Run("polling checks soon after an upcoming reset and failures back off", () =>
            {
                var clock = new FakeClock(); var schedule = new RefreshSchedule(clock);
                var snapshot = new UsageSnapshot(new UsageWindow(20, clock.GetUtcNow().AddMinutes(3), 300), null, null);
                schedule.Succeeded(snapshot); schedule.Succeeded(snapshot); schedule.Succeeded(snapshot);
                Check(schedule.Next == clock.GetUtcNow().AddMinutes(3).AddSeconds(30));
                foreach (var delay in new[] { 15, 30, 60, 120, 300, 300 })
                { schedule.Failed(); Check(schedule.Next == clock.GetUtcNow().AddSeconds(delay)); clock.Advance(TimeSpan.FromSeconds(delay)); Check(schedule.Due); }
                schedule.Succeeded(snapshot);
                schedule.Failed(); Check(schedule.Next == clock.GetUtcNow().AddSeconds(15));
            });
            Run("settings migration preserves unknown fields", () =>
            {
                var directory = Path.Combine(Path.GetTempPath(), "AIUsageOverview-tests-" + Guid.NewGuid());
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "settings.json");
                var previousTemporaryFile = path + ".tmp";
                try
                {
                    File.WriteAllText(path, "{\"taskbarUsageRingEnabled\":true,\"futurePreference\":42}");
                    var preferences = new UserPreferences(path); preferences.Load();
                    Check(preferences.RingEnabled && preferences.StripVisible && preferences.StripPosition == 0.5 && preferences.StripWidth == 210 &&
                        !preferences.StripDesktopOnly && preferences.StripHoverDelay == UserPreferences.DefaultStripHoverDelay &&
                        preferences.HiddenProviders.Count == 0 && !preferences.DarkTheme && preferences.TextSizePercent == 100);
                    preferences.StripVisible = false; preferences.StripPosition = 0.37; preferences.StripWidth = 330;
                    Check(preferences.StripYOffset == 0);
                    preferences.StripDesktopOnly = true; preferences.StripHoverDelay = 0; preferences.StripYOffset = -4;
                    preferences.DarkTheme = true; preferences.TextSizePercent = 175;
                    preferences.HiddenProviders.Add(ClaudeUsageProvider.ProviderId);
                    preferences.LastUpdateCheckUtc = DateTimeOffset.Parse("2026-09-29T12:00:00Z");
                    File.WriteAllText(previousTemporaryFile, "previous save");
                    using (File.Open(previousTemporaryFile, FileMode.Open, FileAccess.Read, FileShare.None))
                        Check(preferences.Save());
                    Check(File.ReadAllText(previousTemporaryFile) == "previous save" && Directory.GetFiles(directory).Length == 2);
                    var next = new UserPreferences(path); next.Load();
                    Check(!next.StripVisible && next.RingEnabled && next.StripPosition == 0.37 && next.StripWidth == 330 &&
                        next.StripDesktopOnly && next.StripHoverDelay == 0 && next.StripYOffset == -4 &&
                        next.DarkTheme && next.TextSizePercent == 175 &&
                        next.LastUpdateCheckUtc == preferences.LastUpdateCheckUtc &&
                        next.HiddenProviders.SetEquals([ClaudeUsageProvider.ProviderId]));
                    Check(File.ReadAllText(path).Contains("futurePreference"));
                    File.WriteAllText(path, "{\"stripAlignment\":\"Right\"}");
                    var legacy = new UserPreferences(path); legacy.Load(); Check(legacy.StripPosition == 1);
                    File.WriteAllText(path, "{\"stripAlignment\":\"Unrecognized\",\"stripWidth\":900,\"stripHoverDelayMs\":-1,\"darkTheme\":\"yes\",\"textSizePercent\":300}");
                    var invalid = new UserPreferences(path); invalid.Load();
                    Check(invalid.StripPosition == 0.5 && invalid.StripWidth == 210 && !invalid.DarkTheme && invalid.TextSizePercent == 100);
                    Check(invalid.StripHoverDelay == UserPreferences.DefaultStripHoverDelay);
                    File.WriteAllText(path, "corrupt"); var corrupt = new UserPreferences(path); corrupt.Load(); Check(corrupt.StripVisible && !corrupt.RingEnabled);
                }
                finally { File.Delete(previousTemporaryFile); File.Delete(path); Directory.Delete(directory); }
            });
            Run("legacy settings import is one-time and keeps an explicitly empty tool list", () =>
            {
                var root = Directory.CreateTempSubdirectory("usage-settings-");
                var legacy = Path.Combine(root.FullName, "old.json");
                var canonical = Path.Combine(root.FullName, "new.json");
                try
                {
                    File.WriteAllText(legacy, """{"stripPosition":0.29,"stripVisible":false,"taskbarUsageRingEnabled":true}""");
                    var first = new UserPreferences(canonical, legacy);
                    first.Load();
                    Check(first.StripPosition == 0.29 && !first.StripVisible && first.RingEnabled &&
                        first.EnabledProviders?.SetEquals(["codex"]) == true);
                    first.EnabledProviders!.Clear();
                    Check(first.Save());
                    var second = new UserPreferences(canonical, legacy);
                    second.Load();
                    Check(second.EnabledProviders?.Count == 0 && File.ReadAllText(legacy).Contains("0.29"));
                    second.EnabledProviders!.Add("third-tool");
                    Check(second.Save());
                    first.Load();
                    Check(first.EnabledProviders?.SetEquals(["third-tool"]) == true);
                }
                finally { root.Delete(recursive: true); }
            });
            Run("visibility persists when the original preferences are read-only", () =>
            {
                var root = Directory.CreateTempSubdirectory("usage-readonly-");
                var path = Path.Combine(root.FullName, "preferences.json");
                try
                {
                    File.WriteAllText(path, """{"hiddenProviders":["claude-code"],"stripWidth":330}""");
                    File.SetAttributes(path, FileAttributes.ReadOnly);
                    var prefs = new UserPreferences(path);
                    prefs.Load();
                    Check(prefs.HiddenProviders.Remove("claude-code") && prefs.Save());
                    var reloaded = new UserPreferences(path);
                    reloaded.Load();
                    Check(reloaded.HiddenProviders.Count == 0 && reloaded.StripWidth == 330 && reloaded.Save());
                    Check(File.ReadAllText(path).Contains("claude-code"));
                }
                finally
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    root.Delete(recursive: true);
                }
            });
            Run("preferences migrate the older settings file without replacing it", () =>
            {
                var root = Directory.CreateTempSubdirectory("usage-preferences-");
                var previous = Path.Combine(root.FullName, "settings.json");
                var legacy = Path.Combine(root.FullName, "legacy.json");
                var canonical = Path.Combine(root.FullName, "preferences.json");
                const string original = """{"stripWidth":330,"enabledProviders":[],"darkTheme":true,"futurePreference":42}""";
                try
                {
                    File.WriteAllText(previous, original);
                    File.WriteAllText(legacy, """{"stripWidth":120}""");
                    var preferences = new UserPreferences(canonical, legacy, previous);
                    using (File.Open(previous, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        preferences.Load();
                        Check(File.Exists(canonical) && File.ReadAllText(canonical).Contains("futurePreference"));
                        Check(preferences.StripWidth == 330 && preferences.DarkTheme && preferences.EnabledProviders?.Count == 0);
                        preferences.StripWidth = 390;
                        Check(preferences.Save());
                    }
                    Check(File.ReadAllText(previous) == original);
                    var reloaded = new UserPreferences(canonical, legacy, previous);
                    reloaded.Load();
                    Check(reloaded.StripWidth == 390 && reloaded.DarkTheme && reloaded.EnabledProviders?.Count == 0);
                }
                finally { root.Delete(recursive: true); }
            });
            await RunAsync("coordinator routes lifecycle to three providers and drops removed events", async () =>
            {
                var coordinator = new UsageProviders();
                var first = new FakeUsageProvider("first");
                var second = new FakeUsageProvider("second");
                var third = new FakeUsageProvider("third");
                var changes = 0;
                coordinator.Changed += () => changes++;
                coordinator.Add(first);
                coordinator.Add(second);
                coordinator.Add(third);
                coordinator.Refresh();
                coordinator.Remove(second.Id);
                second.Publish();
                coordinator.Resume();
                Check(coordinator.Find(first.Id) == first && coordinator.Find(second.Id) is null && coordinator.Find(third.Id) == third);
                Check(first.Refreshes == 2 && second.Refreshes == 1 && third.Refreshes == 2 && changes == 1);
                var thirdView = third.View(DateTimeOffset.UtcNow);
                Check(thirdView.Windows.Count == 3 && thirdView.Primary?.Remaining == 70 && thirdView.Details.Count() == 2);
                await coordinator.DisposeAsync();
                Check(first.Disposed && second.Disposed && third.Disposed);
            });
            await RunAsync("Claude reads /usage automatically without a helper, prompt or settings changes", async () =>
            {
                var root = Directory.CreateTempSubdirectory("usage-claude-");
                try
                {
                    var setup = new ClaudeSetup(root.FullName, Path.Combine(root.FullName, "data"));
                    var path = Path.Combine(root.FullName, ".claude.json");
                    var custom = """{"statusLine":{"type":"command","command":"keep existing"}}""";
                    File.WriteAllText(setup.SettingsPath, custom);
                    await using var provider = new ClaudeUsageProvider(setup, () => throw new Exception(), action => action(), new FakeClaudeReader { Empty = true });
                    var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    provider.Refresh();
                    Check(!setup.HasUsageSource && provider.View(now).Status == ProviderStatus.Waiting);
                    string Sample(string account, string owner, DateTimeOffset fetched, double used) =>
                        JsonSerializer.Serialize(new
                        {
                            oauthAccount = new { accountUuid = account },
                            cachedUsageUtilization = new
                            {
                                accountUuid = owner, fetchedAtMs = fetched.ToUnixTimeMilliseconds(),
                                utilization = new
                                {
                                    five_hour = new { utilization = used, resets_at = now.AddHours(1) },
                                    seven_day = new { utilization = 15, resets_at = now.AddDays(3) }
                                }
                            }
                        });
                    File.WriteAllText(path, Sample("one", "one", now.AddMinutes(-25), 42.5));
                    provider.Tick(now.AddSeconds(5));
                    var view = provider.View(now);
                    Check(setup.HasUsageSource && view.Primary?.Remaining == 57 && view.Stale);
                    Check(view.Details.Single().Remaining == 85 && view.ObservedAt == now.AddMinutes(-25));
                    Check(setup.CheckUsage(now).Contains("stale"));
                    File.WriteAllText(path, "{");
                    provider.Refresh();
                    Check(provider.View(now).Primary?.Remaining == 57);
                    File.WriteAllText(path, Sample("one", "one", now, 63));
                    provider.Resume();
                    Check(provider.View(now).Primary?.Remaining == 37 && !provider.View(now).Stale);
                    Check(provider.View(now.AddHours(2)).Primary is null && provider.View(now.AddHours(2)).Details.Any());
                    File.WriteAllText(path, Sample("two", "one", now, 63));
                    provider.Refresh();
                    Check(provider.View(now).Windows.Count == 0);
                    File.WriteAllText(path, Sample("two", "two", now, 101));
                    provider.Refresh();
                    Check(provider.View(now).Primary is null && provider.View(now).Details.Single().Remaining == 85);
                    File.Delete(path);
                    provider.Refresh();
                    Check(provider.View(now).Windows.Count == 0 && !File.Exists(setup.ScriptPath));
                    Directory.CreateDirectory(Path.GetDirectoryName(setup.ReportPath)!);
                    File.WriteAllText(setup.ReportPath, JsonSerializer.Serialize(new
                    {
                        schema = 1, reportedAt = now, windows = new { five_hour = new { used = 40 } }
                    }));
                    File.WriteAllText(path, "{}");
                    provider.Refresh();
                    Check(provider.View(now).Primary?.Remaining == 60);
                    File.WriteAllText(path, Sample("two", "one", now, 63));
                    provider.Refresh();
                    Check(provider.View(now).Windows.Count == 0);
                    setup.Disconnect();
                    Check(File.ReadAllText(setup.SettingsPath) == custom && !File.Exists(setup.ReportPath));
                }
                finally { root.Delete(recursive: true); }
            });
            Run("terminal screen applies cursor movement and erase sequences to render the usage panel", () =>
            {
                const string block = "███";
                var screen = new TerminalScreen(160, 50);
                screen.Feed("\x1b[?9001h\x1b[2J\x1b[H\x1b]0;claude\a\x1b[?25lStartup text\r\nLoading usage\x1b[2J\x1b[H" +
                    "\x1b[2;3HLoading usage\x1b[2;3H\x1b[K\x1b[1mCurrent\x1b[1Csession\x1b[22m" +
                    "\x1b[3;3H\x1b[38;2;215;119;87m" + block + "\x1b[m\x1b[39C18%\x1b[1Cused" +
                    "\x1b[4;3HResets\x1b[1C12:50pm\x1b[1C(Europe/Zagreb)\x1b[1C·\x1b[1C1h\x1b[1C10m\x1b[1Cof\x1b[1C5h\x1b[?25h" +
                    "\x1b[6;3HCurrent\x1b[1Cweek\x1b[1C(all\x1b[1Cmodels)\r\n\x1b[2C\x1b[38;2;1;2;3m" + block + "\x1b[m\x1b[39C13%\x1b[1Cused\r\n" +
                    "\x1b[2CResets\x1b[1CDec\x1b[1C21,\x1b[1C10am\x1b[1C(Europe/Zagreb)\r\n\x1b[2CTrailing\x1b[2K");
                var lines = screen.Render().Split('\n');
                Check(lines.Length == 8 && lines[0] == "" && lines[1] == "  Current session");
                Check(lines[2] == "  " + block + new string(' ', 39) + "18% used");
                Check(lines[3] == "  Resets 12:50pm (Europe/Zagreb) · 1h 10m of 5h" && lines[4] == "");
                Check(lines[5] == "  Current week (all models)" && lines[6] == "  " + block + new string(' ', 39) + "13% used");
                Check(lines[7] == "  Resets Dec 21, 10am (Europe/Zagreb)" && !screen.Render().Contains("Loading") && !screen.Render().Contains("Trailing"));
                var wrapped = new TerminalScreen(4, 2);
                wrapped.Feed("abcdef\r\nxyz\r\n12");
                Check(wrapped.Render() == "abcd\nef\nxyz\n12");
            });
            Run("Claude usage panel parser reads percentages and resets in the panel's time zone", () =>
            {
                string Panel(string session, string week, string zone = "Europe/Zagreb") =>
                    $"Current session\n  ██  18% used\n  Resets {session} ({zone}) · 1h 10m of 5h\n\nCurrent week (all models)\n  █  13% used\n" +
                    $"  Resets {week} ({zone}) · day 1 of 7\n\nCurrent week (Sonnet only)\n  99% used\n  Resets Jan 1, 1am ({zone})";
                var now = DateTimeOffset.Parse("2026-12-15T10:00:00Z");
                var report = ClaudeUsagePanel.Parse(Panel("12:50pm", "Dec 21, 10am"), now);
                var session = report.Windows[0];
                var week = report.Windows[1];
                Check(report.Source == ClaudeSource.Live && report.ReportedAt == now && report.Windows.Count == 2);
                Check(session.Id == "five_hour" && session.Reading.UsedPercent == 18 && session.Reading.DurationMinutes == 300);
                Check(session.Reading.ResetsAt == DateTimeOffset.Parse("2026-12-15T11:50:00Z"));
                Check(week.Id == "seven_day" && week.Reading.UsedPercent == 13 && week.Reading.DurationMinutes == 10080);
                Check(week.Reading.ResetsAt == DateTimeOffset.Parse("2026-12-21T09:00:00Z"));
                // A time that already passed today means tomorrow.
                var later = ClaudeUsagePanel.Parse(Panel("10:00am", "Dec 21, 10am"), now.AddHours(3));
                Check(later.Windows[0].Reading.ResetsAt == DateTimeOffset.Parse("2026-12-16T09:00:00Z"));
                // Dates choose the year that puts them within the coming week.
                var rollover = ClaudeUsagePanel.Parse(Panel("12:50pm", "Jan 3, 10am"), DateTimeOffset.Parse("2026-12-30T12:00:00Z"));
                Check(rollover.Windows[1].Reading.ResetsAt == DateTimeOffset.Parse("2027-01-03T09:00:00Z"));
                var summer = ClaudeUsagePanel.Parse(Panel("12:50pm", "Jul 2, 12:30am", "America/New_York"), DateTimeOffset.Parse("2027-06-30T12:00:00Z"));
                Check(summer.Windows[1].Reading.ResetsAt == DateTimeOffset.Parse("2027-07-02T04:30:00Z"));
                // An unknown zone falls back to the local one.
                var unknown = ClaudeUsagePanel.Parse(Panel("12:50pm", "Dec 21, 10am", "Mars/Olympus"), now);
                var local = TimeZoneInfo.ConvertTime(unknown.Windows[0].Reading.ResetsAt!.Value, TimeZoneInfo.Local);
                Check(local.Hour == 12 && local.Minute == 50 && local.Offset == TimeZoneInfo.Local.GetUtcOffset(local));
                Check(ClaudeUsagePanel.IsReady(Panel("12:50pm", "Dec 21, 10am")) && !ClaudeUsagePanel.IsReady("Current session\n  18% used"));
                Throws<InvalidDataException>(() => ClaudeUsagePanel.Parse("Welcome back\n> /usage", now));
                Throws<InvalidDataException>(() => ClaudeUsagePanel.Parse("Current session\nResets 12:50pm (Europe/Zagreb)", now));
                const string trust = "Quick safety check: Is this a project you created or one you trust?\n  1. Yes, I trust this folder\n  2. No, exit";
                Check(ClaudeUsagePanel.IsTrustDialog(trust) && !ClaudeUsagePanel.IsTrustDialog(Panel("12:50pm", "Dec 21, 10am")));
            });
            await RunAsync("Claude reads /usage live, merges it with the cache and skips scheduled probes for ten minutes and Refresh probes at most once a minute", async () =>
            {
                var root = Directory.CreateTempSubdirectory("usage-claude-live-");
                try
                {
                    var setup = new ClaudeSetup(root.FullName, Path.Combine(root.FullName, "data"));
                    var clock = new FakeClock();
                    var now = clock.GetUtcNow();
                    var reader = new FakeClaudeReader { Used = 50 };
                    await using var provider = new ClaudeUsageProvider(setup, () => { }, action => action(), reader, clock);
                    async Task Settle() { await Task.Delay(1); await Until(() => provider.View(clock.GetUtcNow()).CanRefresh); }
                    void Cache(DateTimeOffset fetched, double used) => File.WriteAllText(Path.Combine(root.FullName, ".claude.json"), JsonSerializer.Serialize(new
                    {
                        oauthAccount = new { accountUuid = "one" },
                        cachedUsageUtilization = new
                        {
                            accountUuid = "one", fetchedAtMs = fetched.ToUnixTimeMilliseconds(),
                            utilization = new { five_hour = new { utilization = used, resets_at = now.AddHours(3) } }
                        }
                    }));

                    Cache(now.AddMinutes(-5), 40);
                    provider.Refresh();
                    await Settle();
                    var view = provider.View(clock.GetUtcNow());
                    Check(reader.Reads == 1 && view.Primary?.Remaining == 50 && view.Details.Single().Remaining == 90);
                    Check(view.StatusText.StartsWith("Updated") && view.NextRefreshAt is not null);
                    var sessionStart = view.Windows[0].Trend?.SessionStart;
                    Check(sessionStart == now.AddMinutes(-5));
                    Cache(now.AddSeconds(30), 75);
                    clock.Advance(TimeSpan.FromSeconds(31));
                    provider.Tick(clock.GetUtcNow());
                    Check(provider.View(clock.GetUtcNow()).Primary?.Remaining == 25 && provider.View(clock.GetUtcNow()).Windows[0].Trend?.SessionStart == sessionStart);

                    // Scheduled probes wait while the newest reading is younger than ten minutes; Refresh always probes.
                    clock.Advance(TimeSpan.FromMinutes(5));
                    provider.Tick(clock.GetUtcNow());
                    provider.Resume();
                    await Settle();
                    Check(reader.Reads == 1);
                    clock.Advance(TimeSpan.FromMinutes(6));
                    provider.Tick(clock.GetUtcNow());
                    await Settle();
                    Check(reader.Reads == 2);
                    reader.Used = 60;
                    // Clicks within a minute of the previous probe only reload stats; Claude Code is not launched again.
                    var changes = 0;
                    provider.Changed += () => changes++;
                    clock.Advance(TimeSpan.FromSeconds(1));
                    provider.Refresh();
                    await Settle();
                    Check(reader.Reads == 2 && changes > 0);
                    for (var i = 0; i < 3; i++) { provider.Refresh(); await Settle(); }
                    Check(reader.Reads == 2);
                    clock.Advance(TimeSpan.FromSeconds(59));
                    provider.Refresh();
                    await Settle();
                    Check(reader.Reads == 3 && provider.View(clock.GetUtcNow()).Primary?.Remaining == 40);
                }
                finally { root.Delete(recursive: true); }
            });
            await RunAsync("Claude retries failed probes with backoff, never within a minute, and keeps the last reading", async () =>
            {
                var root = Directory.CreateTempSubdirectory("usage-claude-failure-");
                try
                {
                    var setup = new ClaudeSetup(root.FullName, Path.Combine(root.FullName, "data"));
                    var clock = new FakeClock();
                    var reader = new FakeClaudeReader { Error = new IOException("secret detail") };
                    await using var provider = new ClaudeUsageProvider(setup, () => { }, action => action(), reader, clock);
                    async Task Settle() { await Task.Delay(1); await Until(() => provider.View(clock.GetUtcNow()).CanRefresh); }
                    provider.Refresh();
                    await Settle();
                    Check(reader.Reads == 1 && provider.View(clock.GetUtcNow()).Windows.Count == 0 && !provider.View(clock.GetUtcNow()).StatusText.Contains("secret"));
                    clock.Advance(TimeSpan.FromSeconds(10));
                    provider.Tick(clock.GetUtcNow());
                    await Settle();
                    Check(reader.Reads == 1);
                    // The 15 second backoff is due, but a probe never starts within a minute of the previous one.
                    clock.Advance(TimeSpan.FromSeconds(6));
                    provider.Tick(clock.GetUtcNow());
                    await Settle();
                    Check(reader.Reads == 1);
                    clock.Advance(TimeSpan.FromSeconds(44));
                    provider.Tick(clock.GetUtcNow());
                    await Settle();
                    Check(reader.Reads == 2);
                    clock.Advance(TimeSpan.FromSeconds(20));
                    provider.Tick(clock.GetUtcNow());
                    await Settle();
                    Check(reader.Reads == 2);
                    clock.Advance(TimeSpan.FromSeconds(40));
                    reader.Error = null;
                    provider.Tick(clock.GetUtcNow());
                    await Settle();
                    var view = provider.View(clock.GetUtcNow());
                    Check(reader.Reads == 3 && view.Primary?.Remaining == 70 && view.StatusText.StartsWith("Updated"));
                    reader.Error = new IOException();
                    clock.Advance(TimeSpan.FromMinutes(11));
                    provider.Tick(clock.GetUtcNow());
                    await Settle();
                    view = provider.View(clock.GetUtcNow());
                    Check(reader.Reads == 4 && view.Primary?.Remaining == 70 && view.StatusText.Contains("retrying"));
                    reader.Error = new ClaudeNotFoundException();
                    clock.Advance(TimeSpan.FromMinutes(1));
                    provider.Refresh();
                    await Settle();
                    Check(provider.View(clock.GetUtcNow()).StatusText.Contains("not found"));
                }
                finally { root.Delete(recursive: true); }
            });
            await RunAsync("Claude asks for folder trust once and only launches again on Refresh", async () =>
            {
                var root = Directory.CreateTempSubdirectory("usage-claude-trust-");
                try
                {
                    var setup = new ClaudeSetup(root.FullName, Path.Combine(root.FullName, "data"));
                    var clock = new FakeClock();
                    var reader = new FakeClaudeReader { Error = new ClaudeTrustRequiredException() };
                    await using var provider = new ClaudeUsageProvider(setup, () => { }, action => action(), reader, clock);
                    async Task Settle() { await Task.Delay(1); await Until(() => provider.View(clock.GetUtcNow()).CanRefresh); }
                    provider.Refresh();
                    await Settle();
                    var text = provider.View(clock.GetUtcNow()).StatusText;
                    Check(reader.Reads == 1 && text == $"Open Claude Code once in {setup.ProbeDirectory} and choose \"Yes, I trust this folder\".");
                    for (var i = 0; i < 3; i++)
                    {
                        clock.Advance(TimeSpan.FromHours(1));
                        provider.Tick(clock.GetUtcNow());
                        provider.Resume();
                        await Settle();
                    }
                    Check(reader.Reads == 1);
                    reader.Error = null;
                    provider.Refresh();
                    await Settle();
                    var view = provider.View(clock.GetUtcNow());
                    Check(reader.Reads == 2 && view.Primary?.Remaining == 70 && !view.StatusText.Contains("trust"));
                }
                finally { root.Delete(recursive: true); }
            });
            Run("connection diagnostics include only bounded sanitized log entries", () =>
            {
                var path = Path.GetTempFileName();
                try
                {
                    var now = DateTimeOffset.UtcNow;
                    File.WriteAllLines(path, new[] { $"{now:O} unrelated IOException -1", $"{now:O} login-start secret-value -2",
                        $"{now:O} usage-refresh TimeoutException -3 raw provider output" }
                        .Concat(Enumerable.Range(0, 12).Select(index => $"{now:O} usage-refresh TimeoutException {index}")));
                    var events = ConnectionDiagnostics.ReadRecentEvents(path);
                    Check(events.Length == 12 && events.All(entry => entry.Contains("usage-refresh  TimeoutException")));
                    File.WriteAllLines(path, [$"{now:O} unrelated IOException -1", $"{now:O} login-start secret-value -2",
                        $"{now:O} usage-refresh TimeoutException -3 raw provider output",
                        $"{now:O} startup-setting UnauthorizedAccessException -2147024891",
                        $"{now:O} settings-replace UnauthorizedAccessException -2147024891"]);
                    events = ConnectionDiagnostics.ReadRecentEvents(path);
                    Check(events.Length == 3 && events[0].Contains("login-start  Error  -2") && !events[0].Contains("secret-value"));
                    Check(events[1].Contains("startup-setting  UnauthorizedAccessException  -2147024891"));
                    Check(events[2].Contains("settings-replace  UnauthorizedAccessException  -2147024891"));
                }
                finally { File.Delete(path); }
            });
            Run("dual tooltip identifies each provider within the native limit", () =>
            {
                var now = DateTimeOffset.UtcNow;
                var codex = CodexUsageProvider.ToView(PreviewRenderer.Sample, now);
                var claude = PreviewRenderer.ClaudeSample(now);
                var text = UsageTooltip.Format([codex, claude], now);
                Check(text.Length <= 127 && text.Contains("Codex · 38% left") && text.Contains("Claude Code · 73% left"));
            });
            Run("update selects the matching edition and a newer stable version", () =>
            {
                const string digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
                var json = JsonSerializer.Serialize(new { tag_name = "v1.2.6", assets = new[]
                {
                    new { name = "CodexUsageNotch.exe", browser_download_url = "https://github.com/pHorvat/AI-Usage-Overview/releases/download/v1.2.6/CodexUsageNotch.exe", digest },
                    new { name = "CodexUsageNotch-lite.exe", browser_download_url = "https://github.com/pHorvat/AI-Usage-Overview/releases/download/v1.2.6/CodexUsageNotch-lite.exe", digest }
                } });
                using var doc = JsonDocument.Parse(json);
                var update = ReleaseUpdater.Parse(doc.RootElement, "CodexUsageNotch-lite.exe", new Version(1, 2, 5, 0));
                Check(update?.Version == new Version(1, 2, 6) && update.AssetName == "CodexUsageNotch-lite.exe" &&
                    update.ReleasePage.AbsoluteUri == "https://github.com/pHorvat/AI-Usage-Overview/releases/tag/v1.2.6");
                Check(ReleaseUpdater.Parse(doc.RootElement, "CodexUsageNotch-lite.exe", new Version(1, 2, 6, 0)) is null);
                Throws<InvalidDataException>(() => ReleaseUpdater.Parse(doc.RootElement, "unexpected.exe", new Version(1, 2, 5, 0)));
                using var wrongUrl = JsonDocument.Parse(json.Replace("https://github.com/", "https://example.com/"));
                Throws<InvalidDataException>(() => ReleaseUpdater.Parse(wrongUrl.RootElement, "CodexUsageNotch-lite.exe", new Version(1, 2, 5, 0)));
                using var missingDigest = JsonDocument.Parse(json.Replace(digest, ""));
                Throws<InvalidDataException>(() => ReleaseUpdater.Parse(missingDigest.RootElement, "CodexUsageNotch-lite.exe", new Version(1, 2, 5, 0)));
                Check(ReleaseUpdater.Parse(missingDigest.RootElement, "CodexUsageNotch-lite.exe", new Version(1, 2, 6, 0)) is null);
                using var revision = JsonDocument.Parse(json.Replace("v1.2.6", "v1.2.6.1"));
                Check(ReleaseUpdater.Parse(revision.RootElement, "CodexUsageNotch-lite.exe", new Version(1, 2, 6, 0))?.Version == new Version(1, 2, 6, 1));
                Check(AppVersion.Display(new Version(1, 2, 6, 0)) == "1.2.6" &&
                    AppVersion.Display(new Version(1, 2, 6, 1)) == "1.2.6.1");
            });
            Run("canonical release assets match the edition and retain verified download metadata", () =>
            {
                const string tag = "v2.0.1";
                const string url = "https://github.com/pHorvat/AI-Usage-Overview/releases/download/" + tag + "/";
                const string releasePage = "https://github.com/pHorvat/AI-Usage-Overview/releases/tag/" + tag;
                var payload = JsonSerializer.Serialize(new
                {
                    tag_name = tag,
                    html_url = "https://example.invalid/release-page",
                    assets = new[] { "AIUsageOverview.exe", "AIUsageOverview-lite.exe" }
                        .Select(name => new { name, browser_download_url = url + name, digest = "sha256:" + new string('a', 64) })
                });
                using var document = JsonDocument.Parse(payload);
                foreach (var edition in Enum.GetValues<ReleaseEdition>())
                {
                    var canonical = ReleaseUpdater.AssetName(edition);
                    var update = ReleaseUpdater.Parse(document.RootElement, canonical, new Version(2, 0, 0, 1));
                    Check(update?.AssetName == canonical && update.ReleasePage.AbsoluteUri == releasePage &&
                        update.Download.AbsoluteUri == url + canonical && update.Sha256 == new string('a', 64));
                }
            });
            await RunAsync("updater verifies downloaded files and removes rejected staging", async () =>
            {
                var testExecutable = Path.Combine(AppContext.BaseDirectory, "AIUsageOverview.Tests.exe");
                var version = Version.Parse(FileVersionInfo.GetVersionInfo(testExecutable).FileVersion!);
                var bytes = await File.ReadAllBytesAsync(testExecutable);
                var hash = Convert.ToHexString(SHA256.HashData(bytes));
                using var client = new HttpClient(new ReleaseResponseHandler(bytes));
                var uri = new Uri("https://example.invalid/release.exe");
                var update = new ReleaseUpdate(version, uri, "release.exe", uri, hash);
                var root = Directory.CreateTempSubdirectory("usage-download-");
                try
                {
                    var executable = Path.Combine(root.FullName, "AIUsageOverview-lite.exe");
                    var progress = new Progress<int>();
                    var staged = await ReleaseUpdater.DownloadAsync(update, executable, progress, default, client);
                    Check(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(staged))) == hash);
                    File.Delete(staged);

                    await ThrowsAsync<InvalidDataException>(() => ReleaseUpdater.DownloadAsync(update with { Sha256 = new string('0', 64) },
                        executable, progress, default, client));
                    var wrongVersion = new Version(version.Major, version.Minor, version.Build, version.Revision + 1);
                    await ThrowsAsync<InvalidDataException>(() => ReleaseUpdater.DownloadAsync(update with { Version = wrongVersion },
                        executable, progress, default, client));
                    Check(!root.EnumerateFiles().Any());
                }
                finally { root.Delete(recursive: true); }
            });
            Run("updater keeps the installed path and rolls back a failed restart", () =>
            {
                var root = Directory.CreateTempSubdirectory("usage-apply-");
                try
                {
                    foreach (var name in new[] { "AIUsageOverview.exe", "AIUsageOverview-lite.exe", "CodexUsageNotch-lite.exe", "My usage tracker.exe" })
                    {
                        var executable = Path.Combine(root.FullName, name);
                        var staged = executable + ".update-" + Guid.NewGuid().ToString("N") + ".exe";
                        File.WriteAllText(executable, "v1");
                        File.WriteAllText(staged, "v2");
                        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(staged)));
                        var result = ReleaseUpdater.Apply(executable, staged, int.MaxValue, hash,
                            (path, verifyStartup) => path == executable && verifyStartup && File.ReadAllText(path) == "v2",
                            message => throw new InvalidOperationException(message));
                        Check(result == 0 && File.ReadAllText(executable) == "v2");

                        File.WriteAllText(staged, "v3");
                        hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(staged)));
                        string? failure = null;
                        result = ReleaseUpdater.Apply(executable, staged, int.MaxValue, hash,
                            (path, verifyStartup) => !verifyStartup && path == executable && File.ReadAllText(path) == "v2",
                            message => failure = message);
                        Check(result == 1 && failure?.Contains("previous version was restarted") == true && File.ReadAllText(executable) == "v2");
                        Check(!File.Exists(staged) && !root.EnumerateFiles("*.backup-*").Any());

                        File.WriteAllText(staged, "modified after download");
                        result = ReleaseUpdater.Apply(executable, staged, int.MaxValue, hash,
                            (_, verifyStartup) => !verifyStartup, _ => { });
                        Check(result == 1 && !File.Exists(staged) && File.ReadAllText(executable) == "v2");
                    }
                }
                finally { root.Delete(recursive: true); }
            });
            Run("recovery details explain the failed step and next attempt", () =>
            {
                var retry = new RecoveryInfo(RecoveryInfo.CauseFor(new TimeoutException()), false,
                    DateTimeOffset.Parse("2026-09-28T12:00:15Z"));
                Check(retry.Cause.Contains("did not answer") && retry.Action.Contains("request your allowance at"));
                Check(new RecoveryInfo(retry.Cause, true, retry.NextAttempt).Action.Contains("requesting your allowance"));
                Check(RecoveryInfo.CauseFor(new IOException()).Contains("connection was interrupted"));
            });
            Run("strip position covers the top edge and survives a resize", () =>
            {
                var work = new Rectangle(-1920, -200, 1920, 1040);
                const int width = 210;
                Check(StripPlacement.Place(work, width, 0).X == work.Left);
                Check(StripPlacement.Place(work, width, 1).X == work.Right - width);
                var left = StripPlacement.Place(work, width, 0.37).X;
                var position = StripPlacement.PositionFor(work, width, left);
                Check(StripPlacement.Place(work, width, position).X == left);
                Check(StripPlacement.Place(new Rectangle(0, 0, 1000, 700), width, position).X > 0);
            });
            Run("strip offsets move down or crop the upper rows without rescaling", () =>
            {
                var work = new Rectangle(-1920, -200, 1920, 1040);
                var now = DateTimeOffset.UtcNow;
                ProviderView[] views = [CodexUsageProvider.ToView(PreviewRenderer.Sample, now), PreviewRenderer.ClaudeSample(now)];
                foreach (var dpi in new[] { 96, 120, 144, 192 })
                {
                    var size = StripPlacement.SizeFor(work.Width, 210, dpi);
                    var origin = StripPlacement.Place(work, size.Width, .37);
                    Check(StripPlacement.VisibleBounds(work, size, .37, 0) == new Rectangle(origin, size));
                    var down = StripPlacement.VisibleBounds(work, size, .37, 5);
                    Check(down.Top == work.Top + 5 && down.Left == origin.X && down.Size == size);
                    Check(StripPlacement.VisibleBounds(work, size, .37, -100).Height == 1);
                    var half = StripPlacement.VisibleBounds(work, size, .37, -size.Height / 2);
                    Check(half.Location == origin && half.Height * 2 == size.Height && half.Width == size.Width);
                    using var full = new Bitmap(size.Width, size.Height);
                    using var cropped = new Bitmap(half.Width, half.Height);
                    using (var g = Graphics.FromImage(full)) StripRenderer.Draw(g, size, dpi / 96f, views, AppTheme.Light, 0);
                    using (var g = Graphics.FromImage(cropped)) StripRenderer.Draw(g, size, dpi / 96f, views, AppTheme.Light, 0, -half.Height);
                    for (int y = 0; y < half.Height; y++)
                    for (int x = 0; x < half.Width; x++)
                        Check(cropped.GetPixel(x, y) == full.GetPixel(x, y + half.Height));
                }
            });
            Run("strip narrows on displays with less usable width and keeps its height", () =>
            {
                var width = UserPreferences.DefaultStripWidth;
                Check(StripPlacement.SizeFor(1920, width, 96) == new Size(210, 8));
                Check(StripPlacement.SizeFor(1366, width, 96) == new Size(179, 8));
                Check(StripPlacement.SizeFor(1920, width, 144) == new Size(252, 12));
                Check(StripPlacement.SizeFor(2560, width, 144) == new Size(315, 12));
                Check(StripPlacement.SizeFor(1024, width + UserPreferences.StripWidthStep, 96).Width >
                    StripPlacement.SizeFor(1024, width, 96).Width);
                Check(StripPlacement.SizeFor(80, width, 96).Width == 80);
            });
            Run("strip keeps smooth edges, provider colors, and a clickable seam at fractional DPI", () =>
            {
                var now = DateTimeOffset.UtcNow;
                var codex = CodexUsageProvider.ToView(PreviewRenderer.Sample, now);
                var claude = PreviewRenderer.ClaudeSample(now);
                foreach (var scale in new[] { 1f, 1.25f, 1.5f, 2f })
                foreach (var width in new[] { UserPreferences.MinimumStripWidth, UserPreferences.DefaultStripWidth, UserPreferences.MaximumStripWidth })
                foreach (var workWidth in new[] { 1024, 3840 })
                {
                    var size = StripPlacement.SizeFor(workWidth, width, (int)(96 * scale));
                    using var frame = new Bitmap(size.Width, size.Height,
                        System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using var graphics = Graphics.FromImage(frame);
                    var middle = frame.Height / 2;
                    var leftColor = AppTheme.Light.UsageColor(codex, codex.Primary).ToArgb();
                    StripRenderer.Draw(graphics, frame.Size, scale, [codex], AppTheme.Light, 0);
                    Check(frame.GetPixel(0, 0).A == 0 && frame.GetPixel(frame.Width / 8, middle).ToArgb() == leftColor);
                    Check(Enumerable.Range(0, middle).Any(y => Enumerable.Range(0, middle).Any(x => frame.GetPixel(x, y).A is > 0 and < 255)));

                    graphics.Clear(Color.Transparent);
                    StripRenderer.Draw(graphics, frame.Size, scale, [codex, claude], AppTheme.Light, 0);
                    var rightColor = AppTheme.Light.UsageColor(claude, claude.Primary).ToArgb();
                    Check(frame.GetPixel(frame.Width / 8, middle).ToArgb() == leftColor &&
                        frame.GetPixel(frame.Width * 3 / 4, middle).ToArgb() == rightColor &&
                        frame.GetPixel(frame.Width / 2, middle).A == 1);
                }
            });
            Run("native tray tooltip includes allowance details within the shell limit", () =>
            {
                var now = DateTimeOffset.Parse("2026-09-28T12:00:00Z");
                var state = new UsageState(new UsageSnapshot(
                    new UsageWindow(25, now.AddHours(2), 300),
                    new UsageWindow(60, now.AddDays(3), 10080), null), ConnectionStatus.Ready, now);
                var tip = UsageTooltip.Format([CodexUsageProvider.ToView(state, now)], now);
                Check(tip.Contains("75% left") && tip.Contains("40% left") && tip.Contains("Resets in") && tip.Length <= 127);
                Check(UsageTooltip.Format([CodexUsageProvider.ToView(state with { Status = ConnectionStatus.Retrying }, now)], now).Contains("last known"));
            });
            Run("popup clamps on negative-coordinate and edge monitors", () =>
            {
                var work = new Rectangle(-1920, -200, 1920, 1040); var size = new Size(498, 400);
                foreach (var anchor in new[] { new Rectangle(-1900, 10, 20, 20), new Rectangle(-30, 800, 20, 20), new Rectangle(-900, -200, 20, 20) })
                    Check(work.Contains(new Rectangle(PopupPlacement.Place(anchor, size, work), size)));
            });
            await RunAsync("handshake, full read and serialized concurrent requests", async () =>
            {
                var transport = new FakeTransport(Full); var starts = 0;
                await using var client = new CodexUsageClient(() => { starts++; return transport; });
                var reads = await Task.WhenAll(client.ReadRateLimitsAsync(default), client.ReadRateLimitsAsync(default));
                Check(starts == 1 && transport.Methods.Count(m => m == "initialize") == 1 && transport.Methods.Contains("initialized"));
                Check(reads.All(x => x.Update.Apply(null, true).Primary?.Remaining == 38));
            });
            await RunAsync("timeout tears down transport and reconnects", async () =>
            {
                var clock = new FakeClock(); var first = new FakeTransport(Full) { HangReads = true }; var second = new FakeTransport(Full); var attempts = 0;
                await using var client = new CodexUsageClient(() => ++attempts == 1 ? first : second, TimeSpan.FromSeconds(15), clock);
                var read = client.ReadRateLimitsAsync(default);
                await Until(() => first.Methods.Contains("account/rateLimits/read"));
                clock.Advance(TimeSpan.FromSeconds(15));
                await ThrowsAsync<TimeoutException>(() => read);
                Check(first.Disposed);
                var next = await client.ReadRateLimitsAsync(default); Check(next.Update.Primary is not null && attempts == 2);
            });
            await RunAsync("RPC errors keep the session available for retry and login", async () =>
            {
                var transport = new FakeTransport(Full) { HangReads = true }; var starts = 0;
                await using var client = new CodexUsageClient(() => { starts++; return transport; });
                var read = client.ReadRateLimitsAsync(default);
                await Until(() => transport.LastReadId > 0);
                transport.Push("{\"id\":" + transport.LastReadId + ",\"error\":{\"message\":\"authentication required\"}}");
                try { await read; throw new Exception("Expected auth error"); }
                catch (RpcFailure error) { Check(error.NeedsLogin); }
                Check(client.Connected && !transport.Disposed);
                var login = await client.StartLoginAsync(default);
                Check(login.Id == "test-login" && starts == 1 && !transport.Disposed);
            });
            await RunAsync("shutdown cancels pending requests", async () =>
            {
                var transport = new FakeTransport(Full) { HangReads = true }; var client = new CodexUsageClient(() => transport);
                var read = client.ReadRateLimitsAsync(default);
                await Until(() => transport.Methods.Contains("account/rateLimits/read"));
                await client.DisposeAsync(); await ThrowsAsync<OperationCanceledException>(() => read); Check(transport.Disposed);
            });
            await RunAsync("startup account update retries without publishing a stale read", async () =>
            {
                var transport = new FakeTransport(Full) { HangReads = true }; var starts = 0;
                await using var client = new CodexUsageClient(() => { starts++; return transport; });
                var published = 0;
                client.UsageUpdated += _ => published++;
                var read = client.ReadRateLimitsAsync(default);
                await Until(() => transport.LastReadId > 0);
                var firstId = transport.LastReadId;
                transport.Push("{\"method\":\"account/updated\",\"params\":{}}");
                await Until(() => client.AccountGeneration == 1);
                transport.HangReads = false;
                transport.Push("{\"id\":" + firstId + ",\"result\":" + Full + "}");
                var result = await read;
                Check(result.AccountGeneration == 1 && result.Update.Primary is not null &&
                    starts == 1 && !transport.Disposed && published == 1 && transport.LastReadId != firstId);
            });
            await RunAsync("malformed notification does not kill healthy reader", async () =>
            {
                var transport = new FakeTransport(Full); await using var client = new CodexUsageClient(() => transport);
                await client.ReadRateLimitsAsync(default); var count = 0;
                client.UsageUpdated += _ => Interlocked.Increment(ref count);
                transport.Push("not json");
                transport.Push("{\"method\":\"account/rateLimits/updated\",\"params\":" + Full + "}");
                await Until(() => count == 1);
            });
            await RunAsync("EOF fails pending read and next request reconnects", async () =>
            {
                var first = new FakeTransport(Full) { HangReads = true }; var second = new FakeTransport(Full); var starts = 0;
                await using var client = new CodexUsageClient(() => ++starts == 1 ? first : second);
                var read = client.ReadRateLimitsAsync(default); await Until(() => first.LastReadId > 0); first.End();
                await ThrowsAsync<IOException>(() => read);
                await client.ReadRateLimitsAsync(default); Check(starts == 2);
            });
            await RunAsync("EOF before initialize fails without waiting for the request deadline", async () =>
            {
                var transport = new FakeTransport(Full); transport.End();
                await using var client = new CodexUsageClient(() => transport);
                await ThrowsAsync<IOException>(() => client.ReadRateLimitsAsync(default));
                Check(transport.Disposed);
            });
            await RunAsync("cancelling a queued request leaves the active request connected", async () =>
            {
                var transport = new FakeTransport(Full) { HangReads = true };
                await using var client = new CodexUsageClient(() => transport);
                var first = client.ReadRateLimitsAsync(default);
                await Until(() => transport.LastReadId > 0);
                using var cancellation = new CancellationTokenSource();
                var second = client.ReadRateLimitsAsync(cancellation.Token); cancellation.Cancel();
                await ThrowsAsync<OperationCanceledException>(() => second);
                Check(!transport.Disposed);
                transport.Push("{\"id\":" + transport.LastReadId + ",\"result\":" + Full + "}");
                Check((await first).Update.Primary is not null && client.Connected);
            });
            await RunAsync("login completion is correlated and accepted only once", async () =>
            {
                var transport = new FakeTransport(Full); await using var client = new CodexUsageClient(() => transport);
                var login = await client.StartLoginAsync(default);
                Check(login.Id == "test-login" && login.Url.Scheme == "https");
                transport.Push("{\"method\":\"account/login/completed\",\"params\":{\"loginId\":\"other-login\",\"success\":true}}");
                transport.Push("{\"method\":\"account/login/completed\",\"params\":{\"loginId\":\"test-login\",\"success\":null}}");
                transport.Push("{\"method\":\"account/login/completed\",\"params\":{\"loginId\":\"test-login\",\"success\":false}}");
                transport.Push("{\"method\":\"account/login/completed\",\"params\":{\"loginId\":\"test-login\",\"success\":true}}");
                Check(!await login.Completion);
            });
            await RunAsync("reject insecure login URL and dispose connection", async () =>
            {
                var transport = new FakeTransport(Full) { LoginResult = "{\"type\":\"chatgpt\",\"loginId\":\"test\",\"authUrl\":\"http://example.com\"}" };
                await using var client = new CodexUsageClient(() => transport);
                await ThrowsAsync<InvalidDataException>(() => client.StartLoginAsync(default)); Check(transport.Disposed);
            });
            await RunAsync("cancellation tears down pending login", async () =>
            {
                var transport = new FakeTransport(Full) { HangLogin = true }; await using var client = new CodexUsageClient(() => transport);
                using var cancellation = new CancellationTokenSource();
                var login = client.StartLoginAsync(cancellation.Token);
                await Until(() => transport.Methods.Contains("account/login/start")); cancellation.Cancel();
                await ThrowsAsync<OperationCanceledException>(() => login); Check(transport.Disposed);
            });
            await RunAsync("disconnected snapshots carry obsolete connection generation", async () =>
            {
                var first = new FakeTransport(Full); var second = new FakeTransport(Full); var starts = 0;
                await using var client = new CodexUsageClient(() => ++starts == 1 ? first : second);
                var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                client.Disconnected += _ => disconnected.TrySetResult();
                var old = await client.ReadRateLimitsAsync(default); first.End();
                await disconnected.Task;
                var current = await client.ReadRateLimitsAsync(default);
                Check(old.ConnectionGeneration != current.ConnectionGeneration && current.ConnectionGeneration == client.ConnectionGeneration);
            });
            await RunAsync("full response precedes immediately buffered usage notifications", async () =>
            {
                var transport = new FakeTransport(Full)
                {
                    AfterRead = "{\"method\":\"account/rateLimits/updated\",\"params\":{\"rateLimits\":{\"primary\":{\"usedPercent\":80}}}}"
                };
                await using var client = new CodexUsageClient(() => transport);
                var updates = new System.Collections.Concurrent.ConcurrentQueue<UsageRead>();
                client.UsageUpdated += updates.Enqueue;
                await client.ReadRateLimitsAsync(default);
                await Until(() => updates.Count == 2);
                var ordered = updates.ToArray();
                Check(ordered[0].Full && !ordered[1].Full);
                var snapshot = ordered.Aggregate((UsageSnapshot?)null, (old, read) => read.Update.Apply(old, read.Full));
                Check(snapshot?.Primary?.Remaining == 20 && snapshot.Primary.DurationMinutes == 300 && snapshot.Secondary?.Remaining == 90);
            });
            await RunAsync("immediate login completion survives the start response continuation", async () =>
            {
                var transport = new FakeTransport(Full)
                {
                    AfterLogin = "{\"method\":\"account/login/completed\",\"params\":{\"loginId\":\"test-login\",\"success\":true}}"
                };
                await using var client = new CodexUsageClient(() => transport);
                var login = await client.StartLoginAsync(default);
                Check(await login.Completion);
            });
            await RunAsync("disconnect cancels a started login", async () =>
            {
                var transport = new FakeTransport(Full);
                await using var client = new CodexUsageClient(() => transport);
                var login = await client.StartLoginAsync(default);
                transport.End();
                await ThrowsAsync<OperationCanceledException>(() => login.Completion);
            });
            foreach (var result in new[] { "null", "{}", "{\"type\":\"apiKey\",\"loginId\":\"x\",\"authUrl\":\"https://example.com\"}",
                "{\"type\":\"chatgpt\",\"loginId\":\" \",\"authUrl\":\"https://example.com\"}" })
                await RunAsync("reject malformed login response " + result, async () =>
                {
                    var transport = new FakeTransport(Full) { LoginResult = result };
                    await using var client = new CodexUsageClient(() => transport);
                    await ThrowsAsync<InvalidDataException>(() => client.StartLoginAsync(default));
                    Check(transport.Disposed);
                });
            await RunAsync("malformed RPC error fails immediately without waiting for timeout", async () =>
            {
                var transport = new FakeTransport(Full) { HangReads = true };
                await using var client = new CodexUsageClient(() => transport);
                var read = client.ReadRateLimitsAsync(default);
                await Until(() => transport.LastReadId > 0);
                transport.Push("{\"id\":" + transport.LastReadId + ",\"error\":null}");
                await ThrowsAsync<InvalidDataException>(() => read);
                Check(transport.Disposed);
            });
            await RunAsync("server request IDs cannot complete a client request", async () =>
            {
                var transport = new FakeTransport(Full) { HangReads = true };
                await using var client = new CodexUsageClient(() => transport);
                var read = client.ReadRateLimitsAsync(default);
                await Until(() => transport.LastReadId > 0);
                transport.Push("{\"id\":" + transport.LastReadId + ",\"method\":\"server/request\",\"params\":{}}");
                transport.Push("{\"id\":" + transport.LastReadId + ",\"result\":" + Full + "}");
                Check((await read).Update.Primary is not null);
            });
            await RunAsync("account invalidation survives connection teardown", async () =>
            {
                var transport = new FakeTransport(Full) { HangReads = true };
                await using var client = new CodexUsageClient(() => transport);
                var accountGeneration = -1;
                client.AccountChanged += value => accountGeneration = value;
                var read = client.ReadRateLimitsAsync(default);
                await Until(() => transport.LastReadId > 0);
                var firstId = transport.LastReadId;
                transport.Push("{\"method\":\"account/updated\",\"params\":{}}");
                transport.Push("{\"id\":" + firstId + ",\"result\":" + Full + "}");
                await Until(() => transport.LastReadId != firstId);
                transport.End();
                await ThrowsAsync<IOException>(() => read);
                Check(accountGeneration == client.AccountGeneration && accountGeneration > 0);
            });
            Console.WriteLine($"PASS: {_count} tests"); return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
    private static UsageUpdate Parse(string json) { using var doc = JsonDocument.Parse(json); return UsageUpdate.Parse(doc.RootElement); }
    private static void Check(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private sealed class FakeUsageProvider(string id) : IUsageProvider
    {
        public string Id => id;
        public string Name => id;
        public int Refreshes { get; private set; }
        public bool Disposed { get; private set; }
        public event Action? Changed;
        public ProviderView View(DateTimeOffset now) => new(Name, ProviderStatus.Ready, "Updated",
            [new("short", new(10, now, 60)), new("daily", new(20, now, 1440)), new("monthly", new(30, now, 43200))], "monthly");
        public void Connect() { }
        public void Refresh() => Refreshes++;
        public void Resume() => Refresh();
        public void Tick(DateTimeOffset now) { }
        public void UpdateTheme(AppTheme theme) { }
        public void Publish() => Changed?.Invoke();
        public void Abort() => Disposed = true;
        public ValueTask DisposeAsync() { Abort(); return ValueTask.CompletedTask; }
    }
    private static void Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception { try { await action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    private static void Run(string name, Action test) { test(); Console.WriteLine("PASS " + name); _count++; }
    private static async Task RunAsync(string name, Func<Task> test, int timeoutSeconds = 5)
    {
        await test().WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
        Console.WriteLine("PASS " + name);
        _count++;
    }
    private static async Task Until(Func<bool> condition) { for (var i = 0; !condition(); i++) { if (i > 400) throw new TimeoutException(); await Task.Delay(5); } }

    internal sealed class FakeTransport(string result) : IRpcTransport
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
        public System.Collections.Concurrent.ConcurrentBag<string> Methods { get; } = new();
        public bool HangReads { get; set; }
        public int ReadErrorsRemaining { get; set; }
        public bool HangLogin { get; set; }
        public string? AfterRead { get; set; }
        public string? AfterLogin { get; set; }
        public string LoginResult { get; set; } = "{\"type\":\"chatgpt\",\"loginId\":\"test-login\",\"authUrl\":\"https://example.com/login\"}";
        public bool Disposed { get; private set; }
        public int LastReadId;
        public void Push(string line) => _lines.Writer.TryWrite(line);
        public void End() => _lines.Writer.TryComplete();
        public async ValueTask<string?> ReadAsync(CancellationToken token)
        { try { return await _lines.Reader.ReadAsync(token); } catch (ChannelClosedException) { return null; } }
        public Task WriteAsync(string line, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var doc = JsonDocument.Parse(line); var root = doc.RootElement; var method = root.GetProperty("method").GetString()!; Methods.Add(method);
            if (root.TryGetProperty("id", out var id))
            {
                if (method == "account/rateLimits/read")
                {
                    LastReadId = id.GetInt32();
                    if (HangReads) return Task.CompletedTask;
                    if (ReadErrorsRemaining > 0)
                    {
                        ReadErrorsRemaining--;
                        Push("{\"id\":" + id.GetInt32() + ",\"error\":{\"message\":\"authentication required\"}}");
                        return Task.CompletedTask;
                    }
                }
                if (method == "account/login/start" && HangLogin) return Task.CompletedTask;
                Push("{\"id\":" + id.GetInt32() + ",\"result\":" + (method == "initialize" ? "{}" : method == "account/login/start" ? LoginResult : result) + "}");
                if (method == "account/rateLimits/read" && AfterRead is { } update) Push(update);
                if (method == "account/login/start" && AfterLogin is { } completed) Push(completed);
            }
            return Task.CompletedTask;
        }
        public void Dispose() { Disposed = true; End(); }
    }
    private sealed class FakeClaudeReader : IClaudeUsageReader
    {
        public int Reads, Used = 30;
        public bool Empty;
        public Exception? Error;
        public Task<ClaudeReport?> ReadAsync(DateTimeOffset now, CancellationToken cancel)
        {
            Reads++;
            if (Error is { } error) return Task.FromException<ClaudeReport?>(error);
            return Task.FromResult<ClaudeReport?>(Empty ? null : new ClaudeReport(now,
            [
                new("five_hour", new UsageWindow(Used, now.AddHours(3), 300)),
                new("seven_day", new UsageWindow(10, now.AddDays(3), 10080))
            ]) { Source = ClaudeSource.Live });
        }
    }
    private sealed class FakeClock(DateTimeOffset? start = null) : TimeProvider
    {
        private DateTimeOffset _now = start ?? DateTimeOffset.Parse("2026-09-12T12:00:00Z");
        private readonly List<FakeTimer> _timers = new();
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) { _now += delta; foreach (var timer in _timers.ToArray()) timer.Fire(_now); }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        { var timer = new FakeTimer(this, callback, state, dueTime); _timers.Add(timer); return timer; }
        private sealed class FakeTimer(FakeClock clock, TimerCallback callback, object? state, TimeSpan due) : ITimer
        {
            private DateTimeOffset _at = clock.GetUtcNow() + due;
            private bool _disposed;
            public void Fire(DateTimeOffset now) { if (!_disposed && now >= _at) { _disposed = true; callback(state); } }
            public bool Change(TimeSpan dueTime, TimeSpan period) { _at = clock.GetUtcNow() + dueTime; return !_disposed; }
            public void Dispose() => _disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
