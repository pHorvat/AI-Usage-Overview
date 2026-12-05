using System.Windows;
using System.Windows.Automation;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace AIUsageOverview;

internal sealed partial class ProviderCard : System.Windows.Controls.UserControl
{
    public event Action? ConnectRequested;
    public event Action? HideRequested;

    public ProviderCard()
    {
        InitializeComponent();
        ConnectTool.Click += (_, _) => ConnectRequested?.Invoke();
        HideTool.Click += (_, _) => HideRequested?.Invoke();
    }

    public void Present(ProviderView? view, AppTheme theme, DateTimeOffset now, bool compact, bool summary)
    {
        Visibility = view is null ? Visibility.Collapsed : Visibility.Visible;
        if (view is null) return;

        CardChrome.BorderThickness = new Thickness(compact ? 0 : 1);
        CardChrome.Padding = new Thickness(compact ? 0 : 12);
        if (compact) CardChrome.Background = Brushes.Transparent;
        else CardChrome.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "CardSurface");
        ProviderName.Text = view.Name;
        var primary = view.Primary;
        var brush = DesktopTheme.Brush(theme.UsageColor(view, primary));
        StatusDot.Fill = brush;
        Primary.Visibility = primary is null ? Visibility.Collapsed : Visibility.Visible;
        if (primary is not null)
        {
            var label = UsageText.Window(primary);
            PrimaryLabel.Text = summary ? label : $"Remaining\n{label}";
            PrimaryValue.Text = summary ? $"{primary.Remaining}% left" : $"{primary.Remaining}%";
            PrimaryValue.SetResourceReference(FontSizeProperty, summary ? "DetailValue" : compact ? "PreviewValue" : "HeroValue");
            PrimaryMeter.Value = primary.Remaining;
            PrimaryMeter.Foreground = brush;
            PrimaryMeter.Height = summary ? 4 : 8;
            AutomationProperties.SetName(PrimaryMeter, label);
            PrimaryReset.Text = UsageText.Reset(primary.ResetsAt, now);
            PrimaryReset.Visibility = summary ? Visibility.Collapsed : Visibility.Visible;
        }
        Secondary.ItemsSource = summary && primary is not null ? null : view.Details.Select(detail =>
            new AllowanceRow(UsageText.Window(detail), detail.Remaining,
                detail.ResetsAt is { } reset ? UsageText.Reset(reset, now) : null,
                DesktopTheme.Brush(theme.UsageColor(view, detail)))).ToArray();

        var recovery = compact ? null : view.Recovery;
        Status.Text = recovery is null ? view.StatusText : primary is null ? "" : $"Last known reading {UsageText.Age(view.ObservedAt, now)}.";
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

    private sealed record AllowanceRow(string Label, int Remaining, string? Reset, Brush Color)
    {
        public string Amount => $"{Remaining}% left";
        public Visibility ResetVisibility => Reset is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
