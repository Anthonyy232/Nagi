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
    IDispatcherService dispatcher, AppIdentity appInfo, SettingsService settings, ILogger<MpvAudioPlayer> logger)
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
        internal volatile bool PendingAnnouncement;
        internal bool FiltersChanged;
        internal TimeSpan Position;
        internal TimeSpan Duration;
        internal long? DrainingSince;
    }

    private sealed record Successor(Song Song, double Gain, Track Track);

    private volatile Track? _track;
    private Successor? _next;
    private long _activeEntry;

    public event Action<Song, TimeSpan>? NextTrackStarted;
    public event Action<Song, TimeSpan>? NextTrackFailed;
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
            null => LocalPath(song),
            _ => null
        };
        _track = new Track(source);
    });

    private static string? LocalPath(Song song) =>
        Path.IsPathFullyQualified(song.FilePath) && !song.FilePath.Contains('\0') ? song.FilePath : null;

    public Task SetNextAsync(Song? song, double gainDb = 0) => RunAsync(client =>
    {
        if (_track is not { } current) return;
        if (_next != null)
        {
            _next = null;
            ConfigureTransition(client, false);
            if (!client.ClearOtherEntries(current.EntryId))
            {
                if (current.Paused)
                {
                    Reopen(client, current, current.Position);
                    return;
                }
                client.Command("stop");
                current.Started = false;
                current.EntryId = 0;
                Notify(static player => player.PlaybackEnded?.Invoke(), current);
                return;
            }
        }

        if (!current.Started || song == null || LocalPath(song) is not { } source) return;
        Append(client, song, source, gainDb);
    });

    private void Append(MpvClient client, Song song, string source, double gainDb)
    {
        var entry = client.LoadFile(source, "append+play", FileOptions(gainDb));
        _next = new Successor(song, gainDb, new Track(source) { EntryId = entry });
        ConfigureTransition(client, true);
    }

    private void ConfigureTransition(MpvClient client, bool hasNext)
    {
        client.Set("gapless-audio", hasNext ? _output.GaplessMode : "no");
        client.Set("keep-open", hasNext ? "no" : "yes");
    }

    public Task<TimeSpan?> PlayAsync() => RunAsync<TimeSpan?>(client =>
    {
        if (_track is not { } track) return null;
        if (track.Source == null)
        {
            Notify(static player => player.ErrorOccurred?.Invoke(), track);
            return null;
        }

        track.Paused = false;
        if (track.EntryId != 0)
        {
            if (track.Started) Resume(client);
            Notify(static player => player.StateChanged?.Invoke(), track);
            return null;
        }

        Open(client, track);
        Notify(static player => player.StateChanged?.Invoke(), track);
        return track.Position;
    });

    public Task PauseAsync() => RunAsync(client =>
    {
        if (_track is not { EntryId: > 0, Paused: false } track) return;
        track.Paused = true;
        if (track.Started) Pause(client);
        Notify(static player => player.StateChanged?.Invoke(), track);
    });

    public Task StopAsync() => RunAsync(client =>
    {
        var entry = _activeEntry;
        StopCurrent(client);
        // The stop command returns before the file closes. Only START_FILE guarantees a matching END_FILE.
        if (entry > 0)
        {
            var start = Stopwatch.GetTimestamp();
            while (!_disposed)
            {
                var remaining = 5 - Stopwatch.GetElapsedTime(start).TotalSeconds;
                if (remaining <= 0) throw new TimeoutException("libmpv did not finish stopping playback.");
                var message = client.Wait(remaining);
                if (message.Kind == Event.EndFile && message.EntryId == entry)
                {
                    _activeEntry = 0;
                    break;
                }
                HandleEvent(client, message);
            }
        }

        Notify(static player => player.StateChanged?.Invoke());
    });

    private void StopCurrent(MpvClient client)
    {
        if (_session) ReadMixer(client);
        var previous = _track;
        _track = null;
        _fadeLevel = 1;
        _fade = null;
        _session = false;
        if (previous != null || _activeEntry > 0) client.Command("stop");
        _next = null;
    }

    public Task SeekAsync(TimeSpan position)
    {
        if (_track is not { PendingAnnouncement: false } track) return Task.CompletedTask;
        return RunAsync(client => SeekTrack(client, track, position));
    }

    private void SeekTrack(MpvClient client, Track track, TimeSpan position)
    {
        if (_track != track) return;
        var target = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        if (_next is { } next && _activeEntry != track.EntryId)
        {
            Reopen(client, track, target);
            Append(client, next.Song, next.Track.Source!, next.Gain);
            return;
        }
        track.DrainingSince = null;
        if (track.Loaded) Seek(client, target);
        else track.SeekOnLoad = track.EntryId > 0;
        track.Position = target;
    }

    private void Reopen(MpvClient client, Track track, TimeSpan target)
    {
        StopCurrent(client);
        track.Position = target;
        track.Started = track.Loaded = track.Seeking = track.SeekOnLoad = false;
        track.DrainingSince = null;
        _track = track;
        Open(client, track);
    }

    private void Open(MpvClient client, Track track)
    {
        // Apply the saved volume and mute before playing the first sample.
        client.Set("pause", "yes");
        ConfigureTransition(client, false);
        track.EntryId = client.LoadFile(track.Source!, options: FileOptions(_replayGain, track.Position));
        track.FiltersChanged = false;
    }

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

        if (message.Property == Property.Devices)
        {
            if (AudioOutputDeviceId.Length > 0 && !client.Devices(_output).Any(device => device.Id == AudioOutputDeviceId))
            {
                logger.LogWarning("Selected audio output disconnected. Using the system default.");
                SelectDevice(client, string.Empty);
            }
            return;
        }

        if (message.Kind == Event.StartFile) _activeEntry = message.EntryId;
        var active = _activeEntry;
        if (message.Kind == Event.EndFile) _activeEntry = 0;
        if (_track is not { EntryId: > 0 } current) return;
        var next = _next?.Track.EntryId == active ? _next : null;
        var track = next?.Track ?? current;
        if (active != track.EntryId) return;

        switch (message.Kind)
        {
            case Event.PropertyChange when message.Property == Property.Eof:
                track.DrainingSince = message.Value > 0 ? Stopwatch.GetTimestamp() : null;
                if (track.DrainingSince != null && next != null && track.Started) Promote(current, next);
                break;
            case Event.PropertyChange when message.Property == Property.AudioPts && next != null && track.Started && message.Value >= 0:
                // END_FILE precedes the audible boundary by the amount of audio still buffered on the device.
                track.Position = Seconds(message.Value);
                Promote(current, next);
                break;
            case Event.FileLoaded:
                track.Loaded = true;
                if (next != null)
                {
                    // mpv can omit a duration change when consecutive tracks have the same length.
                    track.Duration = Seconds(client.GetDuration());
                    ConfigureEqualizer(client);
                    break;
                }
                if (track.SeekOnLoad)
                {
                    track.SeekOnLoad = false;
                    Seek(client, track.Position);
                }
                Notify(static player => player.MediaOpened?.Invoke(), track);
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
                if (next != null)
                {
                    client.Command("playlist-clear");
                    ConfigureTransition(client, false);
                    break;
                }
                if (!track.Paused) Resume(client);
                Notify(static player => player.StateChanged?.Invoke(), track);
                break;
            case Event.AudioReconfig when track.Started:
                ConfigureEqualizer(client);
                BindOutput(client);
                break;
            case Event.PropertyChange when message.Property == Property.Duration:
                track.Duration = Seconds(message.Value);
                if (next == null) Notify(static player => player.DurationChanged?.Invoke(), track);
                break;
            case Event.PropertyChange when message.Property == Property.Position && next == null && !track.Seeking && track.Started:
                track.Position = Seconds(message.Value);
                Notify(static player => player.PositionChanged?.Invoke(), track);
                break;
            case Event.EndFile when message.EntryId == track.EntryId:
                if (next == null && _next != null && message.Reason == EndReason.Eof)
                {
                    track.DrainingSince = null;
                    return;
                }
                if (next != null && message.Reason == EndReason.Eof) Promote(current, next);
                else if (next != null) track = current;
                _next = null;
                track.DrainingSince = null;
                track.Started = false;
                track.EntryId = 0;
                track.Loaded = false;
                _fade = null;
                _session = false;
                Notify(static player => player.StateChanged?.Invoke(), track);
                if (message.Reason == EndReason.Eof)
                    Notify(static player => player.PlaybackEnded?.Invoke(), track);
                else if (message.Reason != EndReason.Stop)
                {
                    logger.LogWarning("libmpv ended playback with {Reason} ({Code}).", message.Reason, message.Error);
                    if (next != null) Notify(_ => NextTrackFailed?.Invoke(next.Song, current.Duration), current);
                    else Notify(static player => player.ErrorOccurred?.Invoke(), track);
                }
                break;
        }
    }

    private void Promote(Track previous, Successor next)
    {
        var track = next.Track;
        track.Paused = previous.Paused;
        track.PendingAnnouncement = true;
        _track = track;
        _next = null;
        _replayGain = next.Gain;
        Notify(_ =>
        {
            track.PendingAnnouncement = false;
            NextTrackStarted?.Invoke(next.Song, previous.Duration);
            MediaOpened?.Invoke();
            DurationChanged?.Invoke();
            StateChanged?.Invoke();
            PositionChanged?.Invoke();
        }, track);
    }

    private static TimeSpan Seconds(double value) =>
        value > 0 && value < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(value) : TimeSpan.Zero;
}
