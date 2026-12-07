using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms.Integration;

namespace AIUsageOverview;

internal sealed partial class DiagnosticsDialog : Window
{
    public const int DefaultWidth = 470;
    public const int DefaultHeight = 420;
    private const string IssueUrl = "https://github.com/pHorvat/AI-Usage-Overview/issues/new";
    private readonly DesktopTheme _theme;
    private readonly string _version;
    private IReadOnlyList<string> _recentEvents;
    private string? _claudeCheck;
    private bool _codexChecking;
    private double _textScale = 1;
    public event Action? TestCodexRequested;
    public event Action? CheckClaudeRequested;

    public DiagnosticsDialog(string version, IReadOnlyList<string> recentEvents)
    {
        InitializeComponent();
        _version = version;
        _theme = new DesktopTheme(this);
        _recentEvents = recentEvents;
        ElementHost.EnableModelessKeyboardInterop(this);
        TestCodex.Click += (_, _) => TestCodexRequested?.Invoke();
        CheckClaude.Click += (_, _) => CheckClaudeRequested?.Invoke();
        CopyReport.Click += (_, _) => Copy();
        OpenIssue.Click += (_, _) => OpenReportPage();
        HeaderClose.Click += (_, _) => Close();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            e.Handled = true;
            Close();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsVisible) Fit(Screen.FromRectangle(DesktopWindow.Bounds(this)).WorkingArea, center: false);
        }));
    }

    public void Present(ProviderView? codex, ProviderView? claude)
    {
        var checking = codex is { CanRefresh: false, Status: not ProviderStatus.SigningIn };
        if (_codexChecking && !checking) _recentEvents = ConnectionDiagnostics.ReadRecentEvents();
        _codexChecking = checking;
        TestCodex.IsEnabled = codex?.CanRefresh == true;
        var report = ConnectionDiagnostics.BuildReport(_version, ReleaseUpdater.InstalledEdition, codex, claude, _claudeCheck, _recentEvents);
        if (ReportText.Text != report)
        {
            ReportText.Text = report;
            Feedback.Text = "";
        }
    }

    public void ShowClaudeResult(string result)
    {
        _claudeCheck = result;
        _recentEvents = ConnectionDiagnostics.ReadRecentEvents();
    }

    public void ShowFor(SettingsDialog owner, AppTheme theme)
    {
        Owner = owner;
        UpdateTheme(theme);
        var work = Screen.FromRectangle(DesktopWindow.Bounds(owner)).WorkingArea;
        DesktopWindow.Move(this, work.Location);
        Fit(work, center: true);
        Show();
        Fit(work, center: true);
        Activate();
        if (!TestCodex.Focus()) CheckClaude.Focus();
    }

    public void UpdateTheme(AppTheme theme, double? textScale = null)
    {
        _textScale = textScale ?? theme.TextScale;
        _theme.Apply(theme, _textScale);
        if (IsVisible) Fit(Screen.FromRectangle(DesktopWindow.Bounds(this)).WorkingArea, center: false);
    }

    private void Fit(Rectangle work, bool center)
    {
        var scale = DesktopWindow.Scale(this);
        Width = Math.Min(DefaultWidth * Math.Max(1, _textScale * .8), work.Width / scale);
        Height = Math.Min(DefaultHeight * Math.Max(1, _textScale * .8), work.Height / scale);
        var width = (int)Math.Ceiling(Width * scale);
        var height = (int)Math.Ceiling(Height * scale);
        var current = DesktopWindow.Bounds(this);
        DesktopWindow.Move(this, center
            ? new System.Drawing.Point(work.Left + (work.Width - width) / 2, work.Top + (work.Height - height) / 2)
            : new System.Drawing.Point(Math.Clamp(current.Left, work.Left, Math.Max(work.Left, work.Right - width)),
                Math.Clamp(current.Top, work.Top, Math.Max(work.Top, work.Bottom - height))));
    }

    private void Copy()
    {
        try
        {
            System.Windows.Clipboard.SetText(ReportText.Text);
            Feedback.Text = "Diagnostics copied.";
        }
        catch (ExternalException)
        {
            Feedback.Text = "The clipboard is busy. Select the report and try copying it again.";
        }
    }

    private void OpenReportPage()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(IssueUrl) { UseShellExecute = true });
            Feedback.Text = "Paste the diagnostics into the GitHub issue after reviewing them.";
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Feedback.Text = $"Open {IssueUrl} in your browser.";
        }
    }
}
