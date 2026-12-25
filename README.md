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
- **Claude Code.** On first launch the app detects Claude Code’s local usage file. You can also choose **Manage tools → Enable Claude Code**. The app reads the 5-hour and 7-day limits automatically by running Claude Code’s `/usage` in a hidden console. Claude Code asks you once to trust the app’s folder, `%LocalAppData%\AIUsageOverview\claude-code`; see [Claude Code usage](#claude-code-usage). No terminal command or status-line setup is required.
- **Both.** Once you enable both providers, the card shows separate Codex and Claude Code sections. Codex stays on the left half of the tray ring and top strip. Claude Code stays on the right. **Manage tools** lets you disable either provider.

### Usage estimates

The **Pace** beside each reset time estimates the share of that allowance used per hour. Teal means your allowance should last until reset. Soft red means you may run out early. Hover over the pace to see the safe rate and what the color means. The label stays neutral while the app learns your pace or lacks a reset time. Pace appears after your usage first changes, or after 5 minutes of readings. Stale readings have no pace label.

Click the tray icon and select **Stats** beside Codex or Claude Code. **Overview** shows how much you have left and whether it should last until reset. Compare your current pace with the safe pace for each allowance. Closing the card collapses the statistics without clearing your usage history.

Select **History** for charts and averages. Choose **1h**, **5h** (default), or **24h** for the chart. The solid line tracks the percentage used, from 0% at the bottom to 100% at the top. Vertical ticks mark confirmed resets. The dashed line projects current usage and the dotted line shows the pace that would use the remaining allowance at reset. The 15-minute and hourly averages appear once the app has enough readings for each period.

The app measures changes in the reported percentage of a full allowance. Neither feed supplies exact token counts. Session usage starts at the first reading and can exceed 100% across resets. If usage rises from 40% to 50% in an hour, that counts as 10% of the allowance used during the session.

After five minutes of readings and a measurable increase, the forecast combines the last 15 minutes (60%), last hour (30%) and average since the latest restart of the estimate (10%). Shorter histories use the time available. Confidence reflects the number of increases, observation time and agreement between rates. A projected limit time assumes the same pace continues. If you have 30% left and three hours until reset, your safe pace is 10% per hour. At 15% per hour, the card estimates you'll run out an hour early.

The app keeps up to 24 hours of chart data in memory, sampled roughly once per minute, plus session totals. It uses the readings and refresh schedule the cards already have, so it adds no requests of its own. Quota resets, decreases and gaps of at least 20 minutes restart pace estimation. Stale or disconnected readings have no forecast. Disabling a tool, switching detected Codex accounts or exiting clears the corresponding history.

### Notifications

Open **Settings → Notifications** to change the low and critical thresholds (20% and 10% remaining by default), toggle reset and forecast alerts, mute for one hour, or disable alerts. Notifications start enabled for visible tools. Windows controls how tray messages appear. Forecast warnings require medium or high confidence and a projected limit before a known reset. Reset alerts wait for a new report confirming the next window.

Each alert type is sent at most once per allowance cycle. A 30-minute cooldown separates warnings for the same window, except that a critical alert can appear immediately. Notification preferences are saved in the app’s preferences file. Usage history and notification history stay in memory.

### Claude Code usage

Launching the app with `--show-claude` when it is closed enables Claude Code and makes the card visible.

The app reads Claude Code usage by launching `claude` in a hidden console, running `/usage` and reading the panel. It sends no model prompts, starts no MCP servers and uses a folder of its own, `%LocalAppData%\AIUsageOverview\claude-code`. It does this at most every 10 minutes and when you choose **Refresh now**, retrying failures after 15 seconds up to 5 minutes. Each read takes a few seconds. `claude` must be on PATH, and a custom `CLAUDE_CONFIG_DIR` must be visible to the tray app.

**One-time trust step.** The first read stops at Claude Code’s “Is this a project you created or one you trust?” question. The app never answers it. Open Claude Code once in that folder, choose **Yes, I trust this folder**, then choose **Refresh now**. Until then the card shows the folder path and the app does not launch Claude Code again on its own.

The app also checks Claude Code’s saved `cachedUsageUtilization` in `%USERPROFILE%\.claude.json` (or the configuration directory’s `.claude.json`) every three seconds, including while the terminal is closed, and uses whichever reading is newer. A cache or `/usage` reading under 10 minutes old skips scheduled reads. The cache is an internal Claude Code format and the `/usage` panel layout is not a stable interface, so either can vary by version. Readings are marked stale after 20 minutes.

**Manage tools → Show and refresh Claude Code** reveals a hidden card and rereads the file. **Settings → Diagnostics** reports missing, stale or unreadable data. The app leaves custom status lines alone. Older installations can still read an existing export when the configuration file lacks a usage cache.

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

**Refresh now** requests fresh Codex and Claude Code readings and rereads the local Claude cache. Fresh Claude readings are labeled **Updated**; older ones show **Last known usage**. When a Claude allowance window expires, the app waits for Claude Code to report it again. A countdown reaching zero never increases the displayed allowance.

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

Codex authenticates and requests quota through its installed app-server. The app keeps the Codex reading in memory. Claude Code usage stays in memory. The app runs Claude Code’s `/usage` in a hidden console at most every 10 minutes and on Refresh, and reads the percentages and reset times from its screen. It sends no prompts, and it does not read or send Claude Code’s sign-in token (`.credentials.json`). It also keeps reading Claude Code’s usage cache as a fallback. Tools handle their own sign-in. The app uses GitHub's public release API for update checks.

The app stores preferences, legacy Claude exports, and sanitized diagnostics under `%LocalAppData%\AIUsageOverview`. If Windows denies replacement of `preferences.json`, the app saves settings to `preferences.json.local` and uses that file on subsequent launches. Upgrades import settings from `%LocalAppData%\CodexUsageNotch` when needed. The legacy settings file remains available for rollback. To uninstall, disable the Claude Code integration in the app and any startup entry in Windows, exit the app, and delete the executable. You can then remove the app's local data folder.

## Troubleshooting

- **Connection diagnostics.** In the usage card, open **Settings → Diagnostics** to test Codex or inspect the local Claude Code report. Review the report, then use **Copy diagnostics** and **Report an issue** to share it on GitHub.
- **Codex missing.** Install a Windows Codex CLI or expose its underlying `codex.exe` on PATH. The app also checks common installation folders and the OpenAI VS Code extension.
- **Codex connection interrupted.** Check the card for retry details. **Refresh now** retries immediately.
- **Claude asks to open Claude Code.** Run `claude` once in the folder shown on the card, choose **Yes, I trust this folder**, then choose **Refresh now**.
- **Claude is still waiting.** The app needs `claude` on PATH for the same Windows profile and account, or a Claude Code usage cache. A remote terminal, WSL, or a separate configuration directory may have its own.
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

Core tests use local fixtures, including synthetic Claude Code usage cache and legacy report data. Desktop tests exercise tray and window behavior and briefly move the pointer. The preview command checks text layout for setup, single-tool, and dual-tool states across themes, DPI, and text scales. For a read-only check of your own signed-in Codex installation, run `dotnet run --project tests\AIUsageOverview.Tests.csproj -c Release -- --live`.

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
