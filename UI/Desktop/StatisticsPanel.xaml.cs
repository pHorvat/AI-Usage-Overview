using System.Windows;

namespace AIUsageOverview;

internal sealed partial class StatisticsPanel : System.Windows.Controls.UserControl
{
    private int _hours = 5;
    private bool _showHistory;
    private ProviderView? _view;
    private AppTheme _theme = AppTheme.Light;
    public event Action? Resized;

    public StatisticsPanel()
    {
        InitializeComponent();
        Overview.Click += (_, _) => { _showHistory = false; SelectRange(_hours); };
        History.Click += (_, _) => { _showHistory = true; SelectRange(_hours); };
        OneHour.Click += (_, _) => SelectRange(1);
        FiveHours.Click += (_, _) => SelectRange(5);
        Day.Click += (_, _) => SelectRange(24);
    }

    private void SelectRange(int hours)
    {
        _hours = hours;
        Present(_view, _theme, DateTimeOffset.UtcNow);
        Resized?.Invoke();
    }

    public void Present(ProviderView? view, AppTheme theme, DateTimeOffset now)
    {
        _theme = theme;
        _view = view;
        Visibility = view == null ? Visibility.Collapsed : Visibility.Visible;
        if (view == null) { _showHistory = false; Trends.ItemsSource = null; return; }
        Heading.Text = $"{view.Name} statistics";
        Overview.IsEnabled = _showHistory;
        History.IsEnabled = !_showHistory;
        Ranges.Visibility = _showHistory ? Visibility.Visible : Visibility.Collapsed;
        OneHour.IsEnabled = _hours != 1;
        FiveHours.IsEnabled = _hours != 5;
        Day.IsEnabled = _hours != 24;
        Trends.ItemsSource = view.Windows.Where(w => w.Trend is not null)
            .Select(w => new ChartRow(w.Trend!, now, _hours, theme, view) { ShowHistory = _showHistory }).ToArray();
    }
}
