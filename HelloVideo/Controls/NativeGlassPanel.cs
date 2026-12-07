using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Metadata;
using Avalonia.Rendering;
using Avalonia.VisualTree;
using Avalonia.Threading;
using HelloVideo.Infrastructure;

namespace HelloVideo.Controls;

// A blur effect must belong to a small native window directly above the video.
// Applying acrylic to a control inside VLC's full-size transparent overlay only
// draws tint/noise; it cannot blur a different native video surface.
public sealed class NativeGlassPanel : Control
{
    public static readonly StyledProperty<Control?> ContentProperty =
        AvaloniaProperty.Register<NativeGlassPanel, Control?>(nameof(Content));
    public static readonly StyledProperty<Thickness> PaddingProperty =
        AvaloniaProperty.Register<NativeGlassPanel, Thickness>(nameof(Padding));
    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<NativeGlassPanel, double>(nameof(CornerRadius), 10);

    public static readonly StyledProperty<bool> UseBlurProperty =
        AvaloniaProperty.Register<NativeGlassPanel, bool>(nameof(UseBlur), true);
    public bool UseBlur { get => GetValue(UseBlurProperty); set => SetValue(UseBlurProperty, value); }

    [Content]
    public Control? Content { get => GetValue(ContentProperty); set => SetValue(ContentProperty, value); }
    public Thickness Padding { get => GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }
    public double CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }

    public event Action<string[]>? FilesDropped;
    public event EventHandler<KeyEventArgs>? KeyInput;
    public event EventHandler<PointerWheelEventArgs>? WheelInput;
    public event Action? Activity;
    public event Action? Shown;
    public event Action? StackingChanged;
    public event EventHandler<PointerEventArgs>? PointerLeft;
    public event EventHandler<PointerEventArgs>? PointerMovedInput;
    public event EventHandler<PointerPressedEventArgs>? PressInput;
    public event EventHandler<PointerReleasedEventArgs>? ReleaseInput;
    public event Action? CaptureLostInput;
    internal Window? SurfaceWindow => _surface;
    internal ContentControl? SurfaceContent => _presenter;
    internal bool HasPointerCapture => _surface is not null && _lastPointer?.Captured is Visual captured &&
        ReferenceEquals(TopLevel.GetTopLevel(captured), _surface);

    private Window? _owner;
    private Window? _surface;
    private ContentControl? _presenter;
    private Size _clippedSize;
    private double _clippedScaling;
    private double _clippedRadius = -1;
    private bool _syncQueued;
    private bool _createQueued;
    private bool _shuttingDown;
    private IPointer? _lastPointer;
    private Task _surfaceRetirement = Task.CompletedTask;
    internal Task SurfaceRetirement => _surfaceRetirement;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _shuttingDown = false;
        _owner = TopLevel.GetTopLevel(this) as Window;
        if (_owner is null) return;
        _owner.LayoutUpdated += OwnerLayoutUpdated;
        _owner.PositionChanged += OwnerPositionChanged;
        _owner.PropertyChanged += OwnerPropertyChanged;
        _owner.Closed += OwnerClosed;
        RefreshSurface();
    }

    private void CreateSurface()
    {
        _presenter = new ContentControl
        {
            Content = Content, Padding = Padding, DataContext = DataContext,
            CornerRadius = new CornerRadius(CornerRadius),
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch
        };
        RenderOptions.SetTextRenderingMode(_presenter, TextRenderingMode.Antialias);
        _presenter.Classes.Add(UseBlur ? "glassPanel" : "cinemaPanel");
        _surface = new Window
        {
            Title = $"HelloVideo — {Name}", Content = _presenter,
            Background = Brushes.Transparent,
            TransparencyLevelHint = UseBlur ? [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent] : [WindowTransparencyLevel.Transparent],
            CanResize = false, ShowInTaskbar = false, ShowActivated = false,
            SystemDecorations = SystemDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual,
            SizeToContent = SizeToContent.Manual,
            MinWidth = 0, MinHeight = 0
        };
        // The compositor fallback remains readable on systems without blur.
        _surface.Bind(TopLevel.TransparencyBackgroundFallbackProperty,
            this.GetResourceObservable("WindowBrush"));
        FileDropTarget.Attach(_presenter, paths => FilesDropped?.Invoke(paths), () => Activity?.Invoke());
        _surface.AddHandler(KeyDownEvent, (sender, args) => { if (!_shuttingDown && ReferenceEquals(sender, _surface)) KeyInput?.Invoke(this, args); }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _surface.AddHandler(PointerWheelChangedEvent, (sender, args) => { if (!_shuttingDown && ReferenceEquals(sender, _surface)) WheelInput?.Invoke(this, args); }, RoutingStrategies.Tunnel);
        _surface.AddHandler(PointerMovedEvent, SurfaceMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _surface.AddHandler(PointerPressedEvent, SurfacePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _surface.AddHandler(PointerReleasedEvent, SurfaceReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        _surface.PointerExited += SurfaceExited;
        _surface.PointerCaptureLost += (sender, _) => { if (AcceptInput(sender)) CaptureLostInput?.Invoke(); };
        _surface.Activated += (sender, _) => { if (AcceptInput(sender)) StackingChanged?.Invoke(); };
        _surface.Closing += SurfaceClosing;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CloseSurface();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == UseBlurProperty)
        {
            // Recreate the native compositor surface as well as its material.
            // A transparent brush alone cannot disable an acrylic window.
            DisposeNativeSurface();
            RefreshSurface();
        }
        if (change.Property == DataContextProperty && _presenter is not null)
            _presenter.DataContext = DataContext;
        if (change.Property == PaddingProperty && _presenter is not null) _presenter.Padding = Padding;
        if (change.Property == CornerRadiusProperty && _presenter is not null)
            _presenter.CornerRadius = new CornerRadius(CornerRadius);
        if (change.Property == ContentProperty && _presenter is not null) _presenter.Content = Content;
        if (change.Property == BoundsProperty || change.Property == OpacityProperty ||
            change.Property == IsVisibleProperty || change.Property == IsHitTestVisibleProperty ||
            change.Property == CornerRadiusProperty)
        {
            SyncSurface();
            // Visibility and Auto-column layout are not necessarily committed
            // inside the property callback. Retry after the layout has settled.
            RefreshSurface();
        }
    }

    private bool AcceptInput(object? sender) => !_shuttingDown && ReferenceEquals(sender, _surface);
    private void SurfaceMoved(object? sender, PointerEventArgs e) { if (AcceptInput(sender)) { _lastPointer = e.Pointer; PointerMovedInput?.Invoke(this, e); } }
    private void SurfacePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!AcceptInput(sender)) return;
        _lastPointer = e.Pointer;
        // Buttons handle the bubbling press, so reset idle before child dispatch.
        Activity?.Invoke();
        PressInput?.Invoke(this, e);
    }
    private void SurfaceReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (AcceptInput(sender)) { Activity?.Invoke(); ReleaseInput?.Invoke(this, e); }
    }
    private void SurfaceExited(object? sender, PointerEventArgs e) { if (AcceptInput(sender)) PointerLeft?.Invoke(this, e); }

    internal void BeginShutdown()
    {
        _shuttingDown = true;
        if (_presenter is not null) _presenter.IsEnabled = false;
        if (_lastPointer?.Captured is Visual captured && ReferenceEquals(TopLevel.GetTopLevel(captured), _surface))
            _lastPointer.Capture(null);
    }

    private void SurfaceClosing(object? sender, WindowClosingEventArgs e)
    {
        // Alt+F4 while a panel has focus closes the player, not just its controls.
        if (e.CloseReason == WindowCloseReason.OwnerWindowClosing) return;
        e.Cancel = true;
        var root = _owner;
        while (root?.Owner is Window parent) root = parent;
        Dispatcher.UIThread.Post(() => root?.Close());
    }
    private void OwnerLayoutUpdated(object? sender, EventArgs e) => SyncSurface();
    private void OwnerPositionChanged(object? sender, PixelPointEventArgs e) => SyncSurface();
    private void OwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        SyncSurface();
        if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty)
            RefreshSurface();
    }
    private void OwnerClosed(object? sender, EventArgs e) => CloseSurface();

    internal void RefreshSurface()
    {
        if (_shuttingDown || _syncQueued) return;
        _syncQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _syncQueued = false;
            SyncSurface();
        }, DispatcherPriority.Loaded);
    }

    private void SyncSurface()
    {
        if (_shuttingDown || _owner is null) return;
        var visible = IsEffectivelyVisible && IsHitTestVisible && Opacity > 0.01 &&
            _owner.IsVisible && _owner.WindowState != WindowState.Minimized &&
            Bounds.Width > 0 && Bounds.Height > 0;
        if (!visible)
        {
            HideSurface();
            return;
        }
        // An ancestor can already be detached while this child still holds its
        // old VisualRoot and receives an owner notification. PointToScreen on
        // the child dereferences a nullable transform in that transient state.
        // Resolve the client point explicitly and wait for the next layout if
        // the panel is no longer connected to this owner.
        if (!ReferenceEquals(TopLevel.GetTopLevel(this), _owner) ||
            this.TranslatePoint(default, _owner) is not { } clientPoint)
        {
            HideSurface();
            return;
        }
        if (_surface is null)
        {
            QueueCreateSurface();
            return;
        }
        var position = ((IRenderRoot)_owner).PointToScreen(clientPoint);
        if (_surface.Position != position) _surface.Position = position;
        if (_surface.Width != Bounds.Width) _surface.Width = Bounds.Width;
        if (_surface.Height != Bounds.Height) _surface.Height = Bounds.Height;
        _surface.Opacity = Opacity;
        var root = _owner;
        while (root.Owner is Window parent) root = parent;
        _surface.Topmost = root.Topmost;
        if (!_surface.IsVisible)
        {
            if (_presenter is not null) _presenter.Content = Content;
            _surface.Show(_owner);
            Shown?.Invoke();
            _presenter?.InvalidateMeasure();
            _presenter?.InvalidateVisual();
            _surface.InvalidateVisual();
        }
        if (_clippedSize != Bounds.Size || _clippedScaling != _surface.RenderScaling || _clippedRadius != CornerRadius)
        {
            NativePanelCorners.Apply(_surface, CornerRadius);
            _clippedSize = Bounds.Size;
            _clippedScaling = _surface.RenderScaling;
            _clippedRadius = CornerRadius;
        }
    }

    private void HideSurface()
    {
        // Dispose the transparent native renderer on hide. Reusing a hidden
        // acrylic window can leave a blank, noninteractive panel on Windows.
        DisposeNativeSurface();
    }

    private void QueueCreateSurface()
    {
        if (_createQueued) return;
        _createQueued = true;
        var owner = _owner;
        // Content must finish detaching from the old layout manager first.
        Dispatcher.UIThread.Post(() =>
        {
            _createQueued = false;
            if (_shuttingDown || _owner != owner || _owner is null || _surface is not null ||
                !IsEffectivelyVisible || !IsHitTestVisible || Opacity <= 0.01 ||
                !_owner.IsVisible || _owner.WindowState == WindowState.Minimized ||
                !ReferenceEquals(TopLevel.GetTopLevel(this), _owner) ||
                this.TranslatePoint(default, _owner) is null) return;
            CreateSurface();
            SyncSurface();
        }, DispatcherPriority.Background);
    }

    internal void CloseSurface()
    {
        if (_owner is not null)
        {
            _owner.LayoutUpdated -= OwnerLayoutUpdated;
            _owner.PositionChanged -= OwnerPositionChanged;
            _owner.PropertyChanged -= OwnerPropertyChanged;
            _owner.Closed -= OwnerClosed;
        }
        _owner = null;
        DisposeNativeSurface();
    }

    private void DisposeNativeSurface()
    {
        if (HasPointerCapture) CaptureLostInput?.Invoke();
        var surface = _surface;
        var presenter = _presenter;
        _surface = null;
        _presenter = null;
        _clippedSize = default;
        _clippedScaling = 0;
        _clippedRadius = -1;
        if (surface is not null)
        {
            // Stop forwarding input from a retired surface before destroying it.
            // Defer destruction until the current pointer/key dispatch returns.
            surface.RemoveHandler(PointerMovedEvent, SurfaceMoved);
            surface.RemoveHandler(PointerPressedEvent, SurfacePressed);
            surface.RemoveHandler(PointerReleasedEvent, SurfaceReleased);
            surface.PointerExited -= SurfaceExited;
            surface.Closing -= SurfaceClosing;
            if (surface.IsVisible) surface.Hide();
            var retired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _surfaceRetirement = _surfaceRetirement.IsCompleted ? retired.Task : Task.WhenAll(_surfaceRetirement, retired.Task);
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    if (_lastPointer?.Captured is Visual captured && ReferenceEquals(TopLevel.GetTopLevel(captured), surface))
                        _lastPointer.Capture(null);
                    if (presenter is not null) presenter.Content = null;
                    surface.Content = null;
                    if (surface.PlatformImpl is not null) surface.Close();
                    retired.TrySetResult();
                }
                catch (Exception ex) { retired.TrySetException(ex); }
            }, DispatcherPriority.Background);
        }
    }
}
