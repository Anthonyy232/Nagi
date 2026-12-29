using Microsoft.Extensions.Logging;

namespace Nagi.Core.Playback;

public partial class MusicPlaybackService
{
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private CancellationTokenSource? _pendingSave;
    private Guid _queueId = Guid.NewGuid();
    private Guid? _savedQueueId;
    private bool _sessionCleared;
    private long _lastSave;
    private bool _loadingTrack;

    private void ScheduleSave()
    {
        if (!_isInitialized || _isDisposed || _pendingSave != null || _sessionCleared) return;
        _pendingSave = new CancellationTokenSource();
        _ = SaveAfterChangesAsync(_pendingSave.Token);
    }

    private async Task SaveAfterChangesAsync(CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), _timeProvider, cancellation);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!cancellation.IsCancellationRequested) await SaveInBackground();
    }

    private Task SaveInBackground() => RunInBackground(SavePlaybackStateAsync, "Saving playback state");

    public async Task SavePlaybackStateAsync()
    {
        _pendingSave?.Cancel();
        _pendingSave = null;
        await _saveLock.WaitAsync();
        try
        {
            await SaveSessionAsync();
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private async Task SaveSessionAsync()
    {
        _lastSave = _timeProvider.GetTimestamp();
        if (!_settingsService.Get(PlaybackSettings.RestorePlaybackState))
        {
            _savedQueueId = null;
            if (!_sessionCleared) _playbackStateStore.Clear();
            _sessionCleared = true;
            return;
        }
        _sessionCleared = false;
        if (!_isInitialized) return;

        var position = _queue.CurrentId is { } id && !_transientTracks.ContainsKey(id) ? id : (Guid?)null;
        var loaded = position is not null && CurrentTrack?.Id == position;
        var elapsed = loaded && !_loadingTrack && !IsOpening ? ValidPosition(CurrentPosition, Duration) : TimeSpan.Zero;
        if (_savedQueueId == _queueId)
        {
            await _playbackStateStore.SavePositionAsync(new PlaybackPosition(_queueId, position, loaded, elapsed));
            return;
        }

        var state = new PlaybackState
        {
            QueueId = _queueId,
            PlaybackQueueTrackIds = SavedOrder(_queue.Order),
            ShuffledQueueTrackIds = IsShuffleEnabled ? SavedOrder(_queue.PlayOrder) : [],
            ShuffleMode = CurrentShuffleMode,
            PositionId = position,
            IsLoaded = loaded,
            Elapsed = elapsed
        };
        await _playbackStateStore.SaveAsync(state);
        _savedQueueId = state.QueueId;

        List<Guid> SavedOrder(IReadOnlyList<Guid> order) => _transientTracks.IsEmpty
            ? order.ToList()
            : order.Where(id => !_transientTracks.ContainsKey(id)).ToList();
    }

    private static TimeSpan ValidPosition(TimeSpan elapsed, TimeSpan duration) =>
        elapsed > TimeSpan.Zero && elapsed < duration ? elapsed : TimeSpan.Zero;

    private async Task<bool> RestoreInternalPlaybackStateAsync(PlaybackState state, bool shuffle)
    {
        _logger.LogDebug("Attempting to restore previous playback state.");
        var savedIds = state.PlaybackQueueTrackIds;
        if (savedIds is not { Count: > 0 }) return false;
        var libraryIds = await Task.Run(() => _libraryReader.GetExistingSongIdsAsync(savedIds));
        if (_isDisposed) return false;
        if (libraryIds.Count < savedIds.Count)
            _logger.LogWarning("Dropped {Count} missing or duplicate songs from the restored queue.",
                savedIds.Count - libraryIds.Count);

        if (libraryIds.Count == 0) return false;
        SetShuffleMode(Enum.IsDefined(state.ShuffleMode) ? state.ShuffleMode : ShuffleMode.Random, IsShuffleEnabled);
        if (_queue.Restore(state, libraryIds, shuffle) is not { } positionId || !state.IsLoaded) return true;

        var song = await Task.Run(() => _libraryReader.GetSongByIdAsync(positionId));
        if (_isDisposed) return false;
        if (song is null) return true;
        var streamUri = await _musicServers.GetStreamUriAsync(song);
        if (_isDisposed) return false;
        if (song.IsFromServer && streamUri is null) return true;
        CurrentTrack = song;
        try
        {
            await _audioPlayer.LoadAsync(song, streamUri);
            var elapsed = ValidPosition(state.Elapsed, song.Duration);
            if (!_isDisposed && elapsed > TimeSpan.Zero)
            {
                await _audioPlayer.SeekAsync(elapsed);
                _restoredOffset = elapsed;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load the last song, so the session is restored stopped.");
            CurrentTrack = null;
        }
        return true;
    }
}
