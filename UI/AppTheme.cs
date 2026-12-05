using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace AIUsageOverview;

internal sealed record AppTheme(Color Surface, Color Foreground, Color Muted, Color Border, Color Track, bool Dark, bool HighContrast = false)
{
    private const uint GetClientAreaAnimation = 0x1042;
    public static AppTheme Light => new(Color.FromArgb(250, 251, 252), Color.FromArgb(24, 32, 40), Color.FromArgb(87, 101, 112), Color.FromArgb(215, 223, 228), Color.FromArgb(225, 232, 237), false);
    public static AppTheme Night => new(Color.FromArgb(21, 25, 31), Color.FromArgb(233, 237, 242), Color.FromArgb(154, 165, 179), Color.FromArgb(48, 55, 65), Color.FromArgb(48, 56, 66), true);
    public static AppTheme Contrast => new(SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText, SystemColors.ControlDark, false, true);
    public Color ProviderSurface => HighContrast ? Surface : Dark ? Color.FromArgb(26, 31, 38) : Color.White;
    public bool AnimationsEnabled => !HighContrast && SystemParametersInfo(GetClientAreaAnimation, 0, out var enabled, 0) && enabled;
    public static AppTheme Current => ReadWindowsTheme("AppsUseLightTheme");
    public static AppTheme Taskbar => ReadWindowsTheme("SystemUsesLightTheme");

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, [MarshalAs(UnmanagedType.Bool)] out bool value, uint flags);
    private static AppTheme ReadWindowsTheme(string setting)
    {
        if (SystemInformation.HighContrast) return Contrast;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue(setting) is int n && n == 0 ? Night : Light;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return Light; }
    }
    public static float TextScale
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
                return key?.GetValue("TextScaleFactor") is int n ? Math.Clamp(n / 100f, 1, 2.25f) : 1;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return 1; }
        }
    }
    public Color Accent(int remaining) => HighContrast ? SystemColors.Highlight : remaining <= 10
        ? Dark ? Color.FromArgb(255, 126, 120) : Color.FromArgb(182, 44, 44)
        : remaining <= 25 ? Dark ? Color.FromArgb(241, 188, 88) : Color.FromArgb(144, 92, 10)
        : Dark ? Color.FromArgb(87, 219, 193) : Color.FromArgb(0, 122, 102);

    public Color UsageColor(ProviderView? view, UsageWindow? window)
    {
        if (view is null || view.Stale || window is null) return Muted;
        if (view.Accent == UsageAccent.Orange && !HighContrast)
            return Dark ? Color.FromArgb(246, 154, 104) : Color.FromArgb(180, 83, 31);
        return Accent(window.Remaining);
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
