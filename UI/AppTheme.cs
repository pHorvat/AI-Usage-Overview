using System.Runtime.InteropServices;

namespace AIUsageOverview;

internal sealed record AppTheme(Color Surface, Color Foreground, Color Muted, Color Border, Color Track, bool Dark, bool HighContrast = false)
{
    private const uint GetClientAreaAnimation = 0x1042;
    public static AppTheme Light => new(Color.FromArgb(250, 251, 252), Color.FromArgb(24, 32, 40), Color.FromArgb(87, 101, 112), Color.FromArgb(215, 223, 228), Color.FromArgb(225, 232, 237), false);
    public static AppTheme Night => new(Color.FromArgb(17, 20, 26), Color.FromArgb(237, 241, 247), Color.FromArgb(155, 168, 184), Color.FromArgb(43, 51, 63), Color.FromArgb(48, 57, 70), true);
    public static AppTheme Contrast => new(SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText, SystemColors.ControlDark, false, true);
    public static AppTheme Default => SystemInformation.HighContrast ? Contrast : Light;
    public float TextScale { get; init; } = 1;
    public Color ProviderSurface => HighContrast ? Surface : Dark ? Color.FromArgb(25, 30, 38) : Color.White;
    public bool AnimationsEnabled => !HighContrast && SystemParametersInfo(GetClientAreaAnimation, 0, out var enabled, 0) && enabled;

    public static AppTheme FromPreferences(UserPreferences preferences)
    {
        var theme = SystemInformation.HighContrast ? Contrast : preferences.DarkTheme ? Night : Light;
        return theme with { TextScale = preferences.TextSizePercent / 100f };
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, [MarshalAs(UnmanagedType.Bool)] out bool value, uint flags);

    public Color Accent(int remaining) => HighContrast ? SystemColors.Highlight : remaining <= 10
        ? Dark ? Color.FromArgb(255, 126, 120) : Color.FromArgb(182, 44, 44)
        : remaining <= 25 ? Dark ? Color.FromArgb(241, 188, 88) : Color.FromArgb(144, 92, 10)
        : Dark ? Color.FromArgb(91, 216, 195) : Color.FromArgb(0, 122, 102);

    public Color ProviderAccent(UsageAccent accent) => accent == UsageAccent.Orange && !HighContrast
        ? Dark ? Color.FromArgb(246, 154, 104) : Color.FromArgb(180, 83, 31)
        : Accent(100);

    public Color TintForProvider(Color color, UsageAccent? accent, float strength)
    {
        if (HighContrast || accent != UsageAccent.Orange) return color;
        var orange = ProviderAccent(UsageAccent.Orange);
        return Color.FromArgb(Blend(color.R, orange.R), Blend(color.G, orange.G), Blend(color.B, orange.B));

        int Blend(int channel, int target) => (int)MathF.Round(channel + (target - channel) * strength);
    }

    public Color UsageColor(ProviderView? view, UsageWindow? window)
    {
        if (view is null || view.Stale || window is null) return Muted;
        return view.Accent == UsageAccent.Orange ? ProviderAccent(view.Accent) : Accent(window.Remaining);
    }
    public void Apply(Control control)
    {
        control.BackColor = Surface;
        control.ForeColor = Foreground;
        foreach (Control child in control.Controls) Apply(child);
        if (control is Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.MouseOverBackColor = Track;
        }
    }
    public void Apply(ContextMenuStrip menu)
    {
        menu.Renderer = new ThemeRenderer(this);
        menu.BackColor = Surface;
        menu.ForeColor = Foreground;
        ApplyItems(menu.Items);
    }
    private void ApplyItems(ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
        {
            item.ForeColor = Foreground;
            if (item is ToolStripMenuItem { HasDropDownItems: true } parent)
            {
                parent.DropDown.BackColor = Surface;
                parent.DropDown.ForeColor = Foreground;
                ApplyItems(parent.DropDownItems);
            }
        }
    }
    private sealed class ThemeTable(AppTheme theme) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => theme.Surface;
        public override Color ImageMarginGradientBegin => theme.Surface;
        public override Color ImageMarginGradientMiddle => theme.Surface;
        public override Color ImageMarginGradientEnd => theme.Surface;
        public override Color MenuItemSelected => theme.Track;
        public override Color MenuItemBorder => theme.Border;
        public override Color MenuBorder => theme.Border;
        public override Color SeparatorDark => theme.Border;
        public override Color SeparatorLight => theme.Surface;
        public override Color CheckBackground => theme.Track;
        public override Color CheckSelectedBackground => theme.Track;
    }
    private sealed class ThemeRenderer(AppTheme theme) : ToolStripProfessionalRenderer(new ThemeTable(theme))
    {
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var color = e.Item.Selected ? theme.HighContrast ? SystemColors.Highlight : theme.Track : theme.Surface;
            using var brush = new SolidBrush(color);
            e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.Item.Size));
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Selected && theme.HighContrast ? SystemColors.HighlightText : theme.Foreground;
            base.OnRenderItemText(e);
        }
    }
}
