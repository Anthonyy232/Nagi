using LibVLCSharp;
using Microsoft.Extensions.Logging;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Settings;

namespace Nagi.Audio.LibVlc;

public sealed partial class LibVlcAudioPlayerService : IAudioPlayer, IDisposable, IAsyncDisposable
{
    private static readonly TimeSpan NativeStopTimeout = TimeSpan.FromSeconds(5);

    private readonly IAppInfoService _appInfoService;
    private readonly IDispatcherService _dispatcherService;
    private readonly Action _reportPosition;
    private readonly SettingsService _settingsService;
    private readonly ILogger<LibVlcAudioPlayerService> _logger;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly SemaphoreSlim _vlcOperationLock = new(1, 1);
    private readonly ReaderWriterLockSlim _nativeLifetimeLock = new();
    private CancellationTokenSource? _loadCts;

    private readonly Lazy<Task> _disposeTask;
    private volatile bool _isInitialized;

    private LibVLC? _libVlc;
    private MediaPlayer? _mediaPlayer;
    private Equalizer? _equalizer;

    private Media? _currentMedia;
    private Song? _currentSong;

    private volatile bool _isDisposed;
    private volatile bool _isExplicitStop;
    private double _replayGainOffset;

    private float _basePreamp = EqualizerSettings.DefaultPreampDb;

    private double _userVolume = PlaybackSettings.Volume.Default;
    private volatile bool _isFading;
    private readonly List<int> _unreportedVlcVolumes = [];
    private CancellationTokenSource? _fadeCts;

    private float _playbackRate = 1f;

    private volatile bool _isPausing;
    private long _pendingStartTicks = -1;
    private long _pausedSeekTicks = -1;

    // LibVLC 4 keeps reporting Playing while it opens the next song, so opening is tracked from Play until the
    // song first reports a position.
    private volatile bool _isOpening;
    private volatile bool _hasCurrentMediaStarted;

    public LibVlcAudioPlayerService(
        IDispatcherService dispatcherService,
        IAppInfoService appInfoService,
        SettingsService settingsService,
        ILogger<LibVlcAudioPlayerService> logger)
    {
        _dispatcherService = dispatcherService;
        _reportPosition = () =>
        {
            if (!_isDisposed) PositionChanged?.Invoke();
        };
        _appInfoService = appInfoService;
        _settingsService = settingsService;
        _logger = logger;
        _disposeTask = new Lazy<Task>(DisposeCoreAsync);
    }

    private async Task EnsureInitializedAsync()
    {
        if (_isInitialized || _isDisposed) return;
        await _vlcOperationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isInitialized || _isDisposed) return;
            var useWasapiExclusive = _settingsService.Get(PlaybackSettings.WasapiExclusiveMode);
            var outputDeviceId = _settingsService.Get(PlaybackSettings.AudioOutputDeviceId);
            await Task.Run(() => InitializeLibVlcCore(useWasapiExclusive, outputDeviceId), _disposeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_isDisposed)
        {
        }
        catch
        {
            DisposeNativeComponents();
            throw;
        }
        finally
        {
            _vlcOperationLock.Release();
        }
    }

    private void InitializeLibVlcCore(bool useWasapiExclusive, string outputDeviceId)
    {
        _logger.LogDebug("Initializing LibVLC core (deferred).");

        LibVLCSharp.Core.Initialize();

        var vlcOptions = new List<string> { "--no-video", "--no-volume-save" };
        if (useWasapiExclusive && OperatingSystem.IsWindows()) vlcOptions.Add("--wasapi-exclusive");

        _logger.LogDebug("Initializing LibVLC with options: {VlcOptions}", string.Join(" ", vlcOptions));
        _libVlc = new LibVLC(false, vlcOptions.ToArray());

        _libVlc.Log += OnLibVlcLog;

        var httpUserAgent = GetHttpUserAgent();
        _libVlc.SetUserAgent("Nagi", httpUserAgent);
        _logger.LogInformation(
            "LibVLC runtime: Version={Version}; Changeset={Changeset}; ABI={Abi}; Compiler={Compiler}; UserAgent={UserAgent}",
            _libVlc.Version,
            _libVlc.Changeset,
            _libVlc.ABI,
            _libVlc.LibVLCCompiler,
            httpUserAgent);

        _mediaPlayer = new MediaPlayer(_libVlc);
        ApplySavedAudioOutput(outputDeviceId);

        _equalizer = new Equalizer();
        _equalizer.SetPreamp(_basePreamp);
        _mediaPlayer.SetEqualizer(_equalizer);

        _mediaPlayer.PositionChanged += OnMediaPlayerPositionChanged;
        _mediaPlayer.Playing += OnMediaPlayerStateChanged;
        _mediaPlayer.Paused += OnMediaPlayerStateChanged;
        _mediaPlayer.Stopped += OnMediaPlayerStateChanged;
        _mediaPlayer.EncounteredError += OnMediaPlayerEncounteredError;
        _mediaPlayer.MediaChanged += OnMediaPlayerMediaChanged;
        _mediaPlayer.LengthChanged += OnMediaPlayerLengthChanged;
        _mediaPlayer.VolumeChanged += OnMediaPlayerVolumeChanged;
        _mediaPlayer.Muted += OnMediaPlayerMuteChanged;
        _mediaPlayer.Unmuted += OnMediaPlayerMuteChanged;

        _isInitialized = true;
        _logger.LogDebug("LibVLC initialization complete.");
    }

    private string GetHttpUserAgent()
    {
        try
        {
            var version = _appInfoService.GetAppVersion();
            if (!string.IsNullOrWhiteSpace(version)) return $"Nagi/{version.Trim()}";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not determine the package version for LibVLC's HTTP user agent.");
        }

        return "Nagi";
    }

    private static bool UsesNativeDemuxer(string extension)
    {
        return extension is ".opus" or ".ogg" or ".oga" or ".webm";
    }

    private static string? GetAvFormatHint(string extension)
    {
        return extension switch
        {
            ".mp3" => "mp3",
            ".flac" => "flac",
            ".wav" => "wav",
            ".aac" => "aac",
            ".m4a" or ".m4b" or ".mp4" or ".m4v" => "mp4",
            ".wma" or ".asf" => "asf",
            ".aiff" => "aiff",
            ".ape" => "ape",
            ".dsf" => "dsf",
            // Musepack SV7 and SV8 use separate FFmpeg demuxers. Content probing is
            // required so an SV8 file is not forced through the SV7-only "mpc" demuxer.
            ".mpc" or ".mpp" => null,
            ".wv" => "wv",
            ".mpeg" or ".mpg" or ".mpe" => "mpeg",
            _ => null
        };
    }

    public event Action? PlaybackEnded, PositionChanged, StateChanged, VolumeChanged, MediaOpened, DurationChanged, ErrorOccurred;

    public bool IsPlaying => !_isPausing && ReadNative(static player => player.State == VLCState.Playing, false);
    public bool IsOpening => _isOpening;
    public TimeSpan CurrentPosition
    {
        get
        {
            var seek = Volatile.Read(ref _pendingStartTicks);
            if (seek < 0) seek = Volatile.Read(ref _pausedSeekTicks);
            return seek >= 0 ? TimeSpan.FromTicks(seek) : ReadNative(static player => FromVlcMicroseconds(player.Time), TimeSpan.Zero);
        }
    }

    public TimeSpan Duration => ReadNative(static player => FromVlcMicroseconds(player.Length), TimeSpan.Zero);
    public double Volume => _isDisposed || !_isInitialized ? 0 : _userVolume;
    public bool IsMuted => ReadNative(static player => player.Mute, false);

    public string AudioOutputDeviceId => ReadNative(static player => player.OutputDevice ?? string.Empty, string.Empty);

    private T ReadNative<T>(Func<MediaPlayer, T> read, T unavailable)
    {
        if (_isDisposed || !_isInitialized || !_nativeLifetimeLock.TryEnterReadLock(0)) return unavailable;
        try
        {
            return !_isDisposed && _mediaPlayer is { } player ? read(player) : unavailable;
        }
        finally
        {
            _nativeLifetimeLock.ExitReadLock();
        }
    }

    public async Task LoadAsync(Song song, Uri? streamUri = null)
    {
        if (_isDisposed) return;
        await EnsureInitializedAsync().ConfigureAwait(false);
        if (_isDisposed || _mediaPlayer is null) return;

        CancelFade();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        var token = cts.Token;
        var previousLoad = Interlocked.Exchange(ref _loadCts, cts);
        previousLoad?.Cancel();
        previousLoad?.Dispose();

        await _vlcOperationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            _currentSong = song;

            _logger.LogDebug("Loading media for song '{SongTitle}' from path: {FilePath}", song.Title,
                song.FilePath);

            await Task.Run(() =>
            {
                if (_isDisposed) return;

                // Replacing the media stops the old one, which LibVLC reports like a natural end.
                _isExplicitStop = true;
                DisposeCurrentMedia("replacement load");

                var extension = song.FileExtension;
                _currentMedia = streamUri is null ? new Media(song.FilePath, FromType.FromPath) : new Media(streamUri);

                // VLC would otherwise open a .ttml lyrics file beside the song as its subtitles, which fails with an error.
                _currentMedia.AddOption(":no-sub-autodetect-file");

                // Native Ogg and Matroska demuxers integrate more safely with VLC's player clock.
                // FFmpeg remains preferred for the other formats: it handles edge-case MP3s better than
                // VLC's native elementary-stream demuxer, and reads MP4 over HTTP, where VLC's own stalls.
                if (extension.Length > 0 && !UsesNativeDemuxer(extension))
                {
                    _currentMedia.AddOption(":demux=avcodec");

                    var formatHint = GetAvFormatHint(extension);

                    if (formatHint != null)
                    {
                        _currentMedia.AddOption($":avformat-format={formatHint}");
                    }
                }

                _mediaPlayer!.Media = _currentMedia;
                _hasCurrentMediaStarted = false;
                Volatile.Write(ref _pendingStartTicks, 0);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("LoadAsync for '{SongTitle}' was superseded by a newer load request.", song.Title);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load song '{SongTitle}' from path: {FilePath}", song.Title, song.FilePath);
            _dispatcherService.TryEnqueue(() => ErrorOccurred?.Invoke());
            _currentSong = null;

            try
            {
                if (_mediaPlayer is not null) _mediaPlayer.Media = null;
            }
            catch (Exception detachEx)
            {
                _logger.LogWarning(detachEx, "Failed to detach media after a load failure.");
            }

            DisposeCurrentMedia("load failure");
        }
        finally
        {
            _vlcOperationLock.Release();
        }
    }

    public async Task<TimeSpan?> PlayAsync()
    {
        if (_isDisposed) return null;
        await EnsureInitializedAsync().ConfigureAwait(false);
        if (_isDisposed || _mediaPlayer is null) return null;

        var fadeOnPlay = _settingsService.Get(PlaybackSettings.FadeOnPlayPause);
        var fadeCt = ReplaceFade(fadeOnPlay);
        var startFadeIn = false;
        TimeSpan? startedAt = null;

        _dispatcherService.TryEnqueue(() =>
        {
            if (!_isDisposed) StateChanged?.Invoke();
        });

        await _vlcOperationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_currentMedia is not null)
            {
                if (_isDisposed) return null;

                if (fadeOnPlay)
                {
                    _isFading = true;
                    SetVlcVolume(0);
                }
                else
                {
                    SetVlcVolume(ToVlcVolume(_userVolume));
                }

                // LibVLC 4 queues the start command and returns immediately.
                var startTicks = Volatile.Read(ref _pendingStartTicks);
                _isExplicitStop = false;
                _mediaPlayer.SetRate(_playbackRate);
                if (startTicks >= 0) Volatile.Write(ref _pausedSeekTicks, startTicks);
                if (!_hasCurrentMediaStarted) SetOpening(true);
                if (_mediaPlayer.Play())
                {
                    if (startTicks >= 0)
                    {
                        startedAt = TimeSpan.FromTicks(startTicks);
                        if (startTicks > 0 && !_mediaPlayer.SeekTo(startedAt.Value, false))
                        {
                            Interlocked.CompareExchange(ref _pausedSeekTicks, 0, startTicks);
                            startedAt = TimeSpan.Zero;
                            _logger.LogWarning("Could not seek to the requested start position.");
                        }
                        Volatile.Write(ref _pendingStartTicks, -1);
                    }

                    startFadeIn = fadeOnPlay;
                }
                else
                {
                    SetOpening(false);
                    _isExplicitStop = true;
                    _isFading = false;
                    SetVlcVolume(ToVlcVolume(_userVolume));
                    _logger.LogWarning("LibVLC rejected the play command. Last error: {LastError}",
                        UrlRedaction.RemoveQueries(_libVlc?.LastLibVLCError));
                }
            }
            else
            {
                _logger.LogWarning("Play command received, but no media is loaded.");
            }
        }
        finally
        {
            _vlcOperationLock.Release();
        }

        if (startFadeIn)
            _ = FadeAsync(0, ToVlcVolume(_userVolume), TimeSpan.FromMilliseconds(_settingsService.Get(PlaybackSettings.FadeInDurationMs)), fadeCt);
        return startedAt;
    }

    public async Task PauseAsync()
    {
        if (_isDisposed || !_isInitialized || _mediaPlayer is null) return;

        var fadeOnPause = _settingsService.Get(PlaybackSettings.FadeOnPlayPause);
        if (fadeOnPause && !ReadNative(static player => player.CanPause, false)) return;
        var fadeCt = ReplaceFade(fadeOnPause);
        if (fadeOnPause)
        {
            _isPausing = true;

            _ = FadeAndPauseAsync(_userVolume, fadeCt);
            return;
        }

        await _vlcOperationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isDisposed || _mediaPlayer is null) return;

            if (_mediaPlayer.CanPause)
                _mediaPlayer.Pause();
            else
                _logger.LogWarning("Pause command received, but player cannot be paused in its current state.");
        }
        finally
        {
            _vlcOperationLock.Release();
        }
    }

    public async Task StopAsync()
    {
        if (_isDisposed || !_isInitialized || _mediaPlayer is null) return;

        _logger.LogDebug("Stop command received.");

        CancelFade();

        _isExplicitStop = true;

        var pendingLoad = Interlocked.Exchange(ref _loadCts, null);
        pendingLoad?.Cancel();
        pendingLoad?.Dispose();

        await _vlcOperationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isDisposed || _mediaPlayer is null) return;

            // LibVLC 4 stop is asynchronous. Wait for the native Stopped event before
            // releasing the media so a subsequent load cannot race the old pipeline.
            await StopNativePlaybackAsync(_mediaPlayer).ConfigureAwait(false);
            _currentSong = null;

            try
            {
                _mediaPlayer.Media = null;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to detach media after stopping LibVLC playback.");
            }

            DisposeCurrentMedia("stop");
        }
        finally
        {
            _vlcOperationLock.Release();
        }

    }

    private async Task StopNativePlaybackAsync(MediaPlayer player)
    {
        // Upstream StopAsync waits for Stopped even when Stop returns false.
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnStopped(object? sender, EventArgs args) => stopped.TrySetResult();

        player.Stopped += OnStopped;
        try
        {
            if (!player.Stop())
            {
                _logger.LogTrace("LibVLC stop was a no-op because no playback pipeline was active.");
                return;
            }

            try
            {
                await stopped.Task.WaitAsync(NativeStopTimeout, _disposeCts.Token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("Timed out after {TimeoutMs} ms waiting for LibVLC to stop.",
                    NativeStopTimeout.TotalMilliseconds);
            }
            catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
            {
                _logger.LogDebug("Stopped waiting for LibVLC because the audio service is being disposed.");
            }
        }
        finally
        {
            player.Stopped -= OnStopped;
        }
    }

    private void DisposeCurrentMedia(string context)
    {
        Volatile.Write(ref _pendingStartTicks, -1);
        Volatile.Write(ref _pausedSeekTicks, -1);
        var media = _currentMedia;
        _currentMedia = null;
        if (media is null) return;

        try
        {
            media.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error disposing media during {Context}.", context);
        }
    }

    public async Task SeekAsync(TimeSpan position)
    {
        if (_isDisposed || !_isInitialized) return;

        if (position < TimeSpan.Zero)
        {
            _logger.LogWarning("Seek command received with negative position {Position}. Clamping to Zero.", position);
            position = TimeSpan.Zero;
        }

        await _vlcOperationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isDisposed || _mediaPlayer is null) return;
            if (Volatile.Read(ref _pendingStartTicks) >= 0)
            {
                Volatile.Write(ref _pendingStartTicks, position.Ticks);
                return;
            }

            // Precise: a fast seek plays from wherever the demuxer landed, which can be before the position.
            if (_mediaPlayer.IsSeekable && _mediaPlayer.SeekTo(position, false))
            {
                var paused = _isPausing || _mediaPlayer.State == VLCState.Paused;
                Volatile.Write(ref _pausedSeekTicks, paused ? position.Ticks : -1);
            }
            else
            {
                _logger.LogWarning("The player could not seek to {Position}.", position);
            }
        }
        finally
        {
            _vlcOperationLock.Release();
        }
    }

    private static TimeSpan FromVlcMicroseconds(long microseconds)
    {
        if (microseconds <= 0) return TimeSpan.Zero;

        const long ticksPerMicrosecond = TimeSpan.TicksPerMillisecond / 1000;
        return microseconds > TimeSpan.MaxValue.Ticks / ticksPerMicrosecond
            ? TimeSpan.MaxValue
            : TimeSpan.FromTicks(microseconds * ticksPerMicrosecond);
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public ValueTask DisposeAsync() => new(_disposeTask.Value);

    private async Task DisposeCoreAsync()
    {
        _isDisposed = true;
        _disposeCts.Cancel();

        var loadCts = Interlocked.Exchange(ref _loadCts, null);
        loadCts?.Cancel();
        loadCts?.Dispose();
        CancelFade();

        await _vlcOperationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            DisposeCurrentMedia("audio service disposal");
            await Task.Run(DisposeNativeComponents).ConfigureAwait(false);
        }
        finally
        {
            _vlcOperationLock.Release();
        }
        GC.SuppressFinalize(this);
    }

    private void DisposeNativeComponents()
    {
        _nativeLifetimeLock.EnterWriteLock();
        try
        {
            _isInitialized = false;
            using var libVlc = _libVlc;
            _libVlc = null;
            using var equalizer = _equalizer;
            _equalizer = null;
            using var player = _mediaPlayer;
            _mediaPlayer = null;

            if (libVlc is not null) libVlc.Log -= OnLibVlcLog;
            if (player is not null)
            {
                player.PositionChanged -= OnMediaPlayerPositionChanged;
                player.Playing -= OnMediaPlayerStateChanged;
                player.Paused -= OnMediaPlayerStateChanged;
                player.Stopped -= OnMediaPlayerStateChanged;
                player.EncounteredError -= OnMediaPlayerEncounteredError;
                player.MediaChanged -= OnMediaPlayerMediaChanged;
                player.LengthChanged -= OnMediaPlayerLengthChanged;
                player.VolumeChanged -= OnMediaPlayerVolumeChanged;
                player.Muted -= OnMediaPlayerMuteChanged;
                player.Unmuted -= OnMediaPlayerMuteChanged;
            }

            player?.Stop();
        }
        finally
        {
            _nativeLifetimeLock.ExitWriteLock();
        }
    }
}
