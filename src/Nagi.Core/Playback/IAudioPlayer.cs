using Nagi.Core.Model;

namespace Nagi.Core.Playback;

public interface IAudioPlayer : IDisposable
{
    event Action? PlaybackEnded;

    /// <summary>Raised instead of PlaybackEnded when a prepared song starts, with the previous track's duration.</summary>
    event Action<Song, TimeSpan>? NextTrackStarted;

    /// <summary>The previous track finished, but its prepared successor failed before becoming audible.</summary>
    event Action<Song, TimeSpan>? NextTrackFailed;

    event Action? PositionChanged;

    event Action? StateChanged;

    event Action? VolumeChanged;

    event Action? ErrorOccurred;

    event Action? MediaOpened;

    event Action? DurationChanged;

    bool IsPlaying { get; }

    bool IsOpening { get; }

    TimeSpan CurrentPosition { get; }

    TimeSpan Duration { get; }

    double Volume { get; }

    bool IsMuted { get; }

    string AudioOutputDeviceId { get; }

    bool SupportsExclusiveMode { get; }

    Task<IReadOnlyList<AudioOutputDeviceInfo>> GetAudioOutputDevicesAsync();

    Task<bool> SetAudioOutputDeviceAsync(string deviceId);

    Task LoadAsync(Song song, Uri? streamUri = null);

    /// <summary>Replace the local successor, or clear it with null. Loading or stopping also clears it.</summary>
    Task SetNextAsync(Song? song, double gainDb = 0);

    /// <returns>The accepted start position on first play, or null on resume or failure.</returns>
    Task<TimeSpan?> PlayAsync();

    Task PauseAsync();

    Task StopAsync();

    Task SeekAsync(TimeSpan position);

    Task SetVolumeAsync(double volume);

    Task SetMuteAsync(bool isMuted);

    Task SetPlaybackRateAsync(double rate);

    Task ApplyEqualizerSettingsAsync(EqualizerSettings settings);

    Task SetReplayGainAsync(double gainDb);
}
