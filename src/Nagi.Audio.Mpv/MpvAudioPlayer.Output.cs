using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Nagi.Core.Playback;

namespace Nagi.Audio.Mpv;

public sealed partial class MpvAudioPlayer
{
    private const string EqualizerName = "nagi";
    private const double MinVolumeGainDb = -96;
    private const double MaxVolumeGainDb = 12;

    private static string BandName(int index) => $"equalizer@band{index}";

    private static readonly IReadOnlyList<(uint Index, float Frequency)> Bands =
    [
        (0, 31.25f), (1, 62.5f), (2, 125), (3, 250), (4, 500),
        (5, 1000), (6, 2000), (7, 4000), (8, 8000), (9, 16000)
    ];

    private sealed record Fade(double From, double To, int DurationMs, bool Pause, long Start);

    private readonly float[] _gains = new float[Bands.Count];
    private bool _filtersChanged = true;
    private float _preamp = EqualizerSettings.DefaultPreampDb;
    private double _replayGain;
    private bool _exclusive;
    private bool _session;
    private long _lastMixerRead;
    private Fade? _fade;
    private double _level;

    public double Volume { get; private set; } = PlaybackSettings.Volume.Default;
    public bool IsMuted { get; private set; }
    public string AudioOutputDeviceId { get; private set; } = string.Empty;

    public Task<IReadOnlyList<AudioOutputDeviceInfo>> GetAudioOutputDevicesAsync() =>
        RunAsync(client => client.Devices(), Array.Empty<AudioOutputDeviceInfo>());

    public Task<bool> SetAudioOutputDeviceAsync(string deviceId) =>
        RunAsync(client => SelectDevice(client, deviceId));

    private bool SelectDevice(MpvClient client, string id)
    {
        if (id.Length > 0 && !client.Devices().Any(device => device.Id == id)) return false;
        ConfigureEqualizer(client);
        client.SelectDevice(id);
        AudioOutputDeviceId = id;
        return true;
    }

    public Task<IReadOnlyList<(uint Index, float Frequency)>> GetEqualizerBandsAsync() => Task.FromResult(Bands);

    public Task ApplyEqualizerSettingsAsync(EqualizerSettings settings) => RunAsync(client =>
    {
        var live = _track is { Started: true, Seeking: false };
        for (var i = 0; i < Bands.Count; i++)
        {
            var gain = Math.Clamp(settings.BandGains.ElementAtOrDefault(i),
                EqualizerSettings.MinGainDb, EqualizerSettings.MaxGainDb);
            if (gain == _gains[i]) continue;
            if (live && !client.TrySetFilterGain(EqualizerName, BandName(i), gain))
            {
                // The filter can be gone while the native end event is still queued.
                logger.LogDebug("mpv rejected a live band change. Reapplying the equalizer settings.");
                live = false;
            }

            _gains[i] = gain;
            _filtersChanged = true;
        }

        if (!live && _track is { EntryId: > 0 }) ConfigureEqualizer(client);
        _preamp = Math.Clamp(settings.Preamp, EqualizerSettings.MinGainDb, EqualizerSettings.MaxGainDb);
        ApplyGain(client);
    });

    private void ConfigureEqualizer(MpvClient client)
    {
        // Live commands avoid an output gap, but mpv recreates the filters on seek and track change.
        if (!_filtersChanged) return;
        // Automatic precision attenuates quiet 16-bit input even when all bands are flat.
        var filters = Bands.Select((band, i) =>
            FormattableString.Invariant($"{BandName(i)}=f={band.Frequency}:t=o:w=1:r=f32:g={_gains[i]}"));
        client.Set("af", $"@{EqualizerName}:lavfi=[{string.Join(',', filters)}]:o=[threads=1]");
        _filtersChanged = false;
    }

    public Task SetReplayGainAsync(double gainDb) => RunAsync(client =>
    {
        _replayGain = gainDb;
        ApplyGain(client);
    });

    private void ApplyGain(MpvClient client)
    {
        // VLC's flat equalizer multiplies the signal by 0.25 before applying the saved preamp.
        var gain = _preamp + 20 * Math.Log10(0.25) + _replayGain;
        client.Set("volume-gain", Math.Clamp(gain, MinVolumeGainDb, MaxVolumeGainDb));
    }

    public Task SetVolumeAsync(double volume) => RunAsync(client =>
    {
        if (!double.IsFinite(volume)) return;
        Volume = Math.Clamp(volume, 0, 1);
        if (_fade is { Pause: true }) client.Set("pause", "yes");
        _fade = null;
        if (_track is { Started: true }) SetLevel(client, Volume);
        Notify(VolumeChanged);
    });

    public Task SetMuteAsync(bool isMuted) => RunAsync(client =>
    {
        IsMuted = isMuted;
        ApplyMute(client);
        Notify(VolumeChanged);
    });

    private void BindOutput(MpvClient client)
    {
        // In exclusive mode ao-volume and ao-mute control the hardware endpoint for all applications.
        _session = !_exclusive && client.GetSessionVolume() != null && client.GetSessionMute() != null;
        ApplyMute(client);
        SetLevel(client, _fade == null ? Volume : _level);
    }

    private void ApplyMute(MpvClient client)
    {
        var sessionMute = _session && client.TrySetSession("ao-mute", IsMuted ? "yes" : "no");
        client.Set("mute", !sessionMute && IsMuted ? "yes" : "no");
    }

    private void SetLevel(MpvClient client, double level)
    {
        _level = level;
        var sessionVolume = _session && client.TrySetSession("ao-volume", (level * 100).ToString(CultureInfo.InvariantCulture));
        client.Set("volume", sessionVolume ? 100 : Math.Cbrt(level) * 100);
    }

    private void Resume(MpvClient client)
    {
        var duration = settings.Get(PlaybackSettings.FadeOnPlayPause) ? settings.Get(PlaybackSettings.FadeInDurationMs) : 0;
        _fade = duration > 0 ? new Fade(0, Volume, duration, false, Stopwatch.GetTimestamp()) : null;
        SetLevel(client, _fade == null ? Volume : 0);
        client.Set("pause", "no");
    }

    private void Pause(MpvClient client)
    {
        var duration = settings.Get(PlaybackSettings.FadeOnPlayPause) ? settings.Get(PlaybackSettings.FadeOutDurationMs) : 0;
        _fade = duration > 0 ? new Fade(_level, 0, duration, true, Stopwatch.GetTimestamp()) : null;
        if (_fade == null) client.Set("pause", "yes");
    }

    private double NextUpdate() => _fade != null ? 0.01 : _session ? 0.25 : -1;

    private void UpdateOutput(MpvClient client)
    {
        if (_fade is { } fade)
        {
            var fraction = Math.Min(1, Stopwatch.GetElapsedTime(fade.Start).TotalMilliseconds / fade.DurationMs);
            SetLevel(client, fade.From + (fade.To - fade.From) * Math.Sin(fraction * Math.PI / 2));
            if (fraction < 1) return;
            _fade = null;
            if (fade.Pause)
            {
                client.Set("pause", "yes");
                SetLevel(client, Volume);
            }
        }

        if (!_session || Stopwatch.GetElapsedTime(_lastMixerRead).TotalSeconds < 0.25) return;
        _lastMixerRead = Stopwatch.GetTimestamp();
        if (client.GetSessionVolume() is not { } volume || client.GetSessionMute() is not { } mute) return;
        if (Math.Abs(volume / 100 - Volume) < 0.00001 && mute == IsMuted) return;
        Volume = _level = volume / 100;
        IsMuted = mute;
        Notify(VolumeChanged);
    }
}
