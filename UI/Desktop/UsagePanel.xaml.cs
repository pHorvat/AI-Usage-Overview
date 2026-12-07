using System.Windows;

namespace AIUsageOverview;

internal sealed partial class UsagePanel : System.Windows.Controls.UserControl
{
    public const int DetailsWidth = 350;
    public const int PreviewWidth = 270;
    private readonly DesktopTheme _theme;
    public event Action? RefreshRequested;
    public event Action? SettingsRequested;
    public event Action? CloseRequested;
    public event Action<int>? ConnectRequested;
    public event Action<int>? HideRequested;

    public UsagePanel()
    {
        InitializeComponent();
        _theme = new DesktopTheme(this);
        RefreshButton.Click += (_, _) => RefreshRequested?.Invoke();
        SettingsButton.Click += (_, _) => SettingsRequested?.Invoke();
        CloseButton.Click += (_, _) => CloseRequested?.Invoke();
        SetupCodex.Click += (_, _) => ConnectRequested?.Invoke(0);
        SetupClaude.Click += (_, _) => ConnectRequested?.Invoke(1);
        HideCodex.Click += (_, _) => HideRequested?.Invoke(0);
        HideClaude.Click += (_, _) => HideRequested?.Invoke(1);
        FirstCard.ConnectRequested += () => ConnectRequested?.Invoke(0);
        SecondCard.ConnectRequested += () => ConnectRequested?.Invoke(1);
        FirstCard.HideRequested += () => HideRequested?.Invoke(0);
        SecondCard.HideRequested += () => HideRequested?.Invoke(1);
    }

    public void Present(IReadOnlyList<ProviderView> views, AppTheme theme, DateTimeOffset now, double textScale, bool compact,
        bool offerCodex = true, bool offerClaude = true)
    {
        _theme.Apply(theme, textScale);
        var accent = views.Count == 1 ? views[0].Accent : UsageAccent.Allowance;
        ActivityGlyph.Stroke = DesktopTheme.Brush(theme.ProviderAccent(accent));
        var empty = views.Count == 0;
        Header.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        RefreshButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RefreshButton.IsEnabled = views.Any(view => view.CanRefresh);
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyMessage.Text = offerCodex || offerClaude ? "Set up a tool to see your remaining allowance." : "Show a tool in Settings to see its usage.";
        CodexRow.Visibility = !compact && offerCodex ? Visibility.Visible : Visibility.Collapsed;
        ClaudeRow.Visibility = !compact && offerClaude ? Visibility.Visible : Visibility.Collapsed;
        Sections.Margin = compact ? new Thickness(12, 10, 12, 9) : new Thickness(10);
        PreviewDivider.Visibility = compact && views.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        PreviewFooter.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        FirstCard.Present(views.FirstOrDefault(), theme, now, textScale, compact, summary: false);
        SecondCard.Present(views.Count > 1 ? views[1] : null, theme, now, textScale, compact, summary: compact);
    }

    public void FocusFirstAction()
    {
        if (!RefreshButton.IsVisible || !RefreshButton.Focus()) SettingsButton.Focus();
    }

    public bool UpdateNextRefresh(DateTimeOffset now)
    {
        var firstChanged = FirstCard.UpdateNextRefresh(now);
        var secondChanged = SecondCard.UpdateNextRefresh(now);
        return firstChanged || secondChanged;
    }
}
