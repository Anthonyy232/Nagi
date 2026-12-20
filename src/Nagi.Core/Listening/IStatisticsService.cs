using Nagi.Core.Model;

namespace Nagi.Core.Listening;

public interface IStatisticsService
{
    Task<StatisticsOverview> GetOverviewAsync(TimeRange range, RankingMetrics metrics, int limit, CancellationToken ct = default);

    Task<StatisticsPage<SongStats>> GetTopSongsAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default);

    Task<StatisticsPage<ArtistStats>> GetTopArtistsAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default);

    Task<StatisticsPage<AlbumStats>> GetTopAlbumsAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default);

    Task<StatisticsPage<GenreStats>> GetTopGenresAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default);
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
public record RankingMetrics(SortMetric Songs, SortMetric Artists, SortMetric Albums, SortMetric Genres);
public record StatisticsOverview(
    TimeSpan TotalListenTime,
    ListeningPatternStats Patterns,
    IReadOnlyList<ContextStats> Sources,
    StatisticsPage<SongStats> Songs,
    StatisticsPage<ArtistStats> Artists,
    StatisticsPage<AlbumStats> Albums,
    StatisticsPage<GenreStats> Genres);
