using System.Windows;
using System.Windows.Forms.Integration;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Brushes = System.Windows.Media.Brushes;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace AIUsageOverview;

internal sealed class CardPopup : Window, IDisposable
{
    private readonly WinFormsTimer _watch = new() { Interval = 50 };
    private readonly Func<System.Drawing.Point> _pointerPosition;
    private readonly IReadOnlySet<string>? _hiddenProviders;
    private Func<Rectangle>? _anchor;
    private bool _below;
    private bool _disposing;
    private long? _leftAt;
    private IReadOnlyList<ProviderView> _views = [];
    private AppTheme _theme = AppTheme.Current;
    private double _textScale = 1;
    public UsagePanel Card { get; } = new();
    public bool Interactive { get; private set; }
    public Rectangle Bounds => DesktopWindow.Bounds(this);
    public event Action? RefreshRequested;
    public event Action? SettingsRequested;
    public event Action<int>? ConnectRequested;
    public event Action<int>? HideRequested;
    public event Action? MoveRequested;
    public event Action? ReturnFocusRequested;

    public CardPopup(Func<System.Drawing.Point>? pointerPosition = null, IReadOnlySet<string>? hiddenProviders = null)
    {
        _pointerPosition = pointerPosition ?? (() => System.Windows.Forms.Cursor.Position);
        _hiddenProviders = hiddenProviders;
        Title = "AI Usage Overview";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Content = Card;
        ElementHost.EnableModelessKeyboardInterop(this);
        Card.RefreshRequested += () => RefreshRequested?.Invoke();
        Card.SettingsRequested += () => SettingsRequested?.Invoke();
        Card.ConnectRequested += index => ConnectRequested?.Invoke(index);
        Card.HideRequested += index =>
        {
            HideRequested?.Invoke(index);
            if (IsVisible) Card.SettingsButton.Focus();
        };
        Card.MoveRequested += () => MoveRequested?.Invoke();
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
        SizeChanged += (_, _) => { if (IsVisible) Place(); };
        _watch.Tick += (_, _) => CheckPointer();
    }

    public void Open(Func<Rectangle> anchor, bool below, bool interactive)
    {
        var opening = !IsVisible;
        _anchor = anchor;
        _below = below;
        Interactive = interactive;
        _leftAt = null;
        if (opening || Screen.FromRectangle(Bounds).DeviceName != Screen.FromRectangle(anchor()).DeviceName)
            DesktopWindow.Move(this, anchor().Location);
        DesktopWindow.SetPassive(this, !interactive);
        PresentCard();
        Place();
        var animate = opening && _theme.AnimationsEnabled;
        if (animate) Opacity = .38;
        Show();
        Place();
        if (animate && IsVisible)
        {
            var fade = new DoubleAnimation(1, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            fade.Completed += (_, _) => ResetOpacity();
            BeginAnimation(OpacityProperty, fade);
        }
        if (interactive)
        {
            _watch.Stop();
            TrayHost.SetForegroundWindow(DesktopWindow.Handle(this));
            Activate();
            Card.FocusFirstAction();
        }
        else _watch.Start();
    }

    public void Present(IReadOnlyList<ProviderView> views, AppTheme theme, double? textScaleOverride = null)
    {
        _views = views;
        _theme = theme;
        _textScale = textScaleOverride ?? AppTheme.TextScale;
        PresentCard();
        if (IsVisible) Place();
    }

    private void PresentCard()
    {
        var offerCodex = _hiddenProviders?.Contains(CodexUsageProvider.ProviderId) != true;
        var offerClaude = _hiddenProviders?.Contains(ClaudeUsageProvider.ProviderId) != true;
        Card.Present(_views, _theme, DateTimeOffset.UtcNow, _textScale, compact: !Interactive, offerCodex, offerClaude);
        if (Opacity < 1 && !_theme.AnimationsEnabled) ResetOpacity();
    }

    private void Place()
    {
        if (_anchor is null || _disposing) return;
        var anchor = _anchor();
        var work = Screen.FromRectangle(anchor).WorkingArea;
        var top = _below ? Math.Clamp(anchor.Bottom, work.Top, work.Bottom - 1) : work.Top;
        var scale = DesktopWindow.Scale(this);
        var width = Math.Min(MaxWidth, Math.Min((Interactive ? 380 : 302) * Math.Max(1, _textScale * .85), work.Width / scale));
        var maxHeight = Math.Min(MaxHeight, (work.Bottom - top) / scale);
        Width = width;
        Card.MaxHeight = maxHeight;
        Card.Measure(new System.Windows.Size(width, maxHeight));
        var height = IsVisible && ActualHeight > 0 ? ActualHeight : Card.DesiredSize.Height;
        var size = new System.Drawing.Size((int)Math.Ceiling(width * scale), (int)Math.Ceiling(Math.Min(maxHeight, height) * scale));
        var point = _below
            ? new System.Drawing.Point(Math.Clamp(anchor.Left + anchor.Width / 2 - size.Width / 2, work.Left,
                Math.Max(work.Left, work.Right - size.Width)), top)
            : PopupPlacement.Place(anchor, size, work, (int)Math.Round(8 * scale));
        DesktopWindow.Move(this, point);
    }

    private void CheckPointer()
    {
        if (!IsVisible || Interactive) { _watch.Stop(); return; }
        var pointer = _pointerPosition();
        if (Bounds.Contains(pointer) || (_anchor?.Invoke().Contains(pointer) ?? false)) { _leftAt = null; return; }
        _leftAt ??= Environment.TickCount64;
        if (Environment.TickCount64 - _leftAt >= 400) Dismiss();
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

    private void ResetOpacity()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
    }

    public void Dismiss()
    {
        _watch.Stop();
        Interactive = false;
        if (IsVisible) Hide();
        ResetOpacity();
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
