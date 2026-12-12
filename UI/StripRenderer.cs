using System.Drawing.Drawing2D;

namespace AIUsageOverview;

internal static class StripRenderer
{
    public static void Draw(Graphics graphics, Size size, float scale, IReadOnlyList<ProviderView> views, AppTheme theme, double hover, int top = 0)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        var frame = theme.HighContrast ? theme.Foreground : theme.Dark ? Color.FromArgb(114, 129, 148) : Color.FromArgb(126, 142, 159);
        var track = theme.HighContrast ? theme.Surface : theme.Dark ? Color.FromArgb(55, 67, 81) : Color.FromArgb(221, 229, 237);
        var border = Math.Max(1f, MathF.Round(scale));
        var bounds = new RectangleF(0, top, size.Width, size.Height);
        if (views.Count < 2)
        {
            DrawSegment(bounds, views.FirstOrDefault());
            return;
        }

        var gap = Math.Max(2, (int)MathF.Round(3 * scale));
        var half = (size.Width - gap) / 2;
        // A one-alpha seam keeps the center clickable on the layered window.
        using var seam = new SolidBrush(Color.FromArgb(1, theme.Surface));
        graphics.FillRectangle(seam, half, top, gap, size.Height);
        DrawSegment(new RectangleF(0, top, half, size.Height), views[0]);
        DrawSegment(new RectangleF(half + gap, top, size.Width - half - gap, size.Height), views[1]);

        void DrawSegment(RectangleF segment, ProviderView? view)
        {
            var accent = view?.Accent;
            FillPill(graphics, segment, theme.TintForProvider(frame, accent, .42f));
            if (hover > 0)
                FillPill(graphics, segment, Color.FromArgb((int)Math.Round(170 * hover),
                    theme.TintForProvider(theme.Foreground, accent, .65f)));

            segment.Inflate(-border, -border);
            FillPill(graphics, segment, theme.TintForProvider(track, accent, .20f));
            if (view?.Primary is not { Remaining: > 0 } primary) return;
            segment.Width *= primary.Remaining / 100f;
            FillPill(graphics, segment, theme.UsageColor(view, primary));
        }
    }

    private static void FillPill(Graphics graphics, RectangleF bounds, Color color)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var diameter = Math.Min(bounds.Width, bounds.Height);
        using var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        using var brush = new SolidBrush(color);
        graphics.FillPath(brush, path);
    }
}
