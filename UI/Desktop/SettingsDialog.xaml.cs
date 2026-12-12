using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Forms.Integration;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace AIUsageOverview;

internal sealed partial class SettingsDialog : Window
{
    public const int DefaultWidth = 800;
    public const int DefaultMaxHeight = 680;
    private readonly List<(ToolStripMenuItem Item, ButtonBase Control)> _bindings = new();
    private readonly DesktopTheme _theme;
    private double _textScale = 1;
    private int _textSizePercent = UserPreferences.MinimumTextSize;
    private int _stripWidth = UserPreferences.DefaultStripWidth;
    private int _stripYOffset;
    private int _halfOffset;
    private int _hoverDelay = UserPreferences.DefaultStripHoverDelay;
    public event Action<string, bool>? ProviderVisibilityChanged;
    public event Action<bool, int>? AppearanceChanged;
    public event Action<AlertOptions>? AlertsChanged;
    private AlertOptions _alerts = new();
    public event Action<int>? StripWidthChanged;
    public event Action<int>? StripYOffsetChanged;
    public event Action<int>? HoverDelayChanged;
    public event Action? UpdateCheckRequested;
    public event Action? DiagnosticsRequested;

    public SettingsDialog(ToolStripMenuItem visibility, ToolStripMenuItem ring, ToolStripMenuItem startupFolder, ToolStripMenuItem startup,
        ToolStripMenuItem refresh, ToolStripMenuItem move, ToolStripMenuItem connect, ToolStripMenuItem codex,
        ToolStripMenuItem claude, ToolStripMenuItem exit, string? version)
    {
        InitializeComponent();
        _theme = new DesktopTheme(this);
        ElementHost.EnableModelessKeyboardInterop(this);
        Bind(visibility, StripVisible);
        Bind(ring, Ring);
        Bind(startupFolder, StartupFolder);
        Bind(startup, Startup);
        Bind(refresh, RefreshAll);
        Bind(move, MoveStrip);
        Bind(connect, ConnectCodex);
        Bind(codex, CodexToggle);
        Bind(claude, ClaudeToggle);
        Bind(exit, ExitApp);
        VersionText.Text = version;
        CheckUpdates.Click += (_, _) => UpdateCheckRequested?.Invoke();
        OpenDiagnostics.Click += (_, _) => DiagnosticsRequested?.Invoke();
        HeaderClose.Click += (_, _) => Close();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            e.Handled = true;
            Close();
        };
        DpiChanged += (_, _) =>
        {
            if (IsVisible) Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsVisible) Fit(Screen.FromRectangle(DesktopWindow.Bounds(this)).WorkingArea);
            }));
        };
        ShowCodex.Click += (_, _) => ProviderVisibilityChanged?.Invoke(CodexUsageProvider.ProviderId, ShowCodex.IsChecked == true);
        ShowClaude.Click += (_, _) => ProviderVisibilityChanged?.Invoke(ClaudeUsageProvider.ProviderId, ShowClaude.IsChecked == true);
        DarkTheme.Click += (_, _) => ChangeAppearance(_textSizePercent);
        AlertsEnabled.Click += (_, _) => AlertsChanged?.Invoke(_alerts with { Enabled = AlertsEnabled.IsChecked == true });
        PredictAlerts.Click += (_, _) => AlertsChanged?.Invoke(_alerts with { Predictions = PredictAlerts.IsChecked == true });
        ResetAlerts.Click += (_, _) => AlertsChanged?.Invoke(_alerts with { Resets = ResetAlerts.IsChecked == true });
        DecreaseLow.Click += (_, _) => AlertsChanged?.Invoke(_alerts with { Low = _alerts.Low - 5 });
        IncreaseLow.Click += (_, _) => AlertsChanged?.Invoke(_alerts with { Low = _alerts.Low + 5 });
        DecreaseCritical.Click += (_, _) => AlertsChanged?.Invoke(_alerts with { Critical = _alerts.Critical - 5 });
        IncreaseCritical.Click += (_, _) => AlertsChanged?.Invoke(_alerts with { Critical = _alerts.Critical + 5 });
        MuteAlerts.Click += (_, _) => AlertsChanged?.Invoke(_alerts with
        {
            MutedUntil = _alerts.MutedUntil > DateTimeOffset.UtcNow ? null : DateTimeOffset.UtcNow.AddHours(1)
        });
        DecreaseTextSize.Click += (_, _) => ChangeAppearance(_textSizePercent - UserPreferences.TextSizeStep);
        IncreaseTextSize.Click += (_, _) => ChangeAppearance(_textSizePercent + UserPreferences.TextSizeStep);
        DecreaseStripWidth.Click += (_, _) => ChangeStripWidth(_stripWidth - UserPreferences.StripWidthStep);
        IncreaseStripWidth.Click += (_, _) => ChangeStripWidth(_stripWidth + UserPreferences.StripWidthStep);
        MoveStripUp.Click += (_, _) => StripYOffsetChanged?.Invoke(_stripYOffset - 1);
        MoveStripDown.Click += (_, _) => StripYOffsetChanged?.Invoke(_stripYOffset + 1);
        HalfStrip.Click += (_, _) => StripYOffsetChanged?.Invoke(_halfOffset);
        ResetStripOffset.Click += (_, _) => StripYOffsetChanged?.Invoke(0);
        DecreaseHoverDelay.Click += (_, _) => ChangeHoverDelay(_hoverDelay - UserPreferences.StripHoverDelayStep);
        IncreaseHoverDelay.Click += (_, _) => ChangeHoverDelay(_hoverDelay + UserPreferences.StripHoverDelayStep);
    }

    private void ChangeAppearance(int percent) => AppearanceChanged?.Invoke(DarkTheme.IsChecked == true,
        Math.Clamp(percent, UserPreferences.MinimumTextSize, UserPreferences.MaximumTextSize));

    private void ChangeStripWidth(int width) => StripWidthChanged?.Invoke(
        Math.Clamp(width, UserPreferences.MinimumStripWidth, UserPreferences.MaximumStripWidth));

    private void ChangeHoverDelay(int delay) => HoverDelayChanged?.Invoke(
        Math.Clamp(delay, 0, UserPreferences.MaximumStripHoverDelay));

    private void Bind(ToolStripMenuItem item, ButtonBase control)
    {
        _bindings.Add((item, control));
        control.Click += (_, _) => { if (item.Available && item.Enabled) item.PerformClick(); };
    }

    public void Present(UserPreferences preferences, int stripHeight = 8)
    {
        foreach (var (item, control) in _bindings)
        {
            control.Content = item.Text;
            control.Visibility = item.Available ? Visibility.Visible : Visibility.Collapsed;
            control.IsEnabled = item.Enabled;
            if (control is CheckBox option) option.IsChecked = item.Checked;
        }
        ShowCodex.IsChecked = !preferences.HiddenProviders.Contains(CodexUsageProvider.ProviderId);
        ShowClaude.IsChecked = !preferences.HiddenProviders.Contains(ClaudeUsageProvider.ProviderId);
        DarkTheme.IsChecked = preferences.DarkTheme;
        _alerts = preferences.Alerts;
        AlertsEnabled.IsChecked = _alerts.Enabled;
        PredictAlerts.IsChecked = _alerts.Predictions;
        ResetAlerts.IsChecked = _alerts.Resets;
        PredictAlerts.IsEnabled = ResetAlerts.IsEnabled = MuteAlerts.IsEnabled = _alerts.Enabled;
        PresentValue(LowPercent, $"{_alerts.Low}%");
        PresentValue(CriticalPercent, $"{_alerts.Critical}%");
        DecreaseLow.IsEnabled = IncreaseCritical.IsEnabled = _alerts.Enabled && _alerts.Low > _alerts.Critical + 5;
        IncreaseLow.IsEnabled = _alerts.Enabled && _alerts.Low < 95;
        DecreaseCritical.IsEnabled = _alerts.Enabled && _alerts.Critical > 5;
        MuteAlerts.Content = _alerts.MutedUntil is { } until && until > DateTimeOffset.UtcNow
            ? $"Unmute (until {until.ToLocalTime():t})" : "Mute for 1 hour";
        _textSizePercent = preferences.TextSizePercent;
        DecreaseTextSize.IsEnabled = _textSizePercent > UserPreferences.MinimumTextSize;
        IncreaseTextSize.IsEnabled = _textSizePercent < UserPreferences.MaximumTextSize;
        PresentValue(TextSizeValue, $"{_textSizePercent}%");
        _stripWidth = preferences.StripWidth;
        DecreaseStripWidth.IsEnabled = _stripWidth > UserPreferences.MinimumStripWidth;
        IncreaseStripWidth.IsEnabled = _stripWidth < UserPreferences.MaximumStripWidth;
        PresentValue(StripWidthValue, $"{_stripWidth} px");
        _stripYOffset = Math.Max(1 - stripHeight, preferences.StripYOffset);
        _halfOffset = -(stripHeight / 2);
        MoveStripUp.IsEnabled = _stripYOffset > 1 - stripHeight;
        MoveStripDown.IsEnabled = _stripYOffset < UserPreferences.MaximumStripYOffset;
        HalfStrip.IsEnabled = _stripYOffset != _halfOffset;
        ResetStripOffset.IsEnabled = _stripYOffset != 0;
        PresentValue(StripYOffsetValue, $"{_stripYOffset:+0;-0;0} px");
        _hoverDelay = preferences.StripHoverDelay;
        DecreaseHoverDelay.IsEnabled = _hoverDelay > 0;
        IncreaseHoverDelay.IsEnabled = _hoverDelay < UserPreferences.MaximumStripHoverDelay;
        PresentValue(HoverDelayValue, $"{_hoverDelay} ms");
    }

    private static void PresentValue(TextBlock field, string value)
    {
        if (field.Text == value) return;
        field.Text = value;
        UIElementAutomationPeer.CreatePeerForElement(field)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public void PresentUpdateCheck(bool busy, string? status)
    {
        CheckUpdates.IsEnabled = !busy;
        if (UpdateStatus.Text == (status ?? "")) return;
        UpdateStatus.Text = status ?? "";
        UpdateStatus.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
        if (UpdateStatus.IsVisible)
            UIElementAutomationPeer.CreatePeerForElement(UpdateStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public void UpdateTheme(AppTheme theme, double? textScale = null)
    {
        _textScale = textScale ?? theme.TextScale;
        DarkTheme.ToolTip = theme.HighContrast ? "Windows high contrast takes precedence." : null;
        _theme.Apply(theme, _textScale);
        if (IsVisible) Fit(Screen.FromRectangle(DesktopWindow.Bounds(this)).WorkingArea);
    }

    public void ShowAtTop(Rectangle anchor)
    {
        var work = Screen.FromRectangle(anchor).WorkingArea;
        DesktopWindow.Move(this, work.Location);
        Fit(work, anchor);
        Show();
        Fit(work, anchor);
        Activate();
        HeaderClose.Focus();
    }

    private void Fit(Rectangle work, Rectangle? anchor = null)
    {
        var scale = DesktopWindow.Scale(this);
        Width = Math.Min(DefaultWidth * Math.Max(1, _textScale * .8), work.Width / scale);
        var maxHeight = Math.Clamp(work.Height / scale - 12, 1, DefaultMaxHeight);
        Frame.MaxHeight = maxHeight;
        Frame.Measure(new System.Windows.Size(Width, maxHeight));
        var width = (int)Math.Ceiling(Width * scale);
        var height = (int)Math.Ceiling(Math.Min(maxHeight, Frame.DesiredSize.Height) * scale);
        var origin = anchor is { } source
            ? new System.Drawing.Point(source.Left + (source.Width - width) / 2, work.Top + (int)Math.Round(8 * scale))
            : DesktopWindow.Bounds(this).Location;
        DesktopWindow.Move(this, new System.Drawing.Point(
            Math.Clamp(origin.X, work.Left, Math.Max(work.Left, work.Right - width)),
            Math.Clamp(origin.Y, work.Top, Math.Max(work.Top, work.Bottom - height))));
    }
}
