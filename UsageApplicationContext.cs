using System.ComponentModel;
using System.Diagnostics;

namespace AIUsageOverview;

internal sealed class UsageApplicationContext : ApplicationContext
{
    private readonly Control _dispatch = new();
    private readonly StripForm _strip = new();
    private CardPopup? _popup;
    private readonly TrayHost _tray = new();
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _desktopWatch = new() { Interval = 125 };
    private readonly UserPreferences _preferences;
    private readonly UsageProviders _providers = new();
    private readonly UsageAlerts _alerts = new();
    private readonly ClaudeSetup _claude;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ToolStripMenuItem _visibility = new("Show top indicator");
    private readonly ToolStripMenuItem _desktopOnly = new("Show top indicator on desktop only");
    private readonly ToolStripMenuItem _ring = new("Tray usage ring");
    private readonly ToolStripMenuItem _startupFolder = new("Open Startup folder…");
    private readonly ToolStripMenuItem _startup = new("Windows startup settings…");
    private readonly ToolStripMenuItem _connect = new("Connect ChatGPT…");
    private readonly ToolStripMenuItem _refresh = new("Refresh now");
    private readonly ToolStripMenuItem _move = new("Move top indicator…");
    private readonly ToolStripMenuItem _manage = new("Manage tools");
    private readonly ToolStripMenuItem _codexToggle = new("Enable Codex");
    private readonly ToolStripMenuItem _claudeToggle = new("Set up Claude Code");
    private readonly ToolStripMenuItem _claudeRepair = new("Repair Claude Code setup…");
    private readonly ToolStripMenuItem _exitItem = new("Exit");
    private readonly ToolStripLabel _version = new($"Version {AppVersion.Display(typeof(UsageApplicationContext).Assembly.GetName().Version)}");
    private readonly string? _smokeReport;
    private readonly Func<CodexUsageClient> _clientFactory;
    private readonly Func<Version, CancellationToken, Task<ReleaseUpdate?>> _checkForUpdate;
    private readonly Func<Rectangle> _trayBounds;
    private readonly Func<bool> _desktopIsForeground;
    private PositionDialog? _positionDialog;
    private SettingsDialog? _settingsDialog;
    private DiagnosticsDialog? _diagnosticsDialog;
    private IReadOnlyList<ProviderView> _views = [];
    private AppTheme _theme;
    private DateTimeOffset _nextPaint;
    private DateTimeOffset _nextTopMost;
    private bool _exit;
    private bool _disposed;
    private bool _updateInProgress;
    private string? _updateStatus;
    private string? _iconKey;
    internal IUsageProvider? FindProvider(string id) => _providers.Find(id);

    public UsageApplicationContext(string? smokeReport = null, Func<CodexUsageClient>? clientFactory = null, Func<Rectangle>? trayBounds = null,
        UserPreferences? preferences = null, ClaudeSetup? claude = null,
        Func<Version, CancellationToken, Task<ReleaseUpdate?>>? checkForUpdate = null, Func<bool>? desktopIsForeground = null)
    {
        _smokeReport = smokeReport;
        _clientFactory = clientFactory ?? (() => new CodexUsageClient());
        _checkForUpdate = checkForUpdate ?? ReleaseUpdater.CheckAsync;
        _trayBounds = trayBounds ?? _tray.IconBounds;
        _desktopIsForeground = desktopIsForeground ?? DesktopWindow.IsDesktopForeground;
        _preferences = preferences ?? new UserPreferences();
        _claude = claude ?? new ClaudeSetup();
        _dispatch.CreateControl();
        if (smokeReport is null && clientFactory is null && preferences is null) _preferences.Load();
        _theme = AppTheme.FromPreferences(_preferences);
        if (smokeReport is null)
        {
            _preferences.EnabledProviders ??= clientFactory is not null || File.Exists(CodexLocator.Find())
                ? [CodexUsageProvider.ProviderId] : [];
            if (_preferences.EnabledProviders.Contains(CodexUsageProvider.ProviderId)) EnableCodex();
            if (_preferences.EnabledProviders.Contains(ClaudeUsageProvider.ProviderId)) EnableClaude();
        }
        _providers.Changed += Present;
        _visibility.Checked = _preferences.StripVisible;
        _desktopOnly.Checked = _preferences.StripDesktopOnly;
        _strip.LogicalWidth = _preferences.StripWidth;
        _strip.YOffset = _preferences.StripYOffset;
        _strip.HoverDelay = _preferences.StripHoverDelay;
        _strip.Position = _preferences.StripPosition;
        _ring.Checked = _preferences.RingEnabled;
        _refresh.Click += (_, _) => StartRefresh();
        _move.Click += (_, _) => OpenPositionDialog();
        _connect.Click += (_, _) => _providers.Find(CodexUsageProvider.ProviderId)?.Connect();
        _codexToggle.Click += (_, _) => ToggleCodex();
        _claudeToggle.Click += (_, _) => ToggleClaude();
        _claudeRepair.Click += (_, _) => ConfigureClaude();
        _manage.DropDownItems.AddRange([_codexToggle, _claudeToggle, _claudeRepair]);
        _visibility.Click += (_, _) =>
        {
            _preferences.StripVisible = !_preferences.StripVisible;
            _visibility.Checked = _preferences.StripVisible;
            UpdateStripVisibility();
            SavePreferences();
            PresentSettings();
        };
        _desktopOnly.Click += (_, _) =>
        {
            _preferences.StripDesktopOnly = !_preferences.StripDesktopOnly;
            _desktopOnly.Checked = _preferences.StripDesktopOnly;
            UpdateStripVisibility();
            SavePreferences();
        };
        _ring.Click += (_, _) => { _preferences.RingEnabled = !_preferences.RingEnabled; _ring.Checked = _preferences.RingEnabled; SavePreferences(); Present(); };
        _startupFolder.Click += (_, _) => OpenExternal(
            Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            "startup-folder-open", "Press Windows+R, enter shell:startup, and press Enter.", "shell:startup");
        _startup.Click += (_, _) => OpenExternal("ms-settings:startupapps", "startup-settings-open",
            "Open Windows Settings, then choose Apps and Startup.");
        _exitItem.Click += async (_, _) => await ExitAsync();
        _menu.Items.AddRange([_refresh, _move, _connect, _manage, new ToolStripSeparator(), _visibility, _desktopOnly, _ring, _startupFolder, _startup,
            new ToolStripSeparator(), _version, _exitItem]);
        _menu.Closed += (_, _) => _tray.ReturnFocus();
        _tray.Selected += () =>
        {
            if (_popup is { IsVisible: true, Interactive: true }) _popup.Dismiss(); else OpenPopup(_trayBounds, false, true);
        };
        _tray.ContextRequested += () =>
        {
            _popup?.Dismiss(); _tray.FocusHost();
            var anchor = _tray.IconBounds();
            var point = PopupPlacement.Place(anchor, _menu.GetPreferredSize(Size.Empty), Screen.FromRectangle(anchor).WorkingArea);
            _menu.Show(point);
        };
        _tray.EnvironmentChanged += UpdateEnvironment;
        _tray.Resumed += OnResumed;
        _tray.ExitRequested += () => _ = ExitAsync();
        _strip.HoverRequested += () =>
        {
            if (_popup is { Interactive: true } || _menu.Visible || _positionDialog is not null ||
                _settingsDialog is { IsKeyboardFocusWithin: true } || _diagnosticsDialog is { IsKeyboardFocusWithin: true }) return;
            OpenPopup(() => _strip.Bounds, true, false);
        };
        _strip.Selected += () => Post(() =>
        {
            if (!_strip.Visible || _menu.Visible || _positionDialog is not null) return;
            OpenPopup(() => _strip.Bounds, true, true);
        });
        _strip.DragStarted += () => _popup?.Dismiss();
        _strip.PositionChanged += SetStripPosition;
        _theme.Apply(_menu);
        _strip.Present(_views, _theme);
        _desktopWatch.Tick += (_, _) => UpdateStripVisibility();
        UpdateStripVisibility();
        _tick.Tick += (_, _) => Tick(); _tick.Start();
        Present();
        _dispatch.BeginInvoke(new Action(() =>
        {
            if (_smokeReport is null)
            {
                StartRefresh();
                if (clientFactory is null)
                {
                    _ = CheckForUpdatesAsync();
                    if (ReleaseUpdater.InPlaceExecutable() is not null) _ = CleanupUpdateHelpersAsync();
                }
            }
            else
            {
                _views = [CodexUsageProvider.ToView(PreviewRenderer.Sample, DateTimeOffset.UtcNow)];
                Present(); OpenPopup(_trayBounds, false, false);
            }
        }));
    }

    private async Task CleanupUpdateHelpersAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), _shutdown.Token);
            ReleaseUpdater.CleanupHelpers();
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception error) { Diagnostics.Write("update-cleanup", error); }
    }

    private async Task CheckForUpdatesAsync(bool manual = false)
    {
        if (_exit || _updateInProgress) return;
        var now = DateTimeOffset.UtcNow;
        if (!manual && _preferences.LastUpdateCheckUtc is { } last && now >= last && now - last < TimeSpan.FromDays(1)) return;
        _updateInProgress = true;
        _updateStatus = "Checking for updates…";
        _settingsDialog?.PresentUpdateCheck(_updateInProgress, _updateStatus);
        try
        {
            var installed = typeof(UsageApplicationContext).Assembly.GetName().Version ?? new Version(0, 0, 0);
            var update = await _checkForUpdate(installed, _shutdown.Token);
            if (_exit) return;
            _preferences.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
            if (!_preferences.Save()) Diagnostics.Write("update-check-setting");

            if (update is null)
            {
                _updateStatus = manual ? "You’re up to date." : null;
                return;
            }

            var version = AppVersion.Display(update.Version);
            _updateStatus = manual ? $"Version {version} is available." : null;
            _settingsDialog?.PresentUpdateCheck(_updateInProgress, _updateStatus);

            var executable = ReleaseUpdater.InPlaceExecutable();
            var action = executable is null ? "Open the GitHub release page?" : "Download and install it now?";
            var answer = MessageBox.Show(DesktopWindow.Owner(_settingsDialog),
                $"AI Usage Overview v{version} is available. {action}\n\nYour edition is {update.AssetName}.",
                "Update available", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes || _exit) return;
            if (executable is null) OpenReleasePage(update);
            else await InstallUpdateAsync(update, executable);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { return; }
        catch (Exception error)
        {
            Diagnostics.Write("update-check", error);
            _updateStatus = manual ? "Couldn’t check for updates. Please try again." : null;
        }
        finally
        {
            _updateInProgress = false;
            _settingsDialog?.PresentUpdateCheck(_updateInProgress, _updateStatus);
        }
    }

    private async Task InstallUpdateAsync(ReleaseUpdate update, string executable)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        using var dialog = new UpdateProgressDialog(update.Version, _theme);
        dialog.CancelRequested += cancellation.Cancel;
        dialog.Show(DesktopWindow.Owner(_settingsDialog));
        string? staged = null;
        try
        {
            staged = await ReleaseUpdater.DownloadAsync(update, executable, new Progress<int>(dialog.SetProgress), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            ReleaseUpdater.LaunchHelper(executable, staged, update.Sha256);
            staged = null; // The helper now owns the staged file.
            dialog.Finish();
            await ExitAsync();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_exit) _updateStatus = "Update cancelled.";
        }
        catch (Exception error)
        {
            Diagnostics.Write("update-install", error);
            if (_exit) return;
            dialog.Finish();
            _updateStatus = "Couldn’t install the update.";
            var answer = MessageBox.Show(DesktopWindow.Owner(_settingsDialog),
                "Couldn’t install the update. Open GitHub Releases to download it manually?",
                "Update failed", MessageBoxButtons.YesNo, MessageBoxIcon.Error, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes && !_exit) OpenReleasePage(update);
        }
        finally
        {
            dialog.Finish();
            if (staged is not null) ReleaseUpdater.DeleteUpdateFile(staged, "update-staging-cleanup");
        }
    }

    private void OpenReleasePage(ReleaseUpdate update) => OpenExternal(update.ReleasePage.AbsoluteUri, "update-page-open",
        "Open GitHub Releases in your browser to view this update.");

    private void OpenExternal(string target, string operation, string failureMessage, string arguments = "")
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            Diagnostics.Write(operation, error);
            MessageBox.Show(DesktopWindow.Owner(_settingsDialog), failureMessage, "AI Usage Overview",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
    private void SavePreferences()
    {
        if (_preferences.Save()) return;
        MessageBox.Show(DesktopWindow.Owner(_settingsDialog),
            "Windows could not save your app settings. This change applies until you exit. Open Settings → Diagnostics for details.",
            "AI Usage Overview", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
    private void SetStripPosition(double position)
    {
        _strip.Position = position;
        _preferences.StripPosition = _strip.Position;
        SavePreferences();
    }

    private void SetStripWidth(int width)
    {
        if (_exit || _preferences.StripWidth == width) return;
        _strip.LogicalWidth = width;
        _preferences.StripWidth = _strip.LogicalWidth;
        if (_popup is { IsVisible: true }) _popup.Present(_views, _theme);
        PresentSettings();
        SavePreferences();
    }

    private void SetStripYOffset(int offset)
    {
        if (_exit) return;
        _strip.YOffset = Math.Clamp(offset, 1 - _strip.FullHeight, UserPreferences.MaximumStripYOffset);
        _preferences.StripYOffset = _strip.YOffset;
        if (_popup is { IsVisible: true, AnchoredToStrip: true }) _popup.Present(_views, _theme);
        PresentSettings();
        SavePreferences();
    }

    private void SetStripHoverDelay(int delay)
    {
        if (_exit || _preferences.StripHoverDelay == delay) return;
        _strip.HoverDelay = delay;
        _preferences.StripHoverDelay = _strip.HoverDelay;
        PresentSettings();
        SavePreferences();
    }

    private void UpdateStripVisibility()
    {
        var watchDesktop = _preferences.StripVisible && _preferences.StripDesktopOnly;
        _desktopWatch.Enabled = watchDesktop;
        var visible = _positionDialog is not null || (_preferences.StripVisible &&
            (!watchDesktop || _popup is { IsActive: true, AnchoredToStrip: true } || _desktopIsForeground()));
        if (visible == _strip.Visible) return;
        if (visible)
        {
            _strip.Reposition();
            _strip.Show();
            _strip.RestoreTopMost();
        }
        else
        {
            if (_popup is { AnchoredToStrip: true }) _popup.Dismiss();
            _strip.Hide();
        }
    }
    private void OpenSettingsDialog()
    {
        if (_exit || _positionDialog is not null) return;
        var anchor = _popup?.Bounds ?? _trayBounds();
        _popup?.Dismiss();
        _menu.Close();
        if (_settingsDialog is not null)
        {
            _settingsDialog.Activate();
            return;
        }
        var dialog = new SettingsDialog(_visibility, _ring, _startupFolder, _startup, _refresh, _move, _connect, _codexToggle, _claudeToggle,
            _exitItem, _version.Text);
        _settingsDialog = dialog;
        dialog.Closed += (_, _) => _settingsDialog = null;
        dialog.ProviderVisibilityChanged += SetProviderVisibility;
        dialog.AppearanceChanged += SetAppearance;
        dialog.AlertsChanged += options =>
        {
            _preferences.Alerts = options;
            SavePreferences();
            PresentSettings();
        };
        dialog.StripWidthChanged += SetStripWidth;
        dialog.StripYOffsetChanged += SetStripYOffset;
        dialog.HoverDelayChanged += SetStripHoverDelay;
        dialog.UpdateCheckRequested += () => dialog.Dispatcher.BeginInvoke(new Action(() => _ = CheckForUpdatesAsync(manual: true)));
        dialog.DiagnosticsRequested += OpenDiagnosticsDialog;
        dialog.PresentUpdateCheck(_updateInProgress, _updateStatus);
        dialog.UpdateTheme(_theme);
        PresentSettings();
        dialog.ShowAtTop(anchor);
    }

    private void PresentSettings() => _settingsDialog?.Present(_preferences, _strip.FullHeight);

    private void SetAppearance(bool darkTheme, int textSizePercent)
    {
        if (_exit || (_preferences.DarkTheme == darkTheme && _preferences.TextSizePercent == textSizePercent)) return;
        _preferences.DarkTheme = darkTheme;
        _preferences.TextSizePercent = textSizePercent;
        UpdateEnvironment();
        SavePreferences();
    }

    private void OpenDiagnosticsDialog()
    {
        if (_exit || _settingsDialog is not { } settings) return;
        if (_diagnosticsDialog is not null)
        {
            _diagnosticsDialog.Activate();
            return;
        }
        var dialog = new DiagnosticsDialog(_version.Text ?? "Version unknown", ConnectionDiagnostics.ReadRecentEvents());
        _diagnosticsDialog = dialog;
        dialog.Closed += (_, _) => _diagnosticsDialog = null;
        dialog.TestCodexRequested += () => dialog.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_exit && _providers.Find(CodexUsageProvider.ProviderId) is CodexUsageProvider codex) codex.TestConnection();
        }));
        dialog.CheckClaudeRequested += () =>
        {
            dialog.ShowClaudeResult(_claude.CheckExport(DateTimeOffset.UtcNow));
            PresentDiagnostics();
        };
        PresentDiagnostics();
        dialog.ShowFor(settings, _theme);
    }

    private void PresentDiagnostics()
    {
        if (_diagnosticsDialog is not { } dialog) return;
        var now = DateTimeOffset.UtcNow;
        dialog.Present(_providers.Find(CodexUsageProvider.ProviderId)?.View(now), _providers.Find(ClaudeUsageProvider.ProviderId)?.View(now));
    }

    private void OpenPositionDialog()
    {
        if (_exit || _positionDialog is not null) return;
        _popup?.Dismiss(); _menu.Close();
        var originalPosition = _strip.Position;
        var work = (Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position)).WorkingArea;
        using var dialog = new PositionDialog(originalPosition, work.Width - _strip.Width, _theme);
        _positionDialog = dialog;
        UpdateStripVisibility();
        dialog.PositionPreviewed += position => _strip.Position = position;
        try
        {
            if (dialog.ShowDialog(DesktopWindow.Owner(_settingsDialog)) == DialogResult.OK) SetStripPosition(dialog.Position);
            else _strip.Position = originalPosition;
        }
        finally
        {
            _positionDialog = null;
            if (!_exit) UpdateStripVisibility();
        }
    }
    private void Post(Action action)
    {
        if (_exit || _dispatch.IsDisposed) return;
        try { _dispatch.BeginInvoke(new Action(() => { if (!_exit) action(); })); }
        catch (InvalidOperationException) { }
    }
    private void EnableCodex() => _providers.Add(new CodexUsageProvider(Post, _clientFactory, _theme));
    private void EnableClaude() => _providers.Add(new ClaudeUsageProvider(_claude, ConfigureClaude));
    private IEnumerable<IUsageProvider> OrderedProviders() => _providers.Active.OrderBy(provider => provider.Id == CodexUsageProvider.ProviderId ? 0 : 1);
    private IEnumerable<IUsageProvider> VisibleProviders() => OrderedProviders().Where(provider => !_preferences.HiddenProviders.Contains(provider.Id));
    private void StartRefresh() { if (!_exit && _smokeReport is null) _providers.Refresh(); }

    private void ToggleCodex()
    {
        SetEnabled(CodexUsageProvider.ProviderId, EnableCodex);
    }

    private void ToggleClaude()
    {
        if (_providers.Find(ClaudeUsageProvider.ProviderId) is null) { ConfigureClaude(); return; }
        try
        {
            _claude.Disconnect();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Diagnostics.Write("claude-disconnect", error);
            ShowClaudeMessage("Claude Code will be disabled in AI Usage Overview. Check your Claude Code settings to remove any remaining export command.");
        }
        finally { SetEnabled(ClaudeUsageProvider.ProviderId, EnableClaude); }
    }

    private void SetEnabled(string id, Action enable)
    {
        if (_exit || _preferences.EnabledProviders is not { } enabled) return;
        if (enabled.Add(id)) enable();
        else _providers.Remove(id);
        SavePreferences();
        StartRefresh();
        Present();
    }

    private void SetProviderVisibility(string id, bool visible)
    {
        if (_exit) return;
        var changed = visible ? _preferences.HiddenProviders.Remove(id) : _preferences.HiddenProviders.Add(id);
        if (!changed) return;
        SavePreferences();
        Present();
    }

    private void ConfigureClaude()
    {
        if (_exit || _preferences.EnabledProviders is not { } enabled) return;
        try
        {
            var custom = _claude.HasCustomStatusLine();
            var introduction = _claude.IsInstalled ? "" : "Install and sign in to Claude Code before starting a session.\n\n";
            var instructions = custom
                ? "Claude Code already has a custom status line. This will install a local export script and let you copy its command for your existing script. Keep your existing terminal output."
                : $"Show Claude Code and configure open sessions to run the local usage script every 60 seconds?\n\nSettings file\n{_claude.SettingsPath}\n\nCommand\n{_claude.Command}";
            if (MessageBox.Show(DesktopWindow.Owner(_settingsDialog), introduction + instructions, "Set up Claude Code",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            if (custom) _claude.InstallScript();
            else _claude.Install();
            if (enabled.Add(ClaudeUsageProvider.ProviderId)) EnableClaude();
            _preferences.HiddenProviders.Remove(ClaudeUsageProvider.ProviderId);
            SavePreferences();
            StartRefresh();
            Present();
            if (custom)
            {
                Clipboard.SetText(_claude.Command);
                ShowClaudeMessage("The export command is on your clipboard. Pass the original status-line JSON to that command’s standard input and keep printing your current status line.");
            }
            else ShowClaudeMessage("Open a new signed-in Claude Code terminal session and send a prompt. Your allowance appears after Claude Code reports it.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            Diagnostics.Write("claude-setup", error);
            ShowClaudeMessage("Claude Code setup could not finish. Check your settings file and try again.");
        }
    }

    private void ShowClaudeMessage(string message) =>
        MessageBox.Show(DesktopWindow.Owner(_settingsDialog), message, "Claude Code", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void Tick()
    {
        if (_exit) return;
        if (_smokeReport is not null)
        {
            var work = Screen.PrimaryScreen!.WorkingArea;
            var stripAtTopCenter = _strip.Location == StripPlacement.Place(work, _strip.Width, 0.5);
            var popup = _popup ?? throw new InvalidOperationException("The usage preview did not open.");
            var bounds = popup.Bounds;
            File.WriteAllText(_smokeReport, $"edition={ReleaseUpdater.InstalledEdition}\ntrayRegistered={_tray.Registered}\nstripAtTopCenter={stripAtTopCenter}\ncardWidth={bounds.Width}\ncardHeight={bounds.Height}\npreviewInteractive={popup.Interactive}\n");
            _ = ExitAsync(); return;
        }
        var now = DateTimeOffset.UtcNow;
        _providers.Tick(now);
        if (now >= _nextPaint) { Present(); _nextPaint = now.AddSeconds(30); }
        else _popup?.UpdateNextRefresh(now);
        if (now >= _nextTopMost)
        { _strip.RestoreTopMost(); _nextTopMost = now.AddSeconds(5); }
    }
    internal void RequestActivation(Action shown) => Post(() =>
    {
        _menu.Close();
        if (_positionDialog is { Visible: true }) _positionDialog.Activate();
        else if (_diagnosticsDialog is { IsVisible: true }) _diagnosticsDialog.Activate();
        else if (_settingsDialog is { IsVisible: true }) _settingsDialog.Activate();
        else if (_popup is { IsVisible: true, Interactive: true }) _popup.Activate();
        else OpenPopup(_trayBounds, false, true);
        shown();
    });

    private void OpenPopup(Func<Rectangle> anchor, bool below, bool interactive)
    {
        var popup = _popup ??= CreatePopup();
        popup.Open(anchor, below, interactive, _views, _theme);
    }

    private CardPopup CreatePopup()
    {
        var popup = new CardPopup(hiddenProviders: _preferences.HiddenProviders);
        popup.RefreshRequested += StartRefresh;
        popup.SettingsRequested += OpenSettingsDialog;
        popup.ConnectRequested += index =>
        {
            popup.Dismiss();
            var provider = VisibleProviders().ElementAtOrDefault(index);
            if (provider is not null) provider.Connect();
            else if (index == 0) { ToggleCodex(); _providers.Find(CodexUsageProvider.ProviderId)?.Connect(); }
            else ConfigureClaude();
        };
        popup.HideRequested += index =>
        {
            var id = VisibleProviders().ElementAtOrDefault(index)?.Id
                ?? (index == 0 ? CodexUsageProvider.ProviderId : ClaudeUsageProvider.ProviderId);
            SetProviderVisibility(id, false);
        };
        popup.ReturnFocusRequested += () => _tray.ReturnFocus();
        return popup;
    }
    private void Present()
    {
        if (_exit) return;
        var now = DateTimeOffset.UtcNow;
        var active = OrderedProviders().Select(provider => (provider.Id, View: provider.View(now))).ToArray();
        if (_smokeReport is null)
            _views = active.Where(provider => !_preferences.HiddenProviders.Contains(provider.Id)).Select(provider => provider.View).ToArray();
        var text = UsageTooltip.Format(_views, now, _preferences.HiddenProviders.Count > 0);
        _strip.Present(_views, _theme, text);
        if (_popup is { IsVisible: true }) _popup.Present(_views, _theme);
        _refresh.Enabled = active.Any(provider => provider.View.CanRefresh);
        var codex = active.FirstOrDefault(provider => provider.Id == CodexUsageProvider.ProviderId).View;
        _connect.Available = codex is not null;
        _connect.Enabled = codex?.CanConnect == true;
        _codexToggle.Checked = codex is not null;
        _codexToggle.Text = _codexToggle.Checked ? "Disable Codex" : "Enable Codex";
        _claudeToggle.Checked = _providers.Find(ClaudeUsageProvider.ProviderId) is not null;
        _claudeRepair.Available = _claudeToggle.Checked;
        _claudeToggle.Text = _claudeToggle.Checked ? "Disable Claude Code" : "Set up Claude Code";
        PresentSettings();
        PresentDiagnostics();
        var indicators = string.Join(",", _views.Select(view => $"{view.Primary?.Remaining}/{view.Stale}/{view.Accent}"));
        var key = $"{text}|{indicators}|{_preferences.RingEnabled}|{_theme}";
        if (_iconKey != key)
        { _tray.Update(TrayIconRenderer.Create(_views, _theme, _preferences.RingEnabled), text); _iconKey = key; }
        if (_smokeReport is null && _tray.Registered)
        {
            var messages = _views.SelectMany(view => _alerts.Check(view, _preferences.Alerts, now)).ToArray();
            if (messages.Length > 0) _tray.Notify(string.Join("\n", messages));
        }
    }
    private void UpdateEnvironment()
    {
        _theme = AppTheme.FromPreferences(_preferences); _theme.Apply(_menu);
        _providers.UpdateTheme(_theme);
        _positionDialog?.UpdateTheme(_theme);
        _settingsDialog?.UpdateTheme(_theme);
        _diagnosticsDialog?.UpdateTheme(_theme);
        _strip.Reposition(); UpdateStripVisibility(); _strip.RestoreTopMost(); Present();
    }
    private void OnResumed()
    {
        if (_exit) return;
        UpdateStripVisibility(); _strip.RestoreTopMost();
        _providers.Resume();
        Present();
    }
    internal async Task ExitAsync()
    {
        if (_exit) return;
        _exit = true; _tick.Stop(); _desktopWatch.Stop(); _shutdown.Cancel();
        _popup?.Dismiss(); _strip.Hide(); _menu.Close();
        _positionDialog?.Close();
        _diagnosticsDialog?.Close();
        _settingsDialog?.Close();
        try { await _providers.DisposeAsync(); }
        catch (Exception error) { Diagnostics.Write("shutdown", error); }
        finally { ExitThread(); }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _exit = true; _shutdown.Cancel();
            _providers.Abort();
            _diagnosticsDialog?.Close();
            _settingsDialog?.Close();
            _tick.Dispose(); _desktopWatch.Dispose(); _popup?.Dispose(); _strip.Dispose(); _menu.Dispose(); _tray.Dispose(); _dispatch.Dispose();
            _shutdown.Dispose();
        }
        base.Dispose(disposing);
    }
}
