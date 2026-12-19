using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Data;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Settings;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Nagi.Core.Library;

public partial class LibraryReader : ILibraryReader
{
    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly IFileSystemService _fileSystem;
    private readonly SettingsService _settingsService;

    public LibraryReader(
        IDbContextFactory<MusicDbContext> contextFactory,
        IFileSystemService fileSystem,
        SettingsService settingsService)
    {
        _contextFactory = contextFactory;
        _fileSystem = fileSystem;
        _settingsService = settingsService;
    }

    public async Task<Folder?> GetFolderByIdAsync(Guid folderId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Folders.AsNoTracking().Include(f => f.MusicServer)
            .FirstOrDefaultAsync(f => f.Id == folderId).ConfigureAwait(false);
    }

    public async Task<bool> HasAnyFolderAsync(CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        return await context.Folders.AnyAsync(token).ConfigureAwait(false);
    }

    public async Task<IEnumerable<FolderSummary>> GetRootFoldersWithCountsAsync(CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        return await context.Folders.AsNoTracking()
            .Where(f => f.ParentFolderId == null)
            .Select(f => new FolderSummary(f, context.Folders.Count() == 1 ? context.Songs.Count() : f.Songs.Count,
                f.MusicServer != null))
            .ToListAsync(token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Folder>> GetRootFoldersOnDiskAsync(CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        return await context.Folders.AsNoTracking().OnDisk()
            .Where(f => f.ParentFolderId == null)
            .ToListAsync(token).ConfigureAwait(false);
    }

    private static Task<Guid?> GetRandomEntityIdAsync<T>(IQueryable<T> query) where T : class =>
        query.OrderBy(_ => EF.Functions.Random())
            .Select(e => (Guid?)EF.Property<Guid>(e, "Id"))
            .FirstOrDefaultAsync();

    public async Task<Song?> GetSongByIdAsync(Guid songId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Songs.AsNoTracking()
            .Include(s => s.SongArtists).ThenInclude(sa => sa.Artist)
            .Include(s => s.Album).ThenInclude(a => a!.AlbumArtists).ThenInclude(aa => aa.Artist)
            .Include(s => s.Folder)
            .Include(s => s.Genres)
            .Include(s => s.EmbeddedLyrics)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == songId).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Guid?>> GetSongIdsByFilePathsAsync(IReadOnlyList<string> paths, CancellationToken token = default)
    {
        if (paths.Count == 0) return [];
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var json = JsonSerializer.SerializeToUtf8Bytes(paths, CoreJsonContext.Default.IReadOnlyListString);
        return await context.Database.SqlQuery<Guid?>($"""
            SELECT s.Id AS Value
            FROM json_each(CAST({json} AS TEXT)) AS path
            LEFT JOIN Songs AS s ON s.FilePath = path.value
            ORDER BY path.key
            """).ToListAsync(token).ConfigureAwait(false);
    }

    public async Task<IReadOnlySet<Guid>> GetExistingSongIdsAsync(IEnumerable<Guid> songIds)
    {
        var ids = songIds.ToHashSet();
        if (ids.Count == 0) return ids;
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        if (await SongQuery.PreferScanAsync(context, ids.Count).ConfigureAwait(false))
        {
            await context.Database.OpenConnectionAsync().ConfigureAwait(false);
            await using var command = context.Songs.Select(s => s.Id).CreateDbCommand();
            await using var reader = (SqliteDataReader)await command.ExecuteReaderAsync().ConfigureAwait(false);
            ids.IntersectWith(ReadIds(reader));
            return ids;
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(ids, CoreJsonContext.Default.HashSetGuid);
        var missing = context.Database.SqlQuery<Guid>($"""
            SELECT item.value AS Value
            FROM json_each(CAST({json} AS TEXT)) AS item
            WHERE NOT EXISTS (SELECT 1 FROM Songs WHERE Id = upper(item.value))
            """);
        await foreach (var id in missing.AsAsyncEnumerable().ConfigureAwait(false)) ids.Remove(id);
        return ids;

        static IEnumerable<Guid> ReadIds(SqliteDataReader reader)
        {
            while (reader.Read()) yield return reader.ReadGuid(0);
        }
    }

    public async Task<IReadOnlyDictionary<Guid, Song>> GetQueueSongsAsync(IEnumerable<Guid> songIds,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ids = songIds.ToHashSet();
        var songs = new Dictionary<Guid, Song>(ids.Count);
        if (ids.Count == 0) return songs;

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = ((SqliteConnection)context.Database.GetDbConnection()).CreateCommand();
        command.CommandText = """
            SELECT s.Id, s.Title, s.ArtistName, s.DurationTicks
            FROM json_each(CAST($ids AS TEXT)) q JOIN Songs s ON s.Id = upper(q.value);

            SELECT l.SongsId, g.Id, g.Name
            FROM json_each(CAST($ids AS TEXT)) q JOIN GenreSong l ON l.SongsId = upper(q.value)
            JOIN Genres g ON g.Id = l.GenresId;

            SELECT l.SongId, l."Order", a.Id, a.Name
            FROM json_each(CAST($ids AS TEXT)) q JOIN SongArtists l ON l.SongId = upper(q.value)
            JOIN Artists a ON a.Id = l.ArtistId;
            """;
        command.Parameters.AddWithValue("$ids", JsonSerializer.SerializeToUtf8Bytes(ids, CoreJsonContext.Default.HashSetGuid));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.ReadGuid(0);
            songs.Add(id, new Song
            {
                Id = id,
                Title = reader.GetString(1),
                ArtistName = reader.GetString(2),
                DurationTicks = reader.GetInt64(3)
            });
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            if (songs.TryGetValue(reader.ReadGuid(0), out var song))
                song.Genres.Add(new Genre { Id = reader.ReadGuid(1), Name = reader.GetString(2) });

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            if (songs.TryGetValue(reader.ReadGuid(0), out var song))
                song.SongArtists.Add(new SongArtist
                {
                    Order = reader.GetInt32(1),
                    Artist = new Artist { Id = reader.ReadGuid(2), Name = reader.GetString(3) }
                });
        return songs;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    public async Task<TimeSpan> GetSongsDurationAsync(IEnumerable<Guid> songIds,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ids = songIds.ToHashSet();
        if (ids.Count == 0) return TimeSpan.Zero;
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await SongQuery.PreferScanAsync(context, ids.Count, cancellationToken).ConfigureAwait(false))
        {
            await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = context.Songs.Select(s => new { s.Id, s.DurationTicks }).CreateDbCommand();
            await using var reader = (SqliteDataReader)await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            long total = 0;
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                if (ids.Contains(reader.ReadGuid(0))) total = checked(total + reader.GetInt64(1));
            return TimeSpan.FromTicks(total);
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(ids, CoreJsonContext.Default.HashSetGuid);
        var ticks = await context.Database.SqlQuery<long>($"""
            SELECT coalesce(sum(s.DurationTicks), 0) AS Value
            FROM json_each(CAST({json} AS TEXT)) AS item
            JOIN Songs AS s ON s.Id = upper(item.value)
            """).SingleAsync(cancellationToken).ConfigureAwait(false);
        return TimeSpan.FromTicks(ticks);
    }

    public async Task<Artist?> GetArtistByNameAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var normalizedName = TextNormalizer.Normalize(name);
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Artists.AsNoTracking().FirstOrDefaultAsync(a => a.Name == normalizedName).ConfigureAwait(false);
    }

    public async Task<IEnumerable<Album>> GetAlbumsForArtistAsync(Guid artistId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var albumIds = context.AlbumArtists
            .Where(aa => aa.ArtistId == artistId)
            .Select(aa => (Guid?)aa.AlbumId)
            .Union(context.SongArtists.Where(sa => sa.ArtistId == artistId).Select(sa => sa.Song.AlbumId));

        return await context.Albums.AsNoTracking()
            .Where(album => albumIds.Contains(album.Id))
            .OrderByDescending(album => album.Songs.Sum(s => s.PlayCount))
            .ThenByDescending(album => album.Songs.Count)
            .ThenBy(album => album.Id)
            .ToListAsync().ConfigureAwait(false);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    public async Task<IEnumerable<Artist>> GetArtistsForSongAsync(Guid songId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.SongArtists.AsNoTracking()
            .Where(sa => sa.SongId == songId)
            .OrderBy(sa => sa.Order)
            .Select(sa => new Artist
            {
                Id = sa.Artist.Id,
                Name = sa.Artist.Name
            })
            .ToListAsync()
            .ConfigureAwait(false);
    }

    public async Task<Album?> GetAlbumByIdAsync(Guid albumId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Albums.AsNoTracking()
            .Include(al => al.AlbumArtists).ThenInclude(aa => aa.Artist)
            .AsSplitQuery()
            .FirstOrDefaultAsync(al => al.Id == albumId).ConfigureAwait(false);
    }

    public async Task<IEnumerable<GenreSummary>> GetGenreSummariesAsync(CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        return await context.Genres.AsNoTracking()
            .OrderBy(g => g.Name).ThenBy(g => g.Id)
            .Select(g => new GenreSummary(g.Id, g.Name, g.Songs.Count))
            .ToListAsync(token).ConfigureAwait(false);
    }

    public async Task<Guid?> GetRandomAlbumIdAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await GetRandomEntityIdAsync(context.Albums.AsNoTracking()).ConfigureAwait(false);
    }

    public async Task<Guid?> GetRandomArtistIdAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await GetRandomEntityIdAsync(context.Artists.AsNoTracking()).ConfigureAwait(false);
    }

    public async Task<Guid?> GetRandomGenreIdAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await GetRandomEntityIdAsync(context.Genres.AsNoTracking()).ConfigureAwait(false);
    }

    public async Task<Guid?> GetRandomFolderIdAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);

        var query = context.Folders.AsNoTracking().Where(f => f.Songs.Any());
        return await GetRandomEntityIdAsync(query).ConfigureAwait(false);
    }
}
