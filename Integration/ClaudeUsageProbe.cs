using System.Diagnostics;

namespace AIUsageOverview;

internal interface IClaudeUsageReader
{
    Task<ClaudeReport?> ReadAsync(DateTimeOffset now, CancellationToken cancel);
}

internal sealed class ClaudeNotFoundException : Exception;

// Claude Code asks once per folder whether to trust it. The app never answers for the user.
internal sealed class ClaudeTrustRequiredException : Exception;

// Runs interactive Claude Code in a hidden console, types /usage and reads the panel. It sends no model prompts.
internal sealed class ClaudeUsageProbe(string directory) : IClaudeUsageReader
{
    private const short Columns = 160, Rows = 50;
    private const string Flags = "--strict-mcp-config"; // --no-session-persistence is documented as --print only
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30), Settled = TimeSpan.FromMilliseconds(1500), Resend = TimeSpan.FromSeconds(4);

    public static bool IsInstalled => Resolve() is not null;

    public Task<ClaudeReport?> ReadAsync(DateTimeOffset now, CancellationToken cancel) => Task.Run(() => Read(now, cancel), cancel);

    private ClaudeReport? Read(DateTimeOffset now, CancellationToken cancel)
    {
        var (file, arguments) = Resolve() ?? throw new ClaudeNotFoundException();
        Directory.CreateDirectory(directory);
        var clock = Stopwatch.StartNew();
        using var pty = ConPty.Start($"\"{file}\" {arguments}", directory, Columns, Rows);

        string Screen()
        {
            var screen = new TerminalScreen(Columns, Rows);
            screen.Feed(pty.Text());
            return screen.Render();
        }
        void Pause(int milliseconds)
        {
            if (cancel.WaitHandle.WaitOne(milliseconds)) cancel.ThrowIfCancellationRequested();
            if (clock.Elapsed > Timeout) throw new TimeoutException();
        }

        // Ready once the startup output has been quiet for a moment.
        while (true)
        {
            Pause(100);
            var screen = Screen();
            if (ClaudeUsagePanel.IsTrustDialog(screen)) throw new ClaudeTrustRequiredException();
            if (pty.Exited) throw new IOException("Claude Code exited.");
            if (clock.ElapsedMilliseconds > 2000 && pty.HasOutput && pty.Quiet > Settled) break;
        }
        pty.Write("/usage");
        Pause(400);
        pty.Write("\r");
        var sent = clock.Elapsed;
        var resent = false;
        while (true)
        {
            Pause(200);
            var screen = Screen();
            if (ClaudeUsagePanel.IsReady(screen))
            {
                var report = ClaudeUsagePanel.Parse(screen, now);
                try { pty.Write("\x1b"); } catch (IOException) { }
                cancel.WaitHandle.WaitOne(150);
                return report;
            }
            if (pty.Exited) throw new IOException("Claude Code exited.");
            if (!resent && clock.Elapsed - sent > Resend)
            {
                pty.Write("\r");
                resent = true;
            }
        }
    }

    // A claude.exe on PATH, or the native binary beside an npm claude.cmd shim, or the shim through cmd.exe.
    private static (string File, string Arguments)? Resolve()
    {
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var folder = entry.Trim().Trim('"');
            if (folder.Length == 0) continue;
            var executable = Path.Combine(folder, "claude.exe");
            if (File.Exists(executable)) return (executable, Flags);
            var shim = Path.Combine(folder, "claude.cmd");
            if (!File.Exists(shim)) continue;
            var native = Path.Combine(folder, "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe");
            return File.Exists(native) ? (native, Flags) : (Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", $"/c \"\"{shim}\" {Flags}\"");
        }
        return null;
    }
}
