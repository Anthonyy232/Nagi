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

    private Guid? NaturalSuccessor()
    {
        if (StopMode == PlaybackStopMode.AfterTrack) return null;
        var repeat = StopMode == PlaybackStopMode.EndOfQueue ? RepeatMode.Off : CurrentRepeatMode;
        return IsOffQueuePosition || repeat == RepeatMode.RepeatOne
            ? _queue.CurrentId
            : _queue.GetAdjacent(forward: true, wrap: repeat == RepeatMode.RepeatAll);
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
            var song = _transientTracks.GetValueOrDefault(id) ?? await _libraryReader.GetSongByIdAsync(id);
            if (_isDisposed || pending != _successor || song is not { IsFromServer: false }) return;
            pending.Song = song;
            var gain = _settingsService.Get(PlaybackSettings.VolumeNormalization)
                ? new TrackGain(song, song.ReplayGainTrackGain, song.ReplayGainTrackPeak).Adjustment
                : 0;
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
        _replayGainCts.Cancel();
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
        _trackGain = null;
        RunInBackground(() => StartSuccessorListenAsync(song, selection?.Listen), "Starting the next listen");
        TrackChanged?.Invoke();
        ScheduleSave();
    }
}
