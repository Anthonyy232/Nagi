using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Model;

namespace Nagi.Core.Playback;

public interface IMusicPlaybackService : IDisposable, IAsyncDisposable
{
    Song? CurrentTrack { get; }

    ShuffleMode CurrentShuffleMode { get; }
    PlaybackStopMode StopMode { get; }

    TimeSpan? StopTimeRemaining { get; }

    event Action? StopScheduleChanged;

    Task<bool> PlayMixAsync(IEnumerable<Guid> songIds, ShuffleMode mode, TimeSpan? duration = null, PlaybackContext? context = null, int avoidRecentDays = PlaybackLimits.DefaultAvoidRecentDays);

    void ScheduleStop(PlaybackStopMode mode, TimeSpan? delay = null, bool finishCurrentTrack = true);

    long? CurrentListenHistoryId { get; }

    bool IsPlaying { get; }

    bool IsOpening { get; }

    TimeSpan CurrentPosition { get; }

    TimeSpan Duration { get; }

    double Volume { get; }

    bool IsMuted { get; }

    IReadOnlyList<Guid> PlayOrder { get; }

    IReadOnlyList<Guid> UpcomingQueue { get; }

    Guid? NextTrackId { get; }

    bool IsShuffleEnabled { get; }

    RepeatMode CurrentRepeatMode { get; }

    bool CanGoNext { get; }

    bool CanGoPrevious { get; }

    event Action? TrackChanged;

    event Action? PlaybackStateChanged;

    event Action? VolumeStateChanged;

    event Action? ShuffleModeChanged;

    event Action? RepeatModeChanged;

    event Action? QueueChanged;

    event Action? PositionChanged;

    event Action? DurationChanged;

    event Action? ScrobbleEligibilityReached;

    event Action<Song>? ServerSongFailed;

    Task InitializeAsync(bool restoreLastSession = true);

    Task PlayAsync(Guid songId);

    Task PlayAsync(IEnumerable<Guid> songIds, int startIndex = 0, bool? startShuffled = null, PlaybackContext? context = null);

    Task PlayPauseAsync();

    Task NextAsync();

    Task PreviousAsync();

    Task SeekAsync(TimeSpan position);

    Task<bool> PlayScopeAsync(SongScope scope, bool? startShuffled = null);

    Task<bool> PlaySmartPlaylistAsync(Guid smartPlaylistId);

    Task PlayTransientFileAsync(string filePath);

    Task AddTransientFilesToQueueAsync(IEnumerable<string> paths);

    Task SetVolumeAsync(double volume);

    Task ToggleMuteAsync();

    double PlaybackRate { get; }

    Task SetPlaybackRateAsync(double rate);

    Task SetShuffleAsync(bool enable);

    Task SetRepeatModeAsync(RepeatMode mode);

    Task AddRangeToQueueAsync(IEnumerable<Guid> songIds);

    Task PlayNextAsync(IEnumerable<Guid> songIds);

    Task RemoveFromQueueAsync(Guid songId);

    Task PlayQueueItemAsync(Guid songId);

    Task ClearQueueAsync();

    bool MoveQueueItem(Guid songId, Guid? beforeSongId);

    Task<IReadOnlyDictionary<Guid, Song>> GetQueueSongsAsync(IEnumerable<Guid> songIds, CancellationToken cancellationToken = default);

    Task<TimeSpan> GetQueueDurationAsync(IEnumerable<Guid> songIds, CancellationToken cancellationToken = default);

    Task SavePlaybackStateAsync();
}
