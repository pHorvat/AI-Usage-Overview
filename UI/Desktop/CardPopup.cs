using System.Windows;
using System.Windows.Forms.Integration;
using System.Windows.Input;
using System.Windows.Shell;
using Brush = System.Windows.Media.Brush;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace AIUsageOverview;

internal sealed class CardPopup : Window, IDisposable
{
    private readonly WinFormsTimer _watch = new() { Interval = 50 };
    private readonly Func<System.Drawing.Point> _pointerPosition;
    private readonly IReadOnlySet<string>? _hiddenProviders;
    private Func<Rectangle>? _anchor;
    private MouseClickMonitor? _clickMonitor;
    private bool _below;
    private bool _disposing;
    private long? _leftAt;
    private IReadOnlyList<ProviderView> _views = [];
    private AppTheme _theme = AppTheme.Default;
    private double _textScale = 1;
    public UsagePanel Card { get; } = new();
    public bool Interactive { get; private set; }
    public bool AnchoredToStrip => _below;
    public Rectangle Bounds => DesktopWindow.Bounds(this);
    public event Action? RefreshRequested;
    public event Action? SettingsRequested;
    public event Action<int>? ConnectRequested;
    public event Action<int>? HideRequested;
    public event Action? ReturnFocusRequested;

    public CardPopup(Func<System.Drawing.Point>? pointerPosition = null, IReadOnlySet<string>? hiddenProviders = null)
    {
        _pointerPosition = pointerPosition ?? (() => System.Windows.Forms.Cursor.Position);
        _hiddenProviders = hiddenProviders;
        Title = "AI Usage Overview";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Content = Card;
        Card.StatisticsResized += Place;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0),
            GlassFrameThickness = new Thickness(0),
            // WindowChrome passes this value to GDI as the corner ellipse's diameter.
            CornerRadius = new CornerRadius(Card.Frame.CornerRadius.TopLeft * 2 + Card.Frame.BorderThickness.Left),
            UseAeroCaptionButtons = false
        });
        ElementHost.EnableModelessKeyboardInterop(this);
        Card.RefreshRequested += () => RefreshRequested?.Invoke();
        Card.SettingsRequested += () => SettingsRequested?.Invoke();
        Card.ConnectRequested += index => ConnectRequested?.Invoke(index);
        Card.HideRequested += index =>
        {
            HideRequested?.Invoke(index);
            if (IsVisible) Card.SettingsButton.Focus();
        };
        Card.CloseRequested += CloseAndReturnFocus;
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (Interactive || _anchor is not { } anchor) return;
            e.Handled = true;
            Open(anchor, _below, true);
        };
        PreviewKeyDown += OnKeyDown;
        Deactivated += (_, _) => { if (Interactive) Dismiss(); };
        Closing += (_, e) =>
        {
            if (_disposing) return;
            e.Cancel = true;
            CloseAndReturnFocus();
        };
        DpiChanged += (_, _) =>
        {
            if (IsVisible) Dispatcher.BeginInvoke(new Action(Place));
        };
        _watch.Tick += (_, _) => CheckPointer();
    }

    public void Open(Func<Rectangle> anchor, bool below, bool interactive)
    {
        var opening = !IsVisible;
        var target = anchor();
        _anchor = anchor;
        _below = below;
        Interactive = interactive;
        _leftAt = null;
        if (Screen.FromRectangle(Bounds).DeviceName != Screen.FromRectangle(target).DeviceName)
            DesktopWindow.Move(this, target.Location);
        DesktopWindow.SetPassive(this, !interactive);
        PresentCard();
        Place();
        if (opening)
        {
            ShowActivated = interactive;
            Show();
        }
        if (interactive)
        {
            _watch.Stop();
            if (!IsActive) Activate();
            Card.FocusFirstAction();
        }
        else _watch.Start();
        if (interactive && below && IsVisible) _clickMonitor ??= new MouseClickMonitor(QueueOutsideClick);
        else StopClickMonitor();
    }

    public void Open(Func<Rectangle> anchor, bool below, bool interactive, IReadOnlyList<ProviderView> views, AppTheme theme)
    {
        SetPresentation(views, theme, theme.TextScale);
        Open(anchor, below, interactive);
    }

    public void Present(IReadOnlyList<ProviderView> views, AppTheme theme, double? textScaleOverride = null)
    {
        SetPresentation(views, theme, textScaleOverride ?? theme.TextScale);
        PresentCard();
        if (IsVisible) Place();
    }

    private void SetPresentation(IReadOnlyList<ProviderView> views, AppTheme theme, double textScale)
    {
        _views = views;
        _theme = theme;
        _textScale = textScale;
    }

    private void PresentCard()
    {
        var offerCodex = _hiddenProviders?.Contains(CodexUsageProvider.ProviderId) != true;
        var offerClaude = _hiddenProviders?.Contains(ClaudeUsageProvider.ProviderId) != true;
        Card.Present(_views, _theme, DateTimeOffset.UtcNow, _textScale, compact: !Interactive, offerCodex, offerClaude);
        var frame = (Brush)Card.FindResource("Stroke");
        if (Background != frame) Background = frame;
    }

    public void UpdateNextRefresh(DateTimeOffset now)
    {
        if (IsVisible && Card.UpdateNextRefresh(now)) Place();
    }

    private void Place()
    {
        if (_anchor is null || _disposing) return;
        var anchor = _anchor();
        var work = Screen.FromRectangle(anchor).WorkingArea;
        var top = _below ? Math.Clamp(anchor.Bottom, work.Top, work.Bottom - 1) : work.Top;
        var scale = DesktopWindow.Scale(this);
        var preferredWidth = Interactive ? Card.PreferredWidth : UsagePanel.PreviewWidth;
        var width = Math.Min(MaxWidth, Math.Min(preferredWidth * Math.Max(1, _textScale * .85), work.Width / scale));
        var maxHeight = Math.Min(MaxHeight, (work.Bottom - top) / scale);
        if (Interactive) maxHeight = Math.Min(maxHeight, UsagePanel.DetailsMaxHeight);
        Card.MaxHeight = maxHeight;
        // Usage changes can invalidate child layout while the card still has its previous measured size.
        Card.UpdateLayout();
        Card.Measure(new System.Windows.Size(width, maxHeight));
        var size = new System.Drawing.Size((int)Math.Ceiling(width * scale), (int)Math.Ceiling(Card.DesiredSize.Height * scale));
        var point = _below
            ? new System.Drawing.Point(Math.Clamp(anchor.Left + anchor.Width / 2 - size.Width / 2, work.Left,
                Math.Max(work.Left, work.Right - size.Width)), top)
            : PopupPlacement.Place(anchor, size, work, (int)Math.Round(8 * scale));
        DesktopWindow.SetBounds(this, new Rectangle(point, size));
    }

    private void CheckPointer()
    {
        if (!IsVisible || Interactive) { _watch.Stop(); return; }
        var pointer = _pointerPosition();
        if (Bounds.Contains(pointer) || (_anchor?.Invoke().Contains(pointer) ?? false)) { _leftAt = null; return; }
        _leftAt ??= Environment.TickCount64;
        if (Environment.TickCount64 - _leftAt >= 400) Dismiss();
    }

    private void QueueOutsideClick(System.Drawing.Point pointer)
    {
        // A non-activating strip can open the card even when Windows leaves another window focused.
        var monitor = _clickMonitor;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ReferenceEquals(monitor, _clickMonitor) && IsVisible &&
                !Bounds.Contains(pointer) && !(_anchor?.Invoke().Contains(pointer) ?? false)) Dismiss();
        }));
    }

    private void StopClickMonitor()
    {
        _clickMonitor?.Dispose();
        _clickMonitor = null;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        CloseAndReturnFocus();
    }

    private void CloseAndReturnFocus()
    {
        Dismiss();
        ReturnFocusRequested?.Invoke();
    }

    public void Dismiss()
    {
        _watch.Stop();
        StopClickMonitor();
        Interactive = false;
        if (IsVisible) Hide();
        Card.ResetStatistics();
    }

    public void Dispose()
    {
        if (_disposing) return;
        _disposing = true;
        Dismiss();
        _watch.Dispose();
        Close();
    }
}
