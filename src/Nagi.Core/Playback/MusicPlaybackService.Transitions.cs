using Nagi.Core.Model;

namespace Nagi.Core.Playback;

public partial class MusicPlaybackService
{
    private sealed class Successor(Guid id)
    {
        public Guid Id { get; } = id;
        public Song? Song { get; set; }
        public QueueSelection? Selection { get; set; }
    }

    private sealed class QueueSelection(CancellationToken request)
    {
        public CancellationToken Request { get; } = request;
        public Task<long?>? Listen { get; set; }
        public bool Started { get; set; }
    }

    private Successor? _successor;

    private RepeatMode AutomaticRepeatMode =>
        StopMode == PlaybackStopMode.EndOfQueue ? RepeatMode.Off : CurrentRepeatMode;

    private Guid? NaturalSuccessor(Guid? afterMissing = null)
    {
        if (StopMode == PlaybackStopMode.AfterTrack) return null;
        if (afterMissing == null && (IsOffQueuePosition || AutomaticRepeatMode == RepeatMode.RepeatOne))
            return _queue.CurrentId;
        return _queue.GetAdjacent(forward: true, wrap: AutomaticRepeatMode == RepeatMode.RepeatAll, from: afterMissing);
    }

    private void PrepareSuccessor()
    {
        if (_successor != null || IsRequestPending || !IsPlaying || CurrentTrack is not { IsFromServer: false }) return;
        var duration = Duration;
        if (duration <= TimeSpan.Zero || duration - CurrentPosition > TimeSpan.FromSeconds(8)) return;
        if (NaturalSuccessor() is not { } id) return;

        var pending = _successor = new Successor(id);
        RunInBackground(async () =>
        {
            var song = _transientTracks.GetValueOrDefault(id) ?? await Task.Run(() => _libraryReader.GetSongByIdAsync(id));
            if (_isDisposed || pending != _successor || song is not { IsFromServer: false }) return;
            pending.Song = song;
            var gain = _settingsService.Get(PlaybackSettings.VolumeNormalization) ? TrackGain(song) : 0;
            await _audioPlayer.SetNextAsync(song, gain);
        }, "Preparing the next local track");
    }

    private void ReconcileSuccessor()
    {
        if (_successor is { } next && next.Id != NaturalSuccessor()) InvalidateSuccessor();
    }

    private void InvalidateSuccessor()
    {
        var previous = _successor;
        _successor = null;
        if (previous?.Song != null) RunInBackground(() => _audioPlayer.SetNextAsync(null), "Clearing the next track");
    }

    private Successor? CompletePreviousTrack(Song song, TimeSpan previousDuration)
    {
        if (CurrentTrack == null || _loadingRequest != null) return null;
        if (previousDuration <= TimeSpan.Zero) previousDuration = CurrentTrack.Duration;
        if (_successor is not { } next || !ReferenceEquals(next.Song, song) || NaturalSuccessor() != song.Id)
        {
            FinishTrack(previousDuration);
            return null;
        }

        _successor = null;
        _ = EndListenSession(PlaybackEndReason.Finished, previousDuration);
        _queue.SetCurrent(song.Id);
        return next;
    }

    private void OnNextTrackFailed(Song song, TimeSpan previousDuration)
    {
        if (CompletePreviousTrack(song, previousDuration) is not { } next) return;
        RunInBackground(IsRequestPending && next.Selection?.Request != _requestCts.Token
            ? () => StopInternalAsync(_requestCts.Token)
            : StopAsync, "Stopping at the failed track");
    }

    private void OnNextTrackStarted(Song song, TimeSpan previousDuration)
    {
        if (CompletePreviousTrack(song, previousDuration) is not { } next) return;
        var selection = next.Selection;
        if (selection?.Request.IsCancellationRequested == true) selection = null;
        if (selection != null) selection.Started = true;
        CurrentTrack = song;
        RunInBackground(() => StartSuccessorListenAsync(song, selection?.Listen), "Starting the next listen");
        TrackChanged?.Invoke();
        ScheduleSave();
    }
}
