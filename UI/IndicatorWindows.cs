using System.Runtime.InteropServices;

namespace AIUsageOverview;

internal sealed class StripForm : Form
{
    private readonly System.Windows.Forms.Timer _hover = new() { Interval = 850 };
    private readonly System.Windows.Forms.Timer _highlight = new() { Interval = 16 };
    private double _position = 0.5;
    private Point? _dragStart;
    private int _dragLeft;
    private bool _dragging;
    private double _highlightOpacity;
    private double _highlightStart;
    private double _highlightTarget;
    private long _highlightStartedAt;
    private IReadOnlyList<ProviderView> _views = [];
    private AppTheme _theme = AppTheme.Current;
    public event Action? HoverRequested;
    public event Action? Selected;
    public event Action? DragStarted;
    public event Action<double>? PositionChanged;
    public double Position
    {
        get => _position;
        set { _position = Math.Clamp(value, 0, 1); Reposition(); }
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    { get { var p = base.CreateParams; p.ExStyle |= 0x80 | 0x08000000; return p; } }
    public StripForm()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None; DoubleBuffered = true; Cursor = Cursors.Hand;
        AccessibleName = "Usage indicator";
        _hover.Tick += (_, _) => { _hover.Stop(); if (_dragStart is null && Bounds.Contains(Cursor.Position)) HoverRequested?.Invoke(); };
        MouseEnter += (_, _) =>
        {
            if (_dragStart is null) _hover.Start();
            Highlight(true);
        };
        MouseLeave += (_, _) => { _hover.Stop(); Highlight(false); };
        VisibleChanged += (_, _) =>
        {
            if (Visible) return;
            _hover.Stop();
            _highlight.Stop();
            _highlightOpacity = 0;
        };
        _highlight.Tick += (_, _) =>
        {
            var progress = Math.Min(1, (Environment.TickCount64 - _highlightStartedAt) / 120.0);
            _highlightOpacity = _highlightStart + (_highlightTarget - _highlightStart) * progress;
            if (progress >= 1) _highlight.Stop();
            Invalidate();
        };
        MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            BeginDrag(Cursor.Position);
        };
        MouseMove += (_, _) => ContinueDrag(Cursor.Position);
        MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) EndDrag(true);
        };
        MouseCaptureChanged += (_, _) => EndDrag(false);
        DpiChanged += (_, _) => Reposition();
        Shown += (_, _) => { Reposition(); RestoreTopMost(); };
        Reposition();
    }
    internal void BeginDrag(Point pointer)
    {
        _hover.Stop(); _dragStart = pointer; _dragLeft = Left; _dragging = false;
    }
    internal void ContinueDrag(Point pointer)
    {
        if (_dragStart is not { } start) return;
        var distance = pointer.X - start.X;
        if (!_dragging && Math.Abs(distance) < Math.Max(4, SystemInformation.DragSize.Width / 2)) return;
        if (!_dragging) { _dragging = true; DragStarted?.Invoke(); }
        var work = (Screen.PrimaryScreen ?? Screen.FromPoint(pointer)).WorkingArea;
        Position = StripPlacement.PositionFor(work, Width, _dragLeft + distance);
    }
    internal void EndDrag(bool openOnClick)
    {
        if (_dragStart is null) return;
        _dragStart = null;
        if (_dragging) { _dragging = false; PositionChanged?.Invoke(_position); }
        else if (openOnClick) Selected?.Invoke();
    }
    public void RestoreTopMost()
    {
        if (Visible && !SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0213))
            Diagnostics.Write("strip-topmost", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
    }
    public void Present(IReadOnlyList<ProviderView> views, AppTheme theme, string? description = null)
    {
        _views = views; _theme = theme;
        AccessibleDescription = description ?? UsageTooltip.Format(views, DateTimeOffset.UtcNow);
        Invalidate();
    }
    public void Reposition()
    {
        var screen = Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position);
        var scale = DeviceDpi / 96f;
        Size = new Size((int)(210 * scale), Math.Max(6, (int)(6 * scale)));
        Location = StripPlacement.Place(screen.WorkingArea, Width, _position);
        using var shape = Shape.Round(ClientRectangle, Height / 2);
        var previous = Region; Region = new Region(shape); previous?.Dispose();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(_theme.Surface);
        var trackHeight = Math.Max(1, Height - Math.Max(1, (int)Math.Round(DeviceDpi / 96f)));
        var track = new Rectangle(0, (Height - trackHeight) / 2, Width, trackHeight);
        using var trackBrush = new SolidBrush(_theme.Track);
        e.Graphics.FillRectangle(trackBrush, track);
        if (_highlightOpacity > 0)
        {
            using var highlight = new SolidBrush(Color.FromArgb((int)(76 * _highlightOpacity), _theme.Muted));
            e.Graphics.FillRectangle(highlight, ClientRectangle);
        }
        if (_views.Count < 2)
        {
            Draw(_views.FirstOrDefault(), track);
            return;
        }
        var gap = Math.Max(2, Height / 2);
        var half = (track.Width - gap) / 2;
        var right = track.Left + half + gap;
        Draw(_views[0], track with { Width = half });
        Draw(_views[1], new Rectangle(right, track.Top, track.Right - right, track.Height));
        using var divider = new SolidBrush(_theme.Surface);
        e.Graphics.FillRectangle(divider, track.Left + half, track.Top, gap, track.Height);

        void Draw(ProviderView? view, Rectangle bounds)
        {
            var primary = view?.Primary;
            if (primary is null) return;
            using var brush = new SolidBrush(_theme.UsageColor(view, primary));
            e.Graphics.FillRectangle(brush, bounds with { Width = bounds.Width * primary.Remaining / 100 });
        }
    }
    private void Highlight(bool active)
    {
        _highlightTarget = active ? 1 : 0;
        if (_theme.AnimationsEnabled && _highlightOpacity != _highlightTarget)
        {
            _highlightStart = _highlightOpacity;
            _highlightStartedAt = Environment.TickCount64;
            _highlight.Start();
        }
        else
        {
            _highlight.Stop();
            _highlightOpacity = _highlightTarget;
            Invalidate();
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hover.Dispose();
            _highlight.Dispose();
        }
        base.Dispose(disposing);
    }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}

internal static class StripPlacement
{
    public static Point Place(Rectangle work, int width, double position)
    {
        var travel = Math.Max(0, work.Width - width);
        return new Point(work.Left + (int)Math.Round(travel * Math.Clamp(position, 0, 1)), work.Top);
    }
    public static double PositionFor(Rectangle work, int width, int left) =>
        work.Width <= width ? 0 : Math.Clamp((double)(left - work.Left) / (work.Width - width), 0, 1);
}

internal sealed class PositionDialog : Form
{
    private readonly Label _description = new() { AutoSize = true };
    private readonly TrackBar _slider;
    public event Action<double>? PositionPreviewed;
    public double Position => (double)_slider.Value / _slider.Maximum;
    public PositionDialog(double position, int travel, AppTheme theme)
    {
        Text = "Move top indicator";
        AccessibleName = "Move top indicator";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false; TopMost = true;
        MaximizeBox = false; MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(430, 150);
        _slider = new TrackBar
        {
            Dock = DockStyle.Fill, Minimum = 0, Maximum = Math.Max(1, travel),
            TickFrequency = Math.Max(1, travel / 10), SmallChange = 1,
            LargeChange = Math.Max(1, travel / 20), TabIndex = 0,
            AccessibleName = "Top indicator horizontal position"
        };
        _slider.Value = (int)Math.Round(Math.Clamp(position, 0, 1) * _slider.Maximum);
        var save = new Button { Text = "Save position", AutoSize = true, DialogResult = DialogResult.OK, TabIndex = 1 };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel, TabIndex = 2 };
        AcceptButton = save; CancelButton = cancel;
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        actions.Controls.AddRange([save, cancel]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(18) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_description, 0, 0);
        layout.Controls.Add(_slider, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        Controls.Add(layout);
        _slider.ValueChanged += (_, _) => { UpdateDescription(); PositionPreviewed?.Invoke(Position); };
        Shown += (_, _) => _slider.Focus();
        UpdateDescription(); UpdateTheme(theme);
    }
    public void UpdateTheme(AppTheme theme) => theme.Apply(this);
    private void UpdateDescription() => _description.Text = $"Position along the top: {Position:P0} (Left to Right)";
}

internal sealed class CardPopup : Form
{
    internal readonly UsageCard Card = new();
    private readonly Button _refresh = new() { Text = "Refresh", AccessibleName = "Refresh usage", TabIndex = 0 };
    private readonly Button _settings = new() { Text = "Settings", TabIndex = 1 };
    private readonly Button _close = new() { Text = "×", AccessibleName = "Close", TabIndex = 2 };
    private readonly Button _connect = new() { Text = "Connect ChatGPT", TabIndex = 3 };
    private readonly Button _hide = new() { Text = "Hide", TabIndex = 4 };
    private readonly Button _connectSecond = new() { TabIndex = 5 };
    private readonly Button _hideSecond = new() { Text = "Hide", TabIndex = 6 };
    private readonly Button _move = new() { Text = "Move top indicator", AccessibleName = "Move top indicator", TabIndex = 7 };
    private readonly System.Windows.Forms.Timer _watch = new() { Interval = 50 };
    private readonly System.Windows.Forms.Timer _fade = new() { Interval = 16 };
    private readonly Func<Point> _pointerPosition;
    private readonly IReadOnlySet<string>? _hiddenProviders;
    private Func<Rectangle>? _anchor;
    private bool _below;
    private bool _interactive;
    private long? _leftAt;
    private long _fadeStartedAt;
    private IReadOnlyList<ProviderView> _views = [];
    private AppTheme _theme = AppTheme.Current;
    private Font? _buttonFont;
    private bool _layout;
    public event Action? RefreshRequested;
    public event Action? SettingsRequested;
    public event Action<int>? ConnectRequested;
    public event Action<int>? HideRequested;
    public event Action? MoveRequested;
    public event Action? ReturnFocusRequested;
    public bool Interactive => _interactive;
    protected override bool ShowWithoutActivation => !_interactive;
    protected override CreateParams CreateParams
    { get { var p = base.CreateParams; p.ExStyle |= 0x80; if (!_interactive) p.ExStyle |= 0x08000000; return p; } }
    public CardPopup(Func<Point>? pointerPosition = null, IReadOnlySet<string>? hiddenProviders = null)
    {
        _pointerPosition = pointerPosition ?? (() => Cursor.Position);
        _hiddenProviders = hiddenProviders;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual; KeyPreview = true;
        AccessibleName = "Usage details";
        Controls.AddRange([_refresh, _settings, _connect, _hide, _connectSecond, _hideSecond, _move, _close, Card]);
        _refresh.Click += (_, _) => RefreshRequested?.Invoke();
        _settings.Click += (_, _) => SettingsRequested?.Invoke();
        _connect.Click += (_, _) => ConnectRequested?.Invoke(0);
        _connectSecond.Click += (_, _) => ConnectRequested?.Invoke(1);
        _hide.Click += (_, _) => HideProvider(0);
        _hideSecond.Click += (_, _) => HideProvider(1);
        _move.Click += (_, _) => MoveRequested?.Invoke();
        _close.Click += (_, _) => CloseAndReturnFocus();
        Card.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left && !_interactive && _anchor is { } anchor) Open(anchor, _below, true); };
        _watch.Tick += (_, _) => CheckPointer();
        _fade.Tick += (_, _) =>
        {
            var progress = Math.Min(1, (Environment.TickCount64 - _fadeStartedAt) / 140.0);
            Opacity = 0.35 + 0.65 * (1 - (1 - progress) * (1 - progress));
            if (progress >= 1) _fade.Stop();
        };
        Deactivate += (_, _) => { if (_interactive) Dismiss(); };
        DpiChanged += (_, _) => { if (!_layout) Present(_views, _theme); };
    }
    public void Open(Func<Rectangle> anchor, bool below, bool interactive)
    {
        var opening = !Visible;
        _anchor = anchor; _below = below; _interactive = interactive; _leftAt = null;
        UpdateStyles();
        if (opening) Location = anchor().Location; // Let Windows select the anchor monitor before measuring fonts.
        Present(_views, _theme);
        var animate = opening && _theme.AnimationsEnabled;
        if (animate) Opacity = 0.35;
        Show();
        Present(_views, _theme);
        if (!Visible) return;
        if (animate)
        {
            _fadeStartedAt = Environment.TickCount64;
            _fade.Start();
        }
        if (interactive)
        {
            _watch.Stop();
            TrayHost.SetForegroundWindow(Handle);
            Activate();
            if (!_refresh.Focus()) SelectNextControl(null, true, true, true, true);
        }
        else _watch.Start();
    }
    public void Present(IReadOnlyList<ProviderView> views, AppTheme theme, float? textScaleOverride = null)
    {
        if (_layout) return;
        _layout = true;
        try
        {
            _views = views; _theme = theme;
            var scale = DeviceDpi / 96f;
            var textScale = textScaleOverride ?? AppTheme.TextScale;
            var first = views.FirstOrDefault();
            var second = views.Count > 1 ? views[1] : null;
            var setup = views.Count == 0;
            var offerCodex = _hiddenProviders?.Contains(CodexUsageProvider.ProviderId) != true;
            var offerClaude = _hiddenProviders?.Contains(ClaudeUsageProvider.ProviderId) != true;
            var showRefresh = _interactive && !setup;
            var showFirst = _interactive && (setup ? offerCodex : UsageCard.ShowConnect(first));
            var showSecond = _interactive && (setup ? offerClaude : UsageCard.ShowConnect(second));
            var showFirstHide = _interactive && (setup ? offerCodex : UsageCard.ShowHide(first));
            var showSecondHide = _interactive && (setup ? offerClaude : UsageCard.ShowHide(second));
            _refresh.Visible = showRefresh;
            _settings.Visible = _interactive;
            _connect.Visible = showFirst;
            _connectSecond.Visible = showSecond;
            _hide.Visible = showFirstHide;
            _hideSecond.Visible = showSecondHide;
            _move.Visible = _interactive;
            _close.Visible = _interactive;
            _refresh.Enabled = views.Any(view => view.CanRefresh);
            _connect.Enabled = setup || first?.CanConnect == true;
            _connectSecond.Enabled = setup || second?.CanConnect == true;
            _connect.Text = setup ? "Set up Codex" : first?.ConnectLabel ?? "";
            _connectSecond.Text = setup ? "Set up Claude Code" : second?.ConnectLabel ?? "";
            _hide.AccessibleName = $"Hide {first?.Name ?? "Codex"}";
            _hideSecond.AccessibleName = $"Hide {second?.Name ?? "Claude Code"}";
            var anchor = _anchor?.Invoke() ?? Bounds;
            var work = Screen.FromRectangle(anchor).WorkingArea;
            var top = _below ? Math.Clamp(anchor.Bottom, work.Top, Math.Max(work.Top, work.Bottom - 1)) : work.Top;
            var workHeight = work.Bottom - top;
            var available = new Size(Math.Min(work.Width, MaximumSize.Width > 0 ? MaximumSize.Width : work.Width),
                Math.Min(workHeight, MaximumSize.Height > 0 ? MaximumSize.Height : workHeight));
            var desired = Layout(scale);
            if (desired.Width > available.Width || desired.Height > available.Height)
            {
                var low = .05f;
                var high = 1f;
                for (var i = 0; i < 16; i++)
                {
                    var middle = (low + high) / 2;
                    var measured = Layout(scale * middle);
                    if (measured.Width <= available.Width && measured.Height <= available.Height) low = middle;
                    else high = middle;
                }
                desired = Layout(scale * low);
            }
            ClientSize = desired;
            theme.Apply(this);
            _move.FlatAppearance.BorderSize = _close.FlatAppearance.BorderSize = _refresh.FlatAppearance.BorderSize =
                _settings.FlatAppearance.BorderSize = _hide.FlatAppearance.BorderSize = _hideSecond.FlatAppearance.BorderSize =
                theme.HighContrast ? 1 : 0;
            if (_fade.Enabled && !theme.AnimationsEnabled)
            {
                _fade.Stop();
                Opacity = 1;
            }
            using var path = Shape.Round(ClientRectangle, (int)(13 * scale));
            var previous = Region; Region = new Region(path); previous?.Dispose();
            if (_anchor is not null)
            {
                Location = _below ? new Point(Math.Clamp(anchor.Left + anchor.Width / 2 - Width / 2, work.Left, Math.Max(work.Left, work.Right - Width)), top)
                    : PopupPlacement.Place(anchor, Size, work, (int)(8 * scale));
            }

            Size Layout(float layoutScale)
            {
                var now = DateTimeOffset.UtcNow;
                if (!_interactive)
                {
                    Card.Present(views, theme, layoutScale, textScale, now, compact: true,
                        offerCodexSetup: offerCodex, offerClaudeSetup: offerClaude);
                    return Card.Size;
                }
                var fontSize = 12 * layoutScale * textScale;
                if (_buttonFont is null || Math.Abs(_buttonFont.Size - fontSize) > .01f)
                {
                    var oldFont = _buttonFont;
                    _buttonFont = new Font("Segoe UI", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
                    _refresh.Font = _settings.Font = _connect.Font = _connectSecond.Font = _hide.Font = _hideSecond.Font =
                        _move.Font = _close.Font = _buttonFont;
                    oldFont?.Dispose();
                }
                var padding = Math.Max(4, (int)Math.Round(12 * layoutScale));
                var buttonHeight = Math.Max((int)Math.Round(28 * layoutScale), _buttonFont.Height + padding);
                var refreshWidth = showRefresh ? TextRenderer.MeasureText(_refresh.Text, _buttonFont).Width + padding : 0;
                var settingsWidth = TextRenderer.MeasureText(_settings.Text, _buttonFont).Width + padding;
                var closeWidth = Math.Max(buttonHeight, TextRenderer.MeasureText(_close.Text, _buttonFont).Width + padding);
                Card.Present(views, theme, layoutScale, textScale, now,
                    headerActions: new Size(refreshWidth + settingsWidth + closeWidth, buttonHeight),
                    actionHeight: buttonHeight, offerCodexSetup: offerCodex, offerClaudeSetup: offerClaude);
                var header = Card.HeaderActions;
                _refresh.SetBounds(header.Left, header.Top, refreshWidth, header.Height);
                _settings.SetBounds(header.Left + refreshWidth, header.Top, settingsWidth, header.Height);
                _close.SetBounds(header.Right - closeWidth, header.Top, closeWidth, header.Height);
                PlaceProviderActions(Card.ProviderActions[0], _connect, _hide, showFirst, showFirstHide, padding);
                PlaceProviderActions(Card.ProviderActions[1], _connectSecond, _hideSecond, showSecond, showSecondHide, padding);
                _move.Bounds = Card.MoveAction;
                return Card.Size;
            }
        }
        finally { _layout = false; }
    }
    private static void PlaceProviderActions(Rectangle row, Button connect, Button hide, bool showConnect, bool showHide, int padding)
    {
        if (showConnect && showHide)
        {
            var hideWidth = TextRenderer.MeasureText(hide.Text, hide.Font).Width + padding * 2;
            connect.Bounds = row with { Width = Math.Max(1, row.Width - hideWidth) };
            hide.SetBounds(connect.Right, row.Top, hideWidth, row.Height);
        }
        else
        {
            connect.Bounds = hide.Bounds = row;
        }
    }
    private void HideProvider(int index)
    {
        HideRequested?.Invoke(index);
        if (Visible) _settings.Focus();
    }
    private void CheckPointer()
    {
        if (!Visible || _interactive) { _watch.Stop(); return; }
        var pointer = _pointerPosition();
        if (Bounds.Contains(pointer) || (_anchor?.Invoke().Contains(pointer) ?? false)) { _leftAt = null; return; }
        _leftAt ??= Environment.TickCount64;
        if (Environment.TickCount64 - _leftAt >= 400) Dismiss();
    }
    public void Dismiss()
    {
        _watch.Stop();
        _fade.Stop();
        if (Visible) Hide();
        _interactive = false;
        if (Opacity < 1) Opacity = 1;
    }
    private void CloseAndReturnFocus()
    {
        Dismiss();
        ReturnFocusRequested?.Invoke();
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    { if (keyData == Keys.Escape) { CloseAndReturnFocus(); return true; } return base.ProcessCmdKey(ref msg, keyData); }
    protected override void Dispose(bool disposing)
    { if (disposing) { _watch.Dispose(); _fade.Dispose(); _buttonFont?.Dispose(); } base.Dispose(disposing); }
}

internal sealed class LoginDialog : Form
{
    private readonly Label _detail = new() { AutoSize = true, MaximumSize = new Size(420, 0), Text = "Complete sign-in in your browser. Your usage will appear automatically." };
    private readonly Button _open = new() { AutoSize = true, Text = "Open sign-in", TabIndex = 0 };
    private readonly Button _copy = new() { AutoSize = true, Text = "Copy sign-in link", TabIndex = 1 };
    private readonly Button _retry = new() { AutoSize = true, Text = "Try again", TabIndex = 2, Visible = false };
    private readonly Button _close = new() { AutoSize = true, Text = "Close", TabIndex = 3 };
    private Font? _font;
    private Uri? _url;
    public event Action? RetryRequested;
    public LoginDialog()
    {
        Text = "Connect ChatGPT"; StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new SizeF(96, 96);
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var layout = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(24) };
        var title = new Label { Text = "Your ChatGPT allowance, at a glance", AutoSize = true, Margin = new Padding(0, 0, 0, 16) };
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 18, 0, 0) };
        actions.Controls.AddRange([_open, _copy, _retry, _close]);
        layout.Controls.AddRange([title, _detail, actions]); Controls.Add(layout);
        _open.Click += (_, _) => OpenBrowser();
        _copy.Click += (_, _) =>
        {
            if (_url is null) return;
            try { Clipboard.SetText(_url.AbsoluteUri); _detail.Text = "Link copied. Paste it into your browser to finish signing in."; }
            catch (ExternalException e) { Diagnostics.Write("clipboard", e); _detail.Text = "Clipboard is busy. Try copying again, or open the sign-in page."; }
        };
        _retry.Click += (_, _) => RetryRequested?.Invoke();
        _close.Click += (_, _) => Close();
        CancelButton = _close;
        UpdateTheme(AppTheme.Current);
    }
    public void UpdateTheme(AppTheme theme)
    {
        var size = 10 * AppTheme.TextScale;
        if (_font is null || Math.Abs(_font.Size - size) > .01f)
        {
            var old = _font;
            Font = _font = new Font("Segoe UI", size);
            old?.Dispose();
        }
        theme.Apply(this);
    }
    public void SetLogin(Uri url)
    { _url = url; _retry.Visible = false; _open.Enabled = _copy.Enabled = true; _detail.Text = "Complete sign-in in your browser. Your usage will appear automatically."; OpenBrowser(); }
    public void SetPending()
    { _url = null; _retry.Visible = false; _open.Enabled = _copy.Enabled = false; _detail.Text = "Requesting a sign-in link…"; }
    public void SetFailure()
    { _url = null; _open.Enabled = _copy.Enabled = false; _retry.Visible = true; _detail.Text = "Sign-in did not complete. Try again to open a new sign-in page."; }
    private void OpenBrowser()
    {
        if (_url is null) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_url.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        { Diagnostics.Write("browser-open", e); _detail.Text = "Windows could not open your browser. Copy the sign-in link and paste it into a browser."; }
    }
    protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) _font?.Dispose(); }
}
