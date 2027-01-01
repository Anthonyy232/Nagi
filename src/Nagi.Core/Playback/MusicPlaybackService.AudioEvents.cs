using Microsoft.Extensions.Logging;
using Nagi.Core.Model;
using Nagi.Core.Settings;

namespace Nagi.Core.Playback;

public partial class MusicPlaybackService
{
    private void OnAudioPlayerPlaybackEnded() => FinishTrack(Duration);

    private void FinishTrack(TimeSpan duration)
    {
        _successor = null;
        var ended = CurrentTrack;
        var request = _requestCts.Token;
        var finishing = IsRequestPending ? Task.CompletedTask : EndListenSession(PlaybackEndReason.Finished, duration);
        RunInBackground(async () =>
        {
            await finishing;
            if (IsRequestPending || request.IsCancellationRequested)
            {
                while (IsRequestPending) await Task.WhenAny(_request);
                if (ended is null || !ReferenceEquals(CurrentTrack, ended) || PlayRequested) return;
                await EndListenSession(PlaybackEndReason.Finished, duration);
            }

            await RunPlaybackRequest(AdvanceAfterTrackEndAsync);
        }, "Moving on after the track ended");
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
        _logger.LogWarning("Audio playback failed. Stopping playback.");
        var song = CurrentTrack;
        RunInBackground(StopAsync, "Error recovery");
        if (song is { IsFromServer: true }) ServerSongFailed?.Invoke(song);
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

    private async Task ApplyReplayGainIfEnabledAsync()
    {
        _replayGainCts.Cancel();
        _replayGainCts = new CancellationTokenSource();
        var superseded = _replayGainCts.Token;
        var request = _requestCts.Token;
        var song = CurrentTrack;
        if (song == null) return;
        var isEnabled = _settingsService.Get(PlaybackSettings.VolumeNormalization);

        if (isEnabled && !ReferenceEquals(_trackGain?.Song, song))
        {
            var trackGain = new TrackGain(song, song.ReplayGainTrackGain, song.ReplayGainTrackPeak);
            if (!trackGain.GainDb.HasValue && !_transientTracks.ContainsKey(song.Id))
            {
                var refreshed = await _libraryReader.GetSongByIdAsync(song.Id);
                if (request.IsCancellationRequested || superseded.IsCancellationRequested) return;
                if (refreshed != null)
                    trackGain = trackGain with { GainDb = refreshed.ReplayGainTrackGain, Peak = refreshed.ReplayGainTrackPeak };
            }
            _trackGain = trackGain;
        }

        await _audioPlayer.SetReplayGainAsync(isEnabled ? _trackGain!.Adjustment : 0);
    }

    private sealed record TrackGain(Song Song, double? GainDb, double? Peak)
    {
        public double Adjustment => GainDb.HasValue && Peak is > 0
            ? Math.Min(GainDb.Value, -20 * Math.Log10(Peak.Value))
            : GainDb.GetValueOrDefault();
    }

    private void OnSettingChanged(Setting setting)
    {
        if (setting == PlaybackSettings.VolumeNormalization)
        {
            InvalidateSuccessor();
            RunInBackground(ApplyReplayGainIfEnabledAsync, "ReplayGain settings change");
        }
        else if (setting == PlaybackSettings.RestorePlaybackState)
            _ = SaveInBackground();
    }
}
