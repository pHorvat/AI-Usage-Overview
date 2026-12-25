using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace AIUsageOverview;

internal static class ConnectionDiagnostics
{
    public static string BuildReport(string version, ReleaseEdition edition, ProviderView? codex, ProviderView? claude,
        string? claudeCheck, IReadOnlyList<string> events)
    {
        var report = new StringBuilder("AI Usage Overview diagnostics");
        report.AppendLine().AppendLine($"{version} · {edition}");
        report.AppendLine($"Windows {Environment.OSVersion.Version} ({RuntimeInformation.OSArchitecture})");
        report.AppendLine().AppendLine("Codex").AppendLine(CodexStatus(codex));
        if (codex is { CanRefresh: true, Recovery: { } recovery })
            report.AppendLine(recovery.Cause).AppendLine(recovery.Action);
        report.AppendLine().AppendLine("Claude Code").AppendLine(claude?.StatusText ?? "Claude Code is disabled in this app.");
        if (claudeCheck is not null) report.AppendLine(claudeCheck);
        report.AppendLine().AppendLine("Recent events");
        if (events.Count == 0) report.AppendLine("No recent events available.");
        else foreach (var entry in events) report.AppendLine(entry);
        return report.ToString().TrimEnd();
    }

    private static string CodexStatus(ProviderView? codex) => codex switch
    {
        null => "Codex is disabled. Enable Codex in Settings to test the connection.",
        { CanRefresh: false, Status: not ProviderStatus.SigningIn } => "Checking the Codex connection…",
        _ => codex.StatusText
    };

    public static string[] ReadRecentEvents(string? path = null)
    {
        try
        {
            using var stream = new FileStream(path ?? Diagnostics.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 132 * 1024) return [];
            using var reader = new StreamReader(stream);
            var entries = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 4 ||
                    !DateTimeOffset.TryParseExact(parts[0], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
                    parts[1] is not ("usage-refresh" or Diagnostics.ClaudeUsageRefresh or "login-start" or "connection-read" or "protocol-invalid" or
                                     "process-stop" or "codex-shutdown" or "claude-setup" or "claude-disconnect" or "startup-setting" or
                                     "startup-folder-open" or "startup-settings-open" or "update-page-open" or "settings-directory" or "settings-write" or
                                     "settings-replace" or "settings-cleanup" or "update-check" or "update-install" or "update-apply" or
                                     "update-restore" or "update-restart" or "update-cleanup" or "update-staging-cleanup" or "update-backup-cleanup") ||
                    !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)) continue;
                var error = parts[2] is "ok" or "RpcFailure" or "TimeoutException" or "IOException" or "Win32Exception" or
                    "InvalidDataException" or "JsonException" or "UnauthorizedAccessException" or "InvalidOperationException" or
                    "OperationCanceledException" or "ExternalException" or "SecurityException" or "TaskCanceledException" or
                    "ClaudeNotFoundException" or "ClaudeTrustRequiredException" ? parts[2] : "Error";
                if (entries.Count == 12) entries.Dequeue();
                var timestamp = time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                entries.Enqueue($"{timestamp} UTC  {parts[1]}  {error}  {code.ToString(CultureInfo.InvariantCulture)}");
            }
            return entries.ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
