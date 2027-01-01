using Microsoft.Extensions.Logging;
using Nagi.Core.Model;
using Nagi.Core.Settings;

namespace Nagi.Core.Playback;

public partial class MusicPlaybackService
{
    private void OnAudioPlayerPlaybackEnded() => FinishTrack(Duration);

    private void FinishTrack(TimeSpan duration)
    {
        if (_loadingRequest != null || CurrentTrack == null) return;
        _successor = null;
        _ = EndListenSession(PlaybackEndReason.Finished, duration);
        RunInBackground(async () =>
        {
            if (!await CanHandleTrackEndAsync()) return;
            await RunPlaybackRequest(AdvanceAfterTrackEndAsync);
        }, "Moving on after the track ended");
    }

    private async Task<bool> CanHandleTrackEndAsync()
    {
        if (!IsRequestPending) return true;
        var track = _trackVersion;
        var listen = _listen;
        while (IsRequestPending) await Task.WhenAny(_request);
        return !_isDisposed && track == _trackVersion && listen == _listen;
    }

    private void OnAudioPlayerStateChanged()
    {
        PlaybackStateChanged?.Invoke();
        UpdateMediaControlsStatus();
        UpdateMediaControlsTimeline(CurrentPosition);
    }

    private void OnAudioPlayerVolumeChanged()
    {
        VolumeStateChanged?.Invoke();
        _settingsService.Set(PlaybackSettings.Volume, _audioPlayer.Volume);
        _settingsService.Set(PlaybackSettings.IsMuted, _audioPlayer.IsMuted);
    }

    private void OnAudioPlayerPositionChanged()
    {
        PositionChanged?.Invoke();
        PrepareSuccessor();
        MaybeMarkEligibleForScrobbling();
        if (!_sessionCleared && _pendingSave is null && _timeProvider.GetElapsedTime(_lastSave) >= TimeSpan.FromSeconds(15) && IsPlaying)
            _ = SaveInBackground();
    }

    private void OnAudioPlayerDurationChanged()
    {
        DurationChanged?.Invoke();
        UpdateMediaControlsTimeline(CurrentPosition);
    }

    private void OnAudioPlayerErrorOccurred()
    {
        if (_loadingRequest != null || CurrentTrack is not { } song) return;
        RunInBackground(async () =>
        {
            if (!await CanHandleTrackEndAsync()) return;
            _logger.LogWarning("Audio playback failed. Stopping playback.");
            var stopping = StopAsync();
            if (song.IsFromServer) ServerSongFailed?.Invoke(song);
            await stopping;
        }, "Error recovery");
    }

    private void OnAudioPlayerMediaOpened()
    {
        if (CurrentTrack is { } song)
            RunInBackground(() => _mediaControls.SetNowPlayingAsync(song), "Media controls now playing");
        UpdateMediaControlsNavigation();
        UpdateMediaControlsTimeline(CurrentPosition);
    }

    private void OnMediaControlsPlayPressed()
    {
        if (!PlayRequested) RunInBackground(PlayPauseAsync, "Media controls Play");
    }

    private void OnMediaControlsPausePressed()
    {
        if (PlayRequested) RunInBackground(PlayPauseAsync, "Media controls Pause");
    }

    private void OnMediaControlsNextPressed()
    {
        RunInBackground(NextAsync, "Media controls Next");
    }

    private void OnMediaControlsPreviousPressed()
    {
        RunInBackground(PreviousAsync, "Media controls Previous");
    }

    private void OnMediaControlsSeekRequested(TimeSpan position)
    {
        if (position < TimeSpan.Zero || position > Duration)
        {
            _logger.LogDebug("Ignoring media controls seek to {Position} outside the track.", position);
            return;
        }

        RunInBackground(() => SeekAsync(position), "Media controls Seek");
    }

    private static double TrackGain(Song song) =>
        song.ReplayGainTrackGain is { } gain && song.ReplayGainTrackPeak is > 0 and { } peak
            ? Math.Min(gain, -20 * Math.Log10(peak))
            : song.ReplayGainTrackGain.GetValueOrDefault();

    private async Task ApplyReplayGainIfEnabledAsync(bool refresh)
    {
        if (refresh) ++_replayGainVersion;
        var song = CurrentTrack;
        if (song == null) return;
        var isEnabled = _settingsService.Get(PlaybackSettings.VolumeNormalization);

        if (isEnabled && refresh && !_transientTracks.ContainsKey(song.Id))
        {
            var track = _trackVersion;
            var version = _replayGainVersion;
            var updated = await _libraryReader.GetSongByIdAsync(song.Id);
            if (_isDisposed || version != _replayGainVersion || track != _trackVersion) return;
            if (updated != null)
            {
                song.ReplayGainTrackGain = updated.ReplayGainTrackGain;
                song.ReplayGainTrackPeak = updated.ReplayGainTrackPeak;
            }
        }

        await _audioPlayer.SetReplayGainAsync(isEnabled ? TrackGain(song) : 0);
    }

    private void OnSettingChanged(Setting setting)
    {
        if (setting == PlaybackSettings.VolumeNormalization)
        {
            InvalidateSuccessor();
            RunInBackground(() => ApplyReplayGainIfEnabledAsync(refresh: true), "ReplayGain settings change");
        }
        else if (setting == PlaybackSettings.RestorePlaybackState)
            _ = SaveInBackground();
    }
}
