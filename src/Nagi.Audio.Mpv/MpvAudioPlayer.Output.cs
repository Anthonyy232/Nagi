using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Nagi.Core.Playback;

namespace Nagi.Audio.Mpv;

public sealed partial class MpvAudioPlayer
{
    private const string EqualizerName = "nagi";

    private static string BandName(int index) => $"equalizer@band{index}";

    private sealed record Fade(double From, double To, int DurationMs, bool Pause, long Start);

    private readonly float[] _gains = new float[EqualizerSettings.Frequencies.Count];
    private double _replayGain;
    private MpvOutput _output;
    private bool _session;
    private long _lastMixerRead;
    private Fade? _fade;
    private double _fadeLevel = 1;

    public double Volume { get; private set; } = PlaybackSettings.Volume.Default;
    public bool IsMuted { get; private set; }
    public string AudioOutputDeviceId { get; private set; } = string.Empty;
    public bool SupportsExclusiveMode => MpvOutput.UsesWasapi;

    public Task<IReadOnlyList<AudioOutputDeviceInfo>> GetAudioOutputDevicesAsync() =>
        RunAsync(client => client.Devices(_output), Array.Empty<AudioOutputDeviceInfo>());

    public Task<bool> SetAudioOutputDeviceAsync(string deviceId) =>
        RunAsync(client => SelectDevice(client, deviceId));

    private bool SelectDevice(MpvClient client, string id)
    {
        if (id.Length > 0 && !client.Devices(_output).Any(device => device.Id == id)) return false;
        if (id == AudioOutputDeviceId) return true;
        if (_session) ReadMixer(client);
        ConfigureEqualizer(client);
        if (IsMuted) client.Set("mute", "yes");
        client.Set("audio-device", _output.DeviceName(id));
        _session = false;
        AudioOutputDeviceId = id;
        return true;
    }

    public Task ApplyEqualizerSettingsAsync(EqualizerSettings settings) => RunAsync(client =>
    {
        var live = _track is { Started: true, Seeking: false };
        for (var i = 0; i < _gains.Length; i++)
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
            if (_track != null) _track.FiltersChanged = true;
            if (_next != null) _next.Track.FiltersChanged = true;
        }

        if (!live && _track is { EntryId: > 0 }) ConfigureEqualizer(client);
        var preamp = Math.Clamp(settings.PreampDb, EqualizerSettings.MinGainDb, EqualizerSettings.MaxGainDb);
        client.Set("volume-gain", preamp);
    });

    private void ConfigureEqualizer(MpvClient client)
    {
        // Live commands avoid an output gap, but mpv recreates the filters on seek and track change.
        var next = _next?.Track.EntryId == _activeEntry ? _next : null;
        if ((next?.Track ?? _track) is not { FiltersChanged: true } track) return;
        client.Set("af", Filters(next?.Gain ?? _replayGain));
        track.FiltersChanged = false;
    }

    public Task SetReplayGainAsync(double gainDb) => RunAsync(client =>
    {
        if (_replayGain == gainDb) return;
        _replayGain = gainDb;
        if (_track != null) _track.FiltersChanged = true;
        if (_track is { EntryId: > 0 }) ConfigureEqualizer(client);
    });

    private string Filters(double gainDb)
    {
        // Automatic precision attenuates quiet 16-bit input even when all bands are flat.
        var filters = EqualizerSettings.Frequencies.Select((frequency, i) =>
            FormattableString.Invariant($"{BandName(i)}=f={frequency}:t=o:w=1:r=f32:g={_gains[i]}"));
        var gain = double.IsFinite(gainDb) ? Math.Clamp(gainDb, -96, 20) : 0;
        return FormattableString.Invariant($"@{EqualizerName}:lavfi=[{string.Join(',', filters)},volume={gain}dB]:o=[threads=1]");
    }

    private string FileOptions(double gainDb, TimeSpan start = default)
    {
        // File-local filters apply ReplayGain to the decoded samples before the two tracks share an output buffer.
        var filters = Filters(gainDb);
        var options = $"af=%{filters.Length}%{filters}";
        return start == TimeSpan.Zero ? options : options + FormattableString.Invariant($",start={start.TotalSeconds}");
    }

    public Task SetVolumeAsync(double volume) => RunAsync(client =>
    {
        if (!double.IsFinite(volume)) return;
        Volume = Math.Clamp(volume, 0, 1);
        if (_fade is { Pause: true }) client.Set("pause", "yes");
        _fade = null;
        _fadeLevel = 1;
        if (_track is { Started: true }) ApplyVolume(client);
        Notify(static player => player.VolumeChanged?.Invoke());
    });

    public Task SetMuteAsync(bool isMuted) => RunAsync(client =>
    {
        IsMuted = isMuted;
        ApplyMute(client);
        Notify(static player => player.VolumeChanged?.Invoke());
    });

    private void BindOutput(MpvClient client)
    {
        if (_session && ReadMixer(client)) return;
        _session = _output.UseSessionMixer && client.GetSessionVolume() != null && client.GetSessionMute() != null;
        ApplyMute(client);
        ApplyVolume(client);
    }

    private void ApplyMute(MpvClient client)
    {
        var sessionMute = _session && client.TrySetSession("ao-mute", IsMuted ? "yes" : "no");
        client.Set("mute", !sessionMute && IsMuted ? "yes" : "no");
    }

    private void ApplyVolume(MpvClient client)
    {
        if (_session) _session = client.TrySetSession("ao-volume", (Volume * 100).ToString(CultureInfo.InvariantCulture));
        SetFadeLevel(client, _fadeLevel);
    }

    private void SetFadeLevel(MpvClient client, double factor)
    {
        _fadeLevel = factor;
        client.Set("volume", Math.Cbrt(_session ? factor : Volume * factor) * 100);
    }

    private void Resume(MpvClient client)
    {
        var duration = settings.Get(PlaybackSettings.FadeOnPlayPause) ? settings.Get(PlaybackSettings.FadeInDurationMs) : 0;
        _fade = duration > 0 ? new Fade(0, 1, duration, false, Stopwatch.GetTimestamp()) : null;
        SetFadeLevel(client, _fade == null ? 1 : 0);
        client.Set("pause", "no");
    }

    private void Pause(MpvClient client)
    {
        var duration = settings.Get(PlaybackSettings.FadeOnPlayPause) ? settings.Get(PlaybackSettings.FadeOutDurationMs) : 0;
        _fade = duration > 0 ? new Fade(_fadeLevel, 0, duration, true, Stopwatch.GetTimestamp()) : null;
        if (_fade == null) client.Set("pause", "yes");
    }

    private double NextUpdate() => _fade != null || _track?.DrainingSince != null ? 0.01 : _session ? 0.25 : -1;

    private void UpdateOutput(MpvClient client)
    {
        if (_track is { DrainingSince: { } start } track && Stopwatch.GetElapsedTime(start) >= _output.DrainDelay)
        {
            track.DrainingSince = null;
            client.Set("keep-open", "no");
        }
        if (_fade is { } fade)
        {
            var fraction = Math.Min(1, Stopwatch.GetElapsedTime(fade.Start).TotalMilliseconds / fade.DurationMs);
            SetFadeLevel(client, fade.From + (fade.To - fade.From) * Math.Sin(fraction * Math.PI / 2));
            if (fraction < 1) return;
            _fade = null;
            if (fade.Pause)
            {
                client.Set("pause", "yes");
                SetFadeLevel(client, 1);
            }
        }

        if (_session && Stopwatch.GetElapsedTime(_lastMixerRead).TotalSeconds >= 0.25) ReadMixer(client);
    }

    private bool ReadMixer(MpvClient client)
    {
        _lastMixerRead = Stopwatch.GetTimestamp();
        if (client.GetSessionVolume() is not { } volume || client.GetSessionMute() is not { } mute) return false;
        if (Math.Abs(volume / 100 - Volume) >= 0.00001 || mute != IsMuted)
        {
            Volume = volume / 100;
            IsMuted = mute;
            Notify(static player => player.VolumeChanged?.Invoke());
        }
        return true;
    }
}
