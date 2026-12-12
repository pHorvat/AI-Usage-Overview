using System.Runtime.InteropServices;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AIUsageOverview;

internal sealed class StripForm : Form
{
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private readonly System.Windows.Forms.Timer _hover = new();
    private readonly System.Windows.Forms.Timer _highlight = new() { Interval = 16 };
    private int _hoverDelay = UserPreferences.DefaultStripHoverDelay;
    private double _position = 0.5;
    private int _logicalWidth = UserPreferences.DefaultStripWidth;
    private int _yOffset;
    public int FullHeight { get; private set; }
    public int YOffset
    {
        get => _yOffset;
        set { _yOffset = value; Reposition(); }
    }
    private Point? _dragStart;
    private int _dragLeft;
    private bool _dragging;
    private double _highlightOpacity;
    private double _highlightStart;
    private double _highlightTarget;
    private long _highlightStartedAt;
    private IReadOnlyList<ProviderView> _views = [];
    private AppTheme _theme = AppTheme.Default;
    private bool _layered = true;
    public event Action? HoverRequested;
    public event Action? Selected;
    public event Action? DragStarted;
    public event Action<double>? PositionChanged;
    public double Position
    {
        get => _position;
        set { _position = Math.Clamp(value, 0, 1); Reposition(); }
    }
    public int LogicalWidth
    {
        get => _logicalWidth;
        set
        {
            var width = Math.Clamp(value, UserPreferences.MinimumStripWidth, UserPreferences.MaximumStripWidth);
            if (width == _logicalWidth) return;
            _logicalWidth = width;
            Reposition();
        }
    }
    public int HoverDelay
    {
        get => _hoverDelay;
        set
        {
            _hoverDelay = Math.Clamp(value, 0, UserPreferences.MaximumStripHoverDelay);
            if (_hover.Enabled) StartHover();
        }
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x80 | 0x08000000;
            if (_layered) parameters.ExStyle |= StripWindowLayer.ExtendedStyle;
            return parameters;
        }
    }
    public StripForm()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None; DoubleBuffered = true; Cursor = Cursors.Hand;
        AccessibleName = "Usage indicator";
        _hover.Tick += (_, _) => RequestHover();
        MouseEnter += (_, _) =>
        {
            if (_dragStart is null) StartHover();
            Highlight(true);
        };
        MouseLeave += (_, _) => { _hover.Stop(); Highlight(false); };
        VisibleChanged += (_, _) =>
        {
            if (Visible) { RedrawStrip(); return; }
            _hover.Stop();
            _highlight.Stop();
            _highlightOpacity = 0;
        };
        _highlight.Tick += (_, _) =>
        {
            var progress = Math.Min(1, (Environment.TickCount64 - _highlightStartedAt) / 120.0);
            _highlightOpacity = _highlightStart + (_highlightTarget - _highlightStart) * progress;
            if (progress >= 1) _highlight.Stop();
            RedrawStrip();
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
        Shown += (_, _) => { Reposition(); RestoreTopMost(); };
        Reposition();
    }
    private void StartHover()
    {
        _hover.Stop();
        if (_hoverDelay == 0) { RequestHover(); return; }
        _hover.Interval = _hoverDelay;
        _hover.Start();
    }
    private void RequestHover()
    {
        _hover.Stop();
        if (Visible && _dragStart is null && Bounds.Contains(Cursor.Position)) HoverRequested?.Invoke();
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
        RedrawStrip();
    }
    public void Reposition()
    {
        var screen = Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position);
        var work = screen.WorkingArea;
        var fullSize = StripPlacement.SizeFor(work.Width, _logicalWidth, DeviceDpi);
        FullHeight = fullSize.Height;
        Bounds = StripPlacement.VisibleBounds(work, fullSize, _position, _yOffset);
        if (!_layered) SetFallbackRegion();
        RedrawStrip();
    }
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Reposition();
    }
    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmMouseActivate)
        {
            // Taking activation here would dismiss the card before MouseUp opens it again.
            message.Result = (IntPtr)MaNoActivate;
            return;
        }
        base.WndProc(ref message);
    }
    private void SetFallbackRegion()
    {
        using var shape = new GraphicsPath();
        var top = Height - FullHeight;
        shape.AddArc(0, top, FullHeight, FullHeight, 90, 180);
        shape.AddArc(Width - FullHeight, top, FullHeight, FullHeight, 270, 180);
        shape.CloseFigure();
        var previous = Region; Region = new Region(shape); previous?.Dispose();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(_theme.Surface);
        DrawStrip(e.Graphics);
    }
    private void DrawStrip(Graphics graphics) =>
        StripRenderer.Draw(graphics, new Size(ClientSize.Width, FullHeight), DeviceDpi / 96f,
            _views, _theme, _highlightOpacity, ClientSize.Height - FullHeight);
    private void RedrawStrip()
    {
        if (!IsHandleCreated || !Visible) return;
        if (_layered)
        {
            try
            {
                using var frame = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppPArgb);
                using (var graphics = Graphics.FromImage(frame))
                    DrawStrip(graphics);
                StripWindowLayer.Update(Handle, frame);
                return;
            }
            catch (ExternalException error)
            {
                Diagnostics.Write("strip-layer", error);
                _layered = false;
                UpdateStyles();
                SetFallbackRegion();
            }
        }
        Invalidate();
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
            RedrawStrip();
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
    private const float ReferenceWorkAreaWidth = 1600;
    private const float MinimumWidthScale = .6f;
    private const int LogicalHeight = 8;

    public static Size SizeFor(int workWidth, int preferredWidth, int dpi)
    {
        var dpiScale = dpi / 96f;
        var widthScale = Math.Clamp(workWidth / (ReferenceWorkAreaWidth * dpiScale), MinimumWidthScale, 1);
        var width = (int)MathF.Round(preferredWidth * widthScale * dpiScale);
        return new Size(Math.Clamp(width, 1, Math.Max(1, workWidth)), (int)MathF.Round(LogicalHeight * dpiScale));
    }

    // Clip inside the work area so hidden pixels cannot spill onto a monitor above it.
    public static Rectangle VisibleBounds(Rectangle work, Size full, double position, int offset)
    {
        var origin = Place(work, full.Width, position);
        var down = Math.Clamp(offset, 0, Math.Max(0, work.Height - full.Height));
        var visible = Math.Clamp(offset, 1 - full.Height, 0) + full.Height;
        return new Rectangle(origin.X, origin.Y + down, full.Width, visible);
    }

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
    public LoginDialog(AppTheme? theme = null)
    {
        Text = "Connect ChatGPT"; StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new SizeF(96, 96);
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var layout = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(24) };
        var title = new Label { Text = "Your ChatGPT allowance, at a glance", AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 16) };
        var actions = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 18, 0, 0) };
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
        UpdateTheme(theme ?? AppTheme.Default);
    }
    public void UpdateTheme(AppTheme theme)
    {
        var size = 10 * theme.TextScale;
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
