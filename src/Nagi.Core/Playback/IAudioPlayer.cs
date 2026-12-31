using Nagi.Core.Model;

namespace Nagi.Core.Playback;

public interface IAudioPlayer : IDisposable
{
    event Action? PlaybackEnded;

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

    Task<IReadOnlyList<AudioOutputDeviceInfo>> GetAudioOutputDevicesAsync();

    Task<bool> SetAudioOutputDeviceAsync(string deviceId);

    Task LoadAsync(Song song, Uri? streamUri = null);

    /// <returns>The accepted start position on first play, or null on resume or failure.</returns>
    Task<TimeSpan?> PlayAsync();

    Task PauseAsync();

    Task StopAsync();

    Task SeekAsync(TimeSpan position);

    Task SetVolumeAsync(double volume);

    Task SetMuteAsync(bool isMuted);

    Task SetPlaybackRateAsync(double rate);

    Task ApplyEqualizerSettingsAsync(EqualizerSettings settings);

    Task<IReadOnlyList<(uint Index, float Frequency)>> GetEqualizerBandsAsync();

    Task SetReplayGainAsync(double gainDb);
}
