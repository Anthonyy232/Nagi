using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Metadata;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Playlists;
using Nagi.Core.Settings;

namespace Nagi.Core.Playback;

public partial class MusicPlaybackService : IMusicPlaybackService
{
    private readonly IAudioPlayer _audioPlayer;
    private readonly ISystemMediaControls _mediaControls;
    private readonly ILibraryReader _libraryReader;
    private readonly ISmartPlaylistService _smartPlaylists;
    private readonly IListeningService _listening;
    private readonly ILogger<MusicPlaybackService> _logger;
    private readonly IMetadataService _metadataService;
    private readonly IFileSystemService _fileSystem;
    private readonly IMusicServerService _musicServers;
    private readonly SettingsService _settingsService;
    private readonly IPlaybackStateStore _playbackStateStore;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _pendingOperationsLock = new();

    private CancellationTokenSource _requestCts = new();
    private Task _request = Task.CompletedTask;
    private CancellationToken? _loadingRequest;
    private CancellationTokenSource _queueCts = new();
    private int _trackVersion;
    private int _replayGainVersion;
    private bool _isDisposed;
    private bool _isInitialized;
    private Task? _initializationTask;
    private PlaybackQueue _queue = new();
    private readonly TransientTrackCache _transientTracks = new();

    private PlaybackContext _currentContext = new(PlaybackContextType.Library, null);

    private readonly HashSet<Task> _pendingOperations = new();

    public MusicPlaybackService(
        SettingsService settingsService,
        IPlaybackStateStore playbackStateStore,
        IAudioPlayer audioPlayer,
        ISystemMediaControls mediaControls,
        ILibraryReader libraryReader,
        ISmartPlaylistService smartPlaylists,
        IListeningService listening,
        IMetadataService metadataService,
        IFileSystemService fileSystem,
        IMusicServerService musicServers,
        ILogger<MusicPlaybackService> logger, TimeProvider? timeProvider = null)
    {
        _fileSystem = fileSystem;
        _musicServers = musicServers;
        _settingsService = settingsService;
        _playbackStateStore = playbackStateStore;
        _audioPlayer = audioPlayer;
        _mediaControls = mediaControls;
        _libraryReader = libraryReader;
        _smartPlaylists = smartPlaylists;
        _listening = listening;
        _metadataService = metadataService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _audioPlayer.PlaybackEnded += OnAudioPlayerPlaybackEnded;
        _audioPlayer.NextTrackStarted += OnNextTrackStarted;
        _audioPlayer.NextTrackFailed += OnNextTrackFailed;
        _audioPlayer.StateChanged += OnAudioPlayerStateChanged;
        _audioPlayer.VolumeChanged += OnAudioPlayerVolumeChanged;
        _audioPlayer.PositionChanged += OnAudioPlayerPositionChanged;
        _audioPlayer.ErrorOccurred += OnAudioPlayerErrorOccurred;
        _audioPlayer.MediaOpened += OnAudioPlayerMediaOpened;
        _audioPlayer.DurationChanged += OnAudioPlayerDurationChanged;
        _mediaControls.PlayPressed += OnMediaControlsPlayPressed;
        _mediaControls.PausePressed += OnMediaControlsPausePressed;
        _mediaControls.NextPressed += OnMediaControlsNextPressed;
        _mediaControls.PreviousPressed += OnMediaControlsPreviousPressed;
        _mediaControls.SeekRequested += OnMediaControlsSeekRequested;

        _settingsService.SettingChanged += OnSettingChanged;
    }

    public Song? CurrentTrack
    {
        get;
        private set
        {
            field = value;
            ++_trackVersion;
        }
    }

    public bool IsPlaying => _audioPlayer.IsPlaying;
    public bool IsOpening => _audioPlayer.IsOpening;
    private bool PlayRequested => IsPlaying || IsOpening;
    public TimeSpan CurrentPosition =>
        CurrentTrack is null || _loadingRequest != null ? TimeSpan.Zero : _audioPlayer.CurrentPosition;
    public TimeSpan Duration
    {
        get
        {
            if (CurrentTrack is not { } track) return TimeSpan.Zero;
            if (_loadingRequest != null) return track.Duration;
            var duration = _audioPlayer.Duration;
            return duration > TimeSpan.Zero ? duration : track.Duration;
        }
    }

    public double Volume => _audioPlayer.Volume;
    public bool IsMuted => _audioPlayer.IsMuted;
    public IReadOnlyList<Guid> PlayOrder => _queue.PlayOrder;
    public IReadOnlyList<Guid> UpcomingQueue => _queue.Upcoming(Wraps);
    public Guid? NextTrackId => AdjacentId(forward: true);
    public bool IsShuffleEnabled => _queue.IsShuffled;
    public RepeatMode CurrentRepeatMode { get; private set; } = RepeatMode.Off;
    public double PlaybackRate { get; private set; } = 1.0;
    public event Action? TrackChanged;
    public event Action? PlaybackStateChanged;
    public event Action? VolumeStateChanged;
    public event Action? ShuffleModeChanged;
    public event Action? RepeatModeChanged;
    public event Action? QueueChanged;
    public event Action? PositionChanged;
    public event Action? DurationChanged;
    public event Action? ScrobbleEligibilityReached;
    public event Action<Song>? ServerSongFailed;

    public Task InitializeAsync(bool restoreLastSession = true)
    {
        if (_isDisposed) return Task.CompletedTask;
        if (_initializationTask != null) return _initializationTask;
        _initializationTask = InitializeCoreAsync(restoreLastSession);
        TrackPendingOperation(_initializationTask);
        return _initializationTask;
    }

    private async Task InitializeCoreAsync(bool restoreLastSession)
    {
        _logger.LogDebug("Initializing MusicPlaybackService...");

        var savedState = restoreLastSession && _settingsService.Get(PlaybackSettings.RestorePlaybackState)
            ? await _playbackStateStore.LoadAsync()
            : null;
        if (_isDisposed) return;

        try
        {
            var isMuted = _settingsService.Get(PlaybackSettings.IsMuted);
            await _audioPlayer.SetVolumeAsync(_settingsService.Get(PlaybackSettings.Volume));
            if (_isDisposed) return;
            await _audioPlayer.SetMuteAsync(isMuted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The audio player failed to start, so nothing can play.");
        }

        if (_isDisposed) return;
        var shuffle = _settingsService.Get(PlaybackSettings.IsShuffleEnabled);
        CurrentRepeatMode = _settingsService.Get(PlaybackSettings.RepeatMode);

        var restoredSuccessfully = false;
        if (savedState != null && _settingsService.Get(PlaybackSettings.RestorePlaybackState))
        {
            try
            {
                restoredSuccessfully = await RestoreInternalPlaybackStateAsync(savedState, shuffle);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not restore the last session.");
            }
        }

        if (_isDisposed) return;
        if (!restoredSuccessfully)
        {
            ClearQueuesInternal();
            _queue.SetShuffled(shuffle);
        }
        _logger.LogDebug("MusicPlaybackService initialized. Session restored: {IsRestored}", restoredSuccessfully);

        _isInitialized = true;
        UpdateMediaControlsNavigation();

        VolumeStateChanged?.Invoke();
        ShuffleModeChanged?.Invoke();
        RepeatModeChanged?.Invoke();
        QueueChanged?.Invoke();
        TrackChanged?.Invoke();
        PlaybackStateChanged?.Invoke();
        PositionChanged?.Invoke();
    }

    public Task PlayAsync(Guid songId) => PlayAsync([songId]);

    public Task PlayAsync(IEnumerable<Guid> songIds, int startIndex = 0, bool? startShuffled = null, PlaybackContext? context = null) =>
        RunPlaybackRequest(request => PlayInternalAsync(songIds, startIndex, startShuffled, context, request));

    private async Task PlayInternalAsync(IEnumerable<Guid> songIds, int startIndex, bool? startShuffled, PlaybackContext? context, CancellationToken request, IReadOnlyList<Guid>? shuffleOrder = null, ShuffleMode mode = ShuffleMode.Random)
    {
        var requestedIds = songIds as IReadOnlyList<Guid> ?? songIds.ToList();
        var requestedStartId = startIndex >= 0 && startIndex < requestedIds.Count ? requestedIds[startIndex] : Guid.Empty;
        var queue = new PlaybackQueue();
        queue.Replace(requestedIds, startShuffled ?? IsShuffleEnabled, startShuffled == true ? null : requestedStartId, shuffleOrder);
        if (queue.CurrentId is not { } currentId) return;
        CancelQueueEdits();

        _logger.LogDebug(
            "Playing a new queue of {SongCount} songs. Start index: {StartIndex}, Shuffled: {IsShuffled}",
            queue.Count, queue.CurrentPosition, startShuffled);

        var replacement = new QueueReplacement(queue, context ?? new PlaybackContext(PlaybackContextType.Library, null), mode);
        await PlayQueueItemInternalAsync(currentId, request, replacement);
    }

    private sealed record QueueReplacement(PlaybackQueue Queue, PlaybackContext Context, ShuffleMode Mode);

    private void ReplaceQueue(QueueReplacement replacement)
    {
        _currentContext = replacement.Context;
        if (StopMode is PlaybackStopMode.AfterTrack or PlaybackStopMode.EndOfQueue) ScheduleStop(PlaybackStopMode.Off);
        var wasShuffled = IsShuffleEnabled;
        _queue = replacement.Queue;
        SetShuffleMode(replacement.Mode, wasShuffled);
        CommitQueueChanges();
    }

    public Task PlayPauseAsync() =>
        RunPlaybackRequest(PlayPauseInternalAsync);

    private async Task PlayPauseInternalAsync(CancellationToken request)
    {
        if (PlayRequested)
        {
            await _audioPlayer.PauseAsync();
            if (!request.IsCancellationRequested) _ = SaveInBackground();
            return;
        }

        if (CurrentTrack is { } song)
        {
            await ResumeLoadedTrackAsync(song, request);
            return;
        }

        var resumeId = _queue.CurrentId ?? _queue.PlayOrder.FirstOrDefault();
        if (resumeId != Guid.Empty) await PlayQueueItemInternalAsync(resumeId, request);
    }

    private async Task ResumeLoadedTrackAsync(Song song, CancellationToken request)
    {
        var restored = _listen == null;
        if (restored)
        {
            var listenId = await StartListenAsync(song, _currentContext);
            if (request.IsCancellationRequested)
            {
                await AbandonListenAsync(listenId);
                return;
            }
            BeginListen(listenId);
        }
        await StartAudioAsync(request, refreshGain: restored);
    }

    private async Task StartAudioAsync(CancellationToken request, bool refreshGain = false)
    {
        await ApplyReplayGainIfEnabledAsync(refreshGain);
        if (request.IsCancellationRequested) return;

        var listenId = CurrentListenHistoryId;
        var start = await _audioPlayer.PlayAsync();
        if (CurrentListenHistoryId == listenId) _listenStartPosition ??= start;
    }

    internal Task StopAsync() =>
        RunPlaybackRequest(StopInternalAsync);

    private async Task StopInternalAsync(CancellationToken request)
    {
        _successor = null;
        ScheduleStop(PlaybackStopMode.Off);
        _ = EndListenSession(PlaybackEndReason.PausedAndAbandoned);

        CurrentTrack = null;
        ScheduleSave();
        TrackChanged?.Invoke();
        PositionChanged?.Invoke();
        _mediaControls.Clear();
        UpdateMediaControlsNavigation();

        await _audioPlayer.StopAsync();
    }

    public Task NextAsync() =>
        RunPlaybackRequest(request => PlayAdjacentAsync(Navigation.Forward, request));

    public Task PreviousAsync() =>
        RunPlaybackRequest(PreviousInternalAsync);

    private async Task PreviousInternalAsync(CancellationToken request)
    {
        if (CurrentTrack is { } song && CurrentPosition.TotalSeconds > 3)
        {
            var track = _trackVersion;
            await SeekAsync(TimeSpan.Zero);
            if (request.IsCancellationRequested || track != _trackVersion) return;
            if (_listenStartPosition.HasValue) _listenStartPosition = TimeSpan.Zero;
            if (!PlayRequested) await ResumeLoadedTrackAsync(song, request);
            return;
        }

        await PlayAdjacentAsync(Navigation.Backward, request);
    }

    private bool IsOffQueuePosition => CurrentTrack?.Id != _queue.CurrentId;

    private Guid? AdjacentId(bool forward) => IsOffQueuePosition ? _queue.CurrentId : _queue.GetAdjacent(forward, Wraps);

    private enum Navigation { Forward, Backward, Automatic }

    private async Task PlayAdjacentAsync(Navigation navigation, CancellationToken request)
    {
        if (AdjacentId(navigation == Navigation.Forward) is { } id)
            await PlayQueueItemInternalAsync(id, request, navigation: navigation);
        else if (CurrentTrack != null) await StopInternalAsync(request);
    }

    private async Task AdvanceAfterTrackEndAsync(CancellationToken request)
    {
        var endedTrack = _trackVersion;
        while (!request.IsCancellationRequested && endedTrack == _trackVersion)
        {
            if (NaturalSuccessor() is not { } id)
            {
                await StopInternalAsync(request);
                return;
            }
            await PlayQueueItemInternalAsync(id, request, navigation: Navigation.Automatic);
        }
    }

    public async Task SeekAsync(TimeSpan position)
    {
        if (CurrentTrack == null) return;
        var track = _trackVersion;
        var request = _requestCts.Token;
        await _audioPlayer.SeekAsync(position);
        if (request.IsCancellationRequested || track != _trackVersion) return;
        UpdateMediaControlsTimeline(position);
        if (!IsPlaying)
        {
            PositionChanged?.Invoke();
            ScheduleSave();
        }
    }

    public async Task<bool> PlayScopeAsync(SongScope scope, bool? startShuffled = null)
    {
        var isEmpty = false;
        await RunPlaybackRequest(async request =>
        {
            var songIds = await _libraryReader.GetSongIdsAsync(scope, null, PlayOrderOf(scope), request);
            if (request.IsCancellationRequested) return;
            isEmpty = songIds.Count == 0;
            await PlayInternalAsync(songIds, 0, startShuffled, PlaybackContext.Of(scope), request);
        });
        return !isEmpty;
    }

    private static SongSortOrder PlayOrderOf(SongScope scope) => scope switch
    {
        SongScope.Album => SongSortOrder.TrackNumberAsc,
        SongScope.Playlist => SongSortOrder.PlaylistOrder,
        _ => SongSortOrder.TitleAsc
    };

    public async Task<bool> PlaySmartPlaylistAsync(Guid smartPlaylistId)
    {
        var isEmpty = false;
        await RunPlaybackRequest(async request =>
        {
            var songIds = await _smartPlaylists.GetMatchingSongIdsAsync(smartPlaylistId, token: request);
            if (request.IsCancellationRequested) return;
            isEmpty = songIds.Count == 0;
            await PlayInternalAsync(songIds, 0, null, new PlaybackContext(PlaybackContextType.SmartPlaylist, smartPlaylistId), request);
        });
        return !isEmpty;
    }

    public Task SetVolumeAsync(double volume) => _audioPlayer.SetVolumeAsync(volume);

    public Task ToggleMuteAsync() => _audioPlayer.SetMuteAsync(!_audioPlayer.IsMuted);

    public async Task SetPlaybackRateAsync(double rate)
    {
        if (!double.IsFinite(rate) || rate <= 0) return;
        await _audioPlayer.SetPlaybackRateAsync(rate);
        PlaybackRate = rate;
    }

    public Task SetShuffleAsync(bool enable)
    {
        if (IsShuffleEnabled == enable) return Task.CompletedTask;

        _queue.SetShuffled(enable);
        _logger.LogDebug("Shuffle mode set to {ShuffleState}", IsShuffleEnabled);
        CommitQueueChanges();
        SetShuffleMode(ShuffleMode.Random, wasShuffled: !enable);
        return Task.CompletedTask;
    }

    public Task SetRepeatModeAsync(RepeatMode mode)
    {
        if (CurrentRepeatMode == mode) return Task.CompletedTask;

        CurrentRepeatMode = mode;
        ReconcileSuccessor();
        _logger.LogDebug("Repeat mode set to {RepeatMode}", CurrentRepeatMode);
        _settingsService.Set(PlaybackSettings.RepeatMode, CurrentRepeatMode);
        RepeatModeChanged?.Invoke();
        UpdateMediaControlsNavigation();
        return Task.CompletedTask;
    }

    public Task PlayQueueItemAsync(Guid songId) =>
        RunPlaybackRequest(request => PlayQueueItemInternalAsync(songId, request));

    private async Task PlayQueueItemInternalAsync(Guid songId, CancellationToken request,
        QueueReplacement? replacement = null, PlaybackContext? context = null, Navigation navigation = Navigation.Forward)
    {
        var queue = replacement?.Queue ?? _queue;
        const int maxSkipAttempts = 20;
        Guid? candidate = songId;
        var tried = songId;
        var skipCount = 0;
        Song? song = null;
        QueueSelection? selection = null;
        var automatic = navigation == Navigation.Automatic;
        var originalOrder = (_queueId, AutomaticRepeatMode);

        bool Superseded()
        {
            if (request.IsCancellationRequested) return true;
            if (!automatic) return false;
            if (NaturalSuccessor() != songId) return true;
            return skipCount > 0 && originalOrder != (_queueId, AutomaticRepeatMode);
        }

        while (skipCount < maxSkipAttempts && candidate is { } id)
        {
            tried = id;
            selection = null;
            var prepared = replacement == null && _successor?.Id == id ? _successor : null;
            if (prepared != null) selection = prepared.Selection = new QueueSelection(request);
            song = prepared?.Song ?? _transientTracks.GetValueOrDefault(id) ?? await _libraryReader.GetSongByIdAsync(id);
            if (Superseded() || selection?.Started == true) return;
            if (song != null) break;
            if (selection != null) InvalidateSuccessor();

            _logger.LogWarning("Skipping song {SongId} with missing metadata. (Skip {SkipCount}/{MaxSkip})",
                id, skipCount + 1, maxSkipAttempts);
            skipCount++;
            candidate = automatic ? NaturalSuccessor(afterMissing: id)
                : queue.GetAdjacent(navigation == Navigation.Forward, Wraps, from: id);
        }

        if (song == null)
        {
            _logger.LogError("Failed to find playable track after skipping {SkipCount} deleted songs. Stopping playback.", skipCount);
            await StopAtAsync(tried, replacement, request);
            return;
        }

        var streamUri = await _musicServers.GetStreamUriAsync(song);
        if (Superseded() || selection?.Started == true) return;
        if (song.IsFromServer && streamUri is null)
        {
            await StopAtAsync(song.Id, replacement, request);
            ServerSongFailed?.Invoke(song);
            return;
        }

        var listen = StartListenAsync(song, replacement?.Context ?? context ?? _currentContext);
        if (selection != null) selection.Listen = listen;
        var listenId = await listen;
        if (selection?.Started == true) return;
        if (Superseded() || !queue.Contains(song.Id))
        {
            await AbandonListenAsync(listenId);
            return;
        }

        queue.SetCurrent(song.Id);
        if (replacement is not null) ReplaceQueue(replacement);
        else if (context is not null) _currentContext = context;
        _ = EndListenSession(PlaybackEndReason.Skipped);
        BeginListen(listenId);
        _loadingRequest = request;
        _successor = null;
        CurrentTrack = song;
        TrackChanged?.Invoke();
        _logger.LogDebug("Now playing '{SongTitle}' (position {Position} of {Count})",
            song.Title, _queue.CurrentPosition, _queue.Count);

        await _audioPlayer.LoadAsync(song, streamUri);
        if (_loadingRequest != request) return;
        _loadingRequest = null;
        ScheduleSave();
        if (!request.IsCancellationRequested) await StartAudioAsync(request);
    }

    private async Task StopAtAsync(Guid songId, QueueReplacement? replacement, CancellationToken request)
    {
        if (!(replacement?.Queue ?? _queue).Contains(songId)) return;
        if (replacement is not null) ReplaceQueue(replacement);
        _queue.SetCurrent(songId);
        await StopInternalAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();

        try
        {
            await AwaitPendingOperationsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A pending playback request failed during disposal.");
        }

        await EndListenSession(PlaybackEndReason.PausedAndAbandoned);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _pendingSave?.Cancel();
        _stopTimerCts?.Cancel();
        _requestCts.Cancel();
        _queueCts.Cancel();

        _audioPlayer.PlaybackEnded -= OnAudioPlayerPlaybackEnded;
        _audioPlayer.NextTrackStarted -= OnNextTrackStarted;
        _audioPlayer.NextTrackFailed -= OnNextTrackFailed;
        _audioPlayer.StateChanged -= OnAudioPlayerStateChanged;
        _audioPlayer.VolumeChanged -= OnAudioPlayerVolumeChanged;
        _audioPlayer.PositionChanged -= OnAudioPlayerPositionChanged;
        _audioPlayer.ErrorOccurred -= OnAudioPlayerErrorOccurred;
        _audioPlayer.MediaOpened -= OnAudioPlayerMediaOpened;
        _audioPlayer.DurationChanged -= OnAudioPlayerDurationChanged;
        _mediaControls.PlayPressed -= OnMediaControlsPlayPressed;
        _mediaControls.PausePressed -= OnMediaControlsPausePressed;
        _mediaControls.NextPressed -= OnMediaControlsNextPressed;
        _mediaControls.PreviousPressed -= OnMediaControlsPreviousPressed;
        _mediaControls.SeekRequested -= OnMediaControlsSeekRequested;
        _settingsService.SettingChanged -= OnSettingChanged;
    }

    public bool CanGoNext => NextTrackId is not null;

    public bool CanGoPrevious => CurrentTrack is not null || AdjacentId(forward: false) is not null;

    private bool Wraps => CurrentRepeatMode != RepeatMode.Off;

    private void UpdateMediaControlsNavigation() => _mediaControls.SetNavigationEnabled(CanGoNext, CanGoPrevious);

    private void UpdateMediaControlsStatus()
    {
        if (CurrentTrack is null) return;
        _mediaControls.SetPlaybackStatus(IsOpening ? SystemMediaPlaybackStatus.Changing
            : IsPlaying ? SystemMediaPlaybackStatus.Playing
            : SystemMediaPlaybackStatus.Paused);
    }

    private void UpdateMediaControlsTimeline(TimeSpan position)
    {
        if (CurrentTrack != null) _mediaControls.SetTimeline(position, Duration);
    }

    private Task RunPlaybackRequest(Func<CancellationToken, Task> action)
    {
        if (_isDisposed) return Task.CompletedTask;
        _requestCts.Cancel();
        _requestCts = new CancellationTokenSource();
        var request = _requestCts.Token;
        _request = RunAsync();
        TrackPendingOperation(_request);
        return _request;

        async Task RunAsync()
        {
            try
            {
                await action(request).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
        }
    }

    private bool IsRequestPending => !_request.IsCompleted;

    private void CancelQueueEdits()
    {
        _queueCts.Cancel();
        _queueCts = new CancellationTokenSource();
    }

    private Task RunInBackground(Func<Task> asyncAction, string operationName)
    {
        var task = ExecuteAsync();
        TrackPendingOperation(task);
        return task;

        async Task ExecuteAsync()
        {
            try
            {
                await asyncAction();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in background operation: {Operation}", operationName);
            }
        }
    }

    private void TrackPendingOperation(Task task)
    {
        lock (_pendingOperationsLock)
        {
            _pendingOperations.Add(task);
        }

        _ = task.ContinueWith(
            _ =>
            {
                lock (_pendingOperationsLock)
                {
                    _pendingOperations.Remove(task);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    internal Task AwaitPendingOperationsAsync()
    {
        Task[] pending;
        lock (_pendingOperationsLock)
        {
            if (_pendingOperations.Count == 0)
                return Task.CompletedTask;

            pending = _pendingOperations.ToArray();
        }

        return Task.WhenAll(pending);
    }
}
