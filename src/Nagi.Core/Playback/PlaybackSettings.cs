using Nagi.Core.Settings;

namespace Nagi.Core.Playback;

public static class PlaybackSettings
{
    /// <summary>From 0.0 to 1.0.</summary>
    public static readonly Setting<double> Volume = Setting.Value("PlaybackVolume", 1.0, volume => Math.Clamp(volume, 0.0, 1.0));

    // The volume as saved up to 2.8.0, on LibVLC's scale: the cube root of the mixer's. Internal, so not backed up.
    internal static readonly Setting<double?> LegacyVolume = Setting.Value<double?>("AppVolume", null);

    public static readonly Setting<bool> IsMuted = Setting.Value("AppMuteState", false);
    public static readonly Setting<bool> IsShuffleEnabled = Setting.Value("MusicShuffleState", false);
    public static readonly Setting<RepeatMode> RepeatMode = Setting.EnumName("MusicRepeatMode", Playback.RepeatMode.Off);
    public static readonly Setting<bool> RestorePlaybackState = Setting.Value("RestorePlaybackStateEnabled", true);

    /// <summary>Null until the equalizer is first set up for the audio player's bands.</summary>
    public static readonly Setting<EqualizerSettings?> Equalizer =
        Setting.Json<EqualizerSettings?>("EqualizerSettings", () => null);

    public static readonly Setting<bool> VolumeNormalization = Setting.Value("VolumeNormalizationEnabled", false);
    public static readonly Setting<bool> WasapiExclusiveMode = Setting.Value("WasapiExclusiveModeEnabled", false);

    /// <summary>Empty for the system's default output.</summary>
    public static readonly Setting<string> AudioOutputDeviceId = Setting.Value("AudioOutputDeviceId", string.Empty);

    public static readonly Setting<bool> FadeOnPlayPause = Setting.Value("FadeOnPlayPauseEnabled", false);
    public static readonly Setting<int> FadeInDurationMs = Setting.Value("FadeInDurationMs", 200);
    public static readonly Setting<int> FadeOutDurationMs = Setting.Value("FadeOutDurationMs", 150);
}
