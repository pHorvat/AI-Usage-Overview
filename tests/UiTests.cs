using AIUsageOverview;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AutomationProperties = System.Windows.Automation.AutomationProperties;
using DependencyObject = System.Windows.DependencyObject;
using WpfButton = System.Windows.Controls.Button;
using WpfButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfTextBlock = System.Windows.Controls.TextBlock;

internal static class UiTests
{
    public static int Run(bool skipShellRegistration = false)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        var count = 0;
        var savedPointer = Cursor.Position;
        try
        {
            using (var strip = new StripForm())
            {
                var primaryWork = Screen.PrimaryScreen!.WorkingArea;
                var foregroundBeforeStrip = GetForegroundWindow();
                strip.Show(); Pump(80);
                Check(strip.Location == StripPlacement.Place(primaryWork, strip.Width, 0.5),
                    $"strip starts at top center (actual {strip.Left},{strip.Top})");
                strip.Position = 0;
                Check(strip.Left == primaryWork.Left && strip.Top == primaryWork.Top, "strip moves to the left edge");
                strip.Position = 1;
                Check(strip.Right == primaryWork.Right && strip.Top == primaryWork.Top, "strip moves to the right edge");
                strip.Position = 0.37;
                Check(strip.Left == StripPlacement.Place(primaryWork, strip.Width, 0.37).X, "strip accepts a custom top position");
                strip.Position = 0.5;
                var dragged = 0;
                strip.PositionChanged += _ => dragged++;
                var dragStart = new Point(strip.Left + strip.Width / 2, strip.Top + Math.Min(2, strip.Height - 1));
                strip.BeginDrag(dragStart);
                strip.ContinueDrag(new Point(dragStart.X + 180, dragStart.Y));
                strip.EndDrag(true);
                Check(strip.Position > 0.5 && dragged == 1, $"dragging moves and commits the strip position ({strip.Position:F3}, events {dragged})");
                var selections = 0;
                strip.Selected += () => selections++;
                var mouseActivation = SendMessage(strip.Handle, 0x0021, strip.Handle, (IntPtr)0x02010001);
                Check(mouseActivation == (IntPtr)3, "a strip click keeps the active window and delivers the mouse event");
                var clickPoint = (IntPtr)((strip.Height / 2 << 16) | (strip.Width / 2));
                SendMessage(strip.Handle, 0x0201, (IntPtr)1, clickPoint);
                SendMessage(strip.Handle, 0x0202, IntPtr.Zero, clickPoint);
                Check(selections == 1, "clicking the strip selects the usage card");
                strip.Position = 0.5;
                Check(GetForegroundWindow() == foregroundBeforeStrip, "strip startup does not take focus");
                using var rival = new Form { TopMost = true, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new Point(primaryWork.Left + 20, primaryWork.Top + 20), Size = new Size(30, 30) };
                rival.Show(); Pump(80);
                var foregroundBeforeRestore = GetForegroundWindow();
                strip.RestoreTopMost(); Pump(80);
                Check(IsAbove(strip.Handle, rival.Handle), "strip returns above other topmost windows");
                Check(GetForegroundWindow() == foregroundBeforeRestore, "restoring strip order does not take focus");
                rival.Close();
                strip.Hide(); strip.Show(); Pump(80);
                Check(strip.Location == StripPlacement.Place(primaryWork, strip.Width, 0.5),
                    "strip stays at top center after hide/show");
                if (!skipShellRegistration)
                {
                    var hoverCount = 0;
                    strip.HoverRequested += () => hoverCount++;
                    var hoverPoint = new Point(strip.Left + strip.Width / 2, strip.Top + strip.Height / 2);
                    var away = new Point(hoverPoint.X, strip.Bottom + 20);
                    strip.HoverDelay = 300;
                    Cursor.Position = away; Pump(50);
                    Cursor.Position = hoverPoint; Pump(100);
                    Check(hoverCount == 0, "the preview waits for the configured hover delay");
                    Until(() => hoverCount == 1);
                    Cursor.Position = away; Pump(50);
                    strip.HoverDelay = 0;
                    Cursor.Position = hoverPoint;
                    Until(() => hoverCount == 2);
                    Check(!Field<System.Windows.Forms.Timer>(strip, "_hover").Enabled, "zero hover delay displays the preview without a timer");
                }
            }
            using (var dialog = new PositionDialog(0.5, 1000, AppTheme.Default))
            {
                var slider = Field<TrackBar>(dialog, "_slider");
                var previewed = 0d;
                dialog.PositionPreviewed += position => previewed = position;
                slider.Value = 730;
                Check(dialog.Position == 0.73 && previewed == 0.73, "position slider previews a precise top location");
                Check(dialog.AcceptButton is Button && dialog.CancelButton is Button, "position dialog has save and cancel actions");
            }
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Night })
            {
                using var menu = new ContextMenuStrip();
                var item = new ToolStripMenuItem("Hover contrast");
                menu.Items.Add(item); theme.Apply(menu);
                menu.Show(new Point(100, 100)); item.Select(); Pump(30);
                using var image = new Bitmap(menu.Width, menu.Height);
                menu.DrawToBitmap(image, new Rectangle(Point.Empty, menu.Size));
                var sampleColor = image.GetPixel(menu.Width - 5, item.Bounds.Top + item.Height / 2);
                Check(sampleColor.ToArgb() == theme.Track.ToArgb(), "menu hover uses a readable theme color");
                menu.Close();
            }
            using (var stripCard = new CardPopup())
            {
                var stripWork = Screen.PrimaryScreen!.WorkingArea;
                var stripAnchor = new Rectangle(stripWork.Left + stripWork.Width / 2 - 100, stripWork.Top, 200, 6);
                var boundsAtShow = Rectangle.Empty;
                stripCard.IsVisibleChanged += (_, _) => { if (stripCard.IsVisible) boundsAtShow = stripCard.Bounds; };
                stripCard.Present([RetryingCodex()], AppTheme.Default);
                stripCard.Open(() => stripAnchor, true, true);
                Pump(80);
                Check(!stripCard.AllowsTransparency && stripCard.Opacity == 1 && boundsAtShow == stripCard.Bounds,
                    "the top card first appears opaque at its final position and size");
                Check(HasRoundedCorners(stripCard), "the opaque top card's corner cutout matches its border");
                Check(WpfText(stripCard.Card).Contains("check the Codex connection") &&
                    WpfText(stripCard.Card).Contains("account/rateLimits/read"),
                    "interrupted card explains the next step and request");
                Check(stripCard.Interactive && stripCard.Card.SettingsButton.IsVisible && stripCard.Card.RefreshButton.IsVisible &&
                    WpfChildren(stripCard.Card).OfType<WpfButton>().All(button => !Equals(button.Content, "Move top indicator")),
                    "clicked strip card offers Settings and Refresh without a position action");
                Check(stripCard.Bounds.Top == stripAnchor.Bottom, "the preview and card open just below the top strip");
                Check(stripCard.Card.UsageBody.ComputedVerticalScrollBarVisibility == System.Windows.Visibility.Collapsed,
                    "clicked top indicator card has no scrollbars");
                stripCard.Dismiss();

                var visibilityChanges = 0;
                stripCard.IsVisibleChanged += (_, _) => visibilityChanges++;
                stripCard.Open(() => stripAnchor, true, false);
                var previewHasRoundedCorners = HasRoundedCorners(stripCard);
                var previewBounds = stripCard.Bounds;
                stripCard.Open(() => stripAnchor, true, true);
                stripCard.Open(() => stripAnchor, true, true);
                Check(visibilityChanges == 1 && stripCard.IsVisible && stripCard.Interactive && stripCard.Bounds.Width > previewBounds.Width &&
                    stripCard.Bounds.Top == stripAnchor.Bottom,
                    "clicking from the preview and clicking again keep one card open below the strip");
                Check(previewHasRoundedCorners && HasRoundedCorners(stripCard), "the window corners stay rounded when the preview expands");
                stripCard.Dismiss();
                if (!skipShellRegistration)
                {
                    using var outsideStrip = new StripForm { Position = 0 };
                    var outsideClicks = 0;
                    outsideStrip.Selected += () => outsideClicks++;
                    outsideStrip.Show();
                    stripCard.Open(() => stripAnchor, true, true);
                    Cursor.Position = new Point(outsideStrip.Left + outsideStrip.Width / 2, outsideStrip.Top + outsideStrip.Height / 2);
                    Check(WindowFromPoint(Cursor.Position) == outsideStrip.Handle, "the outside click lands on the non-activating test window");
                    MouseEvent(0x0002, 0, 0, 0, UIntPtr.Zero);
                    MouseEvent(0x0004, 0, 0, 0, UIntPtr.Zero);
                    Until(() => !stripCard.IsVisible && outsideClicks == 1);
                    Check(!stripCard.IsVisible && outsideClicks == 1,
                        "a click on a non-activating window dismisses the strip card and reaches the target");
                }
            }
            using (var startupCard = new CardPopup())
            {
                var workArea = Screen.PrimaryScreen!.WorkingArea;
                var startupAnchor = new Rectangle(workArea.Left + workArea.Width / 2 - 100, workArea.Top, 200, 8);
                var now = DateTimeOffset.UtcNow;
                startupCard.Present([CodexUsageProvider.ToView(UsageState.Initial, now)], AppTheme.Night);
                startupCard.Open(() => startupAnchor, true, true);
                Pump(60);
                var connectingHeight = startupCard.Bounds.Height;
                startupCard.Present([CodexUsageProvider.ToView(PreviewRenderer.Sample, now)], AppTheme.Night);
                Pump(80);
                Check(startupCard.IsVisible && startupCard.Bounds.Height > connectingHeight &&
                    startupCard.Card.UsageBody.ComputedVerticalScrollBarVisibility == System.Windows.Visibility.Collapsed,
                    $"the startup card grows to fit the first usage reading ({connectingHeight} → {startupCard.Bounds.Height})");
                startupCard.MaxHeight = 120;
                startupCard.Present([CodexUsageProvider.ToView(PreviewRenderer.Sample, now)], AppTheme.Night);
                Pump(60);
                Check(startupCard.Bounds.Height <= Math.Ceiling(120 * DesktopWindow.Scale(startupCard)) &&
                    startupCard.Card.UsageBody.ComputedVerticalScrollBarVisibility == System.Windows.Visibility.Visible,
                    "the card can still scroll when there isn't room to grow");
            }
            using var tray = new TrayHost();
            tray.Update(TrayIconRenderer.Create([CodexUsageProvider.ToView(PreviewRenderer.Sample, DateTimeOffset.UtcNow)], AppTheme.Default, true), "Usage UI test");
            if (!skipShellRegistration) Check(tray.Registered, "native tray registered");
            var selected = 0; var context = 0;
            tray.Selected += () => selected++; tray.ContextRequested += () => context++;
            foreach (var code in new[] { 0x400, 0x401, 0x7B }) SendMessage(tray.Handle, TrayHost.Callback, IntPtr.Zero, (IntPtr)((1 << 16) | code));
            Check(selected == 2 && context == 1, "version-4 mouse, keyboard and menu routing");
            var resumed = 0; var environment = 0;
            tray.Resumed += () => resumed++; tray.EnvironmentChanged += () => environment++;
            SendMessage(tray.Handle, 0x0218, (IntPtr)0x12, IntPtr.Zero);
            SendMessage(tray.Handle, 0x0218, (IntPtr)0x07, IntPtr.Zero);
            SendMessage(tray.Handle, 0x007E, IntPtr.Zero, IntPtr.Zero);
            Check(resumed == 2 && environment == 1, "resume and display changes route through the native tray window");
            var work = Screen.FromPoint(savedPointer).WorkingArea;
            var anchor = new Rectangle(work.Right - 180, work.Bottom - 30, 24, 24);
            var pointer = new Point(anchor.Left + 5, anchor.Top + 5);
            using var popup = new CardPopup(skipShellRegistration ? () => pointer : null);
            var previewNow = DateTimeOffset.UtcNow;
            var scheduledRefresh = previewNow.AddMinutes(5);
            popup.Present([CodexUsageProvider.ToView(PreviewRenderer.Sample, previewNow) with { NextRefreshAt = scheduledRefresh }], AppTheme.Default);
            MovePointer(pointer);
            var foreground = GetForegroundWindow();
            popup.Open(() => anchor, false, false);
            Pump(80);
            Check(popup.IsVisible && !popup.Interactive && GetForegroundWindow() == foreground, "hover preview does not take focus");
            Check(work.Contains(popup.Bounds), "popup remains in work area");
            var freshness = popup.Card.FirstCard.FreshnessText;
            var nextRefresh = popup.Card.FirstCard.NextRefreshText;
            Check(freshness.IsVisible && freshness.FontSize < popup.Card.FirstCard.PrimaryReset.FontSize &&
                nextRefresh.IsVisible && nextRefresh.Text == $"Next update at {scheduledRefresh.ToLocalTime():t}" &&
                nextRefresh.TranslatePoint(new System.Windows.Point(), popup.Card).X > freshness.TranslatePoint(new System.Windows.Point(), popup.Card).X,
                "the hover preview shows smaller freshness text and the scheduled update time on its right");
            popup.UpdateNextRefresh(scheduledRefresh.AddMinutes(-1));
            Check(!nextRefresh.IsVisible && freshness.IsVisible, "the next update time disappears when one minute remains");
            var previewWidth = popup.Width;
            MovePointer(new Point(popup.Bounds.Left + 20, popup.Bounds.Top + 20)); Pump(500);
            Check(popup.IsVisible, "pointer can cross from icon into card");
            MovePointer(new Point(work.Left + 10, work.Top + 40)); Pump(200);
            Check(popup.IsVisible, "leave grace period");
            Until(() => !popup.IsVisible); Check(!popup.IsVisible, "preview dismisses after leaving");
            popup.Open(() => anchor, false, true); Pump(80);
            Check(popup.IsVisible && popup.Interactive && popup.IsKeyboardFocusWithin, "click opens keyboard-accessible card");
            Check(popup.Width > previewWidth, "the clicked card is wider than its hover preview");
            var buttons = WpfChildren(popup.Card).OfType<WpfButton>().Where(button => button.IsVisible).ToArray();
            Check(buttons.Length == 3 && buttons.All(x => x.Focusable && x.IsTabStop), "actions are keyboard accessible");
            var refreshed = 0; popup.RefreshRequested += () => refreshed++;
            ClickWpf(popup.Card.RefreshButton); Check(refreshed == 1, "refresh action routes once");
            // Post to the focused control's message queue so WinForms runs key preprocessing.
            // SendKeys can target the invoking terminal when the desktop focus changes mid-test.
            PostMessage(DesktopWindow.Handle(popup), 0x100, (IntPtr)Keys.Escape, IntPtr.Zero);
            PostMessage(DesktopWindow.Handle(popup), 0x101, (IntPtr)Keys.Escape, IntPtr.Zero);
            Pump(80); Check(!popup.IsVisible, "Escape dismisses interactive card");
            popup.Open(() => anchor, false, true);
            var returnFocus = 0;
            popup.ReturnFocusRequested += () => returnFocus++;
            ClickWpf(popup.Card.CloseButton);
            Check(!popup.IsVisible && returnFocus == 1, "header Close dismisses the card and returns focus");
            popup.Open(() => anchor, false, true); Pump(80);
            using var outside = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(work.Left + 30, work.Top + 40), Size = new Size(100, 80) };
            outside.Show(); outside.Activate(); Pump(80);
            Check(!popup.IsVisible, "activation outside dismisses card");
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Night, AppTheme.Contrast })
            {
                popup.Present([CodexUsageProvider.ToView(PreviewRenderer.Sample, DateTimeOffset.UtcNow)], theme);
                Check(((System.Windows.Media.SolidColorBrush)popup.Card.FindResource("Panel")).Color ==
                    DesktopTheme.Brush(theme.Surface).Color, "live theme updates card");
            }
            popup.MaxWidth = 420;
            popup.MaxHeight = 400;
            foreach (var textScale in new[] { 1f, 2f, 2.25f })
            {
                popup.Present([RetryingCodex()], AppTheme.Default, textScale);
                popup.Open(() => anchor, false, true); Pump(80);
                popup.Present([RetryingCodex()], AppTheme.Default, textScale);
                Check(popup.Card.UsageBody.ComputedHorizontalScrollBarVisibility == System.Windows.Visibility.Collapsed &&
                    popup.ActualWidth <= 420 && popup.ActualHeight <= 400 && popup.Card.CloseButton.IsVisible && popup.Card.SettingsButton.IsVisible,
                    $"popup fits the constrained work area with reachable actions at {textScale:P0} text scaling");
                popup.Dismiss();
            }
            popup.Dismiss();
            using var login = new LoginDialog();
            login.SetFailure(); login.Show(); Pump(80);
            var loginButtons = login.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().ToArray();
            Check(loginButtons.Single(x => x.Text == "Try again").Visible && !loginButtons.Single(x => x.Text == "Open sign-in").Enabled,
                "failed sign-in offers a retry and disables the expired link");
            login.UpdateTheme(AppTheme.Night);
            Check(login.BackColor == AppTheme.Night.Surface, "sign-in dialog follows theme changes");
            login.Close();
            using (var usage = new CardPopup())
            {
                var now = DateTimeOffset.UtcNow;
                var codex = CodexUsageProvider.ToView(PreviewRenderer.Sample, now);
                var claude = PreviewRenderer.ClaudeSample(now);
                var waiting = new ProviderView("Claude Code", ProviderStatus.Waiting, "Waiting for Claude Code activity.", [],
                    "five_hour", ConnectLabel: "Set up Claude Code", CanConnect: true, Accent: UsageAccent.Orange);
                var selectedProvider = -1;
                usage.ConnectRequested += index => selectedProvider = index;
                var screen = Screen.PrimaryScreen!.WorkingArea;
                usage.Present([codex, waiting], AppTheme.Default);
                usage.Open(() => new Rectangle(screen.Left + 120, screen.Top + 60, 16, 16), false, true);
                var details = WpfText(usage.Card);
                Check(details.Contains("Codex") && details.Contains("38% left") && details.Contains("Updated just now") &&
                    details.Contains("Waiting for Claude Code activity."), "dual card keeps Codex usage and freshness available while Claude waits");
                var claudeIcon = usage.Card.SecondCard.ProviderIcon.Data;
                var claudeBrush = DesktopTheme.Brush(AppTheme.Default.ProviderAccent(UsageAccent.Orange));
                Check(claudeIcon == usage.Card.FindResource("ClaudeIcon") && usage.Card.FirstCard.ProviderIcon.Data == usage.Card.FindResource("TerminalIcon") &&
                    usage.Card.SecondCard.ProviderIcon.Stroke is System.Windows.Media.SolidColorBrush { Color: var waitingColor } && waitingColor == claudeBrush.Color,
                    "Claude Code shows its own orange badge before the first usage reading");
                Check(AutomationProperties.GetName(WpfChildren(usage.Card).OfType<WpfButton>()
                        .Single(button => button.IsVisible && Equals(button.Content, "Hide"))) == "Hide Claude Code",
                    "the waiting provider offers Hide while the connected provider does not");
                Pump(60);
                var headerFocused = usage.Card.CloseButton.Focus();
                var headerAdvanced = usage.Card.CloseButton.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
                var focused = System.Windows.Input.Keyboard.FocusedElement as System.Windows.FrameworkElement;
                Check(usage.Card.SecondCard.ConnectTool.IsKeyboardFocused,
                    $"Tab moves from the popup header to provider setup before Hide and the footer ({headerFocused}, {headerAdvanced}, {focused?.GetType().Name}.{focused?.Name})");
                usage.Card.SecondCard.ConnectTool.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
                Check(usage.Card.SecondCard.HideTool.IsKeyboardFocused, "Tab reaches Hide after the provider setup action");
                ClickWpf(usage.Card.SecondCard.ConnectTool);
                Check(selectedProvider == 1, "dual setup action routes to Claude Code");
                usage.Present([claude], AppTheme.Default);
                details = WpfText(usage.Card);
                Check(details.Contains("Claude Code") && details.Contains("73%") && !details.Contains("Codex") &&
                    usage.Card.FirstCard.ProviderIcon.Data == claudeIcon &&
                    usage.Card.ActivityGlyph.Stroke is System.Windows.Media.SolidColorBrush { Color: var headerColor } && headerColor == claudeBrush.Color,
                    "Claude-only card applies its badge and accent when taking the first slot");
                usage.Present([], AppTheme.Default);
                Check(WpfChildren(usage.Card).OfType<WpfButton>().Count(button =>
                    button.IsVisible && button.Content is string text && text.StartsWith("Set up ")) == 2,
                    "empty card offers setup for both tools");
                var hidden = new HashSet<string> { CodexUsageProvider.ProviderId, ClaudeUsageProvider.ProviderId };
                using var allHidden = new CardPopup(hiddenProviders: hidden);
                usage.Dismiss();
                allHidden.Present([], AppTheme.Default);
                allHidden.Open(() => new Rectangle(screen.Left + 120, screen.Top + 60, 16, 16), false, true);
                Check(WpfText(allHidden.Card).Contains("Show a tool in Settings") &&
                    !WpfChildren(allHidden.Card).OfType<WpfButton>().Any(button =>
                        button.IsVisible && button.Content is string text && text.StartsWith("Set up ")),
                    "an empty card directs users to Settings when both tools are hidden");
                var theme = AppTheme.Light;
                var full = new UsageWindow(0, now.AddHours(1), 300);
                var fullCodex = codex with { Windows = [new(codex.HeadlineId, full)] };
                var fullClaude = claude with { Windows = [new(claude.HeadlineId, full)] };
                var orange = Color.FromArgb(180, 83, 31);
                Check(theme.UsageColor(fullClaude with { Stale = true }, full) == theme.Muted &&
                    AppTheme.Contrast.UsageColor(fullClaude, full) == SystemColors.Highlight,
                    "Claude Code retains stale and high-contrast colors");
                using var ring = TrayIconRenderer.Create([fullCodex, fullClaude], theme, ring: true);
                using var pixels = ring.ToBitmap();
                Check(pixels.GetPixel(2, 16).ToArgb() == theme.Accent(100).ToArgb() &&
                    pixels.GetPixel(29, 16).ToArgb() == orange.ToArgb(),
                    "dual tray ring uses the Codex allowance color and Claude Code orange");
                using var split = new StripForm();
                split.Present([fullCodex, fullClaude], theme);
                split.Show();
                Pump(60);
                using var stripPixels = new Bitmap(split.Width, split.Height);
                using var stripGraphics = Graphics.FromImage(stripPixels);
                StripRenderer.Draw(stripGraphics, split.ClientSize, split.DeviceDpi / 96f, [fullCodex, fullClaude], theme, 0);
                Check(stripPixels.GetPixel(stripPixels.Width / 4, stripPixels.Height / 2).ToArgb() == theme.Accent(100).ToArgb() &&
                    stripPixels.GetPixel(stripPixels.Width * 3 / 4, stripPixels.Height / 2).ToArgb() == orange.ToArgb(),
                    "dual top strip uses the Codex allowance color and Claude Code orange");
                var middle = split.Height / 2;
                var codexColor = theme.Accent(codex.Primary!.Remaining).ToArgb();
                split.Present([codex, waiting], theme);
                StripRenderer.Draw(stripGraphics, split.ClientSize, split.DeviceDpi / 96f, [codex, waiting], theme, 0);
                var waitingTrack = stripPixels.GetPixel(stripPixels.Width * 3 / 4, middle);
                Check(stripPixels.GetPixel(middle, middle).ToArgb() == codexColor && waitingTrack.R > waitingTrack.B &&
                    waitingTrack.ToArgb() != orange.ToArgb(), "Claude Code has a warm empty track while the Codex reading keeps its color");
                split.Present([codex], theme);
                StripRenderer.Draw(stripGraphics, split.ClientSize, split.DeviceDpi / 96f, [codex], theme, 0);
                Check(stripPixels.GetPixel(middle, middle).ToArgb() == codexColor,
                    "a single-provider reading begins at the left edge of the top strip");
            }
            TestApplication(Check);

            void MovePointer(Point point)
            {
                pointer = point;
                if (!skipShellRegistration) Cursor.Position = point;
            }
            Console.WriteLine($"PASS: {count} UI checks"); return 0;
            void Check(bool condition, string message)
            { if (!condition) throw new Exception(message); count++; Console.WriteLine("PASS " + message); }
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally
        {
            Cursor.Position = savedPointer;
            System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
        }
    }

    private static ProviderView RetryingCodex()
    {
        var now = DateTimeOffset.UtcNow;
        return CodexUsageProvider.ToView(new UsageState(null, ConnectionStatus.Retrying, null), now,
            new RecoveryInfo("Codex did not answer the allowance request in time.", false, now.AddSeconds(15)));
    }

    private static void Pump(int milliseconds)
    { var timer = Stopwatch.StartNew(); while (timer.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(5); } }
    private static void Until(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(4)) throw new TimeoutException("Application state did not settle.");
            Pump(10);
        }
    }
    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(target)!;
    private static bool HasRoundedCorners(CardPopup popup)
    {
        var window = DesktopWindow.Handle(popup);
        var size = popup.Bounds.Size;
        using var graphics = Graphics.FromHwnd(window);
        using var region = new Region(new Rectangle(Point.Empty, size));
        var handle = region.GetHrgn(graphics);
        try
        {
            if (GetWindowRgn(window, handle) <= 1) return false;
            var frame = popup.Card.Frame;
            var radius = (frame.CornerRadius.TopLeft + frame.BorderThickness.Left / 2) * DesktopWindow.Scale(popup);
            // Sample inside the curve so the comparison allows for pixel rounding at the window edge.
            var row = (int)Math.Round(radius / 4);
            var verticalOffset = radius - row - .5;
            var expectedInset = radius - Math.Sqrt(radius * radius - verticalOffset * verticalOffset);
            int InsetAtRow(int y) => Enumerable.Range(0, size.Width / 2).FirstOrDefault(x => PtInRegion(handle, x, y), size.Width);
            return Math.Abs(InsetAtRow(row) - expectedInset) <= 2 &&
                Math.Abs(InsetAtRow(size.Height - 1 - row) - expectedInset) <= 2 &&
                !PtInRegion(handle, 0, 0) && !PtInRegion(handle, size.Width - 1, size.Height - 1) &&
                PtInRegion(handle, size.Width / 2, 0) && PtInRegion(handle, size.Width / 2, size.Height - 1);
        }
        finally { region.ReleaseHrgn(handle); }
    }
    private static bool IsAbove(IntPtr higher, IntPtr lower)
    {
        for (var window = GetWindow(higher, 2); window != IntPtr.Zero; window = GetWindow(window, 2))
            if (window == lower) return true;
        return false;
    }
    private static void TestApplication(Action<bool, string> check)
    {
        const string sample = "{\"rateLimits\":{\"primary\":{\"usedPercent\":62}}}";
        var initial = new Tests.FakeTransport(sample)
        {
            AfterLogin = "{\"method\":\"account/login/completed\",\"params\":{\"loginId\":\"test-login\",\"success\":true}}"
        };
        var failed = new Tests.FakeTransport(sample) { LoginResult = "null" };
        var transports = new Queue<Tests.FakeTransport>([initial, failed]);
        // Keep synthetic hover callbacks independent of Shell overflow-icon placement.
        var work = Screen.PrimaryScreen!.WorkingArea;
        var icon = new Rectangle(work.Left + 100, work.Bottom - 100, 24, 24);
        var fixture = Directory.CreateTempSubdirectory("usage-settings-ui-");
        var preferencesPath = Path.Combine(fixture.FullName, "preferences.json");
        var preferences = new UserPreferences(preferencesPath)
        {
            EnabledProviders = [CodexUsageProvider.ProviderId, ClaudeUsageProvider.ProviderId],
            LastUpdateCheckUtc = DateTimeOffset.UtcNow.AddMinutes(-5)
        };
        var claude = new ClaudeSetup(Path.Combine(fixture.FullName, "claude"), Path.Combine(fixture.FullName, "export"));
        claude.Install();
        var updateChecks = 0;
        var updateResult = new TaskCompletionSource<ReleaseUpdate?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var desktopForeground = false;
        using var context = new UsageApplicationContext(clientFactory: () => new CodexUsageClient(() => transports.Dequeue()), trayBounds: () => icon,
            preferences: preferences, claude: claude, checkForUpdate: (_, _) =>
            {
                updateChecks++;
                return updateResult.Task;
            }, desktopIsForeground: () => desktopForeground);
        var provider = (CodexUsageProvider)context.FindProvider(CodexUsageProvider.ProviderId)!;
        UsageState State() => Field<UsageState>(provider, "_state");
        var connect = Field<ToolStripMenuItem>(context, "_connect");
        try
        {
            var menu = Field<ContextMenuStrip>(context, "_menu");
            check(menu.Items.OfType<ToolStripMenuItem>().Any(item => item.Text == "Move top indicator…"),
                "tray menu offers position controls next to refresh");
            check(menu.Items.OfType<ToolStripMenuItem>().All(item => item.Text != "Top indicator position"),
                "tray menu omits the redundant position submenu");
            check(menu.Items.OfType<ToolStripLabel>().Any(item => item.Text == $"Version {AppVersion.Display(typeof(UsageApplicationContext).Assembly.GetName().Version)}"),
                "tray menu displays the installed version");
            Until(() => State().Status == ConnectionStatus.Ready && provider.View(DateTimeOffset.UtcNow).CanRefresh);
            var next = Field<RefreshSchedule>(provider, "_schedule").Next;
            check(provider.View(DateTimeOffset.UtcNow).NextRefreshAt == next, "Codex exposes its scheduled allowance refresh time to the card");
            var refresh = Field<ToolStripMenuItem>(context, "_refresh");
            var reads = initial.Methods.Count(method => method == "account/rateLimits/read");
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                refresh.PerformClick();
                Until(() => initial.Methods.Count(method => method == "account/rateLimits/read") >= reads + attempt &&
                    provider.View(DateTimeOffset.UtcNow).CanRefresh);
            }
            check(provider.View(DateTimeOffset.UtcNow).NextRefreshAt == next, "repeated Refresh now requests keep the displayed automatic deadline");
            initial.Push("{\"method\":\"account/rateLimits/updated\",\"params\":{\"rateLimits\":{\"primary\":{\"usedPercent\":80}}}}");
            Until(() => State().Snapshot?.Primary?.Remaining == 20);
            check(Field<RefreshSchedule>(provider, "_schedule").Next == next, "usage notification preserves the periodic full-read deadline");
            var tray = Field<TrayHost>(context, "_tray");
            Cursor.Position = new Point(icon.Left + icon.Width / 2, icon.Top + icon.Height / 2);
            SendMessage(tray.Handle, TrayHost.Callback, IntPtr.Zero, (IntPtr)((1 << 16) | 0x406));
            Pump(650);
            check(Field<CardPopup?>(context, "_popup") is null, "hovering over the tray leaves the native tooltip in control");
            SendMessage(tray.Handle, TrayHost.Callback, IntPtr.Zero, (IntPtr)((1 << 16) | 0x400));
            var popup = Field<CardPopup>(context, "_popup");
            check(popup.IsVisible && popup.Interactive, "clicking the tray opens the interactive card");
            var hideClaude = popup.Card.SecondCard.HideTool;
            ClickWpf(hideClaude);
            var saved = new UserPreferences(preferencesPath);
            saved.Load();
            check(!WpfText(popup.Card).Contains("Claude Code") && context.FindProvider(ClaudeUsageProvider.ProviderId) is not null &&
                saved.HiddenProviders.Contains(ClaudeUsageProvider.ProviderId) && File.Exists(claude.ScriptPath) && File.Exists(claude.SettingsPath),
                "Hide persists and removes the waiting provider from the card while preserving its setup");
            var trayCardBounds = popup.Bounds;
            ClickWpf(popup.Card.SettingsButton);
            var settings = Field<SettingsDialog>(context, "_settingsDialog");
            var showClaude = settings.ShowClaude;
            check(settings.IsVisible && !popup.IsVisible && showClaude.IsChecked == false &&
                settings.ConnectCodex.IsVisible && Equals(settings.ConnectCodex.Content, "Connect ChatGPT…"),
                "the popup opens Settings with the current tool visibility and tray actions");
            settings.UpdateTheme(AppTheme.Default, 1);
            Pump(40);
            var settingsBounds = DesktopWindow.Bounds(settings);
            var settingsWork = Screen.FromRectangle(trayCardBounds).WorkingArea;
            var settingsTop = settingsWork.Top + (int)Math.Round(8 * DesktopWindow.Scale(settings));
            var settingsLeft = Math.Clamp(trayCardBounds.Left + (trayCardBounds.Width - settingsBounds.Width) / 2,
                settingsWork.Left, settingsWork.Right - settingsBounds.Width);
            check(settingsBounds.Top == settingsTop && settingsBounds.Left == settingsLeft && settingsWork.Contains(settingsBounds),
                "Settings opens near the top of the usage card's monitor and stays inside its work area");
            check(settings.SettingsBody.ComputedVerticalScrollBarVisibility == System.Windows.Visibility.Collapsed,
                "Settings fits at standard text size on this display");
            ClickOption(settings.DarkTheme);
            ClickWpf(settings.IncreaseTextSize);
            saved.Load();
            var selectedTheme = Field<AppTheme>(context, "_theme");
            check(saved.DarkTheme && saved.TextSizePercent == 125 && (selectedTheme.Dark || selectedTheme.HighContrast) &&
                selectedTheme.TextScale == 1.25f && settings.TextSizeValue.Text == "125%" && settings.FontSize == 13 * 1.25,
                "appearance controls apply the theme and text size immediately and save both choices");
            ClickWpf(settings.DecreaseTextSize);
            ClickOption(settings.DarkTheme);
            check(settings.TextSizeValue.Text == "100%" && !settings.DecreaseTextSize.IsEnabled,
                "the text size returns to its minimum and cannot decrease further");
            settings.HeaderClose.Focus();
            settings.HeaderClose.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
            check(settings.CodexToggle.IsKeyboardFocused, "Tab moves from the Settings header to tool controls before the footer");
            var lastCheck = preferences.LastUpdateCheckUtc;
            ClickWpf(settings.CheckUpdates);
            ClickWpf(settings.CheckUpdates);
            Until(() => updateChecks > 0);
            check(updateChecks == 1 && !settings.CheckUpdates.IsEnabled && settings.UpdateStatus.Text == "Checking for updates…",
                "Check for updates runs immediately after a recent check and rejects duplicate requests");
            updateResult.SetResult(null);
            Until(() => settings.CheckUpdates.IsEnabled);
            check(settings.UpdateStatus.Text == "You’re up to date." && preferences.LastUpdateCheckUtc > lastCheck,
                "a successful manual check reports the result and stores the check time");
            lastCheck = preferences.LastUpdateCheckUtc;
            updateResult = new TaskCompletionSource<ReleaseUpdate?>(TaskCreationOptions.RunContinuationsAsynchronously);
            ClickWpf(settings.CheckUpdates);
            Until(() => updateChecks == 2);
            updateResult.SetException(new HttpRequestException("Test connection failure"));
            Until(() => settings.CheckUpdates.IsEnabled);
            check(updateChecks == 2 && settings.UpdateStatus.Text.Contains("Please try again") && preferences.LastUpdateCheckUtc == lastCheck,
                "a failed manual check reports the error and allows retry");
            updateResult = new TaskCompletionSource<ReleaseUpdate?>(TaskCreationOptions.RunContinuationsAsynchronously);
            ClickWpf(settings.CheckUpdates);
            Until(() => updateChecks == 3);
            var settingsHandle = DesktopWindow.Handle(settings);
            var declined = false;
            using (var dismissOffer = new System.Windows.Forms.Timer { Interval = 20 })
            {
                dismissOffer.Tick += (_, _) =>
                {
                    var prompt = GetLastActivePopup(settingsHandle);
                    if (prompt == settingsHandle || GetWindow(prompt, 4) != settingsHandle) return;
                    var no = GetDlgItem(prompt, 7);
                    if (no == IntPtr.Zero) return;
                    declined = PostMessage(prompt, 0x0111, (IntPtr)7, no);
                    if (declined) dismissOffer.Stop();
                };
                dismissOffer.Start();
                updateResult.SetResult(new ReleaseUpdate(new Version(99, 0, 0),
                    new Uri("https://github.com/pHorvat/AI-Usage-Overview/releases/tag/v99.0.0"), "AIUsageOverview-lite.exe",
                    new Uri("https://github.com/pHorvat/AI-Usage-Overview/releases/download/v99.0.0/AIUsageOverview-lite.exe"), new string('a', 64)));
                Until(() => settings.CheckUpdates.IsEnabled);
            }
            check(declined && settings.IsVisible && settings.UpdateStatus.Text == "Version 99.0.0 is available.",
                "an available update is offered in a prompt owned by Settings and declining leaves the app running");
            ClickOption(showClaude);
            check(showClaude.IsChecked == true && !preferences.HiddenProviders.Contains(ClaudeUsageProvider.ProviderId),
                "Settings restores visibility for a hidden provider");
            var ring = settings.Ring;
            ClickOption(ring);
            var trayRing = Field<ToolStripMenuItem>(context, "_ring");
            check(ring.IsChecked == true && trayRing.Checked && preferences.RingEnabled, "Settings applies the existing tray ring action");
            trayRing.PerformClick();
            check(ring.IsChecked == false && !preferences.RingEnabled, "tray changes update the open Settings dialog");
            var visibility = settings.StripVisible;
            var strip = Field<StripForm>(context, "_strip");
            var oldPosition = strip.Position;
            ClickWpf(settings.IncreaseStripWidth);
            saved.Load();
            var expectedWidth = StripPlacement.SizeFor(work.Width, 240, strip.DeviceDpi).Width;
            check(saved.StripWidth == 240 && settings.StripWidthValue.Text == "240 px" && strip.Width == expectedWidth &&
                strip.Position == oldPosition && strip.Location == StripPlacement.Place(work, expectedWidth, oldPosition),
                "strip width updates immediately, preserves placement, and saves the choice");
            ClickWpf(settings.DecreaseStripWidth);
            ClickWpf(settings.IncreaseHoverDelay);
            saved.Load();
            check(saved.StripHoverDelay == 900 && settings.HoverDelayValue.Text == "900 ms" && strip.HoverDelay == 900,
                "the hover delay updates the live strip and survives reloading preferences");
            var desktopOnly = Field<ToolStripMenuItem>(context, "_desktopOnly");
            desktopOnly.PerformClick();
            saved.Load();
            check(desktopOnly.Checked && saved.StripDesktopOnly && !strip.Visible,
                "the tray switch persists desktop-only mode and hides the strip over other windows");
            desktopForeground = true;
            Until(() => strip.Visible);
            desktopForeground = false;
            Until(() => !strip.Visible);
            desktopOnly.PerformClick();
            check(!desktopOnly.Checked && strip.Visible, "returning to always on top shows the strip above other windows");
            ClickOption(visibility);
            check(visibility.IsChecked == false && !strip.Visible, "Settings hides the same top indicator as the tray menu");
            ClickOption(visibility);
            check(visibility.IsChecked == true && strip.Visible, "Settings can show the top indicator again");
            var openedPosition = false;
            settings.Dispatcher.BeginInvoke(new Action(() =>
            {
                var position = Field<PositionDialog?>(context, "_positionDialog");
                openedPosition = position is not null && GetWindow(position.Handle, 4) == DesktopWindow.Handle(settings);
                position?.Close();
            }));
            ClickWpf(settings.MoveStrip);
            check(openedPosition && settings.IsVisible, "Settings opens the existing position dialog and returns to Settings");
            ClickWpf(settings.OpenDiagnostics);
            var diagnostics = Field<DiagnosticsDialog>(context, "_diagnosticsDialog");
            check(diagnostics.IsVisible && diagnostics.Owner == settings && diagnostics.ReportText.IsReadOnly,
                "Settings opens an owned window with a reviewable diagnostic report");
            ClickWpf(diagnostics.CheckClaude);
            check(diagnostics.ReportText.Text.Contains("No local report was found") &&
                !diagnostics.ReportText.Text.Contains(fixture.FullName), "Claude diagnostics explain the missing export without showing local paths");
            initial.ReadErrorsRemaining = 2;
            ClickWpf(diagnostics.TestCodex);
            Until(() => State().Status == ConnectionStatus.Retrying && diagnostics.TestCodex.IsEnabled);
            ClickWpf(diagnostics.TestCodex);
            Until(() => State().Status == ConnectionStatus.NeedsLogin && diagnostics.TestCodex.IsEnabled);
            check(diagnostics.ReportText.Text.Contains("Connect ChatGPT") && Field<LoginDialog?>(provider, "_login") is null,
                "Codex diagnostics report sign-in is needed without opening a sign-in dialog");
            ClickWpf(diagnostics.TestCodex);
            Until(() => State().Status == ConnectionStatus.Ready && diagnostics.TestCodex.IsEnabled);
            check(diagnostics.ReportText.Text.Contains("Updated"), "a successful Codex check updates the diagnostic report");
            diagnostics.Close();
            settings.Activate();
            PostMessage(DesktopWindow.Handle(settings), 0x100, (IntPtr)Keys.Escape, IntPtr.Zero);
            PostMessage(DesktopWindow.Handle(settings), 0x101, (IntPtr)Keys.Escape, IntPtr.Zero);
            Until(() => !settings.IsVisible);
            check(!settings.IsVisible, "Escape closes the modeless WPF Settings window");
            SendMessage(tray.Handle, TrayHost.Callback, IntPtr.Zero, (IntPtr)((1 << 16) | 0x400));
            check(WpfText(popup.Card).Contains("Claude Code"), "showing a hidden provider restores its card");
            popup.Dismiss();
            var capturedAtOpen = true;
            void RecordCapture(object sender, System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (popup.IsVisible) capturedAtOpen = strip.Capture;
            }
            popup.IsVisibleChanged += RecordCapture;
            var clickPoint = (IntPtr)((strip.Height / 2 << 16) | (strip.Width / 2));
            SendMessage(strip.Handle, 0x0201, (IntPtr)1, clickPoint);
            SendMessage(strip.Handle, 0x0202, IntPtr.Zero, clickPoint);
            var openedAfterMouseUp = !popup.IsVisible;
            Until(() => popup.IsVisible);
            popup.IsVisibleChanged -= RecordCapture;
            check(openedAfterMouseUp && !capturedAtOpen && popup.Interactive && popup.Bounds.Top == strip.Bottom,
                "the app opens the card below the strip after releasing mouse capture");
            ClickWpf(popup.Card.SettingsButton);
            var stripSettings = Field<SettingsDialog>(context, "_settingsDialog");
            check(stripSettings.IsVisible && DesktopWindow.Bounds(stripSettings).Top == strip.Bottom && !popup.IsVisible,
                "Settings opens just below the top indicator when reached from the strip");
            stripSettings.Close();
            initial.ReadErrorsRemaining = 1;
            Field<ToolStripMenuItem>(context, "_refresh").PerformClick();
            Until(() => State().Status == ConnectionStatus.Retrying);
            check(Field<LoginDialog?>(provider, "_login") is null && !initial.Disposed,
                "one authentication error retries without restarting Codex or opening sign-in");
            Field<ToolStripMenuItem>(context, "_refresh").PerformClick();
            Until(() => State().Status == ConnectionStatus.Ready);
            var readsBeforeLogin = initial.Methods.Count(method => method == "account/rateLimits/read");
            connect.PerformClick();
            Until(() => initial.Methods.Count(method => method == "account/rateLimits/read") > readsBeforeLogin && State().Status == ConnectionStatus.Ready);
            check(Field<LoginDialog?>(provider, "_login") is null, "immediate sign-in success closes the dialog and refreshes usage");
            check(!initial.Disposed, "sign-in reuses the existing Codex connection");
            initial.AfterLogin = null;
            initial.HangLogin = true;
            connect.PerformClick();
            Until(() => initial.Methods.Count(method => method == "account/login/start") >= 2);
            Field<LoginDialog>(provider, "_login").Close();
            Until(() => initial.Disposed && State().Status == ConnectionStatus.NeedsLogin);
            check(Field<LoginDialog?>(provider, "_login") is null, "closing during a sign-in request cancels it without reopening the dialog");
            connect.PerformClick();
            Until(() => State().Status == ConnectionStatus.LoginFailed);
            check(Field<LoginDialog>(provider, "_login").Visible, "a failed sign-in start leaves a visible retry dialog");
            SendMessage(Field<TrayHost>(context, "_tray").Handle, 0x0218, (IntPtr)0x12, IntPtr.Zero);
            check(State().Status == ConnectionStatus.LoginFailed, "resume preserves a failed sign-in until the user retries");
        }
        finally
        {
            var exit = context.ExitAsync(); Until(() => exit.IsCompleted); exit.GetAwaiter().GetResult();
            var timer = Stopwatch.StartNew(); context.Dispose();
            check(timer.Elapsed < TimeSpan.FromSeconds(2), "application disposal does not block the desktop thread");
            fixture.Delete(recursive: true);
        }
        check(failed.Disposed, "application shutdown disposes its connection");

        static void ClickOption(WpfCheckBox option)
        {
            option.IsChecked = option.IsChecked != true;
            ClickWpf(option);
        }
    }
    private static void ClickWpf(WpfButtonBase button) => button.RaiseEvent(new System.Windows.RoutedEventArgs(WpfButtonBase.ClickEvent));

    private static IEnumerable<DependencyObject> WpfChildren(DependencyObject root) =>
        System.Windows.LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()
            .SelectMany(child => new[] { child }.Concat(WpfChildren(child)));

    private static string WpfText(UsagePanel panel)
    {
        panel.UpdateLayout();
        return string.Join(" ", WpfChildren(panel).OfType<WpfTextBlock>().Where(text => text.IsVisible)
            .Select(text => new System.Windows.Documents.TextRange(text.ContentStart, text.ContentEnd).Text));
    }
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll", EntryPoint = "mouse_event")] private static extern void MouseEvent(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr window, IntPtr region);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(IntPtr region, int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr window, int id);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
}
