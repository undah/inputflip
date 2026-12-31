using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using InputFlip.Core.Monitors;
using InputFlip.Core.Settings;
using InputFlip.Native;
using InputFlip.ViewModels;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace InputFlip;

/// <summary>
/// The app window: a small window with its own taskbar button. It opens where you last put it (by default on a monitor
/// other than the main one) and is as tall as its content. Drag an edge and it keeps your size instead, scrolling when
/// the content doesn't fit. Closing it quits the app.
/// </summary>
public sealed partial class MainWindow : Window
{
    // The standard width, and the narrowest: room for the title, three header buttons and Windows' minimize, maximize
    // (always shown, greyed out) and close.
    private const double MinWidthDip = 380;
    private const double MinHeightDip = 160;
    private const double EdgeMarginDip = 24;

    private readonly AppController _controller;
    private readonly IntPtr _hwnd;
    private readonly OverlappedPresenter _presenter;
    private readonly DispatcherQueueTimer _savePlacementTimer;
    private bool _placed;
    // The size you dragged the window to. Null: the standard width, as tall as the content.
    private double? _chosenWidth, _chosenHeight;
    private readonly DragWatcher _dragWatcher;
    private bool _dragging;
    // Where you put the window and its size then. It moves away from there only while it's too tall to fit.
    private ScreenRect _home;
    // The last place and size this class gave it, to tell its own changes from yours.
    private RectInt32 _given;
    private double _givenWidthDip, _givenHeightDip, _givenScale;
    private bool _fitQueued, _shownBefore;
    private bool _closingForGood;

    public MainWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        _presenter = OverlappedPresenter.Create();
        _presenter.IsResizable = true;
        _presenter.IsMaximizable = false;
        _presenter.IsMinimizable = true;
        AppWindow.SetPresenter(_presenter);
        WindowChrome.SetUp(this, TitleArea, "InputFlip");

        AppWindow.Closing += (_, e) =>
        {
            if (_closingForGood) return;
            e.Cancel = true;
            _controller.OnWindowClosing();
        };
        AppWindow.Changed += OnAppWindowChanged;
        _dragWatcher = new DragWatcher(_hwnd, started: () => _dragging = true, ended: OnLetGo);
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) _controller.OnWindowActivated();
        };
        Root.Loaded += (_, _) =>
        {
            UpdateCaptionSpace();
            // Dragged to a display with other scaling (100% to 150%): the content keeps its size in DIPs,
            // so the window needs a new size in pixels.
            double lastScale = Root.XamlRoot.RasterizationScale;
            Root.XamlRoot.Changed += (_, _) =>
            {
                if (Math.Abs(Root.XamlRoot.RasterizationScale - lastScale) < 0.01) return;
                lastScale = Root.XamlRoot.RasterizationScale;
                UpdateCaptionSpace();
                FitToContent();
            };
        };
        ViewModel.PropertyChanged += OnViewModelChanged;
        PinButton.IsChecked = ViewModel.AlwaysOnTop;
        // Ctrl+, opens settings, as in many Windows apps. Not a KeyboardAccelerator: WinUI crashes on the comma key
        // (VK_OEM_COMMA has no VirtualKey name) when it builds the accelerator's tooltip text.
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(Root_KeyDown), handledEventsToo: true);

        _savePlacementTimer = DispatcherQueue.CreateTimer();
        _savePlacementTimer.Interval = TimeSpan.FromMilliseconds(600);
        _savePlacementTimer.IsRepeating = false;
        _savePlacementTimer.Tick += (_, _) => _controller.SaveWindowPlacement(new WindowPlacement
        {
            X = _home.Left,
            Y = _home.Top,
            Width = Rounded(_chosenWidth),
            Height = Rounded(_chosenHeight),
        });

        AppWindow.ResizeClient(new SizeInt32((int)Math.Round(MinWidthDip * WindowChrome.Scale(this)), (int)Math.Round(300 * WindowChrome.Scale(this))));
        // Until XAML can say (see FrameSize): the edges on both sides, and one at the bottom.
        int edges = AppWindow.Size.Width - AppWindow.ClientSize.Width;
        _frame = (edges, edges / 2);
    }

    public MainViewModel ViewModel => _controller.ViewModel;

    /// <summary>Shows the window, restoring it if minimized and bringing it to the front.</summary>
    public void ShowWindow(bool alwaysOnTop, WindowPlacement? savedPosition)
    {
        _presenter.IsAlwaysOnTop = alwaysOnTop;
        if (!_placed)
        {
            _chosenWidth = savedPosition?.Width;
            _chosenHeight = savedPosition?.Height;
            if (savedPosition is not null && IsOnScreen(savedPosition.X, savedPosition.Y))
                AppWindow.Move(new PointInt32(savedPosition.X, savedPosition.Y));
            else
                MoveToSideMonitor();
            RememberHome();
            _placed = true;
            FitToContent();
        }

        if (_presenter.State == OverlappedPresenterState.Minimized) _presenter.Restore();
        AppWindow.Show(true);
        Activate();
        Win32.SetForegroundWindow(_hwnd);
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            UpdateCaptionSpace();
            FitToContent();
            if (!_shownBefore) MoveInside();
            _shownBefore = true;
        });
    }

    public void SetAlwaysOnTop(bool alwaysOnTop) => _presenter.IsAlwaysOnTop = alwaysOnTop;

    /// <summary>Hides the window; the tray icon brings it back ("close to the tray").</summary>
    public void HideWindow() => AppWindow.Hide();

    public void CloseForGood()
    {
        _closingForGood = true;
        Close();
    }

    /// <summary>The display the window is on, for opening other windows next to it.</summary>
    public DisplayArea Display => DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);

    /// <summary>Where the window is on screen in physical pixels, or null when it's minimized or hidden.</summary>
    public ScreenRect? ScreenBounds
    {
        get
        {
            if (!AppWindow.IsVisible || _presenter.State == OverlappedPresenterState.Minimized) return null;
            var p = AppWindow.Position;
            var s = AppWindow.Size;
            return new ScreenRect(p.X, p.Y, p.X + s.Width, p.Y + s.Height);
        }
    }

    /// <summary>
    /// Has Narrator read a message without showing it, for news the window already shows another way (the highlight
    /// moving to the new input).
    /// </summary>
    public void Announce(string text)
    {
        try
        {
            var peer = FrameworkElementAutomationPeer.FromElement(SettingsButton) ?? FrameworkElementAutomationPeer.CreatePeerForElement(SettingsButton);
            peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "InputFlipSwitch");
        }
        catch (Exception ex)
        {
            InputFlip.Core.Log.Warn($"Announcing \"{text}\" failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Sizes the window to its content (or to the size you dragged it to), moving it up only when it would otherwise run
    /// off the bottom of the screen. Runs by itself when the content changes height.
    /// </summary>
    public void FitToContent()
    {
        if (!_placed || SizingByHand || _presenter.State == OverlappedPresenterState.Minimized) return;
        // Being dragged by the title bar: wherever it is right now, not where it came from.
        if (_dragging) RememberHome();
        double scale = WindowChrome.Scale(this);
        var work = Display.WorkArea;
        double width = WindowFit.Width(_chosenWidth, MinWidthDip, work.Width / scale - 2 * EdgeMarginDip);
        double height = WindowFit.Height(_chosenHeight, ContentHeight(width), MinHeightDip, work.Height / scale - 2 * EdgeMarginDip);
        Resize(width, height, scale, work);
    }

    /// <summary>What the header, everything in the scroller and the footer need together at this width.</summary>
    private double ContentHeight(double widthDip)
    {
        Root.UpdateLayout();
        Root.Measure(new Size(widthDip, double.PositiveInfinity));
        double height = Math.Ceiling(Root.DesiredSize.Height);
        // That measured the scroller without a limit; have it measured again for the window it's really in.
        Root.InvalidateMeasure();
        return height;
    }

    private void Resize(double widthDip, double heightDip, double scale, RectInt32 work)
    {
        var (extraW, extraH) = FrameSize(scale);
        int width = (int)Math.Round(widthDip * scale) + extraW, height = (int)Math.Round(heightDip * scale) + extraH;
        var (x, y) = WindowFit.Place(_home, width, height, WithFrame(work, extraW), allOfIt: ViewModel.Monitors.Any(m => m.LevelsOpen));

        _presenter.PreferredMinimumWidth = (int)Math.Round(MinWidthDip * scale) + extraW;
        _presenter.PreferredMinimumHeight = (int)Math.Round(MinHeightDip * scale) + extraH;
        (_givenWidthDip, _givenHeightDip, _givenScale) = (widthDip, heightDip, scale);
        _given = new RectInt32(x, y, width, height);
        if (AppWindow.Position is var p && AppWindow.Size is var s && p.X == x && p.Y == y && s.Width == width && s.Height == height) return;
        AppWindow.MoveAndResize(_given);
    }

    /// <summary>
    /// How much bigger the window is than what XAML gets: the invisible edges you drag. Our content runs under the title
    /// bar, so AppWindow's client area is no help (it leaves out a system title bar we don't show).
    /// </summary>
    private (int Width, int Height) FrameSize(double scale)
    {
        if (Root.XamlRoot?.Size is not { Width: > 0, Height: > 0 } area) return _frame;
        var outer = AppWindow.Size;
        int w = outer.Width - (int)Math.Round(area.Width * scale), h = outer.Height - (int)Math.Round(area.Height * scale);
        // Right after a resize XAML can still report the old size; the edges never take more than a few dozen pixels.
        if (w >= 0 && h >= 0 && w <= 40 * scale && h <= 40 * scale) _frame = (w, h);
        return _frame;
    }

    private (int Width, int Height) _frame;

    /// <summary>
    /// The invisible edges may hang off the screen: the part you see, with its 1 pixel outline, is what has to fit.
    /// </summary>
    private static ScreenRect WithFrame(RectInt32 work, int extraW)
    {
        int edge = Math.Max(0, extraW / 2 - 1);
        return new(work.X - edge, work.Y, work.X + work.Width + edge, work.Y + work.Height + edge);
    }

    private void RememberHome()
    {
        var p = AppWindow.Position;
        var s = AppWindow.Size;
        _home = new ScreenRect(p.X, p.Y, p.X + s.Width, p.Y + s.Height);
        _given = new RectInt32(p.X, p.Y, s.Width, s.Height);
    }

    /// <summary>When it opens: the whole window on the screen, also if it was taller or on a bigger screen last time.</summary>
    private void MoveInside()
    {
        var (extraW, _) = FrameSize(WindowChrome.Scale(this));
        var s = AppWindow.Size;
        var p = AppWindow.Position;
        var (x, y) = WindowFit.Inside(p.X, p.Y, s.Width, s.Height, WithFrame(Display.WorkArea, extraW));
        if (x != p.X || y != p.Y) AppWindow.Move(new PointInt32(x, y));
        RememberHome();
    }

    /// <summary>
    /// An edge is being dragged, so the size is yours now. Not while the title bar is: then the window may still have to
    /// fit its content, on a display with other scaling.
    /// </summary>
    private bool SizingByHand => _dragging && Math.Abs(WindowChrome.Scale(this) - _givenScale) < 0.01
        && (AppWindow.Size.Width != _given.Width || AppWindow.Size.Height != _given.Height);

    /// <summary>You moved the window or dragged an edge, and let go.</summary>
    private void OnLetGo()
    {
        _dragging = false;
        if (_placed) TakeOver();
    }

    /// <summary>The window has a place or size this class didn't give it: keep that from now on.</summary>
    private void TakeOver()
    {
        double scale = WindowChrome.Scale(this);
        var (extraW, extraH) = FrameSize(scale);
        double width = (AppWindow.Size.Width - extraW) / scale, height = (AppWindow.Size.Height - extraH) / scale;
        if (Math.Abs(width - _givenWidthDip) > 2) _chosenWidth = WindowFit.ChosenWidth(width, MinWidthDip);
        if (Math.Abs(height - _givenHeightDip) > 2) _chosenHeight = WindowFit.ChosenHeight(height, ContentHeight(width));
        RememberHome();
        FitToContent();
        SavePlacementSoon();
    }

    private void SavePlacementSoon()
    {
        _savePlacementTimer.Stop();
        _savePlacementTimer.Start();
    }

    private static int? Rounded(double? dip) => dip is { } d ? (int)Math.Round(d) : null;

    /// <summary>Tiles, scenes or a brightness panel came or went: make room, or give it back.</summary>
    private void Body_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitQueued || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) < 0.5) return;
        _fitQueued = true;
        // Not from inside the layout pass that raised this.
        DispatcherQueue.TryEnqueue(() =>
        {
            _fitQueued = false;
            FitToContent();
        });
    }

    private void LevelsPanel_Loaded(object sender, RoutedEventArgs e)
    {
        // Once the window had its chance to grow: scroll the sliders into view if they still don't fit.
        if (sender is FrameworkElement panel) DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => panel.StartBringIntoView());
    }

    /// <summary>
    /// First launch: put the window on a monitor other than the main one, top right, so it stays visible
    /// while the main monitor shows another device.
    /// </summary>
    private void MoveToSideMonitor()
    {
        var primary = DisplayArea.Primary;
        DisplayArea target = primary;
        var all = DisplayArea.FindAll();
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].DisplayId.Value != primary.DisplayId.Value)
            {
                target = all[i];
                break;
            }
        }

        var work = target.WorkArea;
        int margin = (int)Math.Round(EdgeMarginDip * WindowChrome.Scale(this));
        var size = AppWindow.Size;
        AppWindow.Move(new PointInt32(work.X + work.Width - size.Width - margin, work.Y + margin));
    }

    private static bool IsOnScreen(int x, int y) =>
        DisplayArea.GetFromPoint(new PointInt32(x + 40, y + 20), DisplayAreaFallback.None) is not null;

    private void UpdateCaptionSpace()
    {
        double inset = AppWindow.TitleBar.RightInset / WindowChrome.Scale(this);
        if (inset > 0) CaptionSpace.Width = new GridLength(inset);
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if ((args.DidPositionChange || args.DidSizeChange) && _placed && !_dragging && sender.IsVisible
            && _presenter.State == OverlappedPresenterState.Restored)
        {
            // Not dragged and not from FitToContent: Win+Shift+arrow, a display that went away, a window manager.
            bool moved = sender.Position.X != _given.X || sender.Position.Y != _given.Y;
            // (On its way to the taskbar it can report a tiny size before it says it's minimized.)
            bool resized = (sender.Size.Width != _given.Width || sender.Size.Height != _given.Height)
                && sender.Size.Width >= _presenter.PreferredMinimumWidth && sender.Size.Height >= _presenter.PreferredMinimumHeight;
            if (resized && Math.Abs(WindowChrome.Scale(this) - _givenScale) < 0.01)
            {
                TakeOver();
            }
            else if (moved)
            {
                RememberHome();
                SavePlacementSoon();
            }
        }
        if (args.DidPositionChange)
        {
            // Moving to a monitor with different scaling changes the caption button width and the window's size in pixels.
            UpdateCaptionSpace();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.AlwaysOnTop))
        {
            PinButton.IsChecked = ViewModel.AlwaysOnTop;
        }
        else if (e.PropertyName == nameof(MainViewModel.Status) && ViewModel.HasStatus)
        {
            // Narrator reads status changes ("switched to PS5") without moving focus.
            DispatcherQueue.TryEnqueue(() =>
                FrameworkElementAutomationPeer.FromElement(StatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged));
        }
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        const Windows.System.VirtualKey Comma = (Windows.System.VirtualKey)0xBC;
        if (e.Key != Comma) return;
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
        if (!ctrl.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
        e.Handled = true;
        _controller.OpenSettings(null);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _ = _controller.RefreshAsync(enumerate: true);
        _ = _controller.CheckForUpdatesAsync(quiet: true);
    }

    private void Update_Click(object sender, RoutedEventArgs e) => _ = _controller.InstallUpdateAsync();

    private void AlwaysOnTop_Click(object sender, RoutedEventArgs e) =>
        _controller.SetAlwaysOnTop(PinButton.IsChecked == true);

    private void Settings_Click(object sender, RoutedEventArgs e) => _controller.OpenSettings(null);

    private void ShowHidden_Click(object sender, RoutedEventArgs e) => _controller.ToggleShowHidden();

    private void RenameBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        }
    }

    private void RenameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: InputViewModel input } box) return;
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            input.CommitRename(box.Text);
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            input.CancelRename();
            e.Handled = true;
        }
    }

    private void RenameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: InputViewModel input } box) input.CommitRename(box.Text);
    }
}
