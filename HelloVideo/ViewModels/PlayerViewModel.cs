using HelloVideo.Models;
using LibVLCSharp.Shared;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace HelloVideo.ViewModels;

public sealed class PlayerViewModel : INotifyPropertyChanged
{
    private MediaPlayer? _mediaPlayer;
    private PlaylistItem? _currentItem;
    private double _progress;
    private double _volume = 80;
    private string _currentTime = "00:00";
    private string _totalTime = "00:00";
    private string _playPauseText = "播放";
    private string _windowTitle = "HelloVideo";
    private string _statusText = string.Empty;
    private bool _isPlaylistVisible;
    private double _controlsOpacity = 1;
    private bool _controlsInteractive = true;
    private bool _useCompactControls;
    private bool _useFrostedBackground = true;
    private bool _isSettingsOpen;
    private bool _isTitleBarVisible;
    private int _themeMode;
    private bool _useFillWindow;
    private bool _rememberPlaybackProgress = true;
    private bool _allowMultipleInstances;
    public bool AllowMultipleInstances { get => _allowMultipleInstances; set => SetField(ref _allowMultipleInstances, value); }
    private bool _isVolumeHudVisible;
    public bool IsVolumeHudVisible { get => _isVolumeHudVisible; set => SetField(ref _isVolumeHudVisible, value); }
    public string VolumeLabel => $"{Volume:0}%";
    private double _viewportWidth = 1180;
    private double _viewportHeight = 720;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<PlaylistItem> Playlist { get; } = [];
    private bool _associationsBusy;
    private bool _fileAssociationsEnabled;
    public bool FileAssociationsEnabled
    {
        get => _fileAssociationsEnabled;
        set => SetField(ref _fileAssociationsEnabled, value);
    }
    private string _associationStatus = "打开时注册常见媒体格式，关闭时取消注册。";
    public bool AssociationsBusy
    {
        get => _associationsBusy;
        set => SetField(ref _associationsBusy, value);
    }
    public string AssociationStatus
    {
        get => _associationStatus;
        set => SetField(ref _associationStatus, value);
    }
    public string AssociationHint => OperatingSystem.IsWindows()
        ? "打开时注册常见媒体格式，关闭时取消注册。默认播放器可在 Windows 系统设置中选择。"
        : OperatingSystem.IsMacOS()
            ? "请从 HelloVideo.app 启动。取消关联时恢复原播放器；原默认未知时，请在 Finder 的“显示简介 → 打开方式”中改用其他播放器。"
            : "需安装 xdg-utils。取消时恢复原播放器，同一媒体类型的扩展名会一起生效。";

    public MediaPlayer? MediaPlayer
    {
        get => _mediaPlayer;
        set => SetField(ref _mediaPlayer, value);
    }

    public PlaylistItem? CurrentItem
    {
        get => _currentItem;
        set
        {
            if (SetField(ref _currentItem, value))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentItemName)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowCompactFileName)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEmpty)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowBottomProgress)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowTitleBar)));
            }
        }
    }

    // Bind the label directly: CurrentItem is legitimately null before a file is opened.
    public string CurrentItemName => CurrentItem?.Name ?? "未选择媒体";
    public bool IsEmpty => CurrentItem is null;

    public double Progress
    {
        get => _progress;
        set => SetField(ref _progress, value);
    }

    public double Volume
    {
        get => _volume;
        set
        {
            if (!double.IsFinite(value)) return;
            if (SetField(ref _volume, Math.Clamp(value, 0, 100)))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VolumeHint)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMuted)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VolumeLabel)));
            }
        }
    }
    public string VolumeHint => $"音量 {Volume:0}%（滚轮调节）";
    public bool IsMuted => Volume <= 0;

    public string CurrentTime
    {
        get => _currentTime;
        set => SetField(ref _currentTime, value);
    }

    public string TotalTime
    {
        get => _totalTime;
        set => SetField(ref _totalTime, value);
    }

    public string PlayPauseText
    {
        get => _playPauseText;
        set
        {
            if (SetField(ref _playPauseText, value))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowTitleBar)));
            }
        }
    }
    public bool IsPlaying => PlayPauseText == "暂停";

    public string WindowTitle
    {
        get => _windowTitle;
        set => SetField(ref _windowTitle, value);
    }

    public string StatusText
    {
        get => _statusText;
        set
        {
            if (SetField(ref _statusText, value))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasStatus)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowStatus)));
            }
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);
    public bool ShowStatus => HasStatus;

    public bool IsPlaylistVisible
    {
        get => _isPlaylistVisible;
        set
        {
            if (SetField(ref _isPlaylistVisible, value))
                NotifyChrome();
        }
    }

    private bool _isPinned;
    public bool IsPinned
    {
        get => _isPinned;
        set { if (SetField(ref _isPinned, value)) PropertyChanged?.Invoke(this, new(nameof(PinHint))); }
    }
    public string PinHint => IsPinned ? "取消置顶" : "窗口置顶";
    public bool ShowPlaylist => IsPlaylistVisible && ViewportWidth >= 600 && ViewportHeight >= 320;
    public int ThemeMode
    {
        get => _themeMode;
        set => SetField(ref _themeMode, value is >= 0 and <= 2 ? value : 0);
    }
    public bool RememberPlaybackProgress
    {
        get => _rememberPlaybackProgress;
        set => SetField(ref _rememberPlaybackProgress, value);
    }
    public bool ShowBottomProgress => !IsEmpty && !ControlsInteractive && ControlsOpacity <= 0.01;
    public bool UseFillWindow
    {
        get => _useFillWindow;
        set => SetField(ref _useFillWindow, value);
    }
    public bool UseCompactControls
    {
        get => _useCompactControls;
        set { if (SetField(ref _useCompactControls, value)) NotifyChrome(); }
    }
    public bool UseFrostedBackground
    {
        get => _useFrostedBackground;
        set => SetField(ref _useFrostedBackground, value);
    }
    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set { if (SetField(ref _isSettingsOpen, value)) NotifyChrome(); }
    }
    public bool IsTitleBarVisible
    {
        get => _isTitleBarVisible;
        set
        {
            if (SetField(ref _isTitleBarVisible, value))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowTitleBar)));
        }
    }
    public double ViewportWidth => _viewportWidth;
    public double ViewportHeight => _viewportHeight;
    public double AvailableControlWidth => ViewportWidth;
    public bool ShowSecondaryControls => !UseCompactControls && AvailableControlWidth >= 540 && ViewportHeight >= 180;
    public bool ShowCompactFileName => !ShowSecondaryControls && !IsEmpty;
    public bool ShowTimeLabels => AvailableControlWidth >= 300;
    public bool ShowSeek => AvailableControlWidth >= 170;
    public bool ShowTitleBar => (IsEmpty || !IsPlaying || IsTitleBarVisible || IsSettingsOpen);
    public bool ShowTitleText => ViewportWidth >= 300;
    public bool ShowWindowStateButtons => ViewportWidth >= 240;

    public void UpdateViewport(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        if (_viewportWidth == width && _viewportHeight == height) return;
        _viewportWidth = width;
        _viewportHeight = height;
        NotifyChrome();
    }

    private void NotifyChrome()
    {
        foreach (var name in new[] { nameof(ShowPlaylist), nameof(ShowSecondaryControls), nameof(ShowCompactFileName), nameof(ShowTimeLabels),
            nameof(ShowSeek), nameof(ShowBottomProgress), nameof(ShowTitleBar), nameof(ShowTitleText), nameof(ShowWindowStateButtons),
            nameof(ViewportWidth), nameof(ViewportHeight) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public double ControlsOpacity
    {
        get => _controlsOpacity;
        set { if (SetField(ref _controlsOpacity, value)) PropertyChanged?.Invoke(this, new(nameof(ShowBottomProgress))); }
    }

    public bool ControlsInteractive
    {
        get => _controlsInteractive;
        set { if (SetField(ref _controlsInteractive, value)) PropertyChanged?.Invoke(this, new(nameof(ShowBottomProgress))); }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}
