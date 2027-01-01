using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using static Nagi.Audio.Mpv.MpvClient;

namespace Nagi.Audio.Mpv;

public sealed partial class MpvAudioPlayer(
    IDispatcherService dispatcher, IAppInfoService appInfo, SettingsService settings, ILogger<MpvAudioPlayer> logger)
    : IAudioPlayer, IAsyncDisposable
{
    private sealed class Track(string? source)
    {
        internal readonly string? Source = source;
        internal long EntryId;
        internal bool Loaded;
        internal bool SeekOnLoad;
        internal bool Started;
        internal bool Paused;
        internal bool Seeking;
        internal TimeSpan Position;
        internal TimeSpan Duration;
    }

    private volatile Track? _track;
    private long _activeEntry;

    public event Action? PlaybackEnded, PositionChanged, StateChanged, VolumeChanged, MediaOpened, DurationChanged, ErrorOccurred;

    public bool IsPlaying => _track is { Started: true, Paused: false };
    public bool IsOpening => _track is { EntryId: > 0, Started: false, Paused: false };
    public TimeSpan CurrentPosition => _track?.Position ?? TimeSpan.Zero;
    public TimeSpan Duration => _track?.Duration ?? TimeSpan.Zero;

    public Task LoadAsync(Song song, Uri? streamUri = null) => RunAsync(client =>
    {
        StopCurrent(client);
        var source = streamUri switch
        {
            { IsAbsoluteUri: true, Scheme: "https" or "http" } => streamUri.AbsoluteUri,
            null when Path.IsPathFullyQualified(song.FilePath) && !song.FilePath.Contains('\0') => song.FilePath,
            _ => null
        };
        _track = new Track(source);
    });

    public Task<TimeSpan?> PlayAsync() => RunAsync<TimeSpan?>(client =>
    {
        if (_track is not { } track) return null;
        if (track.Source == null)
        {
            Notify(ErrorOccurred, track);
            return null;
        }

        track.Paused = false;
        if (track.EntryId != 0)
        {
            if (track.Started) Resume(client);
            Notify(StateChanged, track);
            return null;
        }

        // Open paused so the Windows session has the saved volume and mute before the first sample.
        client.Set("pause", "yes");
        ConfigureEqualizer(client);
        var options = track.Position == TimeSpan.Zero
            ? null
            : FormattableString.Invariant($"start={track.Position.TotalSeconds}");
        track.EntryId = client.LoadFile(track.Source, options: options);
        Notify(StateChanged, track);
        return track.Position;
    });

    public Task PauseAsync() => RunAsync(client =>
    {
        if (_track is not { EntryId: > 0, Paused: false } track) return;
        track.Paused = true;
        if (track.Started) Pause(client);
        Notify(StateChanged, track);
    });

    public Task StopAsync() => RunAsync(client =>
    {
        var entry = _track?.EntryId;
        StopCurrent(client);
        // The stop command returns before the file closes. Only START_FILE guarantees a matching END_FILE.
        if (entry is > 0 && entry == _activeEntry)
        {
            var start = Stopwatch.GetTimestamp();
            while (!_disposed)
            {
                var remaining = 5 - Stopwatch.GetElapsedTime(start).TotalSeconds;
                if (remaining <= 0) throw new TimeoutException("libmpv did not finish stopping playback.");
                var message = client.Wait(remaining);
                if (message.Kind == Event.EndFile && message.EntryId == entry) break;
                HandleEvent(client, message);
            }
        }

        Notify(StateChanged);
    });

    private void StopCurrent(MpvClient client)
    {
        var previous = _track;
        _track = null;
        _fade = null;
        _session = false;
        if (previous is { EntryId: > 0 }) client.Command("stop");
    }

    public Task SeekAsync(TimeSpan position) => RunAsync(client =>
    {
        if (_track is not { } track) return;
        var target = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        if (track.Loaded) Seek(client, target);
        else track.SeekOnLoad = track.EntryId > 0;
        track.Position = target;
    });

    private void Seek(MpvClient client, TimeSpan position)
    {
        ConfigureEqualizer(client);
        client.Command("seek", position.TotalSeconds.ToString(CultureInfo.InvariantCulture), "absolute+exact");
    }

    public Task SetPlaybackRateAsync(double rate) => RunAsync(client => client.Set("speed", rate));

    private void HandleEvent(MpvClient client, Notification message)
    {
        if (message.Kind is Event.Shutdown or Event.QueueOverflow)
            throw new InvalidOperationException($"Unexpected mpv event: {message.Kind}.");

        if (message.Kind == Event.StartFile) _activeEntry = message.EntryId;
        if (_track is not { EntryId: > 0 } track || _activeEntry != track.EntryId) return;

        switch (message.Kind)
        {
            case Event.FileLoaded:
                track.Loaded = true;
                if (track.SeekOnLoad)
                {
                    track.SeekOnLoad = false;
                    Seek(client, track.Position);
                }
                Notify(MediaOpened, track);
                break;
            case Event.Seek:
                // A non-seekable stream can accept a command without starting a seek or emitting a restart.
                track.Seeking = true;
                break;
            case Event.PlaybackRestart:
                track.Seeking = false;
                if (track.Started) break;
                track.Started = true;
                BindOutput(client);
                if (!track.Paused) Resume(client);
                Notify(StateChanged, track);
                break;
            case Event.AudioReconfig when track.Started:
                BindOutput(client);
                break;
            case Event.PropertyChange when message.Property == Property.Duration:
                track.Duration = Seconds(message.Value);
                Notify(DurationChanged, track);
                break;
            case Event.PropertyChange when message.Property == Property.Position && !track.Seeking && track.Started:
                track.Position = Seconds(message.Value);
                Notify(PositionChanged, track);
                break;
            case Event.EndFile when message.EntryId == track.EntryId:
                track.Started = false;
                track.EntryId = 0;
                track.Loaded = false;
                _fade = null;
                _session = false;
                Notify(StateChanged, track);
                if (message.Reason == EndReason.Eof)
                    Notify(PlaybackEnded, track);
                else if (message.Reason != EndReason.Stop)
                {
                    logger.LogWarning("libmpv ended playback with {Reason} ({Code}).", message.Reason, message.Error);
                    Notify(ErrorOccurred, track);
                }
                break;
        }
    }

    private static TimeSpan Seconds(double value) =>
        value > 0 && value < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(value) : TimeSpan.Zero;
}
