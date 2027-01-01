using Nagi.Core.Listening;
using Nagi.Core.Model;

namespace Nagi.Core.Playback;

public partial class MusicPlaybackService
{
    private bool _isEligibilityMarked;
    private TimeSpan? _listenStartPosition;
    private Task<long?>? _listen;

    public long? CurrentListenHistoryId => _listen is { IsCompletedSuccessfully: true } listen ? listen.Result : null;

    private async Task StartSuccessorListenAsync(Song song)
    {
        var pending = _listen = StartListenAsync(song, _currentContext, CancellationToken.None);
        _isEligibilityMarked = false;
        _listenStartPosition = TimeSpan.Zero;
        if (await pending != null && _listen == pending && !_isDisposed) PlaybackStateChanged?.Invoke();
    }

    private async Task<long?> StartListenAsync(Song song, PlaybackContext context, CancellationToken request)
    {
        if (_transientTracks.ContainsKey(song.Id)) return null;
        var sessionId = await _listening.StartListenSessionAsync(song.Id, context);
        if (request.IsCancellationRequested) await AbandonListenAsync(sessionId);
        return sessionId;
    }

    private Task AbandonListenAsync(long? sessionId) => sessionId is { } id
        ? _listening.FinalizeListenSessionAsync(id, TimeSpan.Zero, PlaybackEndReason.PausedAndAbandoned)
        : Task.CompletedTask;

    private void BeginListen(long? sessionId)
    {
        _listen = Task.FromResult(sessionId);
        _listenStartPosition = null;
        _isEligibilityMarked = false;
    }

    private TimeSpan ListenDuration(TimeSpan position) =>
        _listenStartPosition is { } start && position > start ? position - start : TimeSpan.Zero;

    private Task EndListenSession(PlaybackEndReason reason, TimeSpan? position = null)
    {
        if (_listen is not { } listen) return Task.CompletedTask;
        _listen = null;
        var listened = ListenDuration(position ?? _audioPlayer.CurrentPosition);
        return RunInBackground(async () =>
        {
            if (await listen is { } sessionId)
                await _listening.FinalizeListenSessionAsync(sessionId, listened, reason);
        }, "Finalizing a listen");
    }

    private void MaybeMarkEligibleForScrobbling()
    {
        if (IsRequestPending || _isEligibilityMarked || !CurrentListenHistoryId.HasValue) return;

        if (!ListenRules.IsEligible(Duration, ListenDuration(_audioPlayer.CurrentPosition))) return;

        _isEligibilityMarked = true;
        var sessionId = CurrentListenHistoryId.Value;
        RunInBackground(
            async () =>
            {
                try
                {
                    if (await _listening.MarkListenAsEligibleForScrobblingAsync(sessionId) && !_isDisposed)
                        ScrobbleEligibilityReached?.Invoke();
                }
                catch
                {
                    if (CurrentListenHistoryId == sessionId) _isEligibilityMarked = false;
                    throw;
                }
            },
            "Mark listen eligible for scrobbling");
    }
}
