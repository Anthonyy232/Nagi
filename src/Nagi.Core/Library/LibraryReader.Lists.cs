using Nagi.Core.Model;
using System.Text.Json;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Data;
using Nagi.Core.Platform;

namespace Nagi.Core.Library;

public partial class LibraryReader
{
    public Task<PagedResult<Song>> GetSongsAsync(SongScope scope, string? searchTerm, SongSortOrder sortOrder,
        int pageNumber, int pageSize, CancellationToken token = default)
    {
        var start = Paging.SanitizeAndGetOffset(ref pageNumber, ref pageSize);
        return ReadSongsAsync(scope, searchTerm, sortOrder, start, pageSize, pageNumber, token);
    }

    public async Task<PagedResult<Song>?> TryGetSongPageByIdsAsync(IReadOnlyList<Guid> orderedIds, int pageNumber, int pageSize,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var offset = Paging.SanitizeAndGetOffset(ref pageNumber, ref pageSize);
        var ids = orderedIds.Skip(offset).Take(pageSize).ToList();
        var items = new List<Song>(ids.Count);
        if (ids.Count > 0)
        {
            await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
            IQueryable<Song> songs;
            if (ids.Count >= 500)
            {
                var json = JsonSerializer.SerializeToUtf8Bytes(ids, CoreJsonContext.Default.ListGuid);
                songs = context.Songs.FromSql($"""
                    SELECT * FROM Songs WHERE Id IN (SELECT upper(value) FROM json_each(CAST({json} AS TEXT)))
                    """).AsNoTracking();
            }
            else
            {
                songs = context.Songs.AsNoTracking().Where(song => ids.Contains(song.Id));
            }

            var rows = await SongQuery.ExcludeHeavyFields(context, songs).ToDictionaryAsync(song => song.Id, token)
                .ConfigureAwait(false);
            foreach (var id in ids)
            {
                if (!rows.TryGetValue(id, out var row)) return null;
                items.Add(row);
            }
        }

        return new PagedResult<Song> { Items = items, TotalCount = orderedIds.Count, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<DirectoryPage> GetDirectoryPageAsync(SongScope.Directory directory, string? searchTerm,
        SongSortOrder sortOrder, int pageNumber, int pageSize, CancellationToken token = default)
    {
        var start = Paging.SanitizeAndGetOffset(ref pageNumber, ref pageSize);

        List<Folder> folders = [];
        var folderCount = 0;
        await using (var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false))
        {
            if (await GetDirectoryFolderIdAsync(context, directory, token).ConfigureAwait(false) is { } folderId)
            {
                var subFolders = SubFolders(context, folderId, searchTerm);
                folderCount = await subFolders.CountAsync(token).ConfigureAwait(false);
                if (start < folderCount)
                    folders = await subFolders.OrderBy(f => f.Name).ThenBy(f => f.Path).ThenBy(f => f.Id)
                        .Skip(start).Take(pageSize).ToListAsync(token).ConfigureAwait(false);
            }
        }

        var songs = await ReadSongsAsync(directory, searchTerm, sortOrder, Math.Max(0, start - folderCount),
            pageSize - folders.Count, pageNumber, token).ConfigureAwait(false);
        return new DirectoryPage
        {
            Items = songs.Items,
            Folders = folders,
            FolderCount = folderCount,
            TotalCount = folderCount + songs.TotalCount,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
    }

    public async Task<List<Guid>> GetSongIdsAsync(SongScope scope, string? searchTerm, SongSortOrder sortOrder,
        CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        if (scope is SongScope.Playlist playlist && sortOrder == SongSortOrder.PlaylistOrder && string.IsNullOrWhiteSpace(searchTerm))
        {
            var entries = SongQuery.PlaylistEntries(context, playlist.PlaylistId).Select(entry => entry.SongId);
            return await SongQuery.ReadIdsAsync(context, entries, token).ConfigureAwait(false);
        }

        var scanLibrary = scope is SongScope.LibraryScope && (string.IsNullOrWhiteSpace(searchTerm)
            ? sortOrder is SongSortOrder.AlbumAsc or SongSortOrder.AlbumDesc or SongSortOrder.TrackNumberAsc or SongSortOrder.TrackNumberDesc
            : sortOrder is SongSortOrder.PlayCountAsc or SongSortOrder.PlayCountDesc or SongSortOrder.YearAsc or SongSortOrder.YearDesc
                or SongSortOrder.DateAddedAsc or SongSortOrder.DateAddedDesc);
        var songs = scanLibrary
            ? context.Songs.FromSqlRaw("SELECT * FROM Songs NOT INDEXED").AsNoTracking()
            : (await SongsInAsync(context, scope, token).ConfigureAwait(false)).Songs;
        var ids = SortSongs(SongQuery.Matching(context, songs, searchTerm), scope, sortOrder, IgnoreArticles).Select(s => s.Id);
        return await SongQuery.ReadIdsAsync(context, ids, token).ConfigureAwait(false);
    }

    public async Task<TimeSpan> GetSongsDurationAsync(SongScope scope, string? searchTerm, CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var (songs, _) = await SongsInAsync(context, scope, token).ConfigureAwait(false);
        var ticks = await SongQuery.Matching(context, songs, searchTerm).SumAsync(s => s.DurationTicks, token).ConfigureAwait(false);
        return TimeSpan.FromTicks(ticks);
    }

    public async Task<PagedResult<Artist>> GetArtistsAsync(string? searchTerm, ArtistSortOrder sortOrder, int pageNumber,
        int pageSize, CancellationToken token = default)
    {
        var start = Paging.SanitizeAndGetOffset(ref pageNumber, ref pageSize);
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var query = context.Artists.AsNoTracking();
        if (LikePatternHelper.SearchPattern(searchTerm) is { } term)
            query = query.Where(a => LikePatternHelper.Matches(a.Name, term));

        var totalCount = await query.CountAsync(token).ConfigureAwait(false);
        var items = start >= totalCount ? [] : await SortArtists(context, query, sortOrder)
            .Skip(start).Take(pageSize).ToListAsync(token).ConfigureAwait(false);
        return new PagedResult<Artist> { Items = items, TotalCount = totalCount, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<PagedResult<Album>> GetAlbumsAsync(string? searchTerm, AlbumSortOrder sortOrder, int pageNumber,
        int pageSize, CancellationToken token = default)
    {
        var start = Paging.SanitizeAndGetOffset(ref pageNumber, ref pageSize);
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var query = context.Albums.AsNoTracking();
        if (LikePatternHelper.SearchPattern(searchTerm) is { } term)
        {
            var artists = context.Artists.Where(artist => LikePatternHelper.Matches(artist.Name, term))
                .Select(artist => artist.Id);
            var creditedAlbums = context.AlbumArtists.Where(credit => artists.Contains(credit.ArtistId))
                .Select(credit => credit.AlbumId);
            query = query.Where(al => LikePatternHelper.Matches(al.Title, term)
                                      || LikePatternHelper.Matches(al.ArtistName, term)
                                      || creditedAlbums.Contains(al.Id));
        }

        var totalCount = await query.CountAsync(token).ConfigureAwait(false);
        var items = start >= totalCount ? [] : await SortAlbums(query.Include(al => al.AlbumArtists).ThenInclude(aa => aa.Artist), sortOrder)
            .Skip(start).Take(pageSize).ToListAsync(token).ConfigureAwait(false);
        return new PagedResult<Album> { Items = items, TotalCount = totalCount, PageNumber = pageNumber, PageSize = pageSize };
    }

    private async Task<Guid?> GetDirectoryFolderIdAsync(MusicDbContext context, SongScope.Directory directory,
        CancellationToken token)
    {
        var rootPath = await context.Folders.AsNoTracking().Where(f => f.Id == directory.RootFolderId)
            .Select(f => f.Path).FirstOrDefaultAsync(token).ConfigureAwait(false);
        if (rootPath is not null && string.Equals(Path.TrimEndingDirectorySeparator(rootPath),
                Path.TrimEndingDirectorySeparator(directory.Path), StringComparison.OrdinalIgnoreCase))
            return directory.RootFolderId;

        var normalizedPath = _fileSystem.NormalizePath(directory.Path);
        if (string.IsNullOrEmpty(normalizedPath)) return null;
        return await context.Folders.AsNoTracking().Where(f => f.Path == normalizedPath)
            .Select(f => (Guid?)f.Id).FirstOrDefaultAsync(token).ConfigureAwait(false);
    }

    private async Task<PagedResult<Song>> ReadSongsAsync(SongScope scope, string? searchTerm, SongSortOrder sortOrder,
        int skip, int take, int pageNumber, CancellationToken token)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var (songs, count) = await SongsInAsync(context, scope, token).ConfigureAwait(false);
        return await SongQuery.ReadPageAsync(context, songs, scope, searchTerm, sortOrder,
            IgnoreArticles, (pageNumber, skip, take), token, unfilteredCount: count).ConfigureAwait(false);
    }

    private static async ValueTask<(IQueryable<Song> Songs, int? Count)> SongsInAsync(MusicDbContext context,
        SongScope scope, CancellationToken token)
    {
        var songs = context.Songs.AsNoTracking();
        if (scope is SongScope.Genre genre)
        {
            var ids = SongQuery.GenreSongIds(context, genre.GenreId);
            var count = await ids.CountAsync(token).ConfigureAwait(false);
            if (!await SongQuery.PreferScanAsync(context, count, token).ConfigureAwait(false))
                return (songs.Where(song => ids.Contains(song.Id)), count);

            return (songs.Where(song => ids.Any(id => id == song.Id)), count);
        }

        songs = scope switch
        {
            SongScope.LibraryScope => songs,
            SongScope.FavoritesScope => songs.Where(s => s.IsLoved),
            SongScope.Album album => songs.Where(s => s.AlbumId == album.AlbumId),
            // IN rather than SongArtists.Any(), whose correlated EXISTS scans every song.
            SongScope.Artist artist => songs.Where(s => context.SongArtists.Where(sa => sa.ArtistId == artist.ArtistId)
                .Select(sa => sa.SongId).Contains(s.Id)),
            SongScope.Playlist playlist => SongQuery.PlaylistEntries(context, playlist.PlaylistId).Select(ps => ps.Song),
            SongScope.Folder folder => songs.Where(s => s.FolderId == folder.RootFolderId),
            SongScope.Directory directory => InDirectory(songs, directory.RootFolderId, directory.Path, false),
            SongScope.DirectoryTree tree => InDirectory(songs, tree.RootFolderId, tree.Path, true),
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null)
        };
        return (songs, null);
    }

    private static IQueryable<Song> InDirectory(IQueryable<Song> songs, Guid rootFolderId, string directoryPath,
        bool includeSubdirectories)
    {
        var path = PathCanonicalizer.NormalizeDirectoryPath(directoryPath);
        if (!includeSubdirectories)
            return songs.Where(s => s.FolderId == rootFolderId && s.DirectoryPath == path);

        var childPrefix = path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return songs.Where(s => s.FolderId == rootFolderId && s.DirectoryPath.StartsWith(path) &&
                                (s.DirectoryPath == path || s.DirectoryPath.StartsWith(childPrefix)));
    }

    private static IQueryable<Folder> SubFolders(MusicDbContext context, Guid parentFolderId, string? searchTerm)
    {
        var folders = context.Folders.AsNoTracking().Where(f => f.ParentFolderId == parentFolderId);
        return LikePatternHelper.SearchPattern(searchTerm) is { } term
            ? folders.Where(f => LikePatternHelper.Matches(f.Name, term))
            : folders;
    }

    private bool IgnoreArticles => _settingsService.Get(LibrarySettings.IgnoreLeadingArticlesOnSort);

    private static IQueryable<Song> SortSongs(IQueryable<Song> query, SongScope scope, SongSortOrder sortOrder, bool ignoreArticles) =>
        scope is SongScope.Playlist && sortOrder == SongSortOrder.PlaylistOrder
            ? query
            : SongQuery.Sort(query, sortOrder, ignoreArticles);

    private IOrderedQueryable<Artist> SortArtists(MusicDbContext context, IQueryable<Artist> query, ArtistSortOrder sortOrder)
    {
        Expression<Func<Artist, string>> name = IgnoreArticles ? a => a.SortName : a => a.Name;
        Expression<Func<Artist, int>> songCount = a => context.SongArtists.Count(sa => sa.ArtistId == a.Id);
        return sortOrder switch
        {
            ArtistSortOrder.NameDesc => query.OrderByDescending(name).ThenByDescending(a => a.Id),
            ArtistSortOrder.SongCountDesc => query.OrderByDescending(songCount).ThenByDescending(name).ThenByDescending(a => a.Id),
            ArtistSortOrder.SongCountAsc => query.OrderBy(songCount).ThenBy(name).ThenBy(a => a.Id),
            _ => query.OrderBy(name).ThenBy(a => a.Id)
        };
    }

    private IOrderedQueryable<Album> SortAlbums(IQueryable<Album> query, AlbumSortOrder sortOrder)
    {
        var ignoreArticles = IgnoreArticles;
        Expression<Func<Album, string>> title = ignoreArticles ? a => a.SortTitle : a => a.Title;
        Expression<Func<Album, string>> artist = ignoreArticles ? a => a.PrimaryArtistSortName : a => a.PrimaryArtistName;
        return sortOrder switch
        {
            AlbumSortOrder.ArtistDesc => query.OrderByDescending(artist).ThenByDescending(title).ThenByDescending(a => a.Id),
            AlbumSortOrder.AlbumTitleAsc => query.OrderBy(title).ThenBy(a => a.Id),
            AlbumSortOrder.AlbumTitleDesc => query.OrderByDescending(title).ThenByDescending(a => a.Id),
            AlbumSortOrder.YearDesc => query.OrderByDescending(a => a.Year ?? 0).ThenByDescending(artist).ThenByDescending(title).ThenByDescending(a => a.Id),
            AlbumSortOrder.YearAsc => query.OrderBy(a => a.Year ?? int.MaxValue).ThenBy(artist).ThenBy(title).ThenBy(a => a.Id),
            AlbumSortOrder.SongCountDesc => query.OrderByDescending(a => a.Songs.Count).ThenByDescending(title).ThenByDescending(a => a.Id),
            AlbumSortOrder.SongCountAsc => query.OrderBy(a => a.Songs.Count).ThenBy(title).ThenBy(a => a.Id),
            _ => query.OrderBy(artist).ThenBy(title).ThenBy(a => a.Id)
        };
    }
}
