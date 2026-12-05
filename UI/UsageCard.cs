using System.Drawing.Drawing2D;

namespace AIUsageOverview;

internal sealed class UsageCard : Control
{
    private sealed record TextRun(string Text, Font Font, Rectangle Bounds, Color Color, TextFormatFlags Flags);
    private readonly List<TextRun> _runs = new();
    private readonly List<Font> _fonts = new();
    private readonly List<Rectangle> _panels = new();
    private readonly List<Rectangle> _dividers = new();
    private readonly List<(Rectangle Bounds, int Remaining, Color Accent)> _bars = new();
    private readonly List<(Rectangle Bounds, Color Accent)> _dots = new();
    private AppTheme _theme = AppTheme.Current;
    private float _scale = 1;
    private float _textScale = 1;
    public IReadOnlyList<Rectangle> TextBounds => _runs.Select(x => x.Bounds).ToArray();
    public Rectangle HeaderActions { get; private set; }
    public Rectangle MoveAction { get; private set; }
    public Rectangle[] ProviderActions { get; } = new Rectangle[2];
    public UsageCard()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AccessibleRole = AccessibleRole.Grouping;
        AccessibleName = "Usage overview";
        TabStop = false;
    }
    public static bool ShowConnect(ProviderView? view) => view is { ConnectLabel: not null, Status: not ProviderStatus.Ready };
    public static bool ShowHide(ProviderView? view) => view is
    {
        Windows.Count: 0, ObservedAt: null,
        Status: ProviderStatus.Missing or ProviderStatus.NeedsLogin or ProviderStatus.LoginFailed or ProviderStatus.Waiting
    };

    public void Present(IReadOnlyList<ProviderView> views, AppTheme theme, float scale, float textScale, DateTimeOffset now,
        bool compact = false, Size headerActions = default, int actionHeight = 0,
        bool offerCodexSetup = true, bool offerClaudeSetup = true)
    {
        _theme = theme; _scale = scale; _textScale = textScale;
        foreach (var font in _fonts) font.Dispose();
        _fonts.Clear(); _runs.Clear(); _panels.Clear(); _dividers.Clear(); _bars.Clear(); _dots.Clear();
        HeaderActions = MoveAction = Rectangle.Empty;
        Array.Clear(ProviderActions);
        BackColor = theme.Surface;
        var width = Px((compact ? 302 : 380) * Math.Max(1, textScale * .85f));
        var outerPad = Px(compact ? 15 : 10);
        var providerInset = compact ? 0 : Px(12);
        var left = outerPad;
        var inner = width - left * 2;
        var title = MakeFont(15, FontStyle.Bold);
        var header = MakeFont(13, FontStyle.Bold);
        var body = MakeFont(12);
        var small = MakeFont(11);
        var metric = MakeFont(compact ? 42 : 46, FontStyle.Bold);
        var secondary = MakeFont(18, FontStyle.Bold);
        using var graphics = CreateGraphics();
        var y = Px(12);
        if (!compact || views.Count == 0)
        {
            var headerLeft = left + Px(3);
            var titleWidth = width - headerLeft * 2;
            var titleSize = Measure("AI Usage Overview", title);
            var oneLine = headerActions.Width == 0 || titleSize.Width + headerActions.Width + Px(8) <= titleWidth;
            var headerHeight = oneLine ? Math.Max(titleSize.Height, headerActions.Height) : titleSize.Height;
            y += headerHeight;
            Add("AI Usage Overview", title, headerLeft, y - headerHeight + (headerHeight - titleSize.Height) / 2,
                Math.Max(1, titleWidth - (oneLine && headerActions.Width > 0 ? headerActions.Width + Px(8) : 0)), theme.Foreground);
            if (headerActions.Width > 0)
            {
                var buttonY = oneLine ? y - (headerHeight + headerActions.Height) / 2 : y + Px(6);
                HeaderActions = new Rectangle(width - headerLeft - headerActions.Width, buttonY, headerActions.Width, headerActions.Height);
                y = Math.Max(y, HeaderActions.Bottom);
            }
            y += Px(10);
            Divide(Px(1), width - Px(1) * 2);
            y += Px(11);
        }
        if (views.Count == 0)
        {
            var message = offerCodexSetup || offerClaudeSetup ? "Set up a tool to see your remaining allowance."
                : "Show a tool in Settings to see its usage.";
            y += Add(message, body, left, y, inner, theme.Muted);
            if (actionHeight > 0)
            {
                if (offerCodexSetup) ReserveActions(0);
                if (offerClaudeSetup) ReserveActions(1);
            }
        }
        for (var index = 0; index < views.Count; index++)
        {
            var view = views[index];
            var panelTop = y;
            var primary = view.Primary;
            var accent = theme.UsageColor(view, primary);
            left = outerPad + providerInset;
            inner = width - left * 2;
            y += providerInset;

            if (compact && index > 0 && primary is not null)
            {
                Pair(view.Name, header, $"{primary.Remaining}% left", secondary, theme.Foreground);
                Meter(primary, accent, Px(4));
            }
            else
            {
                var dotSize = Px(6);
                _dots.Add((new Rectangle(left, y + (Measure(view.Name, header).Height - dotSize) / 2, dotSize, dotSize), accent));
                y += Add(view.Name, header, left + Px(13), y, inner - Px(13), theme.Foreground);
                if (primary is not null)
                {
                    y += Px(9);
                    Pair($"Remaining\n{UsageText.Window(primary)}", body, $"{primary.Remaining}%", metric, theme.Muted);
                    Meter(primary, accent, Px(8));
                    y += Add(UsageText.Reset(primary.ResetsAt, now), small, left, y, inner, theme.Muted);
                }
                foreach (var detail in view.Details)
                {
                    y += Px(9);
                    Divide(left, inner);
                    y += Px(8);
                    Pair(UsageText.Window(detail), body, $"{detail.Remaining}% left", secondary, theme.Muted);
                    Meter(detail, theme.UsageColor(view, detail), Px(4));
                    if (detail.ResetsAt is not null)
                        y += Add(UsageText.Reset(detail.ResetsAt, now), small, left, y, inner, theme.Muted);
                }
            }
            y += Px(8);
            if (view.Recovery is { } recovery && !compact)
            {
                if (primary is not null)
                    y += Add($"Last known reading {UsageText.Age(view.ObservedAt, now)}.", small, left, y, inner, theme.Muted) + Px(7);
                y += Add(recovery.Cause, body, left, y, inner, theme.Foreground) + Px(7);
                y += Add(recovery.Action, small, left, y, inner, theme.Muted) + Px(5);
                y += Add(recovery.Details, small, left, y, inner, theme.Muted);
            }
            else y += Add(view.StatusText, small, left, y, inner, theme.Muted);

            if (actionHeight > 0 && index < ProviderActions.Length && (ShowConnect(view) || ShowHide(view)))
                ReserveActions(index);
            if (!compact)
            {
                y += providerInset;
                _panels.Add(new Rectangle(outerPad, panelTop, width - outerPad * 2, y - panelTop));
            }
            if (index + 1 < views.Count)
            {
                y += Px(9);
                if (compact)
                {
                    Divide(left, inner);
                    y += Px(9);
                }
            }
        }
        if (compact)
        {
            y += Px(10);
            Divide(left, inner);
            y += Px(8);
            y += Add("Click for details", small, left, y, inner, theme.Muted);
        }
        else if (actionHeight > 0)
        {
            y += Px(8);
            MoveAction = new Rectangle(outerPad, y, width - outerPad * 2, actionHeight);
            y = MoveAction.Bottom;
        }
        Size = new Size(width, y + Px(12));
        AccessibleDescription = string.Join(". ", _runs.Select(x => x.Text));
        Invalidate();

        Size Measure(string text, Font font) => TextRenderer.MeasureText(graphics, text, font, Size.Empty, TextFormatFlags.NoPadding);
        void Divide(int x, int length) => _dividers.Add(new Rectangle(x, y, length, Px(1)));
        void Meter(UsageWindow reading, Color color, int height)
        {
            y += Px(6);
            _bars.Add((new Rectangle(left, y, inner, height), reading.Remaining, color));
            y += height + Px(5);
        }
        void ReserveActions(int index)
        {
            y += Px(9);
            ProviderActions[index] = new Rectangle(left, y, inner, actionHeight);
            y += actionHeight;
        }
        int Add(string text, Font font, int x, int top, int available, Color color)
        {
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.WordBreak;
            var measured = TextRenderer.MeasureText(graphics, text, font, new Size(Math.Max(1, available), int.MaxValue), flags);
            _runs.Add(new(text, font, new Rectangle(x, top, Math.Max(1, available), measured.Height), color, flags));
            return measured.Height;
        }
        void Pair(string label, Font labelFont, string value, Font valueFont, Color labelColor)
        {
            var a = Measure(label, labelFont);
            var b = Measure(value, valueFont);
            if (a.Width + b.Width + Px(8) <= inner)
            {
                var height = Math.Max(a.Height, b.Height);
                Add(label, labelFont, left, y + height - a.Height, inner - b.Width - Px(8), labelColor);
                Add(value, valueFont, left + inner - b.Width, y + height - b.Height, b.Width, theme.Foreground);
                y += height;
            }
            else
            {
                y += Add(label, labelFont, left, y, inner, labelColor) + Px(4);
                y += Add(value, valueFont, left, y, inner, theme.Foreground);
            }
        }
    }
    private Font MakeFont(float size, FontStyle style = FontStyle.Regular)
    { var font = new Font("Segoe UI", size * _scale * _textScale, style, GraphicsUnit.Pixel); _fonts.Add(font); return font; }
    private int Px(float value) => Math.Max(1, (int)Math.Round(value * _scale));
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(_theme.Surface);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var border = new Pen(_theme.Border);
        using var divider = new SolidBrush(_theme.Border);
        using var panel = new SolidBrush(_theme.ProviderSurface);
        foreach (var bounds in _panels)
        {
            using var path = Shape.Round(new Rectangle(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1), Px(10));
            e.Graphics.FillPath(panel, path);
            e.Graphics.DrawPath(border, path);
        }
        foreach (var bounds in _dividers) e.Graphics.FillRectangle(divider, bounds);
        foreach (var (bounds, accent) in _dots)
        {
            using var brush = new SolidBrush(accent);
            e.Graphics.FillEllipse(brush, bounds);
        }
        foreach (var (progress, remaining, accent) in _bars)
        {
            using var track = new SolidBrush(_theme.Track);
            using var path = Shape.Round(progress, progress.Height / 2);
            e.Graphics.FillPath(track, path);
            if (remaining > 0)
            {
                var fill = progress with { Width = Math.Max(1, (int)Math.Round(progress.Width * remaining / 100.0)) };
                using var filled = Shape.Round(fill, Math.Min(fill.Height, fill.Width) / 2);
                using var brush = new SolidBrush(accent);
                e.Graphics.FillPath(brush, filled);
            }
        }
        foreach (var run in _runs) TextRenderer.DrawText(e.Graphics, run.Text, run.Font, run.Bounds, run.Color, run.Flags);
        using var outline = Shape.Round(new Rectangle(0, 0, Width - 1, Height - 1), Px(13));
        e.Graphics.DrawPath(border, outline);
    }
    protected override void Dispose(bool disposing)
    { if (disposing) foreach (var font in _fonts) font.Dispose(); base.Dispose(disposing); }
}

internal static class Shape
{
    public static GraphicsPath Round(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(Math.Min(bounds.Width, bounds.Height), radius * 2);
        if (diameter <= 1) { path.AddRectangle(bounds); return path; }
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
