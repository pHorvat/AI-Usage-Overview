using System.Windows;
using System.Windows.Automation;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace AIUsageOverview;

internal sealed partial class ProviderCard : System.Windows.Controls.UserControl
{
    private static readonly DependencyPropertyKey StackMetricsPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(StackMetrics), typeof(bool), typeof(ProviderCard), new PropertyMetadata(false));
    public static readonly DependencyProperty StackMetricsProperty = StackMetricsPropertyKey.DependencyProperty;
    public bool StackMetrics => (bool)GetValue(StackMetricsProperty);
    private double _textScale = 1;
    private DateTimeOffset? _nextRefreshAt;

    public event Action? ConnectRequested;
    public event Action? HideRequested;

    public ProviderCard()
    {
        InitializeComponent();
        ConnectTool.Click += (_, _) => ConnectRequested?.Invoke();
        HideTool.Click += (_, _) => HideRequested?.Invoke();
    }

    public void Present(ProviderView? view, AppTheme theme, DateTimeOffset now, double textScale, bool compact, bool summary)
    {
        Visibility = view is null ? Visibility.Collapsed : Visibility.Visible;
        _nextRefreshAt = null;
        if (view is null) return;

        if (_textScale != textScale)
        {
            _textScale = textScale;
            InvalidateMeasure();
        }
        CardChrome.BorderThickness = new Thickness(compact ? 0 : 1);
        CardChrome.Padding = new Thickness(compact ? 0 : 11);
        if (compact) CardChrome.Background = Brushes.Transparent;
        else CardChrome.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "CardSurface");
        ProviderName.Text = view.Name;
        PresentAccent(view.Accent, theme);

        var headline = view.Windows.FirstOrDefault(window => window.Id == view.HeadlineId);
        var brush = DesktopTheme.Brush(theme.UsageColor(view, headline?.Reading));
        Primary.Visibility = headline is null ? Visibility.Collapsed : Visibility.Visible;
        if (headline is not null)
        {
            var primary = headline.Reading;
            var label = UsageText.Window(primary);
            PrimaryLabel.Text = label;
            PrimaryPercentage.Text = $"{primary.Remaining}%";
            PrimaryValue.SetResourceReference(FontSizeProperty, summary ? "DetailValue" : compact ? "PreviewValue" : "HeroValue");
            PrimaryMeter.Value = primary.Remaining;
            PrimaryMeter.Foreground = brush;
            PrimaryMeter.Height = summary ? 4 : 8;
            AutomationProperties.SetName(PrimaryMeter, label);
            PrimaryReset.Text = UsageText.ResetLabel(primary, now);
            PrimaryPace.Content = compact ? null : PaceLabel.Create(headline, view, theme, now);
            PrimaryPace.Visibility = PrimaryPace.Content is null ? Visibility.Collapsed : Visibility.Visible;
            PrimaryResetLine.Visibility = summary ? Visibility.Collapsed : Visibility.Visible;
        }
        Secondary.ItemsSource = summary && headline is not null ? null : view.Windows
            .Where(window => window.Id != view.HeadlineId).Select(window =>
            {
                var detail = window.Reading;
                return new AllowanceRow(UsageText.Window(detail), detail.Remaining,
                    detail.ResetsAt is { } reset ? UsageText.Reset(reset, now) : null,
                    DesktopTheme.Brush(SecondaryColor(theme, view, detail)),
                    compact ? null : PaceLabel.Create(window, view, theme, now));
            }).ToArray();

        var recovery = compact ? null : view.Recovery;
        var status = recovery is null ? view.StatusText : headline is null ? "" : $"Last known reading {UsageText.Age(view.ObservedAt, now)}.";
        var showFreshness = headline is not null && recovery is null && status.Length > 0 &&
            view is { Status: ProviderStatus.Ready, Stale: false, ObservedAt: not null };
        _nextRefreshAt = showFreshness ? view.NextRefreshAt : null;
        FreshnessText.Text = showFreshness ? status : "";
        Freshness.Visibility = showFreshness ? Visibility.Visible : Visibility.Collapsed;
        Freshness.Margin = compact ? new Thickness(0, 8, 0, 0) : new Thickness(3, 8, 3, 0);
        FreshnessIcon.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        UpdateNextRefresh(now);
        Status.Text = showFreshness ? "" : status;
        Status.Visibility = Status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Recovery.Visibility = recovery is null ? Visibility.Collapsed : Visibility.Visible;
        if (recovery is not null)
        {
            RecoveryCause.Text = recovery.Cause;
            RecoveryAction.Text = recovery.Action;
            RecoveryDetails.Text = recovery.Details;
        }

        var canSetUp = !compact && view is { ConnectLabel: not null, Status: not ProviderStatus.Ready };
        var canHide = !compact && view is
        {
            Windows.Count: 0, ObservedAt: null,
            Status: ProviderStatus.Missing or ProviderStatus.NeedsLogin or ProviderStatus.LoginFailed or ProviderStatus.Waiting
        };
        Actions.Visibility = canSetUp || canHide ? Visibility.Visible : Visibility.Collapsed;
        ConnectTool.Visibility = canSetUp ? Visibility.Visible : Visibility.Collapsed;
        ConnectTool.Content = view.ConnectLabel;
        ConnectTool.IsEnabled = view.CanConnect;
        HideTool.Visibility = canHide ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(HideTool, $"Hide {view.Name}");
    }

    public bool UpdateNextRefresh(DateTimeOffset now)
    {
        var text = _nextRefreshAt is { } next && next - now > TimeSpan.FromMinutes(1)
            ? $"Next update at {next.ToLocalTime():t}"
            : "";
        if (NextRefreshText.Text == text) return false;
        NextRefreshText.Text = text;
        NextRefreshText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        return true;
    }

    private void PresentAccent(UsageAccent accent, AppTheme theme)
    {
        var isClaude = accent == UsageAccent.Orange;
        var brush = DesktopTheme.Brush(theme.ProviderAccent(accent));
        Resources["Accent"] = brush;
        Resources["ProviderDetailAccent"] = isClaude ? brush : DesktopTheme.Brush(theme.Muted);
        Resources["Track"] = DesktopTheme.Brush(theme.TintForProvider(theme.Track, accent, .14f));
        ProviderIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, isClaude ? "ClaudeIcon" : "TerminalIcon");
        if (isClaude)
        {
            ProviderBadge.Background = DesktopTheme.Brush(theme.TintForProvider(theme.ProviderSurface, accent, .16f));
            ProviderBadge.BorderBrush = DesktopTheme.Brush(theme.TintForProvider(theme.Border, accent, .50f));
        }
        else
        {
            ProviderBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "ProviderBadgeFill");
            ProviderBadge.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "ProviderBadgeStroke");
        }
    }

    protected override System.Windows.Size MeasureOverride(System.Windows.Size constraint)
    {
        var metricWidth = constraint.Width - CardChrome.Padding.Left - CardChrome.Padding.Right;
        var stackMetrics = metricWidth < 190 * _textScale;
        if (StackMetrics != stackMetrics) SetValue(StackMetricsPropertyKey, stackMetrics);
        return base.MeasureOverride(constraint);
    }

    private static Color SecondaryColor(AppTheme theme, ProviderView view, UsageWindow window)
    {
        var color = theme.UsageColor(view, window);
        return theme.Dark && !theme.HighContrast && color == theme.Accent(100) ? Color.FromArgb(69, 158, 147) : color;
    }

    private sealed record AllowanceRow(string Label, int Remaining, string? Reset, Brush Color, PaceLabel? Pace)
    {
        public string Amount => $"{Remaining}%";
        public Visibility FooterVisibility => Reset is null && Pace is null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility PaceVisibility => Pace is null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility ResetVisibility => Reset is null ? Visibility.Collapsed : Visibility.Visible;
    }
}

internal sealed record PaceLabel(string Text, Brush Ink, string Explanation)
{
    public static PaceLabel? Create(AllowanceWindow window, ProviderView view, AppTheme theme, DateTimeOffset now)
    {
        if (view.Stale || view.Status != ProviderStatus.Ready || window.Trend is not { } trend ||
            !trend.Fresh(now) || window.Reading.Remaining == 0 || window.Reading.StartsOnNextUse) return null;

        var forecast = trend.Forecast(now);
        const string meaning = "Pace estimates how much of this allowance you use per hour.";
        var neutral = DesktopTheme.Brush(theme.Muted);
        if (forecast.Pace is not double pace)
            return new("Learning pace", neutral, meaning + "\nThe estimate starts once your usage changes or after 5 minutes of readings.");

        var text = $"Pace {UsageForecast.Rate(pace)}";
        if (forecast.Safe is not double safe)
            return new(text, neutral, meaning + "\nNo reset time is available to compare against.");

        var fast = pace > safe;
        var verdict = fast ? "At this pace, you may run out before reset." : "At this pace, your allowance should last until reset.";
        var explanation = $"{meaning}\n{verdict}\nSafe pace until reset: {UsageForecast.Rate(safe)}.";
        if (theme.HighContrast) return new(text, neutral, explanation);

        var accent = theme.Accent(fast ? 0 : 100);
        var muted = theme.Muted;
        static int Tint(int channel, int accent) => (channel + 2 * accent) / 3;
        var ink = Color.FromArgb(Tint(muted.R, accent.R), Tint(muted.G, accent.G), Tint(muted.B, accent.B));
        return new(text, DesktopTheme.Brush(ink), explanation);
    }
}
