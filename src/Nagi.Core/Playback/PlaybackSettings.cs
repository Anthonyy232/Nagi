using Nagi.Core.Settings;

namespace Nagi.Core.Playback;

public static class PlaybackSettings
{
    public static readonly Setting<double> Volume = Setting.Value("PlaybackVolume", 1.0, volume => Math.Clamp(volume, 0.0, 1.0));

    public static readonly Setting<bool> IsMuted = Setting.Value("AppMuteState", false);
    public static readonly Setting<bool> IsShuffleEnabled = Setting.Value("MusicShuffleState", false);
    public static readonly Setting<RepeatMode> RepeatMode = Setting.EnumName("MusicRepeatMode", Playback.RepeatMode.Off);
    public static readonly Setting<bool> RestorePlaybackState = Setting.Value("RestorePlaybackStateEnabled", true);

    public static readonly Setting<EqualizerSettings?> Equalizer =
        Setting.OptionalJson("EqualizerSettings", CoreJsonContext.Default.EqualizerSettings);

    public static readonly Setting<bool> VolumeNormalization = Setting.Value("VolumeNormalizationEnabled", false);
    public static readonly Setting<bool> WasapiExclusiveMode = Setting.Value("WasapiExclusiveModeEnabled", false);

    public static readonly Setting<string> AudioOutputDeviceId = Setting.Value("AudioOutputDeviceId", string.Empty);

    public static readonly Setting<bool> FadeOnPlayPause = Setting.Value("FadeOnPlayPauseEnabled", false);
    public static readonly Setting<int> FadeInDurationMs = Setting.Value("FadeInDurationMs", 200);
    public static readonly Setting<int> FadeOutDurationMs = Setting.Value("FadeOutDurationMs", 150);
}
