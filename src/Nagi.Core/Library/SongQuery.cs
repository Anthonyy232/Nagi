using System.Diagnostics.CodeAnalysis;
using Nagi.Core.Model;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Data;

namespace Nagi.Core.Library;

internal static class SongQuery
{
    public static IOrderedQueryable<PlaylistSong> PlaylistEntries(MusicDbContext context, Guid playlistId) =>
        context.PlaylistSongs.AsNoTracking().Where(entry => entry.PlaylistId == playlistId)
            .OrderBy(entry => entry.Order).ThenBy(entry => entry.SongId);

    public static IQueryable<Dictionary<string, object>> GenreLinks(MusicDbContext context) =>
        context.Set<Dictionary<string, object>>("GenreSong");

    public static IQueryable<Guid> GenreSongIds(MusicDbContext context, Guid genreId) =>
        GenreLinks(context).Where(link => EF.Property<Guid>(link, "GenresId") == genreId)
            .Select(link => EF.Property<Guid>(link, "SongsId"));

    public static IQueryable<Guid> GenreSongIds(MusicDbContext context, IQueryable<Guid> genreIds) =>
        GenreLinks(context).Where(link => genreIds.Contains(EF.Property<Guid>(link, "GenresId")))
            .Select(link => EF.Property<Guid>(link, "SongsId"));

    public static IQueryable<Guid> ArtistSongIds(MusicDbContext context, IQueryable<Guid> artistIds) =>
        context.SongArtists.Where(link => artistIds.Contains(link.ArtistId)).Select(link => link.SongId);

    public static async Task<bool> PreferScanAsync(MusicDbContext context, int selectionSize, CancellationToken token = default) =>
        selectionSize >= 5_000 && await context.Songs.CountAsync(token).ConfigureAwait(false) <= selectionSize * 4L;

    public static async Task<List<Guid>> ReadIdsAsync(MusicDbContext context, IQueryable<Guid> ids, CancellationToken token) =>
        (await ReadIdsAndCountAsync(context, ids, int.MaxValue, token).ConfigureAwait(false)).Ids;

    private static async Task<(List<Guid> Ids, int Total)> ReadIdsAndCountAsync(MusicDbContext context,
        IQueryable<Guid> ids, int limit, CancellationToken token, int skip = 0)
    {
        await context.Database.OpenConnectionAsync(token).ConfigureAwait(false);
        try
        {
            await using var command = ids.CreateDbCommand();
            await using var reader = (SqliteDataReader)await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            var result = new List<Guid>();
            var count = 0;
            while (await reader.ReadAsync(token).ConfigureAwait(false))
                if (count++ >= skip && result.Count < limit)
                    result.Add(reader.ReadGuid(0));
            return (result, count);
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    public static IQueryable<Song> Matching(MusicDbContext context, IQueryable<Song> songs, string? searchTerm)
    {
        if (LikePatternHelper.SearchPattern(searchTerm) is not { } term) return songs;

        var artistIds = context.Artists
            .Where(artist => LikePatternHelper.Matches(artist.Name, term))
            .Select(artist => artist.Id);
        var songArtistIds = ArtistSongIds(context, artistIds);
        var albumIds = context.Albums
            .Where(album => LikePatternHelper.Matches(album.Title, term) || LikePatternHelper.Matches(album.ArtistName, term))
            .Select(album => (Guid?)album.Id)
            .Union(context.AlbumArtists.Where(aa => artistIds.Contains(aa.ArtistId)).Select(aa => (Guid?)aa.AlbumId));
        var genreIds = context.Genres
            .Where(genre => LikePatternHelper.Matches(genre.Name, term))
            .Select(genre => genre.Id);
        var genreSongIds = GenreSongIds(context, genreIds);
        var searchYear = searchTerm.AsSpan().Trim().TrimStart('-').IndexOfAnyExceptInRange('0', '9') < 0;

        return songs
            .Where(s =>
                LikePatternHelper.Matches(s.Title, term)
                || LikePatternHelper.Matches(s.ArtistName, term)
                || songArtistIds.Contains(s.Id)
                || albumIds.Contains(s.AlbumId)
                || (searchYear && s.Year != null && EF.Functions.Like(s.Year.ToString(), term))
                || genreSongIds.Contains(s.Id)
            );
    }

    public static IOrderedQueryable<Song> Sort(IQueryable<Song> query, SongSortOrder sortOrder, bool ignoreArticles,
        string? sortTag = null)
    {
        Expression<Func<Song, string>> title = ignoreArticles ? s => s.SortTitle : s => s.Title;
        Expression<Func<Song, string>> artist = ignoreArticles ? s => s.PrimaryArtistSortName : s => s.PrimaryArtistName;
        if (sortTag is not null && sortOrder is SongSortOrder.TagAsc or SongSortOrder.TagDesc)
        {
            var path = SongTags.PathOf(sortTag);
            Expression<Func<Song, double?>> number = s => MusicDbContext.ToNumber(MusicDbContext.JsonExtract(s.Tags, path));
            Expression<Func<Song, string?>> text = s => EF.Functions.Collate(MusicDbContext.JsonExtract(s.Tags, path), "NOCASE");
            return sortOrder == SongSortOrder.TagAsc
                ? query.OrderBy(number).ThenBy(text).ThenBy(artist).ThenBy(title).ThenBy(s => s.Id)
                : query.OrderByDescending(number).ThenByDescending(text).ThenByDescending(artist).ThenByDescending(title).ThenByDescending(s => s.Id);
        }

        Expression<Func<Song, string>> album = ignoreArticles
            ? s => s.Album != null ? s.Album.SortTitle : string.Empty
            : s => s.Album != null ? s.Album.Title : string.Empty;

        return sortOrder switch
        {
            SongSortOrder.TitleDesc => query.OrderByDescending(title).ThenByDescending(artist).ThenByDescending(s => s.Id),
            SongSortOrder.AlbumAsc or SongSortOrder.TrackNumberAsc => ByTracks(query.OrderBy(album)),
            SongSortOrder.AlbumDesc or SongSortOrder.TrackNumberDesc => ByTracksDescending(query.OrderByDescending(album)),
            SongSortOrder.ArtistAsc => ByTracks(query.OrderBy(artist).ThenBy(album)),
            SongSortOrder.ArtistDesc => ByTracksDescending(query.OrderByDescending(artist).ThenByDescending(album)),
            SongSortOrder.YearAsc => ByTracks(query.OrderBy(s => s.Year).ThenBy(artist).ThenBy(album)),
            SongSortOrder.YearDesc => ByTracksDescending(query.OrderByDescending(s => s.Year).ThenByDescending(artist).ThenByDescending(album)),
            SongSortOrder.FileCreatedDateAsc => ByTracks(query.OrderBy(s => s.FileCreatedDate).ThenBy(artist).ThenBy(album)),
            SongSortOrder.FileCreatedDateDesc => ByTracksDescending(query.OrderByDescending(s => s.FileCreatedDate).ThenByDescending(artist).ThenByDescending(album)),
            SongSortOrder.FileModifiedDateAsc => ByTracks(query.OrderBy(s => s.FileModifiedDate).ThenBy(artist).ThenBy(album)),
            SongSortOrder.FileModifiedDateDesc => ByTracksDescending(query.OrderByDescending(s => s.FileModifiedDate).ThenByDescending(artist).ThenByDescending(album)),
            SongSortOrder.PlayCountAsc => ByMetric(s => s.PlayCount),
            SongSortOrder.PlayCountDesc => ByMetricDescending(s => s.PlayCount),
            SongSortOrder.LastPlayedAsc => ByMetric(s => s.LastPlayedDate),
            SongSortOrder.LastPlayedDesc => ByMetricDescending(s => s.LastPlayedDate),
            SongSortOrder.DateAddedAsc => ByMetric(s => s.DateAddedToLibrary),
            SongSortOrder.DateAddedDesc => ByMetricDescending(s => s.DateAddedToLibrary),
            SongSortOrder.DurationAsc => ByMetric(s => s.DurationTicks),
            SongSortOrder.DurationDesc => ByMetricDescending(s => s.DurationTicks),
            SongSortOrder.BpmAsc => ByMetric(s => s.Bpm ?? 0),
            SongSortOrder.BpmDesc => ByMetricDescending(s => s.Bpm ?? 0),
            SongSortOrder.Random => query.OrderBy(_ => EF.Functions.Random()),
            _ => query.OrderBy(title).ThenBy(artist).ThenBy(s => s.Id)
        };

        IOrderedQueryable<Song> ByTracks(IOrderedQueryable<Song> ordered) =>
            ordered.ThenBy(s => s.DiscNumber ?? 0).ThenBy(s => s.TrackNumber).ThenBy(title).ThenBy(s => s.Id);

        IOrderedQueryable<Song> ByTracksDescending(IOrderedQueryable<Song> ordered) =>
            ordered.ThenByDescending(s => s.DiscNumber ?? 0).ThenByDescending(s => s.TrackNumber)
                .ThenByDescending(title).ThenByDescending(s => s.Id);

        IOrderedQueryable<Song> ByMetric<TKey>(Expression<Func<Song, TKey>> key) =>
            query.OrderBy(key).ThenBy(artist).ThenBy(title).ThenBy(s => s.Id);

        IOrderedQueryable<Song> ByMetricDescending<TKey>(Expression<Func<Song, TKey>> key) =>
            query.OrderByDescending(key).ThenByDescending(artist).ThenByDescending(title).ThenByDescending(s => s.Id);
    }

    public static async Task<PagedResult<Song>> ReadPageAsync(MusicDbContext context, IQueryable<Song> source,
        SongScope? scope, string? searchTerm, SongSortOrder sortOrder, bool ignoreArticles,
        (int Number, int Offset, int Size) page, CancellationToken token, string? sortTag = null, int? unfilteredCount = null)
    {
        var (pageNumber, skip, take) = page;
        var songs = Matching(context, source, searchTerm);
        var library = scope is null or SongScope.LibraryScope;
        var hasSearch = !string.IsNullOrWhiteSpace(searchTerm);
        int totalCount;
        if (library && hasSearch)
        {
            var pageById = scope is SongScope.LibraryScope && sortOrder switch
            {
                SongSortOrder.TitleAsc or SongSortOrder.TitleDesc => ignoreArticles,
                SongSortOrder.AlbumAsc or SongSortOrder.AlbumDesc => true,
                SongSortOrder.TrackNumberAsc or SongSortOrder.TrackNumberDesc => true,
                _ => false
            };
            var candidates = pageById ? Sort(songs, sortOrder, ignoreArticles) : songs;
            var matches = await ReadIdsAndCountAsync(context, candidates.Select(song => song.Id), take, token, pageById ? skip : 0)
                .ConfigureAwait(false);
            totalCount = matches.Total;
            if (pageById || totalCount == matches.Ids.Count)
                songs = context.Songs.AsNoTracking().Where(song => matches.Ids.Contains(song.Id));
            if (pageById && skip < totalCount) skip = 0;
        }
        else if (unfilteredCount.HasValue && !hasSearch)
        {
            totalCount = unfilteredCount.Value;
        }
        else
        {
            totalCount = await CountSongsAsync(context, scope, searchTerm, songs, token).ConfigureAwait(false);
        }

        List<Song> items = [];
        if (take > 0 && skip < totalCount)
        {
            var length = Math.Min(take, totalCount - skip);
            var fromEnd = totalCount - skip - length;
            var reverse = fromEnd < skip && sortOrder != SongSortOrder.Random;
            if (reverse) skip = fromEnd;

            if (library && totalCount > take)
            {
                var narrowPage = hasSearch
                    ? scope is SongScope.LibraryScope && skip == 0 &&
                      sortOrder is SongSortOrder.ArtistAsc or SongSortOrder.ArtistDesc &&
                      await PreferScanAsync(context, totalCount, token).ConfigureAwait(false)
                    : scope is SongScope.LibraryScope || totalCount > Paging.MaxPageSize;
                if (narrowPage)
                    (songs, skip) = await NarrowLibraryPageAsync(context, songs, sortOrder, ignoreArticles, reverse, skip, length, token)
                        .ConfigureAwait(false);
            }

            var sorted = scope is SongScope.Playlist && sortOrder == SongSortOrder.PlaylistOrder
                ? songs
                : Sort(songs, sortOrder, ignoreArticles, sortTag);
            if (reverse) sorted = sorted.Reverse();
            if (skip > take && sortOrder is not (SongSortOrder.TitleAsc or SongSortOrder.TitleDesc
                or SongSortOrder.PlaylistOrder or SongSortOrder.Random))
            {
                var pageIds = sorted.Select(s => s.Id).Skip(skip).Take(length);
                sorted = Sort(context.Songs.AsNoTracking().Where(s => pageIds.Contains(s.Id)), sortOrder, ignoreArticles, sortTag);
                items = await ExcludeHeavyFields(context, sorted).ToListAsync(token).ConfigureAwait(false);
            }
            else
            {
                items = await ExcludeHeavyFields(context, sorted)
                    .Skip(skip).Take(length).ToListAsync(token).ConfigureAwait(false);
                if (reverse) items.Reverse();
            }
        }

        return new PagedResult<Song> { Items = items, TotalCount = totalCount, PageNumber = pageNumber, PageSize = take };
    }

    private static Task<int> CountSongsAsync(MusicDbContext context, SongScope? scope, string? searchTerm,
        IQueryable<Song> songs, CancellationToken token) =>
        (string.IsNullOrWhiteSpace(searchTerm) ? scope : null) switch
        {
            SongScope.Playlist playlist => context.PlaylistSongs.CountAsync(ps => ps.PlaylistId == playlist.PlaylistId, token),
            SongScope.Artist artist => context.SongArtists.CountAsync(sa => sa.ArtistId == artist.ArtistId, token),
            _ => songs.CountAsync(token)
        };

    private static Task<(IQueryable<Song> Songs, int Offset)> NarrowLibraryPageAsync(MusicDbContext context,
        IQueryable<Song> songs, SongSortOrder order, bool ignoreArticles, bool reverse, int skip, int take, CancellationToken token)
    {
        return order switch
        {
            SongSortOrder.AlbumAsc or SongSortOrder.AlbumDesc or SongSortOrder.TrackNumberAsc or SongSortOrder.TrackNumberDesc =>
                NarrowAlbumsAsync(context, songs, ignoreArticles,
                    (order is SongSortOrder.AlbumDesc or SongSortOrder.TrackNumberDesc) != reverse, skip, take, token),
            SongSortOrder.ArtistAsc or SongSortOrder.ArtistDesc =>
                NarrowAsync<string>(ignoreArticles ? nameof(Song.PrimaryArtistSortName) : nameof(Song.PrimaryArtistName),
                    order == SongSortOrder.ArtistDesc),
            SongSortOrder.PlayCountAsc or SongSortOrder.PlayCountDesc =>
                NarrowAsync<int>(nameof(Song.PlayCount), order == SongSortOrder.PlayCountDesc),
            SongSortOrder.BpmAsc or SongSortOrder.BpmDesc =>
                NarrowAsync<double?>(nameof(Song.Bpm), order == SongSortOrder.BpmDesc),
            SongSortOrder.DurationAsc or SongSortOrder.DurationDesc =>
                NarrowAsync<long>(nameof(Song.DurationTicks), order == SongSortOrder.DurationDesc),
            SongSortOrder.YearAsc or SongSortOrder.YearDesc =>
                NarrowAsync<int?>(nameof(Song.Year), order == SongSortOrder.YearDesc),
            SongSortOrder.LastPlayedAsc or SongSortOrder.LastPlayedDesc =>
                NarrowAsync<DateTime?>(nameof(Song.LastPlayedDate), order == SongSortOrder.LastPlayedDesc),
            SongSortOrder.DateAddedAsc or SongSortOrder.DateAddedDesc =>
                NarrowAsync<DateTime?>(nameof(Song.DateAddedToLibrary), order == SongSortOrder.DateAddedDesc),
            SongSortOrder.FileCreatedDateAsc or SongSortOrder.FileCreatedDateDesc =>
                NarrowAsync<DateTime?>(nameof(Song.FileCreatedDate), order == SongSortOrder.FileCreatedDateDesc),
            SongSortOrder.FileModifiedDateAsc or SongSortOrder.FileModifiedDateDesc =>
                NarrowAsync<DateTime?>(nameof(Song.FileModifiedDate), order == SongSortOrder.FileModifiedDateDesc),
            _ => Task.FromResult((songs, skip))
        };

        async Task<(IQueryable<Song>, int)> NarrowAsync<TKey>(string property, bool descending,
            IQueryable<Song>? source = null, int? start = null)
        {
            source ??= songs;
            var position = start ?? skip;
            var keys = source.Select(song => EF.Property<TKey>(song, property));
            if (property == nameof(Song.Bpm)) keys = keys.Where(_ => !source.Any(song => song.Bpm <= 0));

            var ordered = descending != reverse ? keys.OrderByDescending(key => key) : keys.OrderBy(key => key);
            if (position == 0 && typeof(TKey) == typeof(string))
            {
                var artists = ordered.Take(take);
                return (source.Where(song => artists.Contains(EF.Property<TKey>(song, property))), 0);
            }

            var (pageKeys, offset) = await ReadPageKeysAsync(context, ordered, descending != reverse, position, take, token)
                .ConfigureAwait(false);
            if (pageKeys.Count == 0) return (source, position);
            if (ignoreArticles && pageKeys is [var only] &&
                property is nameof(Song.LastPlayedDate) or nameof(Song.Bpm) or nameof(Song.PlayCount))
            {
                var group = source.Where(song => Equals(EF.Property<TKey>(song, property), only));
                return await NarrowAsync<string>(nameof(Song.PrimaryArtistSortName), descending, group, offset)
                    .ConfigureAwait(false);
            }
            if (pageKeys is [null])
            {
                if (typeof(TKey) == typeof(DateTime?) && !await keys.AnyAsync(key => key != null, token).ConfigureAwait(false))
                    return await NarrowAsync<string>(ignoreArticles ? nameof(Song.PrimaryArtistSortName) : nameof(Song.PrimaryArtistName),
                        descending).ConfigureAwait(false);
                return (source, position);
            }
            if (pageKeys is List<DateTime?> dates && !dates.Contains(null))
            {
                var first = dates.Min();
                var last = dates.Max();
                return (source.Where(song => EF.Property<DateTime?>(song, property) >= first &&
                    EF.Property<DateTime?>(song, property) <= last), offset);
            }

            return (source.Where(song => pageKeys.Contains(EF.Property<TKey>(song, property))), offset);
        }
    }

    private static async Task<(List<TKey> Keys, int Offset)> ReadPageKeysAsync<TKey>(MusicDbContext context,
        IOrderedQueryable<TKey> ordered, bool descending, int skip, int take, CancellationToken token)
    {
        await context.Database.OpenConnectionAsync(token).ConfigureAwait(false);
        try
        {
            await using var command = (SqliteCommand)ordered.CreateDbCommand();
            command.CommandText = $"""
                WITH page(sortKey) AS MATERIALIZED ({command.CommandText} LIMIT $pageSize OFFSET $pageSkip),
                     prior(sortKey) AS NOT MATERIALIZED ({command.CommandText} LIMIT $pageSkip)
                SELECT DISTINCT sortKey, (
                    SELECT COUNT(*) FILTER (WHERE sortKey IS (
                        SELECT sortKey FROM page ORDER BY sortKey {(descending ? "DESC" : "ASC")} LIMIT 1
                    )) FROM prior
                ) FROM page
                """;
            command.Parameters.AddWithValue("$pageSize", take);
            command.Parameters.AddWithValue("$pageSkip", skip);
            await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            List<TKey> result = [];
            var offset = 0;
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                result.Add(reader.IsDBNull(0) ? default! : reader.GetFieldValue<TKey>(0));
                offset = reader.GetInt32(1);
            }
            return (result, offset);
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private static async Task<(IQueryable<Song>, int)> NarrowAlbumsAsync(MusicDbContext context,
        IQueryable<Song> songs, bool ignoreArticles, bool descending, int skip, int take, CancellationToken token)
    {
        var sizes = songs.GroupBy(s => s.AlbumId).Select(group => new { Id = group.Key, Size = group.Count() });
        var albums = from size in sizes
                     join album in context.Albums on size.Id equals album.Id into matches
                     from album in matches.DefaultIfEmpty()
                     select new { Title = album == null ? string.Empty : ignoreArticles ? album.SortTitle : album.Title, size.Size };
        var groups = albums.GroupBy(row => row.Title).Select(group => new { Title = group.Key, Size = group.Sum(row => row.Size) });
        var ordered = descending ? groups.OrderByDescending(group => group.Title) : groups.OrderBy(group => group.Title);
        var titles = new List<string>();
        var position = 0;
        var offset = 0;
        await context.Database.OpenConnectionAsync(token).ConfigureAwait(false);
        await using var command = ordered.CreateDbCommand();
        await using var reader = (SqliteDataReader)await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            var start = position;
            position += reader.GetInt32(1);
            if (position <= skip) continue;
            if (titles.Count == 0) offset = skip - start;
            titles.Add(reader.GetString(0));
            if (position >= skip + take) break;
        }

        var ids = context.Albums
            .Where(a => titles.Contains(EF.Functions.Collate(ignoreArticles ? a.SortTitle : a.Title, "BINARY")))
            .Select(a => (Guid?)a.Id);
        var includeUnassigned = titles.Contains(string.Empty);
        return (songs.Where(s => ids.Contains(s.AlbumId) || (includeUnassigned && s.AlbumId == null)), offset);
    }

    private static readonly string[] HeavyFields = [nameof(Song.Comment), nameof(Song.Tags)];

    private static Expression<Func<Song, Song>>? _listRow;

    public static IQueryable<Song> ExcludeHeavyFields(MusicDbContext context, IQueryable<Song> query) =>
        query.Select(_listRow ??= BuildListRow(context));

    private static Expression<Func<Song, Song>> BuildListRow(MusicDbContext context)
    {
        var song = Expression.Parameter(typeof(Song), "s");
        var columns = context.Model.FindEntityType(typeof(Song))!.GetProperties()
            .Select(property => property.PropertyInfo)
            .OfType<PropertyInfo>()
            .Where(property => !HeavyFields.Contains(property.Name));
        var bindings = columns
            .Append(typeof(Song).GetProperty(nameof(Song.Album))!)
            .Select(property => Expression.Bind(property, Expression.Property(song, property)));
        return Expression.Lambda<Func<Song, Song>>(Expression.MemberInit(Expression.New(typeof(Song)), bindings), song);
    }
}
