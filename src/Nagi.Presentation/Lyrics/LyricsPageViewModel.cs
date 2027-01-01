using Nagi.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Lyrics;
using Nagi.Core.Lyrics.Romanization;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Shell;

namespace Nagi.Presentation.Lyrics;

public partial class LyricsPageViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan OptimisticUpdateGracePeriod = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SeekLeadIn = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan SeekTolerance = TimeSpan.FromMilliseconds(100);
    private readonly IDispatcherService _dispatcherService;
    private readonly ILibraryReader _libraryReader;
    private readonly ILyricRomanizationService _lyricRomanizationService;
    private readonly ILogger<LyricsPageViewModel> _logger;
    private readonly ILrcService _lrcService;
    private readonly IMusicPlaybackService _playbackService;
    private readonly IRomanizationPackManager _romanizationPackManager;
    private readonly SettingsService _settingsService;
    private readonly TimeProvider _timeProvider;
    private readonly IUIService _uiService;
    private readonly IWindowService _windowService;
    private readonly Lock _lyricsFetchLock = new();

    private CancellationTokenSource? _lyricsFetchCts;
    private bool _isDisposed;
    private int _lrcSearchHint;

    private LyricLine? _optimisticallySetLine;
    private long _optimisticSetTimestamp;
    private long _positionTimestamp;

    internal Task PendingLoad { get; private set; } = Task.CompletedTask;
    internal Task PendingPrefetch { get; private set; } = Task.CompletedTask;

    public LyricsPageViewModel(
        IMusicPlaybackService playbackService,
        IDispatcherService dispatcherService,
        ILrcService lrcService,
        ILibraryReader libraryReader,
        ILyricRomanizationService lyricRomanizationService,
        SettingsService settingsService,
        IRomanizationPackManager romanizationPackManager,
        IUIService uiService,
        IWindowService windowService,
        ILogger<LyricsPageViewModel> logger,
        TimeProvider? timeProvider = null)
    {
        _playbackService = playbackService;
        _dispatcherService = dispatcherService;
        _lrcService = lrcService;
        _libraryReader = libraryReader;
        _lyricRomanizationService = lyricRomanizationService;
        _settingsService = settingsService;
        _romanizationPackManager = romanizationPackManager;
        _uiService = uiService;
        _windowService = windowService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _playbackService.TrackChanged += OnPlaybackServiceTrackChanged;
        _windowService.UIStateChanged += UpdatePositionSubscription;
        _playbackService.DurationChanged += OnPlaybackServiceDurationChanged;
        _playbackService.PlaybackStateChanged += OnPlaybackServicePlaybackStateChanged;
        _settingsService.SettingChanged += OnSettingChanged;
        _romanizationPackManager.PacksChanged += OnRomanizationPacksChanged;

        PendingLoad = UpdateForTrack(_playbackService.CurrentTrack);
        IsPlaying = _playbackService.IsPlaying;
    }

    [ObservableProperty] public partial string SongTitle { get; set; } = Strings.Lyrics_NoSongSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoLyricsMessage))]
    public partial bool HasLyrics { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoLyricsMessage))]
    public partial bool HasUnsyncedLyrics { get; set; }

    [ObservableProperty] public partial bool IsFollowingPosition { get; private set; }

    [ObservableProperty] public partial LyricLine? CurrentLine { get; set; }

    public int CurrentLineIndex { get; private set; } = -1;

    public event Action<bool>? LyricsScrollRequested;

    [ObservableProperty] public partial TimeSpan SongDuration { get; set; }

    [ObservableProperty] public partial TimeSpan CurrentPosition { get; set; }

    [ObservableProperty]
    public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoLyricsMessage))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditLyrics))]
    private partial Song? EditableSong { get; set; }

    public bool CanEditLyrics => EditableSong is not null;
    [ObservableProperty] public partial string EditableLyrics { get; set; } = string.Empty;

    public bool ShowNoLyricsMessage => !HasLyrics && !HasUnsyncedLyrics && !IsLoading;

    public ObservableRangeCollection<LyricLine> LyricLines { get; } = new();

    public ObservableRangeCollection<LyricLine> UnsyncedLyricLines { get; } = new();

    public (double Fraction, TimeSpan Remaining) GetCurrentLineProgress()
    {
        if (CurrentLine is not { } line) return (0, TimeSpan.Zero);

        var index = CurrentLineIndex;
        var nextLineStart = index >= 0 && index < LyricLines.Count - 1 ? LyricLines[index + 1].StartTime : SongDuration;
        var lineDuration = nextLineStart - line.StartTime;
        if (lineDuration <= TimeSpan.Zero) return (1, TimeSpan.Zero);

        var positionInLine = CurrentPosition < line.StartTime ? TimeSpan.Zero : CurrentPosition - line.StartTime;
        return (Math.Clamp(positionInLine / lineDuration, 0, 1), (lineDuration - positionInLine) / _playbackService.PlaybackRate);
    }

    public (int SungLength, TimeSpan? NextWordIn) GetCurrentLineSungText()
    {
        if (CurrentLine is not { } line) return (0, null);

        var rate = _playbackService.PlaybackRate;
        var position = CurrentPosition;
        if (IsPlaying) position += _timeProvider.GetElapsedTime(_positionTimestamp) * rate;

        var (sungLength, nextWordStart) = line.GetSungText(position);
        return (sungLength, nextWordStart is { } start ? (start - position) / rate : null);
    }

    public void Dispose()
    {
        lock (_lyricsFetchLock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _lyricsFetchCts?.Cancel();
            _lyricsFetchCts?.Dispose();
            _lyricsFetchCts = null;
        }

        _playbackService.TrackChanged -= OnPlaybackServiceTrackChanged;
        _windowService.UIStateChanged -= UpdatePositionSubscription;
        _playbackService.PositionChanged -= OnPlaybackServicePositionChanged;
        _playbackService.DurationChanged -= OnPlaybackServiceDurationChanged;
        _playbackService.PlaybackStateChanged -= OnPlaybackServicePlaybackStateChanged;
        _settingsService.SettingChanged -= OnSettingChanged;
        _romanizationPackManager.PacksChanged -= OnRomanizationPacksChanged;
    }

    public async Task SeekToLineAsync(LyricLine? line)
    {
        if (_isDisposed || line is null || !LyricLines.Contains(line)) return;

        var targetTime = line.StartTime - SeekLeadIn;
        if (targetTime < TimeSpan.Zero) targetTime = TimeSpan.Zero;

        _logger.LogDebug("Seeking lyrics to line with start time {StartTime}", line.StartTime);
        UpdateCurrentLineFromPosition(targetTime, seekTarget: line);

        try { await _playbackService.SeekAsync(targetTime); }
        catch (Exception ex) { _logger.LogError(ex, "Failed to seek to lyric line"); }
    }

    [RelayCommand]
    private async Task EditLyricsAsync()
    {
        if (EditableSong is not { } displayedSong) return;

        var edit = await _uiService.ShowLyricsEditorAsync(EditableLyrics, _lrcService.HasCachedLyrics(displayedSong));
        if (edit is null) return;

        try
        {
            var song = EditableSong?.Id == displayedSong.Id
                ? EditableSong
                : await _libraryReader.GetSongByIdAsync(displayedSong.Id);
            if (song is null) return;

            if (edit.Action == LyricsEditAction.Save)
            {
                if (string.IsNullOrWhiteSpace(edit.Lyrics)) return;
                await _lrcService.SaveLyricsAsync(song, edit.Lyrics.ReplaceLineEndings());
            }
            else if (!await _lrcService.RemoveCachedLyricsAsync(song)) return;

            if (_playbackService.CurrentTrack?.Id == song.Id) await UpdateForTrack(song);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update lyrics.");
            await _uiService.ShowMessageDialogAsync(Strings.LyricsPage_EditLyrics_Error_Title,
                Strings.LyricsPage_EditLyrics_Error_Message);
        }
    }

    partial void OnCurrentLineChanged(LyricLine? value)
    {
        if (value is null) CurrentLineIndex = -1;
        else if (_lrcSearchHint < LyricLines.Count && ReferenceEquals(LyricLines[_lrcSearchHint], value))
            CurrentLineIndex = _lrcSearchHint;
        else CurrentLineIndex = LyricLines.IndexOf(value);
    }

    private void UpdatePositionSubscription()
    {
        if (_isDisposed) return;
        var follow = HasLyrics && LyricLines.Count > 0 && _windowService.IsVisible && !_windowService.IsMinimized;
        if (follow == IsFollowingPosition) return;
        IsFollowingPosition = follow;
        if (follow)
        {
            _playbackService.PositionChanged += OnPlaybackServicePositionChanged;
            UpdateCurrentLineFromPosition(_playbackService.CurrentPosition, resetScroll: true);
        }
        else
        {
            _playbackService.PositionChanged -= OnPlaybackServicePositionChanged;
        }
    }

    private void OnPlaybackServicePositionChanged()
    {
        if (_dispatcherService.HasThreadAccess) RefreshPosition();
        else _dispatcherService.TryEnqueue(RefreshPosition);
    }

    private void RefreshPosition()
    {
        if (!_isDisposed && IsFollowingPosition)
            UpdateCurrentLineFromPosition(_playbackService.CurrentPosition);
    }

    private void UpdateCurrentLineFromPosition(TimeSpan position, bool resetScroll = false, LyricLine? seekTarget = null)
    {
        _positionTimestamp = _timeProvider.GetTimestamp();
        var newCurrentLine = LyricsParser.GetCurrentLine(LyricLines, position, ref _lrcSearchHint);
        var returnedToIntro = newCurrentLine is null && CurrentPosition >= LyricLines[0].StartTime;
        var restarted = position < CurrentPosition && (position == TimeSpan.Zero || returnedToIntro);
        CurrentPosition = position;

        if (seekTarget is not null)
        {
            _optimisticallySetLine = ReferenceEquals(seekTarget, newCurrentLine) ? null : seekTarget;
            _optimisticSetTimestamp = _positionTimestamp;
        }
        else if (_optimisticallySetLine is { } pending)
        {
            var remaining = pending.StartTime - position;
            var inLeadIn = remaining > TimeSpan.Zero && remaining <= SeekLeadIn + SeekTolerance;
            var expired = _timeProvider.GetElapsedTime(_optimisticSetTimestamp, _positionTimestamp)
                          >= OptimisticUpdateGracePeriod;
            if (restarted || ReferenceEquals(newCurrentLine, pending) || (expired && !inLeadIn))
                _optimisticallySetLine = null;
        }

        var previousIndex = CurrentLineIndex;
        CurrentLine = _optimisticallySetLine ?? newCurrentLine;
        var reset = resetScroll || restarted;
        if (reset || previousIndex != CurrentLineIndex)
            LyricsScrollRequested?.Invoke(reset || previousIndex < 0 || CurrentLineIndex < 0);
    }

    private async Task UpdateForTrack(Song? song)
    {
        CancellationToken cancellationToken;
        lock (_lyricsFetchLock)
        {
            if (_isDisposed) return;
            _lyricsFetchCts?.Cancel();
            _lyricsFetchCts?.Dispose();
            _lyricsFetchCts = new CancellationTokenSource();
            cancellationToken = _lyricsFetchCts.Token;
        }

        _dispatcherService.TryEnqueue(() =>
        {
            if (_isDisposed || cancellationToken.IsCancellationRequested) return;
            LyricLines.Clear();
            UnsyncedLyricLines.Clear();
            CurrentLine = null;
            _lrcSearchHint = 0;
            _optimisticallySetLine = null;
            SongDuration = TimeSpan.Zero;
            CurrentPosition = TimeSpan.Zero;
            HasLyrics = false;
            UpdatePositionSubscription();
            HasUnsyncedLyrics = false;
            EditableSong = null;
            EditableLyrics = string.Empty;

            if (song is null)
            {
                _logger.LogDebug("Clearing lyrics view as playback stopped");
                SongTitle = Strings.Lyrics_NoSongSelected;
                IsLoading = false;
            }
            else
            {
                SongTitle = !string.IsNullOrWhiteSpace(song.ArtistName)
                    ? ResourceFormatter.Format(Strings.Lyrics_SongTitleFormat, song.Title, song.ArtistName)
                    : song.Title;
                SongDuration = _playbackService.Duration;
                IsLoading = true;
            }
        });

        if (song is null) return;

        _logger.LogDebug("Updating lyrics for track '{SongTitle}' ({SongId})", song.Title, song.Id);

        var fullSong = song;
        try
        {
            fullSong = await _libraryReader.GetSongByIdAsync(song.Id).WaitAsync(cancellationToken) ?? song;

            var lyrics = await _lrcService.GetLyricsAsync(fullSong, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var displayLines = lyrics is null
                ? []
                : await Task.Run(() => _lyricRomanizationService.ApplyRomanizationAsync(lyrics.Lines, cancellationToken),
                    cancellationToken);

            _dispatcherService.TryEnqueue(() =>
            {
                if (cancellationToken.IsCancellationRequested || _isDisposed) return;
                EditableLyrics = lyrics?.RawLyrics ?? string.Empty;
                EditableSong = fullSong;
                IsLoading = false;
                if (lyrics is { IsSynced: true })
                {
                    LyricLines.ReplaceRange(displayLines);
                    HasLyrics = true;
                    UpdatePositionSubscription();
                }
                else
                {
                    UnsyncedLyricLines.ReplaceRange(displayLines);
                    HasUnsyncedLyrics = displayLines.Count > 0;
                }
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("Lyrics fetch for '{SongTitle}' was cancelled", song.Title);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch lyrics for track '{SongTitle}'", song.Title);
            _dispatcherService.TryEnqueue(() =>
            {
                if (cancellationToken.IsCancellationRequested || _isDisposed) return;
                EditableSong = fullSong;
                IsLoading = false;
            });
        }

        if (!cancellationToken.IsCancellationRequested)
            PendingPrefetch = PrefetchNextTrackLyrics(cancellationToken);
    }

    private void OnPlaybackServiceTrackChanged()
    {
        PendingLoad = UpdateForTrack(_playbackService.CurrentTrack);
    }

    private void OnSettingChanged(Setting setting)
    {
        if (setting != LyricsSettings.LyricsRomanization) return;
        PendingLoad = UpdateForTrack(_playbackService.CurrentTrack);
    }

    private void OnRomanizationPacksChanged()
    {
        PendingLoad = UpdateForTrack(_playbackService.CurrentTrack);
    }

    private void OnPlaybackServiceDurationChanged()
    {
        _dispatcherService.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            SongDuration = _playbackService.Duration;
        });
    }

    private void OnPlaybackServicePlaybackStateChanged()
    {
        _dispatcherService.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            IsPlaying = _playbackService.IsPlaying;
        });
    }

    private async Task PrefetchNextTrackLyrics(CancellationToken cancellationToken)
    {
        try
        {
            var nextSong = await GetNextSongInQueueAsync().WaitAsync(cancellationToken);
            if (nextSong is null) return;

            using var prefetchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            prefetchCts.CancelAfter(TimeSpan.FromSeconds(15));
            await _lrcService.GetLyricsAsync(nextSong, prefetchCts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Pre-fetch failed for next track");
        }
    }

    private async Task<Song?> GetNextSongInQueueAsync()
    {
        if (_playbackService.NextTrackId is not { } id) return null;
        return await _libraryReader.GetSongByIdAsync(id)
               ?? (await _playbackService.GetQueueSongsAsync([id])).GetValueOrDefault(id);
    }
}
