using Nagi.Core.Model;

namespace Nagi.Core.Listening;

public interface IStatisticsService
{
    Task<StatisticsPage<SongStats>> GetTopSongsAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default);

    Task<StatisticsPage<ArtistStats>> GetTopArtistsAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default);

    Task<StatisticsPage<AlbumStats>> GetTopAlbumsAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default);

    Task<StatisticsPage<GenreStats>> GetTopGenresAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default);

    Task<TimeSpan> GetTotalListenTimeAsync(TimeRange range, CancellationToken ct = default);

    Task<ListeningPatternStats> GetListeningPatternsAsync(TimeRange range, CancellationToken ct = default);

    Task<IEnumerable<ContextStats>> GetPlaybackSourceDistributionAsync(TimeRange range, CancellationToken ct = default);
}

public record TimeRange(DateTime? StartUtc, DateTime? EndUtc);

public enum SortMetric
{
    PlayCount,

    Duration
}

public record SongStats(Song Song, int TotalPlays, TimeSpan TotalDuration, int GlobalRank);
public record ArtistStats(Artist Artist, int TotalPlays, TimeSpan TotalDuration, int GlobalRank);
public record AlbumStats(Album Album, int TotalPlays, TimeSpan TotalDuration, int GlobalRank);
public record GenreStats(Genre Genre, int TotalPlays, TimeSpan TotalDuration, int GlobalRank);
public record ContextStats(PlaybackContextType Type, int Count);
public record ListeningPatternStats(DayOfWeek MostActiveDay, int PeakHour);
public record StatisticsPage<T>(IReadOnlyList<T> Items, int TotalCount);
