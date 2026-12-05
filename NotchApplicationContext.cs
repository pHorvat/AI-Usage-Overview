namespace AIUsageOverview;

internal sealed class NotchApplicationContext : ApplicationContext
{
    private readonly Control _dispatch = new();
    private readonly StripForm _strip = new();
    private CardPopup? _popup;
    private readonly TrayHost _tray = new();
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private readonly UserPreferences _preferences;
    private readonly UsageProviders _providers = new();
    private readonly ClaudeSetup _claude;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ToolStripMenuItem _visibility = new("Show top indicator");
    private readonly ToolStripMenuItem _ring = new("Tray usage ring");
    private readonly ToolStripMenuItem _startup = new("Start with Windows");
    private readonly ToolStripMenuItem _connect = new("Connect ChatGPT…");
    private readonly ToolStripMenuItem _refresh = new("Refresh now");
    private readonly ToolStripMenuItem _move = new("Move top indicator…");
    private readonly ToolStripMenuItem _manage = new("Manage tools");
    private readonly ToolStripMenuItem _codexToggle = new("Enable Codex");
    private readonly ToolStripMenuItem _claudeToggle = new("Set up Claude Code");
    private readonly ToolStripMenuItem _exitItem = new("Exit");
    private readonly ToolStripLabel _version = new($"Version {AppVersion.Display(typeof(NotchApplicationContext).Assembly.GetName().Version)}");
    private readonly string? _smokeReport;
    private readonly Func<CodexUsageClient> _clientFactory;
    private readonly Func<Rectangle> _trayBounds;
    private PositionDialog? _positionDialog;
    private SettingsDialog? _settingsDialog;
    private IReadOnlyList<ProviderView> _views = [];
    private AppTheme _theme = AppTheme.Current;
    private DateTimeOffset _nextPaint;
    private DateTimeOffset _nextTopMost;
    private bool _exit;
    private bool _disposed;
    private string? _iconKey;
    internal IUsageProvider? FindProvider(string id) => _providers.Find(id);

    public NotchApplicationContext(string? smokeReport = null, Func<CodexUsageClient>? clientFactory = null, Func<Rectangle>? trayBounds = null,
        UserPreferences? preferences = null, ClaudeSetup? claude = null)
    {
        _smokeReport = smokeReport;
        _clientFactory = clientFactory ?? (() => new CodexUsageClient());
        _trayBounds = trayBounds ?? _tray.IconBounds;
        _preferences = preferences ?? new UserPreferences();
        _claude = claude ?? new ClaudeSetup();
        _dispatch.CreateControl();
        if (smokeReport is null && clientFactory is null && preferences is null) _preferences.Load();
        if (smokeReport is null)
        {
            _preferences.EnabledProviders ??= clientFactory is not null || File.Exists(CodexLocator.Find()) ||
                ReleaseUpdater.IsLegacyName(Application.ExecutablePath) ? [CodexUsageProvider.ProviderId] : [];
            if (_preferences.EnabledProviders.Contains(CodexUsageProvider.ProviderId)) EnableCodex();
            if (_preferences.EnabledProviders.Contains(ClaudeUsageProvider.ProviderId)) EnableClaude();
        }
        _providers.Changed += Present;
        _visibility.Checked = _preferences.StripVisible;
        _strip.Position = _preferences.StripPosition;
        _ring.Checked = _preferences.RingEnabled;
        _startup.Checked = smokeReport is null && StartupRegistration.IsEnabled();
        _refresh.Click += (_, _) => StartRefresh();
        _move.Click += (_, _) => OpenPositionDialog();
        _connect.Click += (_, _) => _providers.Find(CodexUsageProvider.ProviderId)?.Connect();
        _codexToggle.Click += (_, _) => ToggleCodex();
        _claudeToggle.Click += (_, _) => ToggleClaude();
        _manage.DropDownItems.AddRange([_codexToggle, _claudeToggle]);
        _visibility.Click += (_, _) =>
        {
            _preferences.StripVisible = !_preferences.StripVisible;
            _visibility.Checked = _preferences.StripVisible;
            if (_preferences.StripVisible) { _strip.Reposition(); _strip.Show(); _strip.RestoreTopMost(); } else _strip.Hide();
            SavePreferences();
            PresentSettings();
        };
        _ring.Click += (_, _) => { _preferences.RingEnabled = !_preferences.RingEnabled; _ring.Checked = _preferences.RingEnabled; SavePreferences(); Present(); };
        _startup.Click += (_, _) =>
        {
            if (StartupRegistration.TrySetEnabled(!_startup.Checked)) _startup.Checked = !_startup.Checked;
            else MessageBox.Show(DesktopWindow.Owner(_settingsDialog), "Windows could not update your startup preference.", "AI Usage Overview", MessageBoxButtons.OK, MessageBoxIcon.Information);
            PresentSettings();
        };
        _exitItem.Click += async (_, _) => await ExitAsync();
        _menu.Items.AddRange([_refresh, _move, _connect, _manage, new ToolStripSeparator(), _visibility, _ring, _startup,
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
                _settingsDialog is { IsKeyboardFocusWithin: true }) return;
            OpenPopup(() => _strip.Bounds, true, false);
        };
        _strip.Selected += () =>
        {
            if (_menu.Visible || _positionDialog is not null) return;
            OpenPopup(() => _strip.Bounds, true, true);
        };
        _strip.DragStarted += () => _popup?.Dismiss();
        _strip.PositionChanged += SetStripPosition;
        _theme.Apply(_menu);
        _strip.Present(_views, _theme);
        if (_preferences.StripVisible) _strip.Show();
        _tick.Tick += (_, _) => Tick(); _tick.Start();
        Present();
        _dispatch.BeginInvoke(new Action(() =>
        {
            if (_smokeReport is null)
            {
                StartRefresh();
                if (clientFactory is null) { _ = CheckForUpdatesAsync(); _ = CleanupUpdateHelpersAsync(); }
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
        try { await Task.Delay(10000, _shutdown.Token); ReleaseUpdater.CleanupHelpers(); }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception error) { Diagnostics.Write("update-cleanup", error); }
    }
    private async Task CheckForUpdatesAsync()
    {
        var now = DateTimeOffset.UtcNow;
        if (_preferences.LastUpdateCheckUtc is { } last && now >= last && now - last < TimeSpan.FromDays(1)) return;
        ReleaseUpdate? update;
        try
        {
            var installed = typeof(NotchApplicationContext).Assembly.GetName().Version ?? new Version(0, 0, 0);
            update = await ReleaseUpdater.CheckAsync(installed, _shutdown.Token);
            _preferences.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
            if (!_preferences.Save()) Diagnostics.Write("update-check-setting");
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { return; }
        catch (Exception error)
        {
            Diagnostics.Write("update-check", error);
            return;
        }
        if (_exit || update is null) return;
        var answer = MessageBox.Show($"AI Usage Overview v{AppVersion.Display(update.Version)} is available. Download and install it now?",
            "Update available", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes || _exit) return;

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        using var dialog = new UpdateProgressDialog(update.Version, _theme);
        dialog.CancelRequested += cancellation.Cancel;
        dialog.Show();
        string? staged = null;
        var handedOff = false;
        try
        {
            staged = await ReleaseUpdater.DownloadAsync(update, Application.ExecutablePath,
                new Progress<int>(dialog.SetProgress), cancellation.Token);
            if (_exit || cancellation.IsCancellationRequested) return;
            ReleaseUpdater.LaunchHelper(Application.ExecutablePath, staged, update.Sha256);
            handedOff = true;
            await ExitAsync();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            Diagnostics.Write("update-download", error);
            dialog.Hide();
            MessageBox.Show("The update could not be installed. The current app is unchanged. Please try again later or download it from GitHub Releases.",
                "AI Usage Overview", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            dialog.Finish();
            if (!handedOff && staged is not null && File.Exists(staged))
            {
                try { File.Delete(staged); } catch (IOException) { }
            }
        }
    }
    private void SavePreferences()
    {
        if (!_preferences.Save()) MessageBox.Show("Your display preference works for this session, but could not be saved.", "AI Usage Overview", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
    private void SetStripPosition(double position)
    {
        _strip.Position = position;
        _preferences.StripPosition = _strip.Position;
        SavePreferences();
    }
    private void OpenSettingsDialog()
    {
        if (_exit || _positionDialog is not null) return;
        var work = Screen.FromRectangle(_popup?.Bounds ?? _trayBounds()).WorkingArea;
        _popup?.Dismiss();
        _menu.Close();
        if (_settingsDialog is not null)
        {
            _settingsDialog.Activate();
            return;
        }
        var dialog = new SettingsDialog(_visibility, _ring, _startup, _refresh, _move, _connect, _codexToggle, _claudeToggle,
            _exitItem, _version.Text);
        _settingsDialog = dialog;
        dialog.Closed += (_, _) => _settingsDialog = null;
        dialog.ProviderVisibilityChanged += SetProviderVisibility;
        dialog.UpdateTheme(_theme);
        PresentSettings();
        dialog.ShowOn(work);
    }

    private void PresentSettings() => _settingsDialog?.Present(_preferences.HiddenProviders);

    private void OpenPositionDialog()
    {
        if (_exit || _positionDialog is not null) return;
        _popup?.Dismiss(); _menu.Close();
        var originalPosition = _strip.Position;
        var wasVisible = _strip.Visible;
        if (!wasVisible) _strip.Show();
        _strip.RestoreTopMost();
        var work = (Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position)).WorkingArea;
        using var dialog = new PositionDialog(originalPosition, work.Width - _strip.Width, _theme);
        _positionDialog = dialog;
        dialog.PositionPreviewed += position => _strip.Position = position;
        try
        {
            if (dialog.ShowDialog(DesktopWindow.Owner(_settingsDialog)) == DialogResult.OK) SetStripPosition(dialog.Position);
            else _strip.Position = originalPosition;
        }
        finally
        {
            _positionDialog = null;
            if (!wasVisible) _strip.Hide();
        }
    }
    private void Post(Action action)
    {
        if (_exit || _dispatch.IsDisposed) return;
        try { _dispatch.BeginInvoke(new Action(() => { if (!_exit) action(); })); }
        catch (InvalidOperationException) { }
    }
    private void EnableCodex() => _providers.Add(new CodexUsageProvider(Post, _clientFactory));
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
                : $"Install a local usage script and configure Claude Code to run it?\n\nSettings file\n{_claude.SettingsPath}\n\nCommand\n{_claude.Command}";
            if (MessageBox.Show(DesktopWindow.Owner(_settingsDialog), introduction + instructions, "Set up Claude Code",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            if (custom) _claude.InstallScript();
            else _claude.Install();
            if (enabled.Add(ClaudeUsageProvider.ProviderId))
            {
                EnableClaude();
                SavePreferences();
            }
            StartRefresh();
            Present();
            if (custom)
            {
                Clipboard.SetText(_claude.Command);
                ShowClaudeMessage("The export command is on your clipboard. Pass the original status-line JSON to that command’s standard input and keep printing your current status line.");
            }
            else ShowClaudeMessage("Use Claude Code normally. Your allowance appears here after Claude Code reports it in a session.");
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
        _providers.Tick(DateTimeOffset.UtcNow);
        if (DateTimeOffset.UtcNow >= _nextPaint) { Present(); _nextPaint = DateTimeOffset.UtcNow.AddSeconds(30); }
        if (DateTimeOffset.UtcNow >= _nextTopMost)
        { _strip.RestoreTopMost(); _nextTopMost = DateTimeOffset.UtcNow.AddSeconds(5); }
    }
    private void OpenPopup(Func<Rectangle> anchor, bool below, bool interactive)
    {
        var popup = _popup ??= CreatePopup();
        popup.Present(_views, _theme);
        popup.Open(anchor, below, interactive);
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
        popup.MoveRequested += () => { popup.Dismiss(); _dispatch.BeginInvoke(new Action(OpenPositionDialog)); };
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
        _claudeToggle.Text = _claudeToggle.Checked ? "Disable Claude Code" : "Set up Claude Code";
        PresentSettings();
        var iconTheme = AppTheme.Taskbar;
        var indicators = string.Join(",", _views.Select(view => $"{view.Primary?.Remaining}/{view.Stale}/{view.Accent}"));
        var key = $"{text}|{indicators}|{_preferences.RingEnabled}|{iconTheme}";
        if (_iconKey != key)
        { _tray.Update(TrayIconRenderer.Create(_views, iconTheme, _preferences.RingEnabled), text); _iconKey = key; }
    }
    private void UpdateEnvironment()
    {
        _theme = AppTheme.Current; _theme.Apply(_menu);
        _providers.UpdateTheme(_theme);
        _positionDialog?.UpdateTheme(_theme);
        _settingsDialog?.UpdateTheme(_theme);
        _strip.Reposition(); _strip.RestoreTopMost(); Present();
    }
    private void OnResumed()
    {
        if (_exit) return;
        _strip.RestoreTopMost();
        _providers.Resume();
        Present();
    }
    internal async Task ExitAsync()
    {
        if (_exit) return;
        _exit = true; _tick.Stop(); _shutdown.Cancel();
        _popup?.Dismiss(); _strip.Hide(); _menu.Close();
        _positionDialog?.Close();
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
            _settingsDialog?.Close();
            _tick.Dispose(); _popup?.Dispose(); _strip.Dispose(); _menu.Dispose(); _tray.Dispose(); _dispatch.Dispose();
            _shutdown.Dispose();
        }
        base.Dispose(disposing);
    }
}
