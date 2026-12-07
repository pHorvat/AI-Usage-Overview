using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace AIUsageOverview;

internal sealed record ReleaseUpdate(Version Version, Uri ReleasePage, string AssetName, Uri Download, string Sha256);
internal enum ReleaseEdition { Portable, Lite }

internal static class ReleaseUpdater
{
    private const string Repository = "pHorvat/AI-Usage-Overview";
    private const long MaximumDownloadBytes = 300L * 1024 * 1024;
    private static readonly HttpClient Client = CreateClient();
    private static readonly HttpClient DownloadClient = new();
    private static readonly string[] LegacyNames = ["CodexUsageNotch.exe", "CodexUsageNotch-lite.exe"];
    public static bool IsLegacyName(string executable) => LegacyNames.Contains(Path.GetFileName(executable), StringComparer.OrdinalIgnoreCase);
    internal static ReleaseEdition InstalledEdition => typeof(ReleaseUpdater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(attribute => attribute.Key == "UsageOverviewEdition" && attribute.Value == "Portable") ? ReleaseEdition.Portable : ReleaseEdition.Lite;
    internal static string AssetName(ReleaseEdition edition) => edition == ReleaseEdition.Lite ? "AIUsageOverview-lite.exe" : "AIUsageOverview.exe";

    [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "An empty assembly location identifies a single-file release.")]
    internal static string? InPlaceExecutable() => string.IsNullOrEmpty(typeof(ReleaseUpdater).Assembly.Location)
        ? Environment.ProcessPath : null;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AIUsageOverview", "2.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static async Task<ReleaseUpdate?> CheckAsync(Version installed, CancellationToken token)
    {
        using var response = await Client.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        return Parse(document.RootElement, AssetName(InstalledEdition), installed);
    }

    internal static ReleaseUpdate? Parse(JsonElement release, string edition, Version installed)
    {
        if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("tag_name", out var tagValue) ||
            tagValue.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Release metadata is missing its version.");
        var tag = tagValue.GetString();
        if (tag is null || !System.Text.RegularExpressions.Regex.IsMatch(tag, @"^v[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?$") ||
            !Version.TryParse(tag[1..], out var version))
            throw new InvalidDataException("Release metadata has an invalid version.");
        if (version <= installed) return null;
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The update has no download list.");

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || !asset.TryGetProperty("name", out var name) ||
                name.ValueKind != JsonValueKind.String || name.GetString() != edition ||
                !asset.TryGetProperty("browser_download_url", out var urlValue) || urlValue.ValueKind != JsonValueKind.String ||
                !asset.TryGetProperty("digest", out var digestValue) || digestValue.ValueKind != JsonValueKind.String) continue;
            var expectedUrl = $"https://github.com/{Repository}/releases/download/{tag}/{edition}";
            if (urlValue.GetString() != expectedUrl) continue;
            var digest = digestValue.GetString();
            if (digest is null || !System.Text.RegularExpressions.Regex.IsMatch(digest, @"^sha256:[0-9a-fA-F]{64}$")) continue;
            return new ReleaseUpdate(version, new Uri($"https://github.com/{Repository}/releases/tag/{tag}"), edition,
                new Uri(expectedUrl), digest[7..]);
        }
        throw new InvalidDataException("The update has no verified download for the installed edition.");
    }

    public static async Task<string> DownloadAsync(ReleaseUpdate update, string executable, IProgress<int> progress,
        CancellationToken token, HttpClient? clientOverride = null)
    {
        var staged = executable + ".update-" + Guid.NewGuid().ToString("N") + ".exe";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        var downloadToken = deadline.Token;
        var complete = false;
        var created = false;
        try
        {
            using var response = await (clientOverride ?? DownloadClient).GetAsync(update.Download,
                HttpCompletionOption.ResponseHeadersRead, downloadToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var length = response.Content.Headers.ContentLength;
            if (length > MaximumDownloadBytes) throw new InvalidDataException("Release asset is too large.");
            await using var source = await response.Content.ReadAsStreamAsync(downloadToken).ConfigureAwait(false);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long received = 0;
            await using (var destination = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, true))
            {
                created = true;
                var reportedPercent = -1;
                int count;
                while ((count = await source.ReadAsync(buffer, downloadToken).ConfigureAwait(false)) != 0)
                {
                    received += count;
                    if (received > MaximumDownloadBytes) throw new InvalidDataException("Release asset is too large.");
                    hash.AppendData(buffer, 0, count);
                    await destination.WriteAsync(buffer.AsMemory(0, count), downloadToken).ConfigureAwait(false);
                    if (length is > 0)
                    {
                        var percent = (int)Math.Min(100, received * 100 / length.Value);
                        if (percent == reportedPercent) continue;
                        reportedPercent = percent;
                        progress.Report(percent);
                    }
                }
                await destination.FlushAsync(downloadToken).ConfigureAwait(false);
            }
            if (length is { } expected && received != expected) throw new InvalidDataException("Release download was incomplete.");
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Release checksum did not match.");
            var downloadedVersion = FileVersionInfo.GetVersionInfo(staged).FileVersion;
            if (!Version.TryParse(downloadedVersion, out var actualVersion) ||
                actualVersion.Major != update.Version.Major || actualVersion.Minor != update.Version.Minor ||
                actualVersion.Build != update.Version.Build || Math.Max(0, actualVersion.Revision) != Math.Max(0, update.Version.Revision))
                throw new InvalidDataException("Release executable version did not match.");
            downloadToken.ThrowIfCancellationRequested();
            complete = true;
            return staged;
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("The release download timed out.", error);
        }
        finally
        {
            if (created && !complete) DeleteUpdateFile(staged, "update-staging-cleanup");
        }
    }

    public static void LaunchHelper(string executable, string staged, string sha256)
    {
        var folder = Path.Combine(UserPreferences.DataDirectory, "updater-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var helper = Path.Combine(folder, AssetName(InstalledEdition));
        try
        {
            File.Copy(executable, helper);
            var start = new ProcessStartInfo(helper) { UseShellExecute = false, WorkingDirectory = folder };
            start.ArgumentList.Add("--apply-update");
            start.ArgumentList.Add(executable);
            start.ArgumentList.Add(staged);
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(sha256);
            using var process = Process.Start(start) ?? throw new IOException("Updater did not start.");
        }
        catch
        {
            DeleteHelperFolder(folder);
            throw;
        }
    }

    internal static bool IsUpdateHelper()
    {
        var executable = InPlaceExecutable();
        var directory = Path.GetDirectoryName(executable);
        var name = Path.GetFileName(directory);
        const string prefix = "updater-";
        return name is not null && name.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(name[prefix.Length..], "N", out _) &&
            string.Equals(Path.GetDirectoryName(directory), UserPreferences.DataDirectory, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFileName(executable), AssetName(InstalledEdition), StringComparison.OrdinalIgnoreCase);
    }

    public static void CleanupHelpers()
    {
        foreach (var root in new[] { UserPreferences.DataDirectory, UserPreferences.LegacyDataDirectory })
        foreach (var folder in Directory.Exists(root) ? Directory.EnumerateDirectories(root, "updater-*") : [])
            DeleteHelperFolder(folder);
    }

    private static void DeleteHelperFolder(string folder)
    {
        try
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
            foreach (var name in LegacyNames.Concat(Enum.GetValues<ReleaseEdition>().Select(AssetName)))
                File.Delete(Path.Combine(folder, name));
            Directory.Delete(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public static int Apply(string executable, string staged, int oldPid, string sha256,
        Func<string, bool, bool>? restart = null, Action<string>? showError = null)
    {
        restart ??= Restart;
        var backup = executable + ".backup-" + Guid.NewGuid().ToString("N");
        var ownsStagedFile = false;
        var parentExited = false;
        var replaced = false;
        try
        {
            if (!Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(staged) ||
                !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid update location.");
            var stagingPrefix = Path.GetFullPath(executable) + ".update-";
            var stagedPath = Path.GetFullPath(staged);
            if (!stagedPath.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase) ||
                !stagedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(stagedPath[stagingPrefix.Length..^4], "N", out _))
                throw new InvalidDataException("Invalid update location.");
            ownsStagedFile = true;
            try
            {
                using var old = Process.GetProcessById(oldPid);
                if (!old.WaitForExit(30000)) throw new TimeoutException("App did not exit.");
            }
            catch (ArgumentException) { }
            parentExited = true;
            using (var input = File.OpenRead(staged))
                if (!Convert.ToHexString(SHA256.HashData(input)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Staged release checksum did not match.");
            for (var attempt = 0; ; attempt++)
            {
                try { File.Replace(staged, executable, backup); break; }
                catch (IOException) when (attempt < 20 && !File.Exists(backup)) { Thread.Sleep(250); }
            }
            replaced = true;
            if (!restart(executable, true)) throw new IOException("Updated app failed during startup.");
            DeleteUpdateFile(backup, "update-backup-cleanup");
            return 0;
        }
        catch (Exception error)
        {
            Diagnostics.Write("update-apply", error);
            var backupExists = File.Exists(backup);
            var restored = !replaced && !backupExists;
            try
            {
                if (backupExists)
                {
                    if (File.Exists(executable)) File.Replace(backup, executable, null);
                    else File.Move(backup, executable);
                    restored = true;
                }
            }
            catch (Exception restoreError) { Diagnostics.Write("update-restore", restoreError); }
            var restarted = false;
            if (parentExited && restored && File.Exists(executable))
            {
                try { restarted = restart(executable, false); }
                catch (Exception restartError) { Diagnostics.Write("update-restart", restartError); }
            }
            var message = restored
                ? restarted ? "The update failed. The previous version was restarted."
                    : "The update failed. Your previous executable is still in place."
                : $"The update failed and could not be restored automatically. The backup is at {backup}.";
            if (showError is not null) showError(message);
            else MessageBox.Show(message, "AI Usage Overview", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            if (ownsStagedFile) DeleteUpdateFile(staged, "update-staging-cleanup");
        }
    }

    internal static void DeleteUpdateFile(string path, string operation)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Diagnostics.Write(operation, error); }
    }

    internal static string ReadyEventName(string updateId) => "Local\\AIUsageOverview-update-" + updateId;

    private static bool Restart(string executable, bool verifyStartup)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        if (!verifyStartup)
        {
            using var previous = Process.Start(start);
            return previous is not null;
        }

        var updateId = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyEventName(updateId));
        start.ArgumentList.Add("--update-ready");
        start.ArgumentList.Add(updateId);
        using var process = Process.Start(start);
        if (process is null) return false;
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (process.WaitForExit(100)) return false;
            if (ready.WaitOne(0)) return true;
        }
        try { process.Kill(); }
        catch (InvalidOperationException) when (process.HasExited) { }
        process.WaitForExit(5000);
        return false;
    }
}
