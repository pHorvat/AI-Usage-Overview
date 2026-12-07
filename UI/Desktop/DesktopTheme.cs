using System.Windows;
using System.Windows.Media;

namespace AIUsageOverview;

internal sealed class DesktopTheme(FrameworkElement element)
{
    private AppTheme? _theme;
    private double _textScale;

    public void Apply(AppTheme theme, double textScale)
    {
        var resources = element.Resources;
        if (resources.MergedDictionaries.Count == 0)
        {
            var assembly = typeof(DesktopTheme).Assembly.GetName().Name;
            resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/{assembly};component/UI/Desktop/Theme.xaml", UriKind.Relative)
            });
        }
        if (_theme != theme)
        {
            _theme = theme;
            resources["Panel"] = Brush(theme.Surface);
            resources["CardSurface"] = Brush(theme.ProviderSurface);
            resources["Ink"] = Brush(theme.Foreground);
            resources["MutedInk"] = Brush(theme.Muted);
            resources["Stroke"] = Brush(theme.Border);
            resources["Track"] = Brush(theme.Track);
            resources["Accent"] = Brush(theme.Accent(100));
            resources["AccentInk"] = Brush(theme.HighContrast ? System.Drawing.SystemColors.HighlightText
                : theme.Dark ? System.Drawing.Color.FromArgb(21, 25, 31) : System.Drawing.Color.White);
            resources["ProviderBadgeFill"] = Brush(theme.HighContrast ? theme.Surface : theme.Dark
                ? System.Drawing.Color.FromArgb(33, 58, 55) : System.Drawing.Color.FromArgb(229, 244, 241));
            resources["ProviderBadgeStroke"] = Brush(theme.HighContrast ? theme.Foreground : theme.Dark
                ? System.Drawing.Color.FromArgb(51, 86, 79) : System.Drawing.Color.FromArgb(174, 211, 203));
            resources["InteractiveRadius"] = new CornerRadius(theme.HighContrast ? 0 : 7);
        }
        if (_textScale != textScale)
        {
            _textScale = textScale;
            resources["FreshnessTextSize"] = 10 * textScale;
            resources["SmallText"] = 11 * textScale;
            resources["BodyText"] = 13 * textScale;
            resources["LabelText"] = 13 * textScale;
            resources["TitleText"] = 16 * textScale;
            resources["PopupTitleText"] = 14 * textScale;
            resources["DetailValue"] = 18 * textScale;
            resources["HeroValue"] = 37 * textScale;
            resources["PreviewValue"] = 31 * textScale;
        }
    }

    public static SolidColorBrush Brush(System.Drawing.Color color)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }
}
