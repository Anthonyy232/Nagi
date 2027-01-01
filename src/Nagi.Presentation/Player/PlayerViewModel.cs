using Nagi.Core.Model;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Shell;

namespace Nagi.Presentation.Player;

public partial class PlayerViewModel : ObservableObject, IDisposable
{
    private const double VolumeLowThreshold = 33;
    private const double VolumeMediumThreshold = 66;
    private readonly IDispatcherService _dispatcherService;
    private readonly ILogger<PlayerViewModel> _logger;
    private readonly IMusicNavigationService _musicNavigationService;

    private readonly IMusicPlaybackService _playbackService;
    private readonly SettingsService _settingsService;
    private readonly IWindowService _windowService;
    private readonly ILibraryReader _libraryReader;
    private readonly IListeningService _listening;
    private readonly IUIService _uiService;
    private readonly ILibraryNotifier _libraryNotifier;
    private readonly TimeProvider _timeProvider;
    private readonly ITimer _positionTimer;

    private bool _isDisposed;

    private double _lastReportedPosition;
    private bool _followingPlayback;
    private bool _trayPopupVisible;
    private bool _updatingPosition;
    private bool _trackChangedDuringDrag;
    private int _lastDisplayedSecond = -1;
    private const double PositionThrottleSeconds = 0.1;
    private static readonly TimeSpan PositionRefreshInterval = TimeSpan.FromMilliseconds(250);

    // Two-way binding writes the rounded slider position back as an apparent seek.
    private const double SeekThresholdSeconds = 0.5;

    private int _compactQueueViews;

    private static readonly TimeSpan OpeningIndicatorDelay = TimeSpan.FromMilliseconds(500);
    private readonly Debouncer _openingIndicator;

    public PlayerViewModel(IMusicPlaybackService playbackService,
        IMusicNavigationService musicNavigationService,
        IDispatcherService dispatcherService, SettingsService settingsService, IWindowService windowService,
        ILibraryReader libraryReader, IListeningService listening, ILibraryNotifier libraryNotifier, ILogger<PlayerViewModel> logger, IUIService uiService,
        TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _positionTimer = _timeProvider.CreateTimer(_ => OnPlaybackService_PositionChanged(), null,
            Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _openingIndicator = new Debouncer(OpeningIndicatorDelay, _timeProvider);
        _playbackService = playbackService;
        _musicNavigationService = musicNavigationService;
        _dispatcherService = dispatcherService;
        _settingsService = settingsService;
        _windowService = windowService;
        _libraryReader = libraryReader;
        _listening = listening;
        _libraryNotifier = libraryNotifier;
        _logger = logger;
        _uiService = uiService;

        SongTitle = Strings.Status_NoTrackPlaying;
        ArtistName = string.Empty;
        Queue = new PlaybackQueueCollection(_playbackService, _logger);
        History = new RecentHistoryViewModel(_libraryReader, _listening, _dispatcherService, _logger, _timeProvider);
        CurrentTimeText = "0:00";
        TotalDurationText = "0:00";

        SubscribeToPlaybackServiceEvents();
        InitializeListeningEvents();
        _libraryNotifier.Changed += OnQueueLibraryChanged;
        _settingsService.SettingChanged += OnSettingChanged;
        _windowService.UIStateChanged += OnWindowStateChanged;
        InitializeStateFromService();
        LoadPlayerButtonSettings();
        QueueDisplaySettings = _settingsService.Get(PlayerSettings.QueueDisplay);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseIcon))]
    [NotifyPropertyChangedFor(nameof(PlayPauseButtonToolTip))]
    public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseButtonToolTip))]
    public partial bool IsOpening { get; set; }

    [ObservableProperty] public partial string SongTitle { get; set; }

    [ObservableProperty] public partial string ArtistName { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsArtworkAvailable), nameof(IsTrayCoverArtVisible))]
    public partial string? AlbumArtUri { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoToArtistCommand))]
    [NotifyCanExecuteChangedFor(nameof(GoToAlbumCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopAfterTrackCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleFullScreenCommand))]
    [NotifyPropertyChangedFor(nameof(CurrentPlayingSongId))]
    public partial Song? CurrentPlayingTrack { get; set; }

    public Guid? CurrentPlayingSongId => CurrentPlayingTrack?.Id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShuffleButtonToolTip))]
    public partial bool IsShuffleEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepeatIcon))]
    [NotifyPropertyChangedFor(nameof(RepeatButtonToolTip))]
    public partial RepeatMode CurrentRepeatMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeButtonToolTip))]
    [NotifyPropertyChangedFor(nameof(VolumeIcon))]
    public partial bool IsMuted { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeIcon))]
    public partial double CurrentVolume { get; set; }
    [ObservableProperty] public partial double CurrentPosition { get; set; }
    [ObservableProperty] public partial string CurrentTimeText { get; set; }
    [ObservableProperty] public partial bool IsUserDraggingSlider { get; set; }
    [ObservableProperty] public partial double TotalDuration { get; set; }
    [ObservableProperty] public partial string TotalDurationText { get; set; }
    [ObservableProperty] public partial bool IsQueuePanelOpen { get; set; }
    [ObservableProperty] public partial QueueDisplaySettings QueueDisplaySettings { get; set; } = new();

    public PlaybackQueueCollection Queue { get; }

    partial void OnIsQueuePanelOpenChanged(bool value) => UpdateActivePane();

    public void SetCompactQueueShown(bool shown)
    {
        _compactQueueViews += shown ? 1 : -1;
        Queue.SetActive(IsQueueShown);
    }

    private bool IsHistoryShown => IsQueuePanelOpen && IsHistoryVisible;
    private bool IsQueueShown => IsQueuePanelOpen && !IsHistoryVisible || _compactQueueViews > 0;

    private void UpdateActivePane()
    {
        Queue.SetActive(IsQueueShown);
        History.SetActive(IsHistoryShown);
    }

    [ObservableProperty] public partial bool IsVolumeControlVisible { get; set; }

    public ObservableRangeCollection<PlayerButtonSetting> MainTransportButtons { get; } = new();
    public ObservableRangeCollection<PlayerButtonSetting> SecondaryControlsButtons { get; } = new();

    public bool IsArtworkAvailable => !string.IsNullOrWhiteSpace(AlbumArtUri);

    public bool IsTrayCoverArtVisible =>
        IsArtworkAvailable && _settingsService.Get(PlayerSettings.ShowCoverArtInTrayFlyout);

    public AppIcon PlayPauseIcon => IsPlaying ? AppIcon.Pause : AppIcon.Play;
    public string PlayPauseButtonToolTip => IsOpening ? Strings.Status_Loading
        : IsPlaying ? Strings.Tooltip_Pause
        : Strings.Generic_Play;
    public string ShuffleButtonToolTip => IsShuffleEnabled
        ? ShuffleModeText.GetName(_playbackService.CurrentShuffleMode)
        : Strings.Tooltip_ShuffleOff;

    public AppIcon RepeatIcon => CurrentRepeatMode switch
    {
        RepeatMode.RepeatAll => AppIcon.RepeatAll,
        RepeatMode.RepeatOne => AppIcon.RepeatOne,
        _ => AppIcon.RepeatOff
    };

    public string RepeatButtonToolTip => CurrentRepeatMode switch
    {
        RepeatMode.Off => Strings.Tooltip_RepeatOff,
        RepeatMode.RepeatAll => Strings.Tooltip_RepeatAll,
        RepeatMode.RepeatOne => Strings.Tooltip_RepeatOne,
        _ => Strings.Tooltip_Repeat
    };

    public string VolumeButtonToolTip => IsMuted ? Strings.Tooltip_Unmute : Strings.Tooltip_Mute;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullScreenIcon), nameof(FullScreenButtonToolTip))]
    public partial bool IsFullScreen { get; private set; }

    public AppIcon FullScreenIcon => IsFullScreen ? AppIcon.ExitFullScreen : AppIcon.FullScreen;

    public string FullScreenButtonToolTip => IsFullScreen
        ? Strings.Player_ExitFullScreenButton_ToolTip
        : Strings.Player_FullScreenButton_ToolTip;

    partial void OnIsPlayingChanged(bool value)
    {
        UpdatePosition();
        UpdateButtonState(PlayerButtonIds.PlayPause, PlayPauseIcon, PlayPauseButtonToolTip, isLoading: IsOpening);
    }

    partial void OnIsOpeningChanged(bool value)
    {
        UpdateButtonState(PlayerButtonIds.PlayPause, PlayPauseIcon, PlayPauseButtonToolTip, isLoading: value);
    }

    partial void OnIsShuffleEnabledChanged(bool value)
    {
        UpdateButtonState(PlayerButtonIds.Shuffle, AppIcon.Shuffle, ShuffleButtonToolTip, IsShuffleEnabled);
    }

    partial void OnCurrentRepeatModeChanged(RepeatMode value)
    {
        UpdateButtonState(PlayerButtonIds.Repeat, RepeatIcon, RepeatButtonToolTip);
    }

    private void UpdateButtonState(string buttonId, AppIcon icon, string toolTip, bool isIconActive = true,
        bool isLoading = false)
    {
        var button = MainTransportButtons.FirstOrDefault(b => b.Id == buttonId)
                     ?? SecondaryControlsButtons.FirstOrDefault(b => b.Id == buttonId);

        if (button != null)
        {
            button.IsIconActive = isIconActive;
            button.DynamicIcon = icon;
            button.DynamicToolTip = toolTip;
            button.IsLoading = isLoading;
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _logger.LogDebug("Disposing PlayerViewModel");
        UnsubscribeFromPlaybackServiceEvents();
        CleanupListening();
        _libraryNotifier.Changed -= OnQueueLibraryChanged;
        _settingsService.SettingChanged -= OnSettingChanged;
        _windowService.UIStateChanged -= OnWindowStateChanged;

        QueueDisplaySettings.PropertyChanged -= OnQueueDisplaySettingChanged;
        Queue.Dispose();
        _positionTimer.Dispose();
        _openingIndicator.Dispose();
    }

    private void LoadPlayerButtonSettings()
    {
        if (_isDisposed) return;
        var allButtons = _settingsService.Get(PlayerSettings.PlayerButtons);

        var enabledButtons = allButtons.Where(s => s.IsEnabled).ToList();

        IsVolumeControlVisible = enabledButtons.Any(b => b.Id == PlayerButtonIds.Volume);

        var separatorIndex = enabledButtons.FindIndex(b => b.IsSeparator);

        foreach (var button in enabledButtons)
        {
            switch (button.Id)
            {
                case PlayerButtonIds.PlayPause:
                    button.Command = PlayPauseCommand;
                    button.DynamicIcon = PlayPauseIcon;
                    button.DynamicToolTip = PlayPauseButtonToolTip;
                    button.IsLoading = IsOpening;
                    break;
                case PlayerButtonIds.Shuffle:
                    button.Command = ToggleShuffleCommand;
                    button.IsIconActive = IsShuffleEnabled;
                    button.DynamicIcon = AppIcon.Shuffle;
                    button.DynamicToolTip = ShuffleButtonToolTip;
                    break;
                case PlayerButtonIds.Repeat:
                    button.Command = CycleRepeatCommand;
                    button.DynamicIcon = RepeatIcon;
                    button.DynamicToolTip = RepeatButtonToolTip;
                    break;
                case PlayerButtonIds.Volume:
                    button.Command = ToggleMuteCommand;
                    button.DynamicIcon = VolumeIcon;
                    button.DynamicToolTip = VolumeButtonToolTip;
                    break;
                case PlayerButtonIds.Previous:
                    button.Command = PreviousCommand;
                    button.DynamicIcon = button.Icon;
                    button.DynamicToolTip = Strings.Player_PreviousButton_ToolTip;
                    break;
                case PlayerButtonIds.Next:
                    button.Command = NextCommand;
                    button.DynamicIcon = button.Icon;
                    button.DynamicToolTip = Strings.Player_NextButton_ToolTip;
                    break;
                case PlayerButtonIds.Lyrics:
                    button.DynamicIcon = button.Icon;
                    button.DynamicToolTip = Strings.Player_LyricsButton_ToolTip;
                    break;
                case PlayerButtonIds.Queue:
                    button.Command = ToggleQueuePanelCommand;
                    button.DynamicIcon = button.Icon;
                    button.DynamicToolTip = Strings.Player_QueueButton_ToolTip;
                    break;
                case PlayerButtonIds.FullScreen:
                    button.Command = ToggleFullScreenCommand;
                    button.DynamicIcon = FullScreenIcon;
                    button.DynamicToolTip = FullScreenButtonToolTip;
                    break;
            }
        }

        UpdateCollectionIfChanged(MainTransportButtons,
            separatorIndex < 0 ? enabledButtons : enabledButtons.Take(separatorIndex));
        UpdateCollectionIfChanged(SecondaryControlsButtons,
            separatorIndex < 0 ? [] : enabledButtons.Skip(separatorIndex + 1));
    }

    private static void UpdateCollectionIfChanged(ObservableRangeCollection<PlayerButtonSetting> collection,
        IEnumerable<PlayerButtonSetting> newItems)
    {
        if (!collection.Select(button => button.Id).SequenceEqual(newItems.Select(button => button.Id)))
            collection.ReplaceRange(newItems);
    }

    public bool? GetRememberedPaneOpen() =>
        _settingsService.Get(NavigationSettings.RememberPaneState) ? _settingsService.Get(NavigationSettings.LastPaneOpen) : null;

    public IReadOnlyList<NavigationItemSetting> GetVisibleNavigationItems() =>
        _settingsService.Get(NavigationSettings.NavigationItems).Where(item => item.IsEnabled).ToList();

    public void RememberPaneOpen(bool isOpen)
    {
        if (_settingsService.Get(NavigationSettings.RememberPaneState))
            _settingsService.Set(NavigationSettings.LastPaneOpen, isOpen);
    }

    private bool CanClearQueue() => _playbackService.PlayOrder.Count > 0;

    [RelayCommand]
    private void ToggleQueuePanel() => IsQueuePanelOpen = !IsQueuePanelOpen;

    [RelayCommand(CanExecute = nameof(CanClearQueue))]
    private Task ClearQueueAsync() => RunActionAsync(_playbackService.ClearQueueAsync);

    [RelayCommand]
    private Task PlayPauseAsync() => RunActionAsync(_playbackService.PlayPauseAsync);

    [RelayCommand]
    private Task PreviousAsync() => RunActionAsync(_playbackService.PreviousAsync);

    [RelayCommand]
    private Task NextAsync() => RunActionAsync(_playbackService.NextAsync);

    private Task RunActionAsync(Func<Task> action) => UserAction.RunAsync(action, _logger, _uiService, () => _isDisposed);

    [RelayCommand]
    private Task ToggleShuffleAsync() =>
        RunActionAsync(() => _playbackService.SetShuffleAsync(!_playbackService.IsShuffleEnabled));

    [RelayCommand]
    private Task CycleRepeatAsync()
    {
        var nextMode = _playbackService.CurrentRepeatMode switch
        {
            RepeatMode.Off => RepeatMode.RepeatAll,
            RepeatMode.RepeatAll => RepeatMode.RepeatOne,
            _ => RepeatMode.Off
        };
        return RunActionAsync(() => _playbackService.SetRepeatModeAsync(nextMode));
    }

    [RelayCommand]
    private Task ToggleMuteAsync() => RunActionAsync(_playbackService.ToggleMuteAsync);

    public double PlaybackRate => _playbackService.PlaybackRate;

    [RelayCommand]
    private Task SetPlaybackRateAsync(double rate) => RunActionAsync(() => _playbackService.SetPlaybackRateAsync(rate));

    [RelayCommand(CanExecute = nameof(CanGoToArtist))]
    private async Task GoToArtistAsync(ArtistNavigationRequest? request)
    {
        _windowService.ShowAndActivate();
        await _musicNavigationService.OpenArtistAsync(request ?? new ArtistNavigationRequest { Song = CurrentPlayingTrack });
    }

    [RelayCommand(CanExecute = nameof(HasPlayingTrack))]
    private async Task GoToAlbumAsync()
    {
        if (CurrentPlayingTrack is not { } song) return;
        _windowService.ShowAndActivate();
        await _musicNavigationService.OpenAlbumAsync(song);
    }

    [RelayCommand(CanExecute = nameof(HasPlayingTrack))]
    private void ToggleFullScreen() => _windowService.SetFullScreen(!IsFullScreen);

    public void ExitFullScreen() => _windowService.SetFullScreen(false);

    private void OnWindowStateChanged() => RunOnUIThread(() =>
    {
        IsFullScreen = _windowService.IsFullScreen;
        UpdatePositionSubscription();
    });

    public void SetTrayPopupVisible(bool visible)
    {
        _trayPopupVisible = visible;
        UpdatePositionSubscription();
    }

    private void UpdatePositionSubscription()
    {
        if (_isDisposed) return;
        var visible = _trayPopupVisible || _windowService.IsMiniPlayerActive ||
                      (_windowService.IsVisible && !_windowService.IsMinimized);
        if (visible == _followingPlayback) return;
        _followingPlayback = visible;
        if (visible)
        {
            _playbackService.PositionChanged += OnPlaybackService_PositionChanged;
            if (!IsUserDraggingSlider) ShowPosition(_playbackService.CurrentPosition.TotalSeconds);
        }
        else
        {
            _playbackService.PositionChanged -= OnPlaybackService_PositionChanged;
        }
        SchedulePositionRefresh();
    }

    private void SchedulePositionRefresh()
    {
        var delay = _followingPlayback && IsPlaying && !IsUserDraggingSlider
            ? PositionRefreshInterval : Timeout.InfiniteTimeSpan;
        _positionTimer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    partial void OnIsFullScreenChanged(bool value) =>
        UpdateButtonState(PlayerButtonIds.FullScreen, FullScreenIcon, FullScreenButtonToolTip);

    partial void OnCurrentPlayingTrackChanged(Song? value)
    {
        if (value is null) ExitFullScreen();
    }

    private bool CanGoToArtist(ArtistNavigationRequest? request) => request != null || HasPlayingTrack();

    private bool HasPlayingTrack() => CurrentPlayingTrack != null;

    partial void OnIsMutedChanged(bool value) => UpdateButtonState(PlayerButtonIds.Volume, VolumeIcon, VolumeButtonToolTip);

    public void StepVolume(bool up) => CurrentVolume = Math.Clamp(CurrentVolume + (up ? 5 : -5), 0, 100);

    partial void OnCurrentVolumeChanged(double value)
    {
        UpdateButtonState(PlayerButtonIds.Volume, VolumeIcon, VolumeButtonToolTip);
        var serviceVolume = Math.Clamp(value / 100.0, 0.0, 1.0);
        if (Math.Abs(_playbackService.Volume - serviceVolume) > 0.001)
            _ = ApplySliderChangeAsync(() => _playbackService.SetVolumeAsync(serviceVolume));
    }

    partial void OnCurrentPositionChanged(double value)
    {
        var currentSecond = (int)value;
        if (currentSecond != _lastDisplayedSecond)
        {
            _lastDisplayedSecond = currentSecond;
            CurrentTimeText = DurationFormatter.Format(TimeSpan.FromSeconds(value));
        }

        if (!_updatingPosition && !IsUserDraggingSlider) SeekIfMoved();
    }

    private void ShowPosition(double seconds)
    {
        _lastReportedPosition = seconds;
        _updatingPosition = true;
        try { CurrentPosition = seconds; }
        finally { _updatingPosition = false; }
    }

    partial void OnIsUserDraggingSliderChanged(bool value)
    {
        SchedulePositionRefresh();
        if (value) _trackChangedDuringDrag = false;
        else if (_trackChangedDuringDrag) ShowPosition(_playbackService.CurrentPosition.TotalSeconds);
        else SeekIfMoved();
    }

    private void SeekIfMoved()
    {
        var target = TimeSpan.FromSeconds(CurrentPosition);
        var position = _playbackService.CurrentPosition;
        if (target == position || (IsPlaying && Math.Abs((target - position).TotalSeconds) <= SeekThresholdSeconds)) return;
        _ = ApplySliderChangeAsync(() => _playbackService.SeekAsync(target));
    }

    private async Task ApplySliderChangeAsync(Func<Task> change)
    {
        try { await change(); }
        catch (Exception ex) { _logger.LogError(ex, "Failed to apply a slider change."); }
    }

    partial void OnTotalDurationChanged(double value)
    {
        if (CurrentPosition > value) ShowPosition(value);
        TotalDurationText = DurationFormatter.Format(TimeSpan.FromSeconds(value));
    }

    private void UpdateTrackDetails(Song? song)
    {
        CurrentPlayingTrack = song;
        IsCurrentTrackFavorite = song?.IsLoved ?? false;
        ToggleFavoriteCommand.NotifyCanExecuteChanged();
        if (song != null)
        {
            SongTitle = song.Title;
            ArtistName = song.ArtistName;
            AlbumArtUri = song.AlbumArtUriFromTrack;
        }
        else
        {
            SongTitle = Strings.Status_NoTrackPlaying;
            ArtistName = string.Empty;
            AlbumArtUri = null;
            TotalDuration = 0;
        }
    }

    public Task AddFilesToQueueAsync(IEnumerable<string> paths) =>
        _playbackService.AddTransientFilesToQueueAsync(paths.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase));

    public AppIcon VolumeIcon => IsMuted || CurrentVolume == 0
        ? AppIcon.Mute
        : CurrentVolume switch
        {
            <= VolumeLowThreshold => AppIcon.VolumeLow,
            <= VolumeMediumThreshold => AppIcon.VolumeMedium,
            _ => AppIcon.VolumeHigh
        };

    private void RunOnUIThread(Action action)
    {
        void ApplyUpdate()
        {
            if (!_isDisposed) action();
        }

        if (_dispatcherService.HasThreadAccess) ApplyUpdate();
        else _dispatcherService.TryEnqueue(ApplyUpdate);
    }

    private void SubscribeToPlaybackServiceEvents()
    {
        _playbackService.PlaybackStateChanged += OnPlaybackService_PlaybackStateChanged;
        _playbackService.TrackChanged += OnPlaybackService_TrackChanged;
        _playbackService.VolumeStateChanged += OnPlaybackService_VolumeStateChanged;
        _playbackService.ShuffleModeChanged += OnPlaybackService_ShuffleModeChanged;
        _playbackService.RepeatModeChanged += OnPlaybackService_RepeatModeChanged;
        _playbackService.QueueChanged += OnPlaybackService_QueueChanged;
        _playbackService.DurationChanged += OnPlaybackService_DurationChanged;
    }

    private void UnsubscribeFromPlaybackServiceEvents()
    {
        _playbackService.PlaybackStateChanged -= OnPlaybackService_PlaybackStateChanged;
        _playbackService.TrackChanged -= OnPlaybackService_TrackChanged;
        _playbackService.VolumeStateChanged -= OnPlaybackService_VolumeStateChanged;
        _playbackService.ShuffleModeChanged -= OnPlaybackService_ShuffleModeChanged;
        _playbackService.RepeatModeChanged -= OnPlaybackService_RepeatModeChanged;
        _playbackService.QueueChanged -= OnPlaybackService_QueueChanged;
        _playbackService.PositionChanged -= OnPlaybackService_PositionChanged;
        _playbackService.DurationChanged -= OnPlaybackService_DurationChanged;
    }

    private void InitializeStateFromService()
    {
        RunOnUIThread(() =>
        {
            IsPlaying = _playbackService.IsPlaying;
            UpdateTrackDetails(_playbackService.CurrentTrack);
            IsMuted = _playbackService.IsMuted;
            CurrentVolume = Math.Clamp(_playbackService.Volume * 100.0, 0.0, 100.0);
            IsShuffleEnabled = _playbackService.IsShuffleEnabled;
            CurrentRepeatMode = _playbackService.CurrentRepeatMode;
            TotalDuration = Math.Max(0, _playbackService.Duration.TotalSeconds);
            UpdatePositionSubscription();
        });
    }

    private void OnPlaybackService_PlaybackStateChanged()
    {
        RunOnUIThread(() =>
        {
            IsPlaying = _playbackService.IsPlaying;
            UpdateOpening(_playbackService.IsOpening);
        });
    }

    private void UpdateOpening(bool opening)
    {
        if (!opening)
        {
            _openingIndicator.Cancel();
            IsOpening = false;
        }
        else if (!IsOpening)
        {
            _openingIndicator.Trigger(token =>
            {
                RunOnUIThread(() =>
                {
                    if (!token.IsCancellationRequested) IsOpening = _playbackService.IsOpening;
                });
                return Task.CompletedTask;
            });
        }
    }

    internal Task PendingOpeningIndicator => _openingIndicator.PendingInvocation;

    private void OnPlaybackService_TrackChanged()
    {
        RunOnUIThread(() =>
        {
            UpdateOpening(false);
            if (IsUserDraggingSlider) _trackChangedDuringDrag = true;
            _lastDisplayedSecond = -1;
            ShowPosition(0);
            UpdateTrackDetails(_playbackService.CurrentTrack);
            TotalDuration = Math.Max(0, _playbackService.Duration.TotalSeconds);
            Queue.Refresh();
            if (IsHistoryShown) _ = History.RefreshAsync();
        });
    }

    private void OnPlaybackService_VolumeStateChanged()
    {
        RunOnUIThread(() =>
        {
            IsMuted = _playbackService.IsMuted;
            CurrentVolume = Math.Clamp(_playbackService.Volume * 100.0, 0.0, 100.0);
        });
    }

    private void OnPlaybackService_ShuffleModeChanged()
    {
        RunOnUIThread(() =>
        {
            IsShuffleEnabled = _playbackService.IsShuffleEnabled;
            OnPropertyChanged(nameof(ShuffleButtonToolTip));
            UpdateButtonState(PlayerButtonIds.Shuffle, AppIcon.Shuffle, ShuffleButtonToolTip, IsShuffleEnabled);
            Queue.Refresh();
        });
    }

    private void OnPlaybackService_RepeatModeChanged()
    {
        RunOnUIThread(() =>
        {
            CurrentRepeatMode = _playbackService.CurrentRepeatMode;
            Queue.Refresh();
        });
    }

    private void OnPlaybackService_QueueChanged()
    {
        RunOnUIThread(() =>
        {
            ClearQueueCommand.NotifyCanExecuteChanged();
            StopAtQueueEndCommand.NotifyCanExecuteChanged();
            Queue.Refresh();
        });
    }

    private void OnQueueLibraryChanged(object? sender, LibraryChange change)
    {
        if (!change.AffectsSongs && !change.AffectsListenHistory) return;
        RunOnUIThread(() =>
        {
            if (change.AffectsSongs) Queue.Refresh(reloadMetadata: true);
            if (IsHistoryShown) _ = History.SearchAsync();
        });
    }

    private void OnPlaybackService_PositionChanged()
    {
        if (_dispatcherService.HasThreadAccess) UpdatePosition();
        else _dispatcherService.TryEnqueue(UpdatePosition);
    }

    private void UpdatePosition()
    {
        if (_isDisposed || !_followingPlayback || IsUserDraggingSlider) return;
        SchedulePositionRefresh();
        var seconds = _playbackService.CurrentPosition.TotalSeconds;
        if (!IsPlaying || Math.Abs(seconds - _lastReportedPosition) >= PositionThrottleSeconds)
            ShowPosition(seconds);
    }

    private void OnPlaybackService_DurationChanged()
    {
        RunOnUIThread(() => TotalDuration = Math.Max(0, _playbackService.Duration.TotalSeconds));
    }

    private void OnSettingChanged(Setting setting)
    {
        if (setting == PlayerSettings.PlayerButtons) RunOnUIThread(LoadPlayerButtonSettings);
        else if (setting == PlayerSettings.QueueDisplay)
            RunOnUIThread(() => QueueDisplaySettings = _settingsService.Get(PlayerSettings.QueueDisplay));
        else if (setting == PlayerSettings.ShowCoverArtInTrayFlyout)
            RunOnUIThread(() => OnPropertyChanged(nameof(IsTrayCoverArtVisible)));
    }

    partial void OnQueueDisplaySettingsChanging(QueueDisplaySettings value) =>
        QueueDisplaySettings.PropertyChanged -= OnQueueDisplaySettingChanged;

    partial void OnQueueDisplaySettingsChanged(QueueDisplaySettings value)
    {
        value.PropertyChanged += OnQueueDisplaySettingChanged;
        Queue.SetShowTotalDuration(value.ShowTotalDuration);
    }

    private void OnQueueDisplaySettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QueueDisplaySettings.ShowTotalDuration))
            Queue.SetShowTotalDuration(QueueDisplaySettings.ShowTotalDuration);
        _settingsService.Set(PlayerSettings.QueueDisplay, QueueDisplaySettings);
    }
}
