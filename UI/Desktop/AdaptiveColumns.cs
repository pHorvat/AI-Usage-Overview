using System.Windows;
using System.Windows.Documents;
using Size = System.Windows.Size;

namespace AIUsageOverview;

// Use two equal columns when both fit. Stacked rows keep their natural heights.
internal sealed class AdaptiveColumns : System.Windows.Controls.Panel
{
    public double MinimumColumnWidth { get; set; } = 280;
    public double Gap { get; set; } = 12;
    private bool _paired;

    protected override Size MeasureOverride(Size available)
    {
        var minimum = MinimumColumnWidth * TextElement.GetFontSize(this) / 13;
        _paired = InternalChildren.Count == 2 && double.IsFinite(available.Width) &&
            available.Width >= 2 * minimum + Gap &&
            InternalChildren[0].Visibility != Visibility.Collapsed && InternalChildren[1].Visibility != Visibility.Collapsed;
        var width = _paired ? (available.Width - Gap) / 2 : available.Width;
        var height = 0d;
        var desiredWidth = 0d;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            var size = child.DesiredSize;
            desiredWidth = Math.Max(desiredWidth, size.Width);
            if (size.Height == 0) continue;
            height = _paired ? Math.Max(height, size.Height) : height + (height > 0 ? Gap : 0) + size.Height;
        }
        return new Size(_paired ? available.Width : desiredWidth, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = _paired ? Math.Max(0, finalSize.Width - Gap) / 2 : finalSize.Width;
        double x = 0, y = 0;
        foreach (UIElement child in InternalChildren)
        {
            var height = child.DesiredSize.Height;
            if (height == 0) continue;
            child.Arrange(new Rect(x, y, width, height));
            if (_paired) x += width + Gap;
            else y += height + Gap;
        }
        return finalSize;
    }
}
