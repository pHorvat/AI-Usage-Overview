using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace AIUsageOverview;

internal static class TrayIconRenderer
{
    public static Icon Create(IReadOnlyList<ProviderView> views, AppTheme theme, bool ring)
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        // Keep the icon legible when the app and taskbar use different colors.
        using var background = new SolidBrush(theme.Surface);
        graphics.FillEllipse(background, 0, 0, 32, 32);
        if (ring)
        {
            if (views.Count < 2)
                Arc(views.FirstOrDefault(), -90, 360);
            else
            {
                Arc(views[0], 96, 168);
                Arc(views[1], -84, 168);
            }
        }
        DrawMark(graphics, ring ? new Rectangle(7, 7, 18, 18) : new Rectangle(3, 3, 26, 26), theme.Foreground);
        var handle = bitmap.GetHicon();
        try { using var icon = Icon.FromHandle(handle); return (Icon)icon.Clone(); }
        finally { DestroyIcon(handle); }

        void Arc(ProviderView? view, float start, float sweep)
        {
            var primary = view?.Primary;
            var trackColor = view is not null && primary is null ? theme.Muted : theme.Border;
            trackColor = theme.TintForProvider(trackColor, view?.Accent, .28f);
            using var track = new Pen(trackColor, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            var bounds = new Rectangle(2, 2, 28, 28);
            graphics.DrawArc(track, bounds, start, sweep);
            if (primary is not { Remaining: > 0 }) return;
            var color = theme.UsageColor(view, primary);
            using var fill = new Pen(color, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            graphics.DrawArc(fill, bounds, start, sweep * primary.Remaining / 100);
        }
    }

    private static void DrawMark(Graphics graphics, Rectangle bounds, Color color)
    {
        using var stroke = new Pen(color, bounds.Width * .105f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var baseline = bounds.Top + bounds.Height * .76f;
        graphics.DrawLine(stroke, bounds.Left + bounds.Width * .22f, baseline, bounds.Left + bounds.Width * .22f, bounds.Top + bounds.Height * .54f);
        graphics.DrawLine(stroke, bounds.Left + bounds.Width * .50f, baseline, bounds.Left + bounds.Width * .50f, bounds.Top + bounds.Height * .22f);
        graphics.DrawLine(stroke, bounds.Left + bounds.Width * .78f, baseline, bounds.Left + bounds.Width * .78f, bounds.Top + bounds.Height * .39f);
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
}
