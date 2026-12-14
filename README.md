# AI Usage Overview

AI Usage Overview is a Windows tray app for checking how much of your AI tool subscriptions you have left. It supports **Codex** and **Claude Code**. Use one tool for a full usage ring and compact card, or enable both to see each allowance at a glance.

![Codex and Claude Code shown together in dark mode](Assets/usage-card-dual.png)

## Get started

Download either Windows x64 edition. [GitHub Releases](https://github.com/pHorvat/AI-Usage-Overview/releases)

| Download | Requirements |
| --- | --- |
| `AIUsageOverview.exe` | Includes .NET |
| `AIUsageOverview-lite.exe` | Requires the .NET 8 Windows Desktop Runtime |

Open one edition. The app appears beside the clock, sometimes in the notification overflow area.

Lite and standalone share one running instance per Windows user session. Launching either edition again opens the running copy’s usage card or brings its open dialog forward. Your in-memory history stays intact. To switch editions or try a newer build, choose **Exit** from the tray menu first. If the running copy does not respond within three seconds, including older builds without this feature, the second launch displays a reminder.

The portable app does not register itself in Windows Startup Apps. To start it when you sign in, keep the executable in a stable location and choose **Open Startup folder…** under **Settings → Start at sign-in** or in the tray menu. In the folder, right-click an empty area, choose **New → Shortcut**, and browse to the executable you use. Remove the shortcut from the same folder to undo the setup. Use **Windows startup settings…** to manage entries that Windows lists. [Configure Startup applications in Windows](https://support.microsoft.com/en-us/windows/experience/startup-boot/configure-startup-applications-in-windows)

- **Codex.** If the app finds your installed Windows `codex.exe`, it enables Codex and checks its existing sign-in. Use **Connect ChatGPT** if you need to sign in. The app starts the local Codex app-server itself.
- **Claude Code.** Choose **Manage tools → Set up Claude Code**. Confirm the local export setup, then use a signed-in Claude Code session. Anthropic documents the 5-hour and 7-day status-line fields on Pro, Max, and Ultra after the first API response. The app shows **Waiting for Claude Code activity** until a quota report arrives. [Claude Code status line documentation](https://code.claude.com/docs/en/statusline)
- **Both.** Once you enable both providers, the card shows separate Codex and Claude Code sections. Codex stays on the left half of the tray ring and top strip. Claude Code stays on the right. **Manage tools** lets you disable either provider.

### Usage estimates

The **Pace** beside each reset time estimates the share of that allowance used per hour. Teal means your allowance should last until reset. Soft red means you may run out early. Hover over the pace to see the safe rate and what the color means. The label stays neutral while the app learns your pace or lacks a reset time. Stale readings have no pace label.

Click the tray icon and select **Stats** beside Codex or Claude Code. **Overview** shows how much you have left and whether it should last until reset. Compare your current pace with the safe pace for each allowance. Closing the card collapses the statistics without clearing your usage history.

Select **History** for charts and averages. Choose **1h**, **5h** (default), or **24h** for the chart. The solid line tracks the percentage used, from 0% at the bottom to 100% at the top. Vertical ticks mark confirmed resets. The dashed line projects current usage and the dotted line shows the pace that would use the remaining allowance at reset. The 15-minute and hourly averages appear once the app has enough readings for each period.

The app measures changes in the reported percentage of a full allowance. Neither feed supplies exact token counts. Session usage starts at the first reading and can exceed 100% across resets. If usage rises from 40% to 50% in an hour, that counts as 10% of the allowance used during the session.

After five minutes of readings and a measurable increase, the forecast combines the last 15 minutes (60%), last hour (30%) and average since the latest restart of the estimate (10%). Shorter histories use the time available. Confidence reflects the number of increases, observation time and agreement between rates. A projected limit time assumes the same pace continues. If you have 30% left and three hours until reset, your safe pace is 10% per hour. At 15% per hour, the card estimates you'll run out an hour early.

The app keeps up to 24 hours of chart data in memory, sampled roughly once per minute, plus session totals. It makes no extra provider requests. Quota resets, decreases and gaps of at least 20 minutes restart pace estimation. Stale or disconnected readings have no forecast. An unchanged Claude report retains its original timestamp. Disabling a tool, switching detected Codex accounts or exiting clears the corresponding history.

### Notifications

Open **Settings → Notifications** to change the low and critical thresholds (20% and 10% remaining by default), toggle reset and forecast alerts, mute for one hour, or disable alerts. Notifications start enabled for visible tools. Windows controls how tray messages appear. Forecast warnings require medium or high confidence and a projected limit before a known reset. Reset alerts wait for a new report confirming the next window.

Each alert type is sent at most once per allowance cycle. A 30-minute cooldown separates warnings for the same window, except that a critical alert can appear immediately. Notification preferences are saved in the app’s preferences file. Usage history and notification history stay in memory.

### Repairing Claude Code reporting

If Claude is enabled but hidden or no longer updating, choose **Manage tools → Repair Claude Code setup**. This shows Claude again, reinstalls the helper and upgrades the app's original status line. Open a new signed-in Claude Code terminal session and send a prompt. Check **Settings → Diagnostics** for the latest report.

The default status line requests a run every 60 seconds while Claude Code is open. The app checks the local file about every three seconds. **Connected** means the helper recently received quota fields. Claude Code can repeat cached values, so the app tracks helper activity separately and keeps the original quota timestamp for forecasts and stale warnings.

### Existing Claude Code status lines

If you already use a custom status-line command, setup installs the export script and copies its command. Keep your current command and pass the same JSON it reads to the export script as an additional step. Keep printing your current status-line output. To request periodic runs, add `"refreshInterval": 60` inside your existing `statusLine` object.

For a PowerShell status line, pass the input to the export command and use the same variable to render your existing output.

```powershell
$payload = [Console]::In.ReadToEnd()
$payload | powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "$env:LOCALAPPDATA\AIUsageOverview\claude-code\status-line.ps1"
# Render your current status line from $payload.
```

In a Bash status line, pipe the captured JSON to the copied command with `printf '%s' "$payload"`. The export command uses process-scoped `RemoteSigned` for the locally generated script. Windows Group Policy settings still apply.

The default setup edits the user-level Claude Code settings file. If a project or managed setting takes precedence, use the export step within the effective status line where permitted. To disconnect, use **Disable Claude Code**. If you added the export step yourself, remove that call from your status-line script as well. If you changed the app-created status line after setup, check your settings and remove the export call manually.

## Read and control the indicator

| Action | Result |
| --- | --- |
| Hover the tray icon | Show the Windows tooltip |
| Click the tray icon or select it with the keyboard | Open the interactive usage card |
| Hover the top strip | Show the preview |
| Click the top strip | Open the interactive card |
| Drag the top strip | Move it along the top edge |
| Press Escape or click elsewhere | Close the card |
| Right-click the tray icon | Refresh, manage tools, move or hide the strip, switch the strip to desktop-only, toggle the ring, open the Startup folder or Windows startup settings, or exit |

The app displays **percentage remaining**. Codex uses its primary allowance for the compact indicator. Its colors are green above 25% remaining, amber from 11–25%, and red at 10% or less. Claude Code uses the 5-hour allowance and has an orange starburst badge, card accents, and strip segment. The interactive card lists the other windows and provided reset times. High-contrast mode follows Windows colors. Status text identifies missing and stale readings.

**Refresh now** requests a fresh Codex reading and reloads the latest local Claude report. The Claude reading is labeled **Last reported**. Repeating the same status-line data keeps its previous timestamp. When a Claude allowance window expires, the app waits for Claude Code to report it again. A countdown reaching zero never increases the displayed allowance.

In **Settings → Display**, use **Dark theme** and **Text size** to adjust the app. Text size ranges from 100% to 225%. The app saves both choices. Windows high contrast takes precedence over the theme choice.

Use **Strip width** in the same section to set a preferred width from 120 to 420 px at 100% Windows scaling. The default is 210 px. The strip narrows automatically on smaller displays and keeps its position along the top edge. Use **Move top indicator** in **Settings → Display** to change that position.

Use **Settings → Display → Strip Y offset** to adjust the strip vertically in physical pixels. **+** moves it down by up to 100 px. **−** moves it up, hiding the top portion while keeping at least one pixel visible. **Show half** calculates the offset for your current display scaling (−4 px at 100%, −6 px at 150%). **Reset to 0** restores the full strip at the top edge. The app saves the pixel offset immediately.

Use **Top bar hover delay** in **Settings → Display** to set how long the pointer must stay on the strip before the preview appears. The default is 850 ms. Set it to 0 ms for an immediate preview. To show the strip only while the Windows desktop is in the foreground, turn on **Show top indicator on desktop only** in the tray menu.

![Codex-only card in light mode](Assets/usage-card-light.png)

[Codex-only card in dark mode](Assets/usage-card-dark.png)

## Updates and upgrades

The app checks for new versions. In a release build, accept the prompt to download and install the matching edition. The app verifies the download, replaces the executable in place, and restarts. If the new version fails to start, the updater attempts to restore the previous executable. Keeping the same filename and location preserves existing shortcuts and Windows startup entries.

If your copy opens GitHub Releases, download the matching edition and exit the running app through the tray before replacing its executable. Once you’re running a release with in-app updates, future updates can install from the prompt.

To move from a legacy executable name, exit the running copy from its tray menu and download `AIUsageOverview.exe` from GitHub Releases. Point any shortcuts you use to the new executable, including any shortcut you manage in the Startup folder. The app imports your existing display preferences on first launch.

## Data and privacy

Codex authenticates and requests quota through its installed app-server. The app keeps the Codex reading in memory. Claude Code sends quota fields to a local helper through its status line. The helper keeps one sanitized snapshot with usage percentages, reset timestamps, and a report time. Tools handle their own sign-in. The app uses GitHub's public release API for update checks.

The app stores preferences, Claude data, and sanitized diagnostics under `%LocalAppData%\AIUsageOverview`. Upgrades import settings from `%LocalAppData%\CodexUsageNotch` when needed. The legacy settings file remains available for rollback. To uninstall, disable the Claude Code integration in the app and any startup entry in Windows, exit the app, and delete the executable. You can then remove the app's local data folder.

## Troubleshooting

- **Connection diagnostics.** In the usage card, open **Settings → Diagnostics** to test Codex or inspect the local Claude Code report. Review the report, then use **Copy diagnostics** and **Report an issue** to share it on GitHub.
- **Codex missing.** Install a Windows Codex CLI or expose its underlying `codex.exe` on PATH. The app also checks common installation folders and the OpenAI VS Code extension.
- **Codex connection interrupted.** Check the card for retry details. **Refresh now** retries immediately.
- **Claude is still waiting.** Check that Claude Code is signed in to a supported subscription and that the export command is part of the effective status line. Use Claude Code normally to get an API response. Workspace trust and managed settings can affect whether the command runs. See the [Claude Code status-line troubleshooting guide](https://code.claude.com/docs/en/statusline#troubleshoot).
- **Tray icon hidden.** Check Windows’ notification overflow and select **Show top indicator** if you want the strip visible.
- **Release blocked by antivirus.** Leave the block in place and ask your antivirus vendor to review the release.
- **Update folder is read-only.** Download the matching edition and replace the old copy after exiting it, or move to a location you can write to.

## Develop, test, and release

Requires the .NET 8 SDK or newer. Run these commands from the project root.

```powershell
dotnet run --project AIUsageOverview.csproj -c Release
.\build\test.bat -CoreOnly
.\build\test.bat
dotnet run --project AIUsageOverview.csproj -c Release -- --render-previews .\build\previews
```

Core tests use local fixtures, including a real Windows PowerShell invocation with synthetic Claude status-line data. Desktop tests exercise tray and window behavior and briefly move the pointer. The preview command checks text layout for setup, single-tool, and dual-tool states across themes, DPI, and text scales. For a read-only check of your own signed-in Codex installation, run `dotnet run --project tests\AIUsageOverview.Tests.csproj -c Release -- --live`.

```powershell
.\build\build-release.bat
.\build\build-release.bat -StageOnly
.\build\build-release.bat -PromoteOnly
.\build\test.bat -CoreOnly -Smoke
.\build\clean.bat -WhatIf
```

The release build writes `AIUsageOverview.exe` and `AIUsageOverview-lite.exe` to the project root. Use staging and promotion to build while the app is running. The CI pipeline runs checks on pull requests and publishes tagged stable releases from the exact version commit. It verifies both executables before publishing. After a push to main, the version workflow increments the patch number and publishes a three-part tag. The CI workflow can be rerun with an existing `release_tag` after a release build failure.

| Path | Responsibility |
| --- | --- |
| `Core/` | Shared provider contract, preferences, and usage display state |
| `Integration/` | Codex and Claude Code adapters, Windows tray, and updater |
| `UI/` | Usage card, tray ring, top strip, dialogs, and preview rendering |
| `tests/` | Core and desktop test fixtures |
| `build/` | Local builds, smoke tests, cleanup, and stable release packaging |
