using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Nagi.Core.Playlists;

public class PlaylistService : IPlaylistService
{
    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly PlaylistRules _rules;
    private readonly ILogger<PlaylistService> _logger;
    private readonly TimeProvider _timeProvider;

    public PlaylistService(
        IDbContextFactory<MusicDbContext> contextFactory,
        IFileSystemService fileSystem,
        IImageProcessor imageProcessor,
        IPathConfiguration pathConfig,
        ILibraryNotifier libraryNotifier,
        ILogger<PlaylistService> logger,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory;
        _rules = new PlaylistRules(fileSystem, imageProcessor, pathConfig, logger);
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        libraryNotifier.Changed += OnLibraryChanged;
    }

    public event EventHandler<PlaylistUpdatedEventArgs>? PlaylistUpdated;

    public event EventHandler? PlaylistsChanged;

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    public async Task<IEnumerable<Playlist>> GetAllPlaylistsAsync(CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        return await context.Playlists.AsNoTracking()
            .Include(p => p.ServerFolder)
            .OrderBy(p => p.Name).ThenBy(p => p.Id)
            .ToListAsync(token).ConfigureAwait(false);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    public async Task<Dictionary<Guid, int>> GetAllSongCountsAsync(CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        return await context.PlaylistSongs
            .GroupBy(ps => ps.PlaylistId)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Key, row => row.Count, token).ConfigureAwait(false);
    }

    public async Task<Playlist?> GetPlaylistByIdAsync(Guid playlistId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Playlists.AsNoTracking().FirstOrDefaultAsync(p => p.Id == playlistId).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PlaylistExportSong>> GetSongsForExportAsync(Guid playlistId, CancellationToken token = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        return await SongQuery.PlaylistEntries(context, playlistId)
            .Select(entry => entry.Song)
            .Where(song => song.RemoteId == null)
            .Select(song => new PlaylistExportSong(song.FilePath, song.Title, song.ArtistName, song.DurationTicks))
            .ToListAsync(token).ConfigureAwait(false);
    }

    public async Task<int> GetPlaylistCountAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Playlists.CountAsync().ConfigureAwait(false);
    }

    public async Task<Guid?> GetRandomPlaylistIdAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await context.Playlists.OrderBy(_ => EF.Functions.Random()).Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync().ConfigureAwait(false);
    }

    private void OnLibraryChanged(object? sender, LibraryChange change)
    {
        if (change.AddsOrRemovesSongs)
            PlaylistsChanged?.Invoke(this, EventArgs.Empty);
    }

    internal async Task<bool> SyncServerPlaylistsAsync(Guid folderId, IReadOnlyList<ServerPlaylist> playlists,
        CancellationToken cancellationToken)
    {
        var utcNow = UtcNow;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var stored = await context.Playlists.Where(p => p.ServerFolderId == folderId)
                .ToDictionaryAsync(p => p.RemoteId!, cancellationToken).ConfigureAwait(false);

            var (entries, songIds) = await ReadServerEntriesAsync(context, folderId, stored.Count > 0, playlists, cancellationToken)
                .ConfigureAwait(false);

            var edits = new List<(Guid PlaylistId, Dictionary<Guid, int> Orders, Guid[] Removed)>();
            foreach (var listed in playlists)
            {
                stored.Remove(listed.RemoteId, out var playlist);
                var renamed = playlist?.Name != listed.Name;
                if (playlist is null)
                {
                    playlist = new Playlist
                    {
                        ServerFolderId = folderId,
                        RemoteId = listed.RemoteId,
                        DateCreated = listed.CreatedUtc ?? utcNow
                    };
                    context.Playlists.Add(playlist);
                }

                playlist.Name = listed.Name;
                var previous = entries.GetValueOrDefault(playlist.Id) ?? [];
                var updates = new Dictionary<Guid, int>();
                var order = 0;
                foreach (var songId in listed.SongIds.Select(id => songIds.GetValueOrDefault(id)).Where(id => id != Guid.Empty).Distinct())
                {
                    order++;
                    if (!previous.Remove(songId, out var oldOrder) || oldOrder != order) updates.Add(songId, order);
                }

                if (!renamed && previous.Count == 0 && updates.Count == 0) continue;
                playlist.DateModified = utcNow;
                edits.Add((playlist.Id, updates, previous.Keys.ToArray()));
            }

            if (edits.Count == 0 && stored.Count == 0) return false;

            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            context.Playlists.RemoveRange(stored.Values);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            foreach (var (id, orders, removed) in edits)
            {
                if (removed.Length > 0)
                    await context.PlaylistSongs.Where(ps => ps.PlaylistId == id && removed.Contains(ps.SongId))
                        .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                await WriteOrdersAsync(context, id, orders, addMissing: true, cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        PlaylistsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private static async Task<(Dictionary<Guid, Dictionary<Guid, double>> Entries, Dictionary<string, Guid> SongIds)>
        ReadServerEntriesAsync(MusicDbContext context, Guid folderId, bool hasStoredPlaylists,
            IReadOnlyList<ServerPlaylist> playlists, CancellationToken token)
    {
        var entries = new Dictionary<Guid, Dictionary<Guid, double>>();
        var songIds = new Dictionary<string, Guid>();
        if (hasStoredPlaylists && playlists.Count > 0)
        {
            var links = context.PlaylistSongs.Where(ps => ps.Playlist.ServerFolderId == folderId)
                .Select(ps => new
                {
                    ps.PlaylistId,
                    ps.SongId,
                    ps.Order,
                    RemoteId = ps.Song.FolderId == folderId ? ps.Song.RemoteId : null
                });
            await context.Database.OpenConnectionAsync(token).ConfigureAwait(false);
            await using var command = links.CreateDbCommand();
            await using var reader = (SqliteDataReader)await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                var playlistId = reader.ReadGuid(0);
                var songId = reader.ReadGuid(1);
                if (!entries.TryGetValue(playlistId, out var orders)) entries.Add(playlistId, orders = []);
                orders.Add(songId, reader.GetDouble(2));
                if (!reader.IsDBNull(3)) songIds.TryAdd(reader.GetString(3), songId);
            }
        }

        var missing = playlists.SelectMany(p => p.SongIds).Where(id => !songIds.ContainsKey(id)).Distinct().ToArray();
        if (missing.Length > 0)
        {
            var matches = context.Songs.Where(s => s.FolderId == folderId && s.RemoteId != null && missing.Contains(s.RemoteId))
                .Select(s => new { s.RemoteId, s.Id });
            await foreach (var song in matches.AsAsyncEnumerable().WithCancellation(token).ConfigureAwait(false))
                songIds.Add(song.RemoteId!, song.Id);
        }
        return (entries, songIds);
    }

    public async Task<Playlist> CreatePlaylistAsync(string name, string? coverImageUri = null)
    {
        var normalizedName = PlaylistRules.NormalizeName(name);
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        await PlaylistRules.ThrowIfNameTakenAsync(OwnNames(context, exceptId: null), normalizedName).ConfigureAwait(false);
        var utcNow = UtcNow;
        var playlist = new Playlist
        {
            Name = normalizedName,
            DateCreated = utcNow,
            DateModified = utcNow
        };

        if (!string.IsNullOrEmpty(coverImageUri))
            (_, playlist.CoverImageUri) = await _rules.ReplaceCoverAsync(playlist.Id, coverImageUri).ConfigureAwait(false);

        context.Playlists.Add(playlist);
        await context.SaveChangesAsync().ConfigureAwait(false);
        PlaylistsChanged?.Invoke(this, EventArgs.Empty);
        return playlist;
    }

    public async Task<string> FindFreeNameAsync(string name)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await PlaylistRules.FindFreeNameAsync(OwnNames(context, exceptId: null), name).ConfigureAwait(false);
    }

    public async Task<bool> DeletePlaylistAsync(Guid playlistId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);

        var playlist = await FindOwnPlaylistAsync(context, playlistId).ConfigureAwait(false);
        if (playlist is null) return false;

        context.Playlists.Remove(playlist);
        await context.SaveChangesAsync().ConfigureAwait(false);
        _rules.DeleteCoverOfRemovedPlaylist(playlistId);
        PlaylistsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public async Task<bool> RenamePlaylistAsync(Guid playlistId, string newName)
    {
        var normalizedName = PlaylistRules.NormalizeName(newName);
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var playlist = await FindOwnPlaylistAsync(context, playlistId).ConfigureAwait(false);
        if (playlist is null) return false;

        await PlaylistRules.ThrowIfNameTakenAsync(OwnNames(context, playlistId), normalizedName).ConfigureAwait(false);
        playlist.Name = normalizedName;
        await SaveChangesAsync(context, playlist).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> UpdatePlaylistCoverAsync(Guid playlistId, string? newCoverImageUri)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var playlist = await FindOwnPlaylistAsync(context, playlistId).ConfigureAwait(false);
        if (playlist is null) return false;

        var (replaced, cover) = await _rules.ReplaceCoverAsync(playlistId, newCoverImageUri).ConfigureAwait(false);
        if (!replaced) return false;

        playlist.CoverImageUri = cover;
        await SaveChangesAsync(context, playlist).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> AddSongsToPlaylistAsync(Guid playlistId, IEnumerable<Guid> songIds)
    {
        var uniqueSongIds = songIds.Distinct().ToList();
        if (uniqueSongIds.Count == 0) return false;

        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var json = JsonSerializer.SerializeToUtf8Bytes(uniqueSongIds, CoreJsonContext.Default.ListGuid);
        await using var transaction = await context.Database.BeginTransactionAsync().ConfigureAwait(false);
        var playlist = await FindOwnPlaylistAsync(context, playlistId).ConfigureAwait(false);
        if (playlist is null) return false;

        var maxOrder = await context.PlaylistSongs
            .Where(ps => ps.PlaylistId == playlistId)
            .MaxAsync(ps => (double?)ps.Order).ConfigureAwait(false) ?? 0;

        var added = await context.Database.ExecuteSqlAsync($"""
            INSERT INTO PlaylistSongs (PlaylistId, SongId, "Order")
            SELECT {playlistId}, upper(song.value), {Math.Floor(maxOrder)} + row_number() OVER (ORDER BY song.key)
            FROM json_each(CAST({json} AS TEXT)) AS song
            WHERE NOT EXISTS (
                SELECT 1 FROM PlaylistSongs
                WHERE PlaylistId = {playlistId} AND SongId = upper(song.value)
            )
            """).ConfigureAwait(false);
        if (added > 0) await SaveChangesAsync(context, playlist, transaction).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> RemoveSongsFromPlaylistAsync(Guid playlistId, IEnumerable<Guid> songIds)
    {
        var uniqueSongIds = songIds.Distinct().ToArray();
        if (uniqueSongIds.Length == 0) return false;

        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync().ConfigureAwait(false);
        var playlist = await FindOwnPlaylistAsync(context, playlistId).ConfigureAwait(false);
        if (playlist is null) return false;

        await context.PlaylistSongs
            .Where(ps => ps.PlaylistId == playlistId && uniqueSongIds.Contains(ps.SongId))
            .ExecuteDeleteAsync().ConfigureAwait(false);

        await SaveChangesAsync(context, playlist, transaction).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> UpdatePlaylistOrderAsync(Guid playlistId, IEnumerable<Guid> orderedSongIds)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync().ConfigureAwait(false);
        var playlist = await FindOwnPlaylistAsync(context, playlistId).ConfigureAwait(false);
        if (playlist is null) return false;

        var updated = await WriteOrdersAsync(context, playlistId, NumberSongs(orderedSongIds), addMissing: false)
            .ConfigureAwait(false) > 0;
        if (updated)
        {
            await SaveChangesAsync(context, playlist, transaction).ConfigureAwait(false);
            _logger.LogInformation("Successfully normalized order for playlist {PlaylistId}", playlistId);
        }
        else
        {
            _logger.LogDebug("Normalization for playlist {PlaylistId} resulted in no changes.", playlistId);
        }

        return updated;
    }

    private static Dictionary<Guid, int> NumberSongs(IEnumerable<Guid> songIds)
    {
        var orders = new Dictionary<Guid, int>(songIds.TryGetNonEnumeratedCount(out var count) ? count : 0);
        var order = 0;
        foreach (var id in songIds) orders[id] = ++order;
        return orders;
    }

    private static Task<int> WriteOrdersAsync(MusicDbContext context, Guid playlistId, Dictionary<Guid, int> orders,
        bool addMissing, CancellationToken token = default)
    {
        if (orders.Count == 0) return Task.FromResult(0);
        var json = JsonSerializer.SerializeToUtf8Bytes(orders, CoreJsonContext.Default.DictionaryGuidInt32);
        return context.Database.ExecuteSqlAsync($"""
            INSERT INTO PlaylistSongs (PlaylistId, SongId, "Order")
            SELECT {playlistId}, upper(item.key), item.value FROM json_each(CAST({json} AS TEXT)) AS item
            WHERE {addMissing} OR EXISTS (
                SELECT 1 FROM PlaylistSongs WHERE PlaylistId = {playlistId} AND SongId = upper(item.key)
            )
            ON CONFLICT (PlaylistId, SongId) DO UPDATE SET "Order" = excluded."Order"
            WHERE PlaylistSongs."Order" <> excluded."Order"
            """, token);
    }

    public async Task<bool> MoveSongAsync(Guid playlistId, Guid songId, Guid? previousSongId, Guid? nextSongId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var playlist = await FindOwnPlaylistAsync(context, playlistId).ConfigureAwait(false);
        if (playlist is null) return false;

        Guid[] ids = [songId, .. new[] { previousSongId, nextSongId }.OfType<Guid>()];
        var entries = await context.PlaylistSongs.Where(ps => ps.PlaylistId == playlistId && ids.Contains(ps.SongId))
            .ToDictionaryAsync(ps => ps.SongId).ConfigureAwait(false);
        if (!entries.TryGetValue(songId, out var moved)) return false;
        var previous = previousSongId is { } previousId ? entries.GetValueOrDefault(previousId)?.Order : null;
        var next = nextSongId is { } nextId ? entries.GetValueOrDefault(nextId)?.Order : null;

        if (OrderBetween(previous, next) is { } order)
        {
            moved.Order = order;
        }
        else
        {
            await using var transaction = await context.Database.BeginTransactionAsync().ConfigureAwait(false);
            var remaining = SongQuery.PlaylistEntries(context, playlistId).Where(ps => ps.SongId != songId).Select(ps => ps.SongId);
            var others = await SongQuery.ReadIdsAsync(context, remaining, CancellationToken.None).ConfigureAwait(false);
            var index = nextSongId is { } before ? others.IndexOf(before) : -1;
            others.Insert(index < 0 ? others.Count : index, songId);
            await WriteOrdersAsync(context, playlistId, NumberSongs(others), addMissing: false).ConfigureAwait(false);
            await SaveChangesAsync(context, playlist, transaction).ConfigureAwait(false);
            _logger.LogDebug("Renumbered playlist {PlaylistId} to make room for song {SongId}.", playlistId, songId);
            return true;
        }

        await SaveChangesAsync(context, playlist).ConfigureAwait(false);
        return true;
    }

    private static double? OrderBetween(double? previous, double? next)
    {
        var order = (previous, next) switch
        {
            (null, null) => 1,
            (null, { } n) => n > 0.5 ? n / 2 : n - 1,
            ({ } p, null) => Math.Floor(p) + 1,
            ({ } p, { } n) => p + (n - p) / 2
        };
        var tooClose = previous is { } low && next is { } high && high - low < 1e-9;
        return double.IsFinite(order) && !tooClose && order > (previous ?? double.NegativeInfinity) &&
               order < (next ?? double.PositiveInfinity)
            ? order
            : null;
    }

    private async Task SaveChangesAsync(MusicDbContext context, Playlist playlist, IDbContextTransaction? transaction = null)
    {
        playlist.DateModified = UtcNow;
        await context.SaveChangesAsync().ConfigureAwait(false);
        if (transaction is not null) await transaction.CommitAsync().ConfigureAwait(false);
        PlaylistUpdated?.Invoke(this, new PlaylistUpdatedEventArgs(playlist.Id, playlist.CoverImageUri, playlist.DateModified));
        PlaylistsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Task<Playlist?> FindOwnPlaylistAsync(MusicDbContext context, Guid playlistId) =>
        context.Playlists.FirstOrDefaultAsync(p => p.Id == playlistId && p.ServerFolderId == null);

    private static IQueryable<string> OwnNames(MusicDbContext context, Guid? exceptId) =>
        context.Playlists.Where(p => p.Id != exceptId && p.ServerFolderId == null).Select(p => p.Name);
}
