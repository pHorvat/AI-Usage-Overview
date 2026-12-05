namespace AIUsageOverview;

internal sealed class SettingsDialog : Form
{
    private readonly List<(ToolStripMenuItem Item, ButtonBase Control)> _bindings = new();
    private readonly CheckBox _showCodex = new() { Text = "Show Codex in usage", AutoSize = true, AutoCheck = false };
    private readonly CheckBox _showClaude = new() { Text = "Show Claude Code in usage", AutoSize = true, AutoCheck = false };
    private readonly Font _settingsFont;
    public event Action<string, bool>? ProviderVisibilityChanged;

    public SettingsDialog(ToolStripMenuItem[] options, ToolStripMenuItem[] actions, ToolStripMenuItem codex, ToolStripMenuItem claude,
        ToolStripMenuItem exit, string? version)
    {
        Text = "AI Usage Overview Settings";
        StartPosition = FormStartPosition.Manual;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(395, 470);
        MaximizeBox = false;
        _settingsFont = new Font(SystemFonts.MessageBoxFont?.FontFamily ?? Font.FontFamily, 9.5f * AppTheme.TextScale);
        Font = _settingsFont;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var body = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12)
        };
        foreach (var item in actions) body.Controls.Add(Command(item));
        AddHeading("Manage tools");
        AddTool(codex, _showCodex, CodexUsageProvider.ProviderId);
        AddTool(claude, _showClaude, ClaudeUsageProvider.ProviderId);
        AddHeading("Display and startup");
        foreach (var item in options) body.Controls.Add(Bind(item, new CheckBox { AutoSize = true, AutoCheck = false }));
        body.Controls.Add(new Label { Text = version, AutoSize = true, Margin = new Padding(3, 10, 3, 3) });

        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        close.Click += (_, _) => Close();
        CancelButton = close;
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(12, 4, 12, 8)
        };
        footer.Controls.AddRange([close, Command(exit)]);
        layout.Controls.Add(body, 0, 0);
        layout.Controls.Add(footer, 0, 1);
        Controls.Add(layout);

        void AddHeading(string text) => body.Controls.Add(new Label
        {
            Text = text, AutoSize = true, Margin = new Padding(3, 10, 3, 4)
        });
        void AddTool(ToolStripMenuItem item, CheckBox show, string id)
        {
            show.Click += (_, _) => ProviderVisibilityChanged?.Invoke(id, !show.Checked);
            body.Controls.Add(show);
            body.Controls.Add(Command(item));
        }
    }

    private Button Command(ToolStripMenuItem item) => Bind(item, new Button { AutoSize = true, Padding = new Padding(6, 2, 6, 2) });

    private T Bind<T>(ToolStripMenuItem item, T control) where T : ButtonBase
    {
        _bindings.Add((item, control));
        control.Click += (_, _) => { if (item.Available && item.Enabled) item.PerformClick(); };
        return control;
    }

    public void Present(IReadOnlySet<string> hiddenProviders)
    {
        foreach (var (item, control) in _bindings)
        {
            control.Text = item.Text;
            control.Visible = item.Available;
            control.Enabled = item.Enabled;
            if (control is CheckBox option) option.Checked = item.Checked;
        }
        _showCodex.Checked = !hiddenProviders.Contains(CodexUsageProvider.ProviderId);
        _showClaude.Checked = !hiddenProviders.Contains(ClaudeUsageProvider.ProviderId);
    }

    public void UpdateTheme(AppTheme theme) => theme.Apply(this);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _settingsFont.Dispose();
    }
}
