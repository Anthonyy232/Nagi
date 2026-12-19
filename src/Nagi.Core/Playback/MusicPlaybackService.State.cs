using Microsoft.Extensions.Logging;

namespace Nagi.Core.Playback;

public partial class MusicPlaybackService
{
    public async Task SavePlaybackStateAsync()
    {
        if (!_settingsService.Get(PlaybackSettings.RestorePlaybackState))
        {
            _playbackStateStore.Clear();
            return;
        }
        if (!_isInitialized) return;

        var position = _queue.CurrentId is { } id && !_transientTracks.ContainsKey(id) ? id : (Guid?)null;
        var state = new PlaybackState
        {
            PlaybackQueueTrackIds = SavedOrder(_queue.Order),
            ShuffledQueueTrackIds = IsShuffleEnabled ? SavedOrder(_queue.PlayOrder) : [],
            ShuffleMode = CurrentShuffleMode,
            PositionId = position,
            IsLoaded = position is not null && CurrentTrack?.Id == position
        };
        await _playbackStateStore.SaveAsync(state);

        List<Guid> SavedOrder(IReadOnlyList<Guid> order) => _transientTracks.IsEmpty
            ? order.ToList()
            : order.Where(id => !_transientTracks.ContainsKey(id)).ToList();
    }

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
        var restoredIds = savedIds.Count == libraryIds.Count ? savedIds : savedIds.Where(libraryIds.Contains).ToList();
        SetShuffleMode(Enum.IsDefined(state.ShuffleMode) ? state.ShuffleMode : ShuffleMode.Random, IsShuffleEnabled);

        List<Guid>? shuffledOrder = null;
        if (shuffle && state.ShuffledQueueTrackIds is { Count: > 0 } savedShuffle)
        {
            var candidates = savedShuffle.Count == libraryIds.Count ? savedShuffle : savedShuffle.Where(libraryIds.Contains).ToList();
            if (candidates.Count == libraryIds.Count && libraryIds.SetEquals(candidates)) shuffledOrder = candidates;
        }
        _queue.Replace(restoredIds, shuffle, startId: null, shuffledOrder);

        if (state.PositionId is not { } positionId || !_queue.Contains(positionId)) return true;
        _queue.SetCurrent(positionId);
        if (!state.IsLoaded) return true;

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
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load the last song, so the session is restored stopped.");
            CurrentTrack = null;
        }
        return true;
    }
}
