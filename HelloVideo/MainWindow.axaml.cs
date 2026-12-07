using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Rendering;
using Avalonia.Media;
using HelloVideo.Infrastructure;
using HelloVideo.Controls;
using HelloVideo.Models;
using HelloVideo.ViewModels;
using LibVLCSharp.Shared;
using System.Diagnostics;
using LibVLCSharp.Avalonia;

namespace HelloVideo;

public partial class MainWindow : Window
{
    private static readonly Cursor HiddenPointer = new(StandardCursorType.None);
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".3g2", ".3gp", ".asf", ".avi", ".divx", ".flv", ".m2ts", ".m4v",
        ".mkv", ".mov", ".mp4", ".mpeg", ".mpg", ".mts", ".ogm", ".ogv",
        ".rm", ".rmvb", ".ts", ".vob", ".webm", ".wmv"
    };

    private readonly PlayerViewModel _viewModel = new();
    private readonly PlayerPreferences _preferences = new();
    private readonly PlaybackHistory _playbackHistory = new();
    private Task _historyWrite = Task.CompletedTask;
    private MediaFileStamp? _currentFileStamp;
    private long? _pendingResumeMs;
    private TimeSpan _nextHistoryCapture;
    private Task _preferencesWrite = Task.CompletedTask;
    private bool _instancePolicyDirty;
    private bool _syncingInstancePolicy;
    private int _preferencesGeneration;
    private WindowState _beforeMinimize = WindowState.Normal;
    private WindowPlacement? _windowPlacement;
    private bool _trackWindowPlacement;
    private bool _placementCaptureQueued;
    private Task _associationOperation = Task.CompletedTask;
    private IFileAssociationBackend? _associationBackend;
    private readonly IReadOnlyList<FileFormatOption> _associationFormats = FileAssociations.CreateFormats();
    private bool _videoFitPending = true;
    private readonly DispatcherTimer _positionTimer;
    private readonly DispatcherTimer _idleTimer;
    private readonly DispatcherTimer _resizeDebounceTimer;
    private readonly DispatcherTimer _seekTimer;
    private readonly SeekRequestBuffer _seekRequests = new();
    private readonly Stopwatch _seekClock = Stopwatch.StartNew();
    private double? _requestedPosition;
    private TimeSpan _requestedPositionAt;
    private bool _updatingProgress;

    private Task<PlaybackEngine>? _initializationTask;
    private bool _engineBindingStarted;
    private PlaybackEngine? _engine;
    private MediaPlayer? _mediaPlayer;
    private LocalPlaybackMedia? _currentMedia;
    private VideoView? _videoView;
    private TopLevel? _videoKeyboardRoot;
    private Task? _surfaceCreationTask;
    private Task _returnHomeTask = Task.CompletedTask;
    private int _mediaRequest;
    internal bool HasVideoSurface => _videoView is not null;
    private bool _isSeeking;
    private bool _isAdjustingVolume;
    private bool _isLoaded;
    private bool _isFullscreen;
    private readonly ResizePlaybackState _playbackState = new();
    private PlaylistItem? _pendingItem;
    private bool _isClosing;
    private bool _allowClose;
    private Task _shutdownTask = Task.CompletedTask;
    internal Task ShutdownTask => _shutdownTask;
    internal bool NativeResourcesReleased { get; private set; }
    private WindowState _windowStateBeforeFullscreen = WindowState.Normal;
    private double _lastAudibleVolume = 80;
    private PixelPoint? _lastPointerScreenPosition;
    private PixelPoint? _resizePointerScreenPosition;
    private bool _pointerOverInteractiveControl;
    private bool _topmostSyncQueued;
    private PixelPoint? _windowDragStart;
    private PixelPoint _windowDragOrigin;
    private IPointer? _windowDragPointer;
    private readonly DispatcherTimer _volumeHudTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private SettingsWindow? _settingsWindow;
    private PixelPoint? _settingsPosition;
    internal SettingsWindow? SettingsWindow => _settingsWindow;

    public MainWindow() : this(initializePlaybackEngine: true) { }

    // UI-only tests can exercise native panel lifecycles without opening an
    // audio device in a headless dispatcher. Production uses the public ctor.
    internal MainWindow(bool initializePlaybackEngine)
    {
        if (initializePlaybackEngine) _initializationTask = PlaybackEngine.WarmUp();
        var preferences = _preferences.Load();
        ApplyTheme(preferences.ThemeMode);
        InitializeComponent();
        RenderOptions.SetTextRenderingMode(EmptyState, TextRenderingMode.Antialias);
        if (preferences.WindowPlacement is { } savedPlacement)
        {
            _windowPlacement = savedPlacement.FitToScreens(Screens.All
                .Select(screen => new DisplayWorkArea(screen.WorkingArea, screen.Scaling, screen.IsPrimary)).ToArray());
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = _windowPlacement.Width;
            Height = _windowPlacement.Height;
            Position = new PixelPoint(_windowPlacement.X, _windowPlacement.Y);
            if (_windowPlacement.Maximized) WindowState = WindowState.Maximized;
        }
        Opened += (_, _) => { _trackWindowPlacement = true; CaptureWindowPlacement(); QueuePlacementCapture(); };
        PositionChanged += (_, _) => { QueuePlacementCapture(); QueueNativeTopmost(); };
        Activated += (_, _) => QueueNativeTopmost();
        _viewModel.UseCompactControls = preferences.CompactControls;
        _viewModel.UseFrostedBackground = preferences.FrostedBackground;
        _viewModel.ThemeMode = preferences.ThemeMode;
        _viewModel.UseFillWindow = preferences.FillWindow;
        _viewModel.RememberPlaybackProgress = preferences.RememberPlaybackProgress;
        _viewModel.AllowMultipleInstances = preferences.AllowMultipleInstances;
        _viewModel.Volume = preferences.Volume;
        _lastAudibleVolume = preferences.LastAudibleVolume;
        DataContext = _viewModel;

        _positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _positionTimer.Tick += PositionTimer_OnTick;

        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _idleTimer.Tick += IdleTimer_OnTick;

        _resizeDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _resizeDebounceTimer.Tick += ResizeDebounceTimer_OnTick;

        _seekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _seekTimer.Tick += (_, _) => FlushSeekRequest();

        AddHandler(KeyDownEvent, GlobalKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        // VideoView.Content lives in a separate native overlay window.
        VideoOverlay.AddHandler(KeyDownEvent, GlobalKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        VideoOverlay.AttachedToVisualTree += (_, _) => BindVideoKeyboardRoot();
        VideoOverlay.DetachedFromVisualTree += (_, _) => UnbindVideoKeyboardRoot();
        foreach (var target in new InputElement[] { this, VideoOverlay })
        {
            target.AddHandler(PointerReleasedEvent, WindowDrag_OnPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            target.PointerCaptureLost += (_, _) => EndWindowDrag();
            target.AddHandler(PointerMovedEvent, Resize_OnPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            target.AddHandler(PointerPressedEvent, Resize_OnPointerPressed, RoutingStrategies.Tunnel);
        }
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty && args.GetNewValue<WindowState>() == WindowState.Minimized &&
                args.GetOldValue<WindowState>() != WindowState.Minimized) _beforeMinimize = args.GetOldValue<WindowState>();
            if (args.Property == WindowStateProperty || args.Property == CanResizeProperty)
                ApplyPointerCursor();
            if (args.Property == WindowStateProperty) QueuePlacementCapture();
            if (args.Property == TopmostProperty)
            {
                _viewModel.IsPinned = Topmost;
                if (_settingsWindow is { } settings) settings.Topmost = Topmost;
                SyncOverlayMode();
            }
        };
        ScalingChanged += (_, _) => UpdateChromeLayout();
        var contextMenu = VideoOverlay.ContextMenu!;
        contextMenu.Cursor = Cursor.Default;
        contextMenu.Opened += (_, _) => { WakeControls(); _idleTimer.Stop(); };
        contextMenu.Closed += (_, _) => { if (!_isClosing) WakeControls(); };
        AddHandler(PointerWheelChangedEvent, Volume_OnPointerWheelChanged, RoutingStrategies.Tunnel);
        VideoOverlay.AddHandler(PointerWheelChangedEvent, Volume_OnPointerWheelChanged, RoutingStrategies.Tunnel);
        FileDropTarget.Attach(this, paths => AddFiles(paths, autoPlay: true), WakeControls);
        FileDropTarget.Attach(VideoOverlay, paths => AddFiles(paths, autoPlay: true), WakeControls);
        foreach (var panel in new[] { ControlBar, PlaylistPanel, TitleBar, VolumeHud })
        {
            panel.FilesDropped += paths => AddFiles(paths, autoPlay: true);
            panel.KeyInput += GlobalKeyDown;
            panel.Activity += WakeControls;
            panel.PointerMovedInput += Panel_OnPointerMoved;
            panel.PressInput += (_, args) =>
            {
                Resize_OnPointerPressed(panel.SurfaceWindow, args);
                TrackPointerMovement(panel.SurfaceWindow, args);
            };
            panel.Shown += ApplyPointerCursor;
            panel.Shown += QueueNativeTopmost;
            panel.StackingChanged += QueueNativeTopmost;
        }
        ControlBar.WheelInput += Volume_OnPointerWheelChanged;
        VolumeHud.WheelInput += Volume_OnPointerWheelChanged;
        PlaylistPanel.Shown += () => PlaylistBox.SelectedItem = _viewModel.CurrentItem;
        TitleBar.Activity += () => _viewModel.IsTitleBarVisible = true;
        TitleBar.PointerLeft += (_, args) =>
        {
            if (!TitleBar.HasPointerCapture && !args.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
                SetTitleBarHover(false);
        };
        TitleBar.PressInput += TitleBar_OnPointerPressed;
        TitleBar.ReleaseInput += (_, args) => { if (args.InitialPressMouseButton == MouseButton.Left) EndWindowDrag(); };
        TitleBar.CaptureLostInput += EndWindowDrag;
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PlayerViewModel.AllowMultipleInstances) && !_syncingInstancePolicy)
            {
                _instancePolicyDirty = true;
                if (!_isClosing) SavePreferences();
            }
            if (args.PropertyName == nameof(PlayerViewModel.Volume))
            {
                if (_viewModel.Volume > 0) _lastAudibleVolume = _viewModel.Volume;
                ApplyVolume();
            }
            if (!_isClosing && (args.PropertyName is nameof(PlayerViewModel.UseCompactControls) or nameof(PlayerViewModel.UseFrostedBackground)
                or nameof(PlayerViewModel.ThemeMode) or nameof(PlayerViewModel.UseFillWindow) or nameof(PlayerViewModel.RememberPlaybackProgress) or nameof(PlayerViewModel.Volume)))
                SavePreferences();
            if (args.PropertyName == nameof(PlayerViewModel.ThemeMode))
            {
                ApplyTheme(_viewModel.ThemeMode);
                WakeControls();
            }
            if (args.PropertyName == nameof(PlayerViewModel.RememberPlaybackProgress) && !_viewModel.RememberPlaybackProgress)
                _pendingResumeMs = null;
            if (args.PropertyName == nameof(PlayerViewModel.IsSettingsOpen)) UpdateSettingsWindow();
            if (args.PropertyName == nameof(PlayerViewModel.UseFillWindow)) ApplyVideoFit();
            if (args.PropertyName is nameof(PlayerViewModel.ShowSecondaryControls) or nameof(PlayerViewModel.ShowCompactFileName)) UpdateChromeLayout();
        };
        SizeChanged += (_, args) =>
        {
            _viewModel.UpdateViewport(args.NewSize.Width, args.NewSize.Height);
            UpdateChromeLayout();
            QueuePlacementCapture();
        };
        _volumeHudTimer.Tick += (_, _) => { _volumeHudTimer.Stop(); _viewModel.IsVolumeHudVisible = false; };
        HudVolumeSlider.AddHandler(PointerPressedEvent, (_, e) => { if (e.GetCurrentPoint(HudVolumeSlider).Properties.IsLeftButtonPressed) _isAdjustingVolume = true; }, RoutingStrategies.Tunnel, handledEventsToo: true);
        HudVolumeSlider.AddHandler(PointerReleasedEvent, (_, _) => { _isAdjustingVolume = false; RestartVolumeHudTimer(); }, RoutingStrategies.Bubble, handledEventsToo: true);
        HudVolumeSlider.AddHandler(PointerCaptureLostEvent, (_, _) => _isAdjustingVolume = false, RoutingStrategies.Direct, handledEventsToo: true);
        UpdateChromeLayout();
        SeekSlider.AddHandler(PointerPressedEvent, SeekSlider_OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        SeekSlider.AddHandler(PointerMovedEvent, SeekSlider_OnPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        SeekSlider.AddHandler(PointerReleasedEvent, SeekSlider_OnPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        SeekSlider.AddHandler(PointerCaptureLostEvent, SeekSlider_OnPointerCaptureLost, RoutingStrategies.Direct, handledEventsToo: true);
        SeekSlider.AddHandler(Avalonia.Controls.Primitives.Thumb.DragCompletedEvent,
            (_, _) => { if (_isSeeking) FinishSeek(); }, RoutingStrategies.Bubble, handledEventsToo: true);
        SeekSlider.ValueChanged += SeekSlider_OnValueChanged;
        VolumeSlider.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(VolumeSlider).Properties.IsLeftButtonPressed) _isAdjustingVolume = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        VolumeSlider.AddHandler(PointerReleasedEvent, (_, _) => _isAdjustingVolume = false,
            RoutingStrategies.Bubble, handledEventsToo: true);
        VolumeSlider.AddHandler(PointerCaptureLostEvent, (_, _) => _isAdjustingVolume = false,
            RoutingStrategies.Direct, handledEventsToo: true);

        if (initializePlaybackEngine) Loaded += Window_OnLoaded;
        Closing += Window_OnClosing;

    }

    private void SavePreferences()
    {
        var generation = ++_preferencesGeneration;
        var write = _preferences.SaveForWindowAsync(new PlayerSettings(
            _viewModel.UseCompactControls, _viewModel.UseFrostedBackground, _viewModel.ThemeMode,
            _viewModel.UseFillWindow, _viewModel.Volume, _lastAudibleVolume, _windowPlacement,
            _viewModel.RememberPlaybackProgress, _viewModel.AllowMultipleInstances), _instancePolicyDirty);
        _preferencesWrite = write;
        _ = FinishPreferenceSaveAsync(write, generation);
    }

    private async Task FinishPreferenceSaveAsync(Task<bool> write, int generation)
    {
        if (await write && generation == _preferencesGeneration) _instancePolicyDirty = false;
    }

    internal void ReceiveExternalOpen(string[] paths)
    {
        if (_isClosing) return;
        if (WindowState == WindowState.Minimized) WindowState = _beforeMinimize;
        if (!IsVisible) Show();
        Activate();
        WakeControls();
        if (paths.Length > 0) OpenMediaPaths(paths);
    }

    private void QueuePlacementCapture()
    {
        if (!_trackWindowPlacement || _isClosing || _placementCaptureQueued) return;
        _placementCaptureQueued = true;
        // Native resize/state/position notifications can arrive separately.
        // Capture after they settle so maximized bounds never replace restore bounds.
        Dispatcher.UIThread.Post(() =>
        {
            _placementCaptureQueued = false;
            CaptureWindowPlacement();
        }, DispatcherPriority.Background);
    }

    private void CaptureWindowPlacement()
    {
        if (!_trackWindowPlacement || _isClosing || !IsVisible || _isFullscreen) return;
        if (WindowState == WindowState.Normal && Bounds.Width > 0 && Bounds.Height > 0)
            _windowPlacement = new WindowPlacement(Bounds.Width, Bounds.Height, Position.X, Position.Y).Normalize();
        else if (WindowState == WindowState.Maximized && _windowPlacement is { } placement)
            _windowPlacement = placement with { Maximized = true };
    }

    internal void OpenMediaPaths(IEnumerable<string> paths) => AddFiles(paths, autoPlay: true);

    internal Task EnsureVideoSurfaceAsync() => _surfaceCreationTask ??= CreateVideoSurfaceAsync();

    private async Task CreateVideoSurfaceAsync()
    {
        if (_videoView is not null) return;
        // No native video host or detached video overlay exists during startup.
        // The main window paints the frosted home scene from frame one.
        TransparencyLevelHint = [WindowTransparencyLevel.None];
        PlayerRoot.Children.Remove(VideoOverlay);
        // Explicit video dimensions can briefly lag behind a mode change.
        // Anchor the overlay at the client origin rather than centering old bounds.
        VideoOverlay.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        VideoOverlay.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        // Let the old native windows finish their pending layout before moving
        // their content to a different top-level layout manager.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (_isClosing) return;
        _videoView = new VideoView { DataContext = _viewModel, Content = VideoOverlay, MediaPlayer = _mediaPlayer };
        _videoView.SizeChanged += VideoView_OnSizeChanged;
        PlayerRoot.Children.Add(_videoView);
        if (_settingsWindow is { IsVisible: true } settings)
            Dispatcher.UIThread.Post(() => { if (!settings.IsRetiring) settings.Activate(); }, DispatcherPriority.Background);
    }

    private async void Window_OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (_engineBindingStarted || _isClosing) return;
        _engineBindingStarted = true;
        _viewModel.StatusText = "正在初始化播放引擎，可先打开或拖入视频…";
        try
        {
            _initializationTask ??= PlaybackEngine.WarmUp();
            var engine = await _initializationTask;
            // Closing owns disposal, including an engine that finishes initializing late.
            if (_isClosing) return;
            _engine = engine;
            _mediaPlayer = engine.Player;
            ApplyVolume();
            _mediaPlayer.EndReached += MediaPlayer_OnEndReached;
            _mediaPlayer.EncounteredError += MediaPlayer_OnEncounteredError;
            _mediaPlayer.Playing += MediaPlayer_OnPlaying;
            _mediaPlayer.Vout += MediaPlayer_OnVout;
            _viewModel.MediaPlayer = _mediaPlayer;
            _positionTimer.Start();
            _isLoaded = true;
            _viewModel.StatusText = string.Empty;
            if (_pendingItem is { } pending)
            {
                _pendingItem = null;
                PlayItem(pending);
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing)
                _viewModel.StatusText = $"播放引擎初始化失败，请检查对应架构的 LibVLC（Linux 需安装系统 VLC）：{ex.Message}";
        }
    }

    private async void OpenFiles_OnClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择视频文件",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("视频文件")
                {
                    Patterns = SupportedExtensions.Select(extension => $"*{extension}").ToArray(),
                    MimeTypes = ["video/*"]
                },
                FilePickerFileTypes.All
            ]
        });

        if (!_isClosing && files.Count > 0)
            AddFiles(files.Select(MediaPath.FromStorageItem).OfType<string>(), autoPlay: true);
    }

    private void AddFiles(IEnumerable<string> paths, bool autoPlay)
    {
        if (_isClosing) return;
        var added = new List<PlaylistItem>();

        foreach (var path in paths.Select(MediaPath.Normalize).OfType<string>().Where(File.Exists))
        {
            if (!SupportedExtensions.Contains(Path.GetExtension(path)))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(path);
            var existing = _viewModel.Playlist.FirstOrDefault(item => PathsEqual(item.Path, fullPath));
            if (existing is not null)
            {
                added.Add(existing);
                continue;
            }

            var item = new PlaylistItem(fullPath);
            _viewModel.Playlist.Add(item);
            added.Add(item);
        }

        if (added.Count == 0)
        {
            _viewModel.StatusText = "没有发现受支持的视频文件";
            return;
        }

        _viewModel.StatusText = $"已添加 {added.Count} 个视频";
        if (autoPlay)
        {
            PlayItem(added[0]);
        }
    }

    private async void PlayItem(PlaylistItem item)
    {
        var request = ++_mediaRequest;
        if (_isClosing) return;
        await _returnHomeTask;
        if (_isClosing || request != _mediaRequest) return;
        if (_mediaPlayer is null || _engine is null)
        {
            _pendingItem = item;
            _viewModel.StatusText = $"等待播放引擎就绪：{item.Name}";
            return;
        }

        try
        {
            CapturePlaybackProgress();
            _pendingResumeMs = null;
            var playbackStart = await Task.Run(() => _playbackHistory.Open(item.Path));
            if (_isClosing || request != _mediaRequest) return;
            CancelSeek();
            CancelResize();
            _playbackState.SetPlayback(false);
            await EnsureVideoSurfaceAsync();
            if (_isClosing || request != _mediaRequest) return;
            // Retain the new media until VLC has accepted it, then release the old reference.
            var media = new LocalPlaybackMedia(_engine.Vlc, item.Path);
            bool started;
            _videoFitPending = true;
            try { started = _mediaPlayer.Play(media.Media); }
            catch { media.Dispose(); throw; }
            _currentMedia?.Dispose();
            _currentMedia = media;
            _currentFileStamp = playbackStart.Stamp;
            _pendingResumeMs = _viewModel.RememberPlaybackProgress && playbackStart.PositionMs > 0 ? playbackStart.PositionMs : null;
            _nextHistoryCapture = _seekClock.Elapsed + TimeSpan.FromSeconds(5);
            _viewModel.CurrentItem = item;
            _viewModel.WindowTitle = $"{item.Name} — HelloVideo";
            _viewModel.StatusText = string.Empty;
            PlaylistBox.SelectedItem = item;
            _playbackState.SetPlayback(started);
            _viewModel.PlayPauseText = started ? "暂停" : "播放";
            if (!started) _viewModel.StatusText = "无法开始播放，请检查视频文件";
            WakeControls();
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"无法播放：{ex.Message}";
        }
    }

    private void PlayPause_OnClick(object? sender, RoutedEventArgs e) => TogglePlayback();

    private void TogglePlayback()
    {
        if (_isClosing) return;
        if (_mediaPlayer is null)
        {
            if (_viewModel.Playlist.Count > 0)
                _pendingItem = PlaylistBox.SelectedItem as PlaylistItem ?? _viewModel.Playlist[0];
            return;
        }

        if (_viewModel.CurrentItem is null && _viewModel.Playlist.Count > 0)
        {
            PlayItem(_viewModel.Playlist[0]);
            return;
        }

        if (_viewModel.CurrentItem is null) return;

        var wantsPlayback = !_playbackState.WantsPlayback;
        _playbackState.SetPlayback(wantsPlayback);
        if (_playbackState.IsResizing)
        {
            // A click while resizing changes the final intent, not the temporary pause.
            _viewModel.PlayPauseText = wantsPlayback ? "暂停" : "播放";
        }
        else
        {
            if (wantsPlayback && _mediaPlayer.State is VLCState.Error or VLCState.Ended or VLCState.Stopped)
            {
                PlayItem(_viewModel.CurrentItem);
                return;
            }
            _mediaPlayer.SetPause(!wantsPlayback);
            _viewModel.PlayPauseText = wantsPlayback ? "暂停" : "播放";
        }

        WakeControls();
    }

    private void Previous_OnClick(object? sender, RoutedEventArgs e) => PlayRelative(-1);

    private void Next_OnClick(object? sender, RoutedEventArgs e) => PlayRelative(1);

    private void PlayRelative(int offset)
    {
        if (_viewModel.Playlist.Count == 0)
        {
            return;
        }

        var currentIndex = _viewModel.CurrentItem is null
            ? -1
            : _viewModel.Playlist.IndexOf(_viewModel.CurrentItem);
        var nextIndex = (currentIndex + offset + _viewModel.Playlist.Count) % _viewModel.Playlist.Count;
        PlayItem(_viewModel.Playlist[nextIndex]);
    }

    private void PlaylistBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PlaylistBox.SelectedItem is PlaylistItem item && !ReferenceEquals(item, _viewModel.CurrentItem))
        {
            PlayItem(item);
        }
    }

    private void VolumeSlider_OnValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        // A native panel releases its inherited DataContext while hidden. The
        // slider's fallback zero is not an instruction to mute the player.
        if (!_isAdjustingVolume || !ReferenceEquals(VolumeSlider.DataContext, _viewModel)) return;
        _viewModel.Volume = e.NewValue;
    }

    private void SeekSlider_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(SeekSlider).Properties.IsLeftButtonPressed) return;
        if (_mediaPlayer?.IsSeekable != true || _isClosing) return;
        _pendingResumeMs = null;
        _isSeeking = true;
        _seekRequests.Reset();
        WakeControls();
        SeekSlider.Focus();
        e.Pointer.Capture(SeekSlider);
        UpdateSeekFromPointer(e);
        // Prevent the track RepeatButtons from also issuing a small step.
        e.Handled = true;
    }

    private void SeekSlider_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isSeeking || !e.GetCurrentPoint(SeekSlider).Properties.IsLeftButtonPressed) return;
        UpdateSeekFromPointer(e);
        e.Handled = true;
    }

    private void UpdateSeekFromPointer(PointerEventArgs e)
    {
        if (SeekSlider.Bounds.Width <= 0) return;
        var fraction = Math.Clamp(e.GetPosition(SeekSlider).X / SeekSlider.Bounds.Width, 0, 1);
        if (SeekSlider.IsDirectionReversed) fraction = 1 - fraction;
        SeekSlider.SetCurrentValue(Slider.ValueProperty,
            SeekSlider.Minimum + fraction * (SeekSlider.Maximum - SeekSlider.Minimum));
    }

    private void SeekSlider_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_isSeeking && e.InitialPressMouseButton == MouseButton.Left)
        {
            UpdateSeekFromPointer(e);
            FinishSeek();
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void SeekSlider_OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_isSeeking) FinishSeek();
    }

    private void SeekSlider_OnValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        // Only pointer interaction may turn slider changes into a seek.
        // Telemetry, binding fallback and native-panel reattachment also change
        // Value; in particular detaching used to seek to zero after idle hide.
        if (!_isSeeking || _updatingProgress || _isClosing || _mediaPlayer?.IsSeekable != true) return;
        QueueSeek(e.NewValue / SeekSlider.Maximum);
        FlushSeekRequest(flush: !_isSeeking);
    }

    private void FinishSeek()
    {
        QueueSeek(SeekSlider.Value / SeekSlider.Maximum);
        FlushSeekRequest(flush: true);
        _isSeeking = false;
        _seekRequests.Reset();
        WakeControls();
    }

    private void QueueSeek(double position)
    {
        _seekRequests.Queue(position);
        _updatingProgress = true;
        try { _viewModel.Progress = Math.Clamp(position, 0, 1) * SeekSlider.Maximum; }
        finally { _updatingProgress = false; }
        if (_mediaPlayer is { Length: > 0 } player)
            _viewModel.CurrentTime = TimeFormatter.Format((long)(Math.Clamp(position, 0, 1) * player.Length));
        _seekTimer.Start();
    }

    private void FlushSeekRequest(bool flush = false)
    {
        if (_isClosing || _mediaPlayer?.IsSeekable != true)
        {
            CancelSeek();
            return;
        }
        var now = _seekClock.Elapsed;
        if (_seekRequests.Take(now, flush) is { } position)
        {
            _requestedPosition = position;
            _requestedPositionAt = now;
            _mediaPlayer.Position = (float)position;
            // VLC 3 can retain the old paused picture until a frame is requested.
            if (!_playbackState.WantsPlayback && !_playbackState.IsResizing)
                _mediaPlayer.NextFrame();
        }
        if (!_seekRequests.HasPending)
        {
            _seekTimer.Stop();
            if (!_isSeeking) _seekRequests.Reset();
        }
    }

    private void CancelSeek()
    {
        _seekTimer.Stop();
        _seekRequests.Reset();
        _requestedPosition = null;
        _isSeeking = false;
    }

    private void PositionTimer_OnTick(object? sender, EventArgs e) => UpdatePlaybackTelemetry();

    private void UpdatePlaybackTelemetry()
    {
        if (_isClosing || _mediaPlayer is null || _viewModel.CurrentItem is null)
        {
            return;
        }

        if (_videoFitPending) ApplyVideoFit();
        TryRestorePlaybackProgress();
        if (_seekClock.Elapsed >= _nextHistoryCapture) CapturePlaybackProgress();
        var length = Math.Max(0, _mediaPlayer.Length);
        var time = Math.Clamp(_mediaPlayer.Time, 0, Math.Max(length, 0));
        _viewModel.TotalTime = TimeFormatter.Format(length);
        _viewModel.PlayPauseText = _playbackState.WantsPlayback ? "暂停" : "播放";

        // Native seek is asynchronous: don't snap the thumb/time back to a stale
        // decoder position immediately after releasing the pointer.
        if (_isSeeking) return;
        if (_requestedPosition is { } requested && length > 0)
        {
            var distance = Math.Abs(time - requested * length);
            if (distance > 2_000 && _seekClock.Elapsed - _requestedPositionAt < TimeSpan.FromSeconds(2)) return;
            _requestedPosition = null;
        }
        _viewModel.CurrentTime = TimeFormatter.Format(time);
        _updatingProgress = true;
        try { _viewModel.Progress = length > 0 ? Math.Clamp((double)time / length * 1000d, 0d, 1000d) : 0; }
        finally { _updatingProgress = false; }
    }

    private void TryRestorePlaybackProgress()
    {
        if (_isClosing || !_viewModel.RememberPlaybackProgress || _pendingResumeMs is not { } position ||
            _mediaPlayer?.IsSeekable != true || _mediaPlayer.Length <= 0 || _playbackState.IsResizing ||
            (_mediaPlayer.VoutCount == 0 && _mediaPlayer.Time <= 0)) return;
        var length = _mediaPlayer.Length;
        _pendingResumeMs = null;
        if (position >= length - Math.Min(1000, length / 20)) return;
        QueueSeek((double)position / length);
        FlushSeekRequest(flush: true);
        _nextHistoryCapture = _seekClock.Elapsed + TimeSpan.FromSeconds(5);
    }

    private void CapturePlaybackProgress(bool completed = false)
    {
        if (!_viewModel.RememberPlaybackProgress || _pendingResumeMs is not null || _mediaPlayer is null ||
            _currentMedia is null || _currentFileStamp is null || _viewModel.CurrentItem is not { } item) return;
        var length = _mediaPlayer.Length;
        if (length <= 0) return;
        var position = completed ? length : _isSeeking ? (long)(_viewModel.Progress / 1000 * length)
            : _requestedPosition is { } requested ? (long)(requested * length) : _mediaPlayer.Time;
        _historyWrite = _playbackHistory.RecordAsync(item.Path, _currentFileStamp, position, length);
        _nextHistoryCapture = _seekClock.Elapsed + TimeSpan.FromSeconds(5);
    }

    private void BindVideoKeyboardRoot()
    {
        UnbindVideoKeyboardRoot();
        var root = TopLevel.GetTopLevel(VideoOverlay);
        if (root is null || ReferenceEquals(root, this)) return;
        // The native overlay can hold keyboard focus itself, outside the
        // content grid's event route (especially after fullscreen/idle hide).
        _videoKeyboardRoot = root;
        root.AddHandler(KeyDownEvent, GlobalKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void UnbindVideoKeyboardRoot()
    {
        _videoKeyboardRoot?.RemoveHandler(KeyDownEvent, GlobalKeyDown);
        _videoKeyboardRoot = null;
    }

    private void GlobalKeyDown(object? sender, KeyEventArgs e)
    {
        if (_isClosing || e.Handled) return;
        if (e.Key is Key.Space or Key.Enter or Key.Left or Key.Right && e.Source is Visual source &&
            source.GetSelfAndVisualAncestors().Any(v => v is ComboBox or ToggleSwitch or CheckBox or Expander))
            return;
        switch (e.Key)
        {
            case Key.Space:
                TogglePlayback();
                e.Handled = true;
                break;
            case Key.Enter:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.Left:
                SeekBy(-5_000);
                e.Handled = true;
                break;
            case Key.Right:
                SeekBy(5_000);
                e.Handled = true;
                break;
            case Key.Escape when _viewModel.IsSettingsOpen:
                _viewModel.IsSettingsOpen = false;
                e.Handled = true;
                break;
            case Key.Escape when _isFullscreen:
                ToggleFullscreen();
                e.Handled = true;
                break;
        }
    }

    private void SeekBy(long milliseconds)
    {
        if (_isClosing || _mediaPlayer is null || !_mediaPlayer.IsSeekable)
        {
            return;
        }

        if (_videoFitPending) ApplyVideoFit();
        _pendingResumeMs = null;
        var length = Math.Max(0, _mediaPlayer.Length);
        if (length <= 0) return;
        var currentTime = _requestedPosition is { } requested ? requested * length : _mediaPlayer.Time;
        var target = Math.Clamp(currentTime + milliseconds, 0, length);
        QueueSeek(target / length);
        FlushSeekRequest(flush: true);
        WakeControls();
    }

    private void VideoOverlay_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (MoveWindowDrag(TopLevel.GetTopLevel(VideoOverlay), e)) return;
        if (!TrackPointerMovement(TopLevel.GetTopLevel(VideoOverlay), e)) return;
        SetTitleBarHover(e.GetPosition(VideoOverlay).Y <= 52);
        WakeControls();
    }

    private void Panel_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is NativeGlassPanel draggingPanel && MoveWindowDrag(draggingPanel.SurfaceWindow, e)) return;
        if (sender is NativeGlassPanel source) Resize_OnPointerMoved(source.SurfaceWindow, e);
        if (sender is not NativeGlassPanel panel || !TrackPointerMovement(panel.SurfaceWindow, e)) return;
        if (ReferenceEquals(panel, TitleBar)) _viewModel.IsTitleBarVisible = true;
        WakeControls();
    }

    private bool TrackPointerMovement(TopLevel? root, PointerEventArgs e)
    {
        if (root is null) return false;
        // Native window hide/show and cursor changes can emit PointerMoved at
        // the same physical location. Compare screen coordinates across all
        // surfaces so those notifications cannot immediately undo idle hide.
        var screenPosition = ((IRenderRoot)root).PointToScreen(e.GetPosition(root));
        if (_lastPointerScreenPosition == screenPosition) return false;
        _lastPointerScreenPosition = screenPosition;
        return true;
    }

    internal void SetTitleBarHover(bool hovered) => _viewModel.IsTitleBarVisible = hovered || _windowDragStart.HasValue;

    private void TitleBar_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || IsInteractiveSource(e.Source) ||
            !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) Maximize_OnClick(sender, e);
        else if (!_isFullscreen && TitleBar.SurfaceWindow is { } surface)
        {
            BeginWindowDrag(surface, e);
        }
        e.Handled = true;
    }

    private void BeginWindowDrag(TopLevel surface, PointerPressedEventArgs e)
    {
        var screen = ((IRenderRoot)surface).PointToScreen(e.GetPosition(surface));
        if (WindowState == WindowState.Maximized)
        {
            var fraction = Math.Clamp(e.GetPosition(surface).X / Math.Max(1, Bounds.Width), 0, 1);
            WindowState = WindowState.Normal;
            if (_windowPlacement is { } placement) { Width = placement.Width; Height = placement.Height; }
            Position = new PixelPoint(screen.X - (int)(Width * RenderScaling * fraction), screen.Y - (int)(20 * RenderScaling));
        }
        _windowDragStart = screen;
        _windowDragOrigin = Position;
        _windowDragPointer = e.Pointer;
        // Keep video movement routed through the overlay even though its
        // native root is a separate window. Title-bar input uses its panel root.
        e.Pointer.Capture(ReferenceEquals(surface, TopLevel.GetTopLevel(VideoOverlay)) ? VideoOverlay : surface);
        SetTitleBarHover(true);
        WakeControls();
        _idleTimer.Stop();
    }

    private bool MoveWindowDrag(TopLevel? surface, PointerEventArgs e)
    {
        if (_windowDragStart is not { } start || surface is null) return false;
        if (!e.GetCurrentPoint(null).Properties.IsLeftButtonPressed) { EndWindowDrag(); return true; }
        var pointer = ((IRenderRoot)surface).PointToScreen(e.GetPosition(surface));
        var proposed = new PixelPoint(_windowDragOrigin.X + pointer.X - start.X, _windowDragOrigin.Y + pointer.Y - start.Y);
        if (!_isClosing && WindowState == WindowState.Normal)
        {
            var screen = Screens.ScreenFromPoint(pointer) ?? Screens.ScreenFromWindow(this);
            Position = screen is null ? proposed : WindowEdgeSnap.Apply(proposed,
                new PixelSize((int)Math.Ceiling(Bounds.Width * RenderScaling), (int)Math.Ceiling(Bounds.Height * RenderScaling)),
                new DisplayWorkArea(screen.WorkingArea, screen.Scaling));
        }
        e.Handled = true;
        return true;
    }

    private void WindowDrag_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left) EndWindowDrag();
    }

    private void EndWindowDrag()
    {
        if (_windowDragStart is null) return;
        _windowDragStart = null;
        var pointer = _windowDragPointer;
        _windowDragPointer = null;
        if (pointer?.Captured is not null) pointer.Capture(null);
        if (!_isClosing) WakeControls();
    }

    private void TogglePin_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_isClosing) return;
        Topmost = !Topmost;
        WakeControls();
    }

    private void Minimize_OnClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_isFullscreen) { ToggleFullscreen(); return; }
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void ToggleSettings_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_isClosing) return;
        if (_viewModel.IsSettingsOpen) { UpdateSettingsWindow(); _settingsWindow?.Activate(); }
        else _viewModel.IsSettingsOpen = true;
        WakeControls();
    }

    private void UpdateSettingsWindow()
    {
        if (_isClosing) return;
        if (!_instancePolicyDirty)
        {
            _syncingInstancePolicy = true;
            try { _viewModel.AllowMultipleInstances = _preferences.Load().AllowMultipleInstances; }
            finally { _syncingInstancePolicy = false; }
        }
        if (!_viewModel.IsSettingsOpen) { _settingsWindow?.Close(); return; }
        if (_settingsWindow is { IsRetiring: false } existing) { existing.Activate(); QueueNativeTopmost(); return; }
        var settings = new SettingsWindow { DataContext = _viewModel, Topmost = Topmost };
        _settingsWindow = settings;
        var center = _settingsPosition ?? new PixelPoint(Position.X + (int)((Bounds.Width - settings.Width) * RenderScaling / 2),
            Position.Y + (int)((Bounds.Height - settings.Height) * RenderScaling / 2));
        var placement = new WindowPlacement(settings.Width, settings.Height, center.X, center.Y).FitToScreens(
            Screens.All.Select(screen => new DisplayWorkArea(screen.WorkingArea, screen.Scaling, screen.IsPrimary)).ToArray());
        settings.Width = placement.Width;
        settings.Height = placement.Height;
        settings.Position = new PixelPoint(placement.X, placement.Y);
        _settingsPosition = settings.Position;
        settings.PositionChanged += (_, _) =>
        {
            if (settings.IsVisible && !settings.IsRetiring)
            {
                _settingsPosition = settings.Position;
                QueueNativeTopmost();
            }
        };
        settings.Activated += (_, _) => QueueNativeTopmost();
        settings.AssociationChangeRequested += associate =>
        {
            if (!_isClosing && !_viewModel.AssociationsBusy) _associationOperation = ChangeAssociationsAsync(associate);
        };
        settings.RefreshAssociationsRequested += () =>
        {
            if (!_isClosing && !_viewModel.AssociationsBusy) _associationOperation = RefreshAssociationsAsync();
        };
        settings.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_settingsWindow, settings)) return;
            _settingsWindow = null;
            _viewModel.IsSettingsOpen = false;
            WakeControls();
        };
        settings.Show(this);
        settings.Activate();
        QueueNativeTopmost();
        if (!_viewModel.AssociationsBusy) _associationOperation = RefreshAssociationsAsync();
    }

    private void RestartVolumeHudTimer() { _volumeHudTimer.Stop(); _volumeHudTimer.Start(); }

    private void HudVolume_OnValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (!_isAdjustingVolume || !ReferenceEquals(HudVolumeSlider.DataContext, _viewModel)) return;
        _viewModel.Volume = e.NewValue;
        RestartVolumeHudTimer();
    }

    private void UpdateChromeLayout()
    {
        var tiny = _viewModel.ViewportWidth < 200 || _viewModel.ViewportHeight < 160;
        ControlBar.Height = _viewModel.ShowSecondaryControls ? 144 : _viewModel.ShowCompactFileName ? 114 : 84;
        ControlBar.Margin = new Thickness(tiny ? 4 : 14);
        ControlBar.Padding = tiny ? new Thickness(4, 6) : new Thickness(12, 10);
        PrimaryControlsRow.ColumnSpacing = tiny ? 2 : 10;
        var stripHeight = 2 / RenderScaling;
        BottomProgressPanel.Height = BottomEdgeProgress.Height = stripHeight;
        BottomProgressPanel.Width = _viewModel.ViewportWidth;
        BottomProgressPanel.Margin = new Thickness(0, Math.Max(0, _viewModel.ViewportHeight - stripHeight), 0, 0);
        // Reserve space above the full-width controls for the playlist.
        PlaylistPanel.Margin = new Thickness(0, 56, 14, ControlBar.Height + ControlBar.Margin.Bottom + 12);
        StatusNotice.Margin = new Thickness(16, 0, 16, ControlBar.Height + 32);
        EmptyViewbox.Margin = new Thickness(8, 48, 8, ControlBar.Height + 20);
        foreach (var panel in new[] { ControlBar, PlaylistPanel, TitleBar, VolumeHud }) panel.RefreshSurface();
    }

    private void VideoOverlay_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        TrackPointerMovement(TopLevel.GetTopLevel(VideoOverlay), e);
        WakeControls();
        var point = e.GetCurrentPoint(VideoOverlay);

        if (point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed && e.ClickCount == 2)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
        else if (point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed && !_isFullscreen &&
                 !IsInteractiveSource(e.Source))
        {
            if (TopLevel.GetTopLevel(VideoOverlay) is { } surface) BeginWindowDrag(surface, e);
            e.Handled = true;
        }
    }

    private static bool IsInteractiveSource(object? source) => source is Visual visual &&
        visual.GetSelfAndVisualAncestors().Any(v => v is Button or Avalonia.Controls.Primitives.RangeBase or Menu or ListBox);

    private void Volume_OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled || e.Delta.Y == 0) return;
        // The playlist keeps its normal scrolling behavior.
        if (e.Source is Visual visual && visual.GetSelfAndVisualAncestors().Any(v => v is ListBox)) return;
        AdjustVolumeFromWheel(e.Delta.Y);
        e.Handled = true;
    }

    internal void AdjustVolumeFromWheel(double delta)
    {
        if (!double.IsFinite(delta) || _isClosing) return;
        _viewModel.Volume += delta * 5;
        if (delta != 0) { _viewModel.IsVolumeHudVisible = true; RestartVolumeHudTimer(); }
        WakeControls();
    }

    private void ApplyVolume()
    {
        if (_isClosing || _mediaPlayer is null) return;
        var volume = (int)Math.Round(_viewModel.Volume);
        if (_mediaPlayer.Volume != volume) _mediaPlayer.Volume = volume;
    }

    private void Mute_OnClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.Volume = _viewModel.Volume > 0 ? 0 : _lastAudibleVolume;
        WakeControls();
    }

    private void ToggleFullscreen_OnClick(object? sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        if (_isFullscreen)
        {
            WindowState = _windowStateBeforeFullscreen == WindowState.FullScreen
                ? WindowState.Normal
                : _windowStateBeforeFullscreen;
            _isFullscreen = false;
            QueuePlacementCapture();
        }
        else
        {
            CaptureWindowPlacement();
            _windowStateBeforeFullscreen = WindowState;
            _isFullscreen = true;
            WindowState = WindowState.FullScreen;
        }

        WakeControls();
    }

    private void TogglePlaylist_OnClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.IsPlaylistVisible = !_viewModel.IsPlaylistVisible;
        PlaylistPanel.RefreshSurface();
        ControlBar.RefreshSurface();
        WakeControls();
    }

    private void Close_OnClick(object? sender, RoutedEventArgs e) => Close();
    internal WindowEdge? ResizeEdgeAt(Point clientPoint) =>
        CanResize && !_isFullscreen && WindowState == WindowState.Normal
            ? WindowResizeEdges.HitTest(clientPoint, Bounds.Size) : null;

    private void Resize_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_isClosing) return;
        if (sender is not Visual visual || TopLevel.GetTopLevel(visual) is not { } root) return;
        _resizePointerScreenPosition = ((IRenderRoot)root).PointToScreen(e.GetPosition(root));
        _pointerOverInteractiveControl = IsInteractiveSource(e.Source);
        ApplyPointerCursor();
    }

    private void Resize_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || IsInteractiveSource(e.Source) || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed ||
            sender is not Visual visual || TopLevel.GetTopLevel(visual) is not { } root) return;
        var screenPoint = ((IRenderRoot)root).PointToScreen(e.GetPosition(root));
        if (ResizeEdgeAt(((IRenderRoot)this).PointToClient(screenPoint)) is not { } edge) return;
        _resizePointerScreenPosition = screenPoint;
        WakeControls();
        e.Handled = true;
        BeginResizeDrag(edge, e);
    }

    private void ApplyPointerCursor()
    {
        if (_isClosing) return;
        var edge = !_pointerOverInteractiveControl && VideoOverlay.ContextMenu?.IsOpen != true && _resizePointerScreenPosition is { } point
            ? ResizeEdgeAt(((IRenderRoot)this).PointToClient(point)) : null;
        var cursor = !_viewModel.ControlsInteractive && edge is null
            ? HiddenPointer : WindowResizeEdges.CursorFor(edge);
        Cursor = VideoOverlay.Cursor = cursor;
        if (TopLevel.GetTopLevel(VideoOverlay) is { } overlayRoot) overlayRoot.Cursor = cursor;
        foreach (var panel in new[] { ControlBar, PlaylistPanel, TitleBar, VolumeHud })
            if (panel.SurfaceWindow is { } surface) surface.Cursor = cursor;
    }

    private void SyncOverlayMode()
    {
        if (TopLevel.GetTopLevel(VideoOverlay) is Window overlay && !ReferenceEquals(overlay, this))
            overlay.Topmost = Topmost;
        UpdateChromeLayout();
        QueueNativeTopmost();
    }

    private void QueueNativeTopmost()
    {
        if (_isClosing || _topmostSyncQueued) return;
        _topmostSyncQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _topmostSyncQueued = false;
            if (_isClosing) return;
            NativeWindowOrder.Synchronize(this, new Window?[]
                {
                    TopLevel.GetTopLevel(VideoOverlay) as Window,
                    TitleBar.SurfaceWindow, ControlBar.SurfaceWindow, PlaylistPanel.SurfaceWindow, VolumeHud.SurfaceWindow,
                    _settingsWindow is { IsVisible: true, IsRetiring: false } settings ? settings : null
                });
        }, DispatcherPriority.Background);
    }

    private void WakeControls()
    {
        if (_isClosing) return;
        _viewModel.ControlsOpacity = 1;
        _viewModel.ControlsInteractive = true;
        ApplyPointerCursor();

        _idleTimer.Stop();
        if (_mediaPlayer?.IsPlaying == true && !_windowDragStart.HasValue && !_viewModel.IsSettingsOpen && VideoOverlay.ContextMenu?.IsOpen != true)
        {
            _idleTimer.Start();
        }
    }

    private void IdleTimer_OnTick(object? sender, EventArgs e)
    {
        _idleTimer.Stop();
        if (_isClosing || _mediaPlayer?.IsPlaying != true || _viewModel.IsSettingsOpen || VideoOverlay.ContextMenu?.IsOpen == true)
        {
            return;
        }

        if (_windowDragStart.HasValue || _isSeeking || _isAdjustingVolume || TitleBar.HasPointerCapture || ControlBar.HasPointerCapture ||
            PlaylistPanel.HasPointerCapture || VolumeHud.HasPointerCapture)
        {
            _idleTimer.Start();
            return;
        }

        // Hide presentation only: the user's playlist preference is untouched.
        _viewModel.ControlsOpacity = 0;
        _viewModel.ControlsInteractive = false;
        _viewModel.IsTitleBarVisible = false;
        ApplyPointerCursor();
    }

    private void VideoView_OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // VideoView.Content lives in a size-to-content native window. Its first
        // layout may otherwise shrink to the controls' desired width, leaving
        // part of the empty native black surface uncovered until the first resize.
        VideoOverlay.Width = e.NewSize.Width;
        VideoOverlay.Height = e.NewSize.Height;
        SyncOverlayMode();
        if (!_isLoaded || _isClosing || _mediaPlayer is null || _viewModel.CurrentItem is null)
            return;

        if (_playbackState.BeginResize())
        {
            _mediaPlayer.SetPause(true);
        }
        _positionTimer.Stop();
        // Keep VLC's existing paused video surface. Never snapshot, decode PNGs or
        // create another image/window during a resize (also avoids VLC's preview).
        _resizeDebounceTimer.Stop();
        _resizeDebounceTimer.Start();
    }

    private void ResizeDebounceTimer_OnTick(object? sender, EventArgs e)
    {
        _resizeDebounceTimer.Stop();
        if (_isClosing || _mediaPlayer is null) return;
        ApplyVideoFit();
        if (_playbackState.EndResize()) _mediaPlayer.SetPause(false);
        else if (_requestedPosition.HasValue) _mediaPlayer.NextFrame();
        _positionTimer.Start();
        WakeControls();
    }

    private void CancelResize()
    {
        _resizeDebounceTimer.Stop();
        _playbackState.Reset();
        if (_isLoaded && !_isClosing) _positionTimer.Start();
    }

    private void MediaPlayer_OnEndReached(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _currentMedia?.State != VLCState.Ended) return;
            CapturePlaybackProgress(completed: true);
            CancelSeek();
            CancelResize();
            PlayRelative(1);
        });

    private void MediaPlayer_OnEncounteredError(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _currentMedia?.State != VLCState.Error) return;
            CancelSeek();
            CancelResize();
            _viewModel.PlayPauseText = "播放";
            _viewModel.StatusText = "播放失败，请检查文件、网络或 LibVLC 日志";
        });

    private void MediaPlayer_OnPlaying(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _mediaPlayer is null || _currentMedia is null) return;
            _videoFitPending = true;
            ApplyVideoFit();
            ApplyVolume();
            TryRestorePlaybackProgress();
            // Opening/buffering may complete after a pause or resize request.
            if (_playbackState.IsResizing || !_playbackState.WantsPlayback)
                _mediaPlayer.SetPause(true);
            else
                WakeControls();
        });

    private static void ApplyTheme(int mode)
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = mode switch
            {
                1 => ThemeVariant.Light,
                2 => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
    }

    private void MediaPlayer_OnVout(object? sender, MediaPlayerVoutEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _currentMedia is null) return;
            _videoFitPending = true;
            if (e.Count > 0) ApplyVideoFit();
        });

    internal IFileAssociationBackend? AssociationBackend { set => _associationBackend = value; }
    internal Task AssociationOperation => _associationOperation;

    private async Task RefreshAssociationsAsync()
    {
        if (_viewModel.AssociationsBusy || _isClosing) return;
        _viewModel.AssociationsBusy = true;
        try { await ReadAssociationStatesAsync(showStatus: true); }
        catch (Exception ex) { _viewModel.AssociationStatus = "无法读取关联状态：" + ex.Message; }
        finally { _viewModel.AssociationsBusy = false; }
    }
    private async Task ReadAssociationStatesAsync(bool showStatus = false)
    {
        var states = await Task.Run(() =>
        {
            _associationBackend ??= FileAssociations.CreateBackend();
            return _associationFormats.Select(format => _associationBackend.GetState(format)).ToArray();
        });
        var registered = states.Count(state => state.Registered);
        // Reflect actual registration, including a partial operation. Refreshing
        // or reattaching the native settings panel must never write OS settings.
        _viewModel.FileAssociationsEnabled = registered > 0;
        _settingsWindow?.SynchronizeAssociation(registered > 0);
        if (showStatus)
            _viewModel.AssociationStatus = registered == 0 ? "未注册文件关联。" : registered == states.Length
                ? "已注册常见媒体格式。" : "部分格式已注册，可关闭后重新开启以重新注册。";
        else if (registered > 0 && registered < states.Length)
            _viewModel.AssociationStatus += " 部分格式仍已注册。";
    }
    private async Task ChangeAssociationsAsync(bool associate)
    {
        if (_viewModel.AssociationsBusy || _isClosing) return;
        _viewModel.AssociationsBusy = true;
        _viewModel.AssociationStatus = associate ? "正在注册文件关联…" : "正在取消注册…";
        try
        {
            var result = await Task.Run(() =>
            {
                _associationBackend ??= FileAssociations.CreateBackend();
                return associate ? _associationBackend.Associate(_associationFormats) : _associationBackend.Unassociate(_associationFormats);
            });
            _viewModel.AssociationStatus = result.Message;
        }
        catch (Exception ex) { _viewModel.AssociationStatus = "操作未完成：" + ex.Message; }
        finally
        {
            try { await ReadAssociationStatesAsync(); }
            catch (Exception ex) { _viewModel.AssociationStatus += " 状态刷新失败：" + ex.Message; }
            _viewModel.AssociationsBusy = false;
        }
    }

    private void ApplyVideoFit()
    {
        if (_isClosing || _mediaPlayer is null) return;
        var crop = _viewModel.UseFillWindow
            ? $"{Math.Max(1, (int)Math.Round(_viewModel.ViewportWidth))}:{Math.Max(1, (int)Math.Round(_viewModel.ViewportHeight))}"
            : string.Empty;
        // Playing may arrive before a video output exists. The player's stored
        // crop string alone does not prove the new output received it. Reapply
        // after every output creation and retry on telemetry until size is ready.
        uint width = 0, height = 0;
        var ready = _currentMedia is not null && _mediaPlayer.VoutCount > 0 &&
            _mediaPlayer.Size(0, ref width, ref height) && width > 0 && height > 0;
        if (_videoFitPending && ready || (_mediaPlayer.CropGeometry ?? string.Empty) != crop)
            _mediaPlayer.CropGeometry = crop;
        _videoFitPending = !ready;
    }

    private async void ReturnHome_OnClick(object? sender, RoutedEventArgs e) => await ReturnHomeAsync();

    internal Task ReturnHomeAsync() => !_returnHomeTask.IsCompleted
        ? _returnHomeTask : _returnHomeTask = ReturnHomeCoreAsync();

    private async Task ReturnHomeCoreAsync()
    {
        if (_isClosing) return;
        CapturePlaybackProgress();
        _pendingResumeMs = null;
        ++_mediaRequest;
        _pendingItem = null;
        var player = _mediaPlayer;
        var media = _currentMedia;
        _currentMedia = null;
        CancelSeek();
        CancelResize();
        _playbackState.SetPlayback(false);
        if (_isFullscreen) ToggleFullscreen();
        _viewModel.IsPlaylistVisible = false;
        _viewModel.IsVolumeHudVisible = false;
        _volumeHudTimer.Stop();
        _viewModel.CurrentItem = null;
        PlaylistBox.SelectedItem = null;
        _viewModel.Progress = 0;
        _viewModel.CurrentTime = _viewModel.TotalTime = "00:00";
        _viewModel.PlayPauseText = "播放";
        _viewModel.WindowTitle = "HelloVideo";
        _viewModel.StatusText = string.Empty;
        _idleTimer.Stop();

        // Keep the native target alive while VLC stops. Destroying it first can
        // leave Stop waiting for a video-output/window callback that cannot run.
        try { await Task.Run(() => player?.Stop()); }
        catch (Exception ex) { Trace.WriteLine($"HelloVideo return home stop: {ex}"); }
        if (_isClosing) { media?.Dispose(); return; }
        if (_surfaceCreationTask is { } creating) await creating;
        var view = _videoView;
        if (view is not null)
        {
            view.SizeChanged -= VideoView_OnSizeChanged;
            view.MediaPlayer = null;
            view.Content = null;
            PlayerRoot.Children.Remove(view);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            VideoOverlay.Width = VideoOverlay.Height = double.NaN;
            VideoOverlay.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            VideoOverlay.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
            if (!_isClosing) PlayerRoot.Children.Add(VideoOverlay);
            _videoView = null;
            _surfaceCreationTask = null;
        }
        media?.Dispose();
        if (!_isClosing)
            TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent];
        WakeControls();
    }

    private void Window_OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        if (_isClosing) return;
        Program.Router?.Dispose();
        CaptureWindowPlacement();
        CapturePlaybackProgress();
        SavePreferences();
        _isClosing = true;
        _isLoaded = false;
        ++_mediaRequest;
        _positionTimer.Stop();
        _idleTimer.Stop();
        CancelSeek();
        CancelResize();
        _volumeHudTimer.Stop();
        _pendingItem = null;
        _viewModel.StatusText = string.Empty;
        _shutdownTask = ShutdownAsync();
    }

    private async Task ShutdownAsync()
    {
        ShutdownWatchdog? watchdog = null;
        var panels = new[] { VolumeHud, ControlBar, PlaylistPanel, TitleBar };
        try
        {
            // Closing may originate inside a panel's pointer-release handler.
            // Let that complete before disabling input or destroying any window.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var settings = _settingsWindow;
            _settingsWindow = null;
            _viewModel.IsSettingsOpen = false;
            settings?.CloseForPlayerShutdown();
            foreach (var panel in panels) panel.BeginShutdown();
            VideoOverlay.ContextMenu?.Close();
            IsEnabled = false;
            VideoOverlay.IsEnabled = false;
            // Conceal presentation immediately, but retain the native video
            // target until VLC Stop completes. Hiding/detaching that target
            // early can deadlock the driver's shutdown.
            foreach (var panel in panels)
                if (panel.SurfaceWindow is { } surface) surface.Opacity = 0;
            if (TopLevel.GetTopLevel(VideoOverlay) is Window overlay && !ReferenceEquals(overlay, this)) overlay.Opacity = 0;
            Opacity = 0;
            ShowInTaskbar = false;
            await _preferencesWrite;
            await _historyWrite;
            // A driver must not keep this single-window player alive forever.
            // This fallback applies only to its explicit, standalone app exit;
            // settings have already been flushed before the deadline starts.
            if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop &&
                ReferenceEquals(desktop.MainWindow, this))
                watchdog = new ShutdownWatchdog(TimeSpan.FromSeconds(8), () =>
                {
                    Trace.WriteLine("HelloVideo: native shutdown exceeded 8 seconds; ending the player process after saving settings.");
                    Environment.Exit(0);
                });
            await _returnHomeTask;
            // A pending engine has no attached video target. Do not make closing
            // an empty startup window wait on native plugin/audio initialization.
            var engine = _engine;
            if (engine is null && _initializationTask is { } initialization)
            {
                if (initialization.IsCompletedSuccessfully) engine = initialization.Result;
                else _ = DisposeLateInitializationAsync(initialization);
            }
            if (engine is not null)
            {
                engine.Player.EndReached -= MediaPlayer_OnEndReached;
                engine.Player.EncounteredError -= MediaPlayer_OnEncounteredError;
                engine.Player.Playing -= MediaPlayer_OnPlaying;
                engine.Player.Vout -= MediaPlayer_OnVout;
                Trace.WriteLine("HelloVideo shutdown: stopping playback with native target alive.");
                await Task.Run(engine.Player.Stop);
            }
            Trace.WriteLine("HelloVideo shutdown: playback stopped, retiring panels and video target.");
            _viewModel.MediaPlayer = null;
            _mediaPlayer = null;
            foreach (var panel in panels) panel.CloseSurface();
            await Task.WhenAll(panels.Select(panel => panel.SurfaceRetirement));
            if (_surfaceCreationTask is { } creating) await creating;
            if (_videoView is { } view)
            {
                view.SizeChanged -= VideoView_OnSizeChanged;
                view.MediaPlayer = null;
                view.Content = null;
                PlayerRoot.Children.Remove(view);
                _videoView = null;
            }
            var media = _currentMedia;
            _currentMedia = null;
            await Task.Run(() =>
            {
                try { engine?.Dispose(); }
                finally { media?.Dispose(); }
            });
            // OS registration can outlive the UI; none of its callbacks touch VLC.
            // Avoid blocking window closure on an external system command.
            _ = ObserveAssociationCompletionAsync(_associationOperation);
            NativeResourcesReleased = true;
            Trace.WriteLine("HelloVideo shutdown: native resources released.");
        }
        catch (Exception ex) { Trace.WriteLine($"HelloVideo shutdown: {ex}"); }
        finally
        {
            _engine = null;
            _allowClose = true;
            Close();
            watchdog?.Dispose();
        }
    }

    private static async Task DisposeLateInitializationAsync(Task<PlaybackEngine> initialization)
    {
        try { var engine = await initialization.ConfigureAwait(false); await Task.Run(engine.Dispose).ConfigureAwait(false); }
        catch (Exception ex) { Trace.WriteLine($"HelloVideo late initialization: {ex}"); }
    }

    private static async Task ObserveAssociationCompletionAsync(Task operation)
    {
        try { await operation.ConfigureAwait(false); }
        catch (Exception ex) { Trace.WriteLine($"HelloVideo pending association: {ex}"); }
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            MediaPath.ComparisonKey(left),
            MediaPath.ComparisonKey(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

