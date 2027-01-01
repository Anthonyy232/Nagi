using Nagi.Core.Model;
using System.Linq.Expressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Nagi.Core.Data;
using Nagi.Core.Library;
using System.Diagnostics.CodeAnalysis;

namespace Nagi.Core.Listening;

[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
public class StatisticsService : IStatisticsService
{
    private static readonly Expression<Func<ListenHistory, ScoredListen>> Score = WithPlayRule((listen, countsAsPlay) =>
        new ScoredListen { SongId = listen.SongId, Plays = countsAsPlay ? 1 : 0, DurationTicks = listen.ListenDurationTicks });

    // Inlines the rule's expression, since a call to it couldn't be translated to SQL.
    private static Expression<Func<ListenHistory, ScoredListen>> WithPlayRule(
        Expression<Func<ListenHistory, bool, ScoredListen>> score)
    {
        var listen = score.Parameters[0];
        var countsAsPlay = ReplacingExpressionVisitor.Replace(
            ListenRules.CountsAsPlay.Parameters[0], listen, ListenRules.CountsAsPlay.Body);
        return Expression.Lambda<Func<ListenHistory, ScoredListen>>(
            ReplacingExpressionVisitor.Replace(score.Parameters[1], countsAsPlay, score.Body), listen);
    }

    private static readonly EntityKind<Song, SongStats> Songs = new(
        (_, listens) => listens.Select(listen => new RankedRow
        {
            Id = listen.SongId,
            Plays = listen.Plays,
            DurationTicks = listen.DurationTicks
        }),
        (context, pattern) => context.Songs
            .Where(song => LikePatternHelper.Matches(song.Title, pattern))
            .Select(song => song.Id),
        (context, ids, ct) => context.Songs.AsNoTracking().Where(song => ids.Contains(song.Id)).ToDictionaryAsync(song => song.Id, ct),
        (song, row) => new SongStats(song, row.Plays, TimeSpan.FromTicks(row.DurationTicks), row.Rank));

    private static readonly EntityKind<Artist, ArtistStats> Artists = new(
        (context, listens) => ByEntity(listens.Join(context.SongArtists, listen => listen.SongId, songArtist => songArtist.SongId,
            (listen, songArtist) => new Credit { EntityId = songArtist.ArtistId, Listen = listen })),
        (context, pattern) => context.Artists
            .Where(artist => LikePatternHelper.Matches(artist.Name, pattern))
            .Select(artist => artist.Id),
        (context, ids, ct) => context.Artists.AsNoTracking().Where(artist => ids.Contains(artist.Id)).ToDictionaryAsync(artist => artist.Id, ct),
        (artist, row) => new ArtistStats(artist, row.Plays, TimeSpan.FromTicks(row.DurationTicks), row.Rank));

    private static readonly EntityKind<Album, AlbumStats> Albums = new(
        (context, listens) => ByEntity(listens.Join(context.Songs.Where(song => song.AlbumId != null), listen => listen.SongId, song => song.Id,
            (listen, song) => new Credit { EntityId = song.AlbumId!.Value, Listen = listen })),
        (context, pattern) => context.Albums
            .Where(album => LikePatternHelper.Matches(album.Title, pattern))
            .Select(album => album.Id),
        (context, ids, ct) => context.Albums.AsNoTracking().Where(album => ids.Contains(album.Id)).ToDictionaryAsync(album => album.Id, ct),
        (album, row) => new AlbumStats(album, row.Plays, TimeSpan.FromTicks(row.DurationTicks), row.Rank));

    private static readonly EntityKind<Genre, GenreStats> Genres = new(
        (context, listens) => ByEntity(listens.Join(SongQuery.GenreLinks(context),
            listen => listen.SongId, link => EF.Property<Guid>(link, "SongsId"),
            (listen, link) => new Credit { EntityId = EF.Property<Guid>(link, "GenresId"), Listen = listen })),
        (context, pattern) => context.Genres
            .Where(genre => LikePatternHelper.Matches(genre.Name, pattern))
            .Select(genre => genre.Id),
        (context, ids, ct) => context.Genres.AsNoTracking().Where(genre => ids.Contains(genre.Id)).ToDictionaryAsync(genre => genre.Id, ct),
        (genre, row) => new GenreStats(genre, row.Plays, TimeSpan.FromTicks(row.DurationTicks), row.Rank));

    private static IQueryable<ScoredListen> BySong(IQueryable<ScoredListen> listens) => listens.GroupBy(listen => listen.SongId)
        .Select(group => new ScoredListen
        {
            SongId = group.Key,
            Plays = group.Sum(listen => listen.Plays),
            DurationTicks = group.Sum(listen => listen.DurationTicks)
        });

    private static IQueryable<RankedRow> ByEntity(IQueryable<Credit> credits) => credits
        .GroupBy(credit => credit.EntityId)
        .Select(group => new RankedRow
        {
            Id = group.Key,
            Plays = group.Sum(credit => credit.Listen.Plays),
            DurationTicks = group.Sum(credit => credit.Listen.DurationTicks)
        });

    private readonly IDbContextFactory<MusicDbContext> _contextFactory;

    public StatisticsService(IDbContextFactory<MusicDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<StatisticsOverview> GetOverviewAsync(
        TimeRange range, RankingMetrics metrics, int limit, CancellationToken ct = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        await using var snapshot = connection.BeginTransaction(deferred: true);
        await using var transaction = await context.Database.UseTransactionAsync(snapshot, ct).ConfigureAwait(false);
        if (range is { StartUtc: null, EndUtc: { } until } &&
            !await context.ListenHistory.AnyAsync(listen => listen.ListenTimestampUtc > until, ct).ConfigureAwait(false))
            range = new TimeRange(null, null);

        var history = ApplyTimeRange(context.ListenHistory.AsNoTracking(), range);
        await using var command = BySong(history.Select(Score)).CreateDbCommand();
        command.CommandText = "CREATE TEMP TABLE SongTotals AS " + command.CommandText;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        var totals = context.Database.SqlQuery<ScoredListen>($"SELECT * FROM temp.SongTotals NOT INDEXED");
        var ticks = await totals.SumAsync(song => song.DurationTicks, ct).ConfigureAwait(false);
        return new StatisticsOverview(
            TimeSpan.FromTicks(ticks),
            await ReadPatternsAsync(history, ct).ConfigureAwait(false),
            await ReadSourcesAsync(history, ct).ConfigureAwait(false),
            await ReadTopAsync(context, totals, Songs, metrics.Songs, 0, limit, null, ct).ConfigureAwait(false),
            await ReadTopAsync(context, totals, Artists, metrics.Artists, 0, limit, null, ct).ConfigureAwait(false),
            await ReadTopAsync(context, totals, Albums, metrics.Albums, 0, limit, null, ct).ConfigureAwait(false),
            await ReadTopAsync(context, totals, Genres, metrics.Genres, 0, limit, null, ct).ConfigureAwait(false));
    }

    public Task<StatisticsPage<SongStats>> GetTopSongsAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default) =>
        GetTopAsync(Songs, range, metric, offset, limit, searchTerm, ct);

    public Task<StatisticsPage<ArtistStats>> GetTopArtistsAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default) =>
        GetTopAsync(Artists, range, metric, offset, limit, searchTerm, ct);

    public Task<StatisticsPage<AlbumStats>> GetTopAlbumsAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default) =>
        GetTopAsync(Albums, range, metric, offset, limit, searchTerm, ct);

    public Task<StatisticsPage<GenreStats>> GetTopGenresAsync(TimeRange range, SortMetric metric, int offset, int limit, string? searchTerm = null, CancellationToken ct = default) =>
        GetTopAsync(Genres, range, metric, offset, limit, searchTerm, ct);

    private async Task<StatisticsPage<TStats>> GetTopAsync<TEntity, TStats>(
        EntityKind<TEntity, TStats> kind,
        TimeRange range,
        SortMetric metric,
        int offset,
        int limit,
        string? searchTerm,
        CancellationToken ct)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        var totals = BySong(ApplyTimeRange(context.ListenHistory, range).Select(Score));
        return await ReadTopAsync(context, totals, kind, metric, offset, limit, searchTerm, ct).ConfigureAwait(false);
    }

    private static async Task<StatisticsPage<TStats>> ReadTopAsync<TEntity, TStats>(
        MusicDbContext dbContext, IQueryable<ScoredListen> perSong, EntityKind<TEntity, TStats> kind,
        SortMetric metric, int offset, int limit, string? searchTerm, CancellationToken ct)
    {
        offset = Math.Max(0, offset);
        limit = Math.Max(0, limit);
        var totals = kind.Totals(dbContext, perSong).Where(row => row.Plays > 0);
        var ranked = metric == SortMetric.PlayCount
            ? totals.OrderByDescending(row => row.Plays).ThenBy(row => row.Id)
            : totals.OrderByDescending(row => row.DurationTicks).ThenBy(row => row.Id);

        var pattern = LikePatternHelper.SearchPattern(searchTerm);
        var matching = pattern is null ? null : kind.Matching(dbContext, pattern);
        var rows = matching is null
            ? ranked.Select(row => new { row.Id, row.Plays, row.DurationTicks, Matches = true })
            : ranked.Select(row => new { row.Id, row.Plays, row.DurationTicks, Matches = matching.Contains(row.Id) });

        var pageRows = new List<RankedRow>();
        var rank = 0;
        var totalCount = 0;
        await using (var command = rows.CreateDbCommand())
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rank++;
                if (matching is not null && !reader.GetBoolean(3)) continue;
                if (totalCount++ < offset || pageRows.Count >= limit) continue;
                pageRows.Add(new RankedRow
                {
                    Id = reader.GetGuid(0),
                    Plays = reader.GetInt32(1),
                    DurationTicks = reader.GetInt64(2),
                    Rank = rank
                });
            }
        }

        if (pageRows.Count == 0) return new StatisticsPage<TStats>([], totalCount);

        var entities = await kind.Load(dbContext, pageRows.Select(row => row.Id).ToArray(), ct).ConfigureAwait(false);
        var items = pageRows
            .Where(row => entities.ContainsKey(row.Id))
            .Select(row => kind.Create(entities[row.Id], row))
            .ToList();
        return new StatisticsPage<TStats>(items, totalCount);
    }

    private static IQueryable<ListenHistory> ApplyTimeRange(IQueryable<ListenHistory> query, TimeRange range)
    {
        if (range.StartUtc is { } start)
        {
            var end = range.EndUtc ?? DateTime.MaxValue;
            return query.Where(history => history.ListenTimestampUtc >= start && history.ListenTimestampUtc <= end);
        }

        return range.EndUtc is { } until ? query.Where(history => history.ListenTimestampUtc <= until) : query;
    }

    private static async Task<ListeningPatternStats> ReadPatternsAsync(IQueryable<ListenHistory> query, CancellationToken ct)
    {
        await using var command = query.Select(lh => lh.ListenTimestampUtc).CreateDbCommand();
        await using var reader = (SqliteDataReader)await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var days = new Dictionary<DayOfWeek, int>();
        var hours = new Dictionary<int, int>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var local = reader.ReadTimestamp(0).ToLocalTime();
            days[local.DayOfWeek] = days.GetValueOrDefault(local.DayOfWeek) + 1;
            hours[local.Hour] = hours.GetValueOrDefault(local.Hour) + 1;
        }

        return days.Count == 0
            ? new ListeningPatternStats(DayOfWeek.Monday, 12)
            : new ListeningPatternStats(days.MaxBy(day => day.Value).Key, hours.MaxBy(hour => hour.Value).Key);
    }

    private static Task<List<ContextStats>> ReadSourcesAsync(IQueryable<ListenHistory> query, CancellationToken ct) =>
        query.Where(ListenRules.CountsAsPlay).GroupBy(listen => listen.ContextType)
            .Select(group => new ContextStats(group.Key, group.Count()))
            .ToListAsync(ct);

    private sealed class ScoredListen
    {
        public Guid SongId { get; init; }
        public int Plays { get; init; }
        public long DurationTicks { get; init; }
    }

    private sealed class Credit
    {
        public Guid EntityId { get; init; }
        public ScoredListen Listen { get; init; } = null!;
    }

    private sealed class RankedRow
    {
        public Guid Id { get; init; }
        public int Plays { get; init; }
        public long DurationTicks { get; init; }
        public int Rank { get; set; }
    }

    private sealed record EntityKind<TEntity, TStats>(
        Func<MusicDbContext, IQueryable<ScoredListen>, IQueryable<RankedRow>> Totals,
        Func<MusicDbContext, string, IQueryable<Guid>> Matching,
        Func<MusicDbContext, Guid[], CancellationToken, Task<Dictionary<Guid, TEntity>>> Load,
        Func<TEntity, RankedRow, TStats> Create);
}
