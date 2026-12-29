using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Playlists;
using Nagi.Core.Scanning;
using Nagi.Core.Settings;

namespace Nagi.Core.MusicServers;

public sealed class ServerLibrarySync : IServerLibrarySync
{
    private const int MaxSharedNameLists = 4096;
    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly IFileSystemService _fileSystem;
    private readonly IImageProcessor _imageProcessor;
    private readonly SettingsService _settingsService;
    private readonly LibraryImporter _importer;
    private readonly IArtworkService _artwork;
    private readonly LibraryArtwork _libraryArtwork;
    private readonly PlaylistService _playlists;
    private readonly LibraryNotifier _notifier;
    private readonly LibraryWriteLock _writeLock;
    private readonly ILogger<ServerLibrarySync> _logger;

    public ServerLibrarySync(
        IDbContextFactory<MusicDbContext> contextFactory,
        IFileSystemService fileSystem,
        IImageProcessor imageProcessor,
        SettingsService settingsService,
        LibraryImporter importer,
        IArtworkService artwork,
        LibraryArtwork libraryArtwork,
        PlaylistService playlists,
        LibraryNotifier notifier,
        LibraryWriteLock writeLock,
        ILogger<ServerLibrarySync> logger)
    {
        _contextFactory = contextFactory;
        _fileSystem = fileSystem;
        _imageProcessor = imageProcessor;
        _settingsService = settingsService;
        _importer = importer;
        _artwork = artwork;
        _libraryArtwork = libraryArtwork;
        _playlists = playlists;
        _notifier = notifier;
        _writeLock = writeLock;
        _logger = logger;
    }

    public async Task<Folder> AddAsync(MusicServer server, string name)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        server.Folder = new Folder { Id = server.FolderId, Name = name, Path = $"nagi-server:{server.FolderId:N}" };
        context.MusicServers.Add(server);
        await context.SaveChangesAsync().ConfigureAwait(false);
        _notifier.Raise(LibraryChangeKind.RootAdded, server.FolderId);
        return server.Folder;
    }

    public async Task<bool> RemoveAsync(Guid folderId)
    {
        var token = _writeLock.ShutdownToken;
        _writeLock.CancelActiveScan("server removal");
        await _writeLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await IsMusicServerFolderAsync(folderId, token).ConfigureAwait(false)
                   && await _importer.RemoveRootAsync(folderId, token).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SyncAsync(Guid folderId, IMusicServerClient client, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _writeLock.ShutdownToken);
        var operationToken = operationCts.Token;
        try
        {
            progress?.Report(FetchingProgress(0));
            var import = await ImportSongsAsync(folderId, client, progress, operationToken).ConfigureAwait(false);
            var importChanged = import.Added + import.Updated + import.Removed > 0;
            if (importChanged) _notifier.Raise(LibraryChangeKind.FolderRescanned, folderId);

            progress?.Report(new ScanProgress
            {
                LibraryReady = true,
                StatusText = import.SyncPlaylists ? Resources.Strings.Status_FetchingPlaylists : Resources.Strings.Status_DownloadingServerCovers,
                IsIndeterminate = true
            });
            var playlistCount = import.SyncPlaylists
                ? await SyncPlaylistsAsync(folderId, client, progress, operationToken).ConfigureAwait(false)
                : 0;
            if (import.SyncPlaylists && import.CoverPaths.Count > 0)
                progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_DownloadingServerCovers, IsIndeterminate = true });
            var covers = await DownloadCoversAsync(folderId, client, import.CoverPaths, progress, operationToken)
                .ConfigureAwait(false);
            var coverUpdates = covers;
            if (importChanged || covers > 0 || await HasMismatchedCoversAsync(folderId, operationToken).ConfigureAwait(false))
            {
                await _writeLock.WaitAsync(operationToken).ConfigureAwait(false);
                try
                {
                    var albumCovers = await _libraryArtwork.UpdateAlbumCoversAsync(folderId, import.ReplacedCovers, false,
                        operationToken, server: true).ConfigureAwait(false);
                    coverUpdates += albumCovers.Albums + albumCovers.Tracks;
                }
                finally
                {
                    _writeLock.Release();
                }
            }

            if (coverUpdates > 0) _notifier.Raise(LibraryChangeKind.SongsChanged);
            if (importChanged) _ = _artwork.StartMetadataBackgroundFetchAsync();

            _logger.LogInformation("Synced server folder {FolderId}: +{Added} ~{Updated} -{Removed}, {Covers} songs got covers, {Playlists} playlists.",
                folderId, import.Added, import.Updated, import.Removed, covers, playlistCount);
            progress?.Report(new ScanProgress
            {
                StatusText = playlistCount is null ? Resources.Strings.Status_PlaylistSyncIncomplete : Resources.Strings.Status_SyncComplete,
                IsWarning = playlistCount is null,
                Percentage = 100
            });
        }
        catch (OperationCanceledException)
        {
            progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_ScanCancelled, Percentage = 100 });
            throw;
        }
    }

    private async Task<int?> SyncPlaylistsAsync(Guid folderId, IMusicServerClient client, IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ServerPlaylist> playlists;
        try
        {
            playlists = await client.GetPlaylistsAsync(cancellationToken, (index, total) => progress?.Report(new ScanProgress
            {
                StatusText = string.Format(Resources.Strings.Format_SyncingPlaylist, index, total),
                Percentage = (index - 1) * 100.0 / total
            })).ConfigureAwait(false);
        }
        catch (MusicServerException ex) when (ex.Error is MusicServerError.Unreachable or MusicServerError.ServerError)
        {
            _logger.LogWarning(ex, "Keeping existing playlists for server folder {FolderId}.", folderId);
            return null;
        }

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await IsMusicServerFolderAsync(folderId, cancellationToken).ConfigureAwait(false))
                throw new OperationCanceledException($"Server folder {folderId} was removed.");
            await _playlists.SyncServerPlaylistsAsync(folderId, playlists, cancellationToken).ConfigureAwait(false);
            return playlists.Count;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static ScanProgress FetchingProgress(int count) => new()
    {
        StatusText = string.Format(Resources.Strings.Format_FetchingServerSongs, count.ToString("N0")),
        IsIndeterminate = true
    };

    private sealed record ServerImport(int Added, int Updated, int Removed, bool SyncPlaylists,
        Dictionary<(string Id, string CacheKey), List<string>> CoverPaths, List<string> ReplacedCovers);

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private async Task<ServerImport> ImportSongsAsync(Guid folderId, IMusicServerClient client,
        IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var folder = await context.Folders.Where(f => f.Id == folderId)
            .Select(f => new { f.Path, Count = f.Songs.Count })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new OperationCanceledException($"Server folder {folderId} was removed.");

        var listed = new HashSet<Guid>(folder.Count);
        var updatePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, CachedCover>? cachedCovers = null;
        var buffer = new char[512];
        var artistSplitCharacters = _settingsService.Get(LibrarySettings.ArtistSplitCharacters);
        var genreSplitCharacters = _settingsService.Get(LibrarySettings.GenreSplitCharacters);
        var addedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var toImport = new Queue<ServerSongMetadata>();
        Dictionary<string, IReadOnlyList<string>>? sharedNames = null;
        var coverPaths = new Dictionary<(string Id, string CacheKey), List<string>>();
        var replacedCovers = new List<string>();
        using var hasher = new ServerSongMetadata.Hasher();
        var received = 0;
        await foreach (var page in client.GetSongsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (cachedCovers is null && page.Any(song => song.CoverArtId is not null))
                cachedCovers = await GetCachedCoversAsync(context, folderId, cancellationToken).ConfigureAwait(false);
            await ComparePageAsync(page).ConfigureAwait(false);
            received += page.Count;
            progress?.Report(FetchingProgress(received));
        }
        var added = addedPaths.Count;
        var missing = folder.Count - listed.Count;
        if (received == 0 && folder.Count > 0)
        {
            _logger.LogError("Server folder {FolderId} listed no songs. Keeping its {ExistingCount} songs; the server likely has a library offline.",
                folderId, folder.Count);
            return new ServerImport(0, 0, 0, false, coverPaths, replacedCovers);
        }
        var canRemoveMissing = !_importer.IsSuspiciousDrop(folderId, folder.Count, missing, added);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await IsMusicServerFolderAsync(folderId, cancellationToken).ConfigureAwait(false))
                throw new OperationCanceledException($"Server folder {folderId} was removed.");

            List<string> gone = canRemoveMissing && missing > 0
                ? await GetMissingPathsAsync(folderId, listed, cancellationToken).ConfigureAwait(false)
                : [];

            var total = toImport.Count;
            if (total > 0)
            {
                await using var import = await _importer.BeginAsync(folderId, path => updatePaths.GetValueOrDefault(path),
                        _ => true, cancellationToken)
                    .ConfigureAwait(false);
                addedPaths.Clear();
                sharedNames = null;
                var batchSize = updatePaths.Count == 0 ? SongImport.InsertBatchSize : SongImport.BatchSize;
                var batch = new List<ServerSongMetadata>(Math.Min(batchSize, total));
                while (toImport.TryDequeue(out var song))
                {
                    batch.Add(song);
                    if (batch.Count < batchSize && toImport.Count != 0) continue;
                    await import.WriteBatchAsync(batch, cancellationToken, ApplyServerDetails).ConfigureAwait(false);
                    batch.Clear();
                    progress?.Report(new ScanProgress
                    {
                        StatusText = Resources.Strings.Status_AddingServerSongs,
                        Percentage = (total - toImport.Count) * 100.0 / total
                    });
                }
                replacedCovers.AddRange(import.ReplacedCovers);
            }

            var removed = await _importer.DeleteSongsAsync(folderId, gone, cancellationToken)
                .ConfigureAwait(false);
            if (updatePaths.Count > 0 || removed > 0)
                await _importer.CleanUpOrphansAsync(cancellationToken).ConfigureAwait(false);

            return new ServerImport(added, updatePaths.Count, removed, canRemoveMissing, coverPaths, replacedCovers);
        }
        finally
        {
            _writeLock.Release();
        }

        async Task ComparePageAsync(IReadOnlyList<ServerSongMetadata> page)
        {
            var paths = new string[page.Count];
            for (var i = 0; i < page.Count; i++)
            {
                var song = page[i];
                var extension = song.FileExtension is { } suffix ? "." + Uri.EscapeDataString(suffix.ToLowerInvariant()) : string.Empty;
                paths[i] = song.FilePath = $"{folder.Path}{Path.DirectorySeparatorChar}{Uri.EscapeDataString(song.RemoteId).Replace(".", "%2E")}{extension}";
            }

            await using var lookup = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await lookup.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = ((SqliteConnection)lookup.Database.GetDbConnection()).CreateCommand();
            command.CommandText = """
                SELECT item.key, s.Id, s.RemoteHash, s.RemoteCoverArtId, s.AlbumArtUriFromTrack, s.FilePath
                FROM json_each(CAST($paths AS TEXT)) item
                LEFT JOIN Songs s ON s.FilePath = item.value AND s.FolderId = $folder
                """;
            command.Parameters.AddWithValue("$paths", JsonSerializer.SerializeToUtf8Bytes(paths, CoreJsonContext.Default.IReadOnlyListString));
            command.Parameters.AddWithValue("$folder", folderId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var song = page[reader.GetInt32(0)];
                var isNew = reader.IsDBNull(1);
                if (isNew ? !addedPaths.Add(song.FilePath) : !listed.Add(reader.ReadGuid(1))) continue;
                song.FileCreatedDate = song.AddedUtc;
                song.NormalizeTags(artistSplitCharacters, genreSplitCharacters);
                var changed = isNew || !hasher.Matches(song, reader.ReadText(2, buffer)) ||
                              song.CoverArtId is null && !reader.IsDBNull(3);
                if (song.CoverArt is { } art && cachedCovers is not null)
                {
                    if (!cachedCovers.TryGetValue(art.CacheKey, out var cover))
                    {
                        if (!coverPaths.TryGetValue(art, out var files)) coverPaths.Add(art, files = []);
                        files.Add(song.FilePath);
                        if (!reader.IsDBNull(4)) replacedCovers.Add(reader.GetString(4));
                    }
                    else if (!reader.ReadText(3, buffer).SequenceEqual(art.CacheKey) || reader.IsDBNull(4) ||
                             (!reader.ReadText(4, buffer).Equals(cover.Path, StringComparison.OrdinalIgnoreCase) &&
                              !_fileSystem.FileExists(reader.GetString(4))))
                        changed = true;
                }

                if (!changed) continue;
                if (!isNew) updatePaths.Add(song.FilePath, reader.GetString(5));
                song.Artists = ShareNames(song.Artists);
                song.AlbumArtists = ShareNames(song.AlbumArtists);
                song.Genres = ShareNames(song.Genres);
                toImport.Enqueue(song);
            }
        }

        IReadOnlyList<string> ShareNames(IReadOnlyList<string> values)
        {
            if (values.Count == 0) return values;
            sharedNames ??= [];
            if (sharedNames.TryGetValue(values[0], out var existing))
                return existing.SequenceEqual(values) ? existing : values;
            if (sharedNames.Count < MaxSharedNameLists) sharedNames.Add(values[0], values);
            return values;
        }

        void ApplyServerDetails(Song song, ServerSongMetadata remote, bool isNew)
        {
            song.RemoteId = remote.RemoteId;
            song.RemoteHash = hasher.Compute(remote);
            song.PlayCount = remote.PlayCount;
            song.LastPlayedDate = remote.LastPlayedUtc;
            if (!song.IsLovedSyncPending) song.IsLoved = remote.IsFavorite;
            if (isNew && remote.AddedUtc is { } addedUtc) song.DateAddedToLibrary = addedUtc;
            if (remote.CoverArt is not { } art)
            {
                song.RemoteCoverArtId = null;
                return;
            }

            if (cachedCovers is null || !cachedCovers.TryGetValue(art.CacheKey, out var cover)) return;
            song.RemoteCoverArtId = art.CacheKey;
            song.AlbumArtUriFromTrack = cover.Path;
            song.LightSwatchId = cover.LightSwatchId;
            song.DarkSwatchId = cover.DarkSwatchId;
        }
    }

    private sealed record CachedCover(string Id, string Path, string? LightSwatchId, string? DarkSwatchId);

    private async Task<Dictionary<string, CachedCover>> GetCachedCoversAsync(MusicDbContext context, Guid folderId,
        CancellationToken cancellationToken)
    {
        var cached = new Dictionary<string, CachedCover>();
        var covers = context.Songs.Where(s => s.FolderId == folderId &&
                s.RemoteCoverArtId != null && s.AlbumArtUriFromTrack != null)
            .Select(s => new CachedCover(s.RemoteCoverArtId!, s.AlbumArtUriFromTrack!, s.LightSwatchId, s.DarkSwatchId))
            .Distinct();
        await foreach (var cover in covers.AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
            if (!cached.ContainsKey(cover.Id) && _fileSystem.FileExists(cover.Path))
                cached.Add(cover.Id, cover);
        return cached;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private async Task<List<string>> GetMissingPathsAsync(Guid folderId, HashSet<Guid> listed,
        CancellationToken cancellationToken)
    {
        var gone = new List<string>();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = context.Songs.Where(s => s.FolderId == folderId).Select(s => new { s.Id, s.FilePath });
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = rows.CreateDbCommand();
        await using var reader = (SqliteDataReader)await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            if (!listed.Contains(reader.ReadGuid(0))) gone.Add(reader.GetString(1));
        return gone;
    }

    private async Task<int> DownloadCoversAsync(Guid folderId, IMusicServerClient client,
        Dictionary<(string Id, string CacheKey), List<string>> covers, IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (covers.Count == 0) return 0;
        const int maxConcurrentDownloads = 4;
        var done = 0;
        var updated = 0;
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var update = ((SqliteConnection)context.Database.GetDbConnection()).CreateCommand();
        update.CommandText = """
            UPDATE Songs INDEXED BY IX_Songs_FilePath
            SET AlbumArtUriFromTrack = $uri, LightSwatchId = $light, DarkSwatchId = $dark, RemoteCoverArtId = $coverId
            WHERE FilePath IN (SELECT value FROM json_each(CAST($paths AS TEXT))) AND FolderId = $folder
            """;
        update.Parameters.AddWithValue("$folder", folderId);
        update.Parameters.Add("$uri", SqliteType.Text);
        update.Parameters.Add("$light", SqliteType.Text);
        update.Parameters.Add("$dark", SqliteType.Text);
        update.Parameters.Add("$coverId", SqliteType.Text);
        update.Parameters.Add("$paths", SqliteType.Blob);
        update.Prepare();
        using var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            await Parallel.ForEachAsync(covers,
                new ParallelOptions { MaxDegreeOfParallelism = maxConcurrentDownloads, CancellationToken = downloadCts.Token },
                async (cover, token) =>
                {
                    try
                    {
                        var image = await client.GetCoverArtAsync(cover.Key.Id, token).ConfigureAwait(false);
                        if (image is not null)
                            Interlocked.Add(ref updated, await ApplyCoverAsync(update, image, cover.Key.CacheKey, cover.Value, token)
                                .ConfigureAwait(false));
                    }
                    catch (MusicServerException ex) when (ex.Error is MusicServerError.Unreachable
                                                              or MusicServerError.SecureConnectionFailed
                                                              or MusicServerError.SignInFailed)
                    {
                        _logger.LogWarning(ex, "Stopped downloading covers for server folder {FolderId}.", folderId);
                        await downloadCts.CancelAsync().ConfigureAwait(false);
                    }
                    catch (MusicServerException ex)
                    {
                        _logger.LogDebug(ex, "Couldn't download cover {CoverArtId} for server folder {FolderId}.", cover.Key.Id, folderId);
                    }

                    progress?.Report(new ScanProgress
                    {
                        StatusText = Resources.Strings.Status_DownloadingServerCovers,
                        Percentage = Interlocked.Increment(ref done) * 100.0 / covers.Count
                    });
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }

        return updated;
    }

    private async Task<int> ApplyCoverAsync(SqliteCommand update, byte[] image, string coverArtId,
        List<string> filePaths, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (uri, lightSwatchId, darkSwatchId) = await _imageProcessor.SaveCoverArtAndExtractColorsAsync(image).ConfigureAwait(false);
            if (uri is null) return 0;

            update.Parameters["$uri"].Value = uri;
            update.Parameters["$light"].Value = (object?)lightSwatchId ?? DBNull.Value;
            update.Parameters["$dark"].Value = (object?)darkSwatchId ?? DBNull.Value;
            update.Parameters["$coverId"].Value = coverArtId;
            update.Parameters["$paths"].Value = JsonSerializer.SerializeToUtf8Bytes(filePaths, CoreJsonContext.Default.IReadOnlyListString);
            return await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<bool> HasMismatchedCoversAsync(Guid folderId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.Songs.AnyAsync(s => s.FolderId == folderId && s.AlbumId != null &&
            s.AlbumArtUriFromTrack != s.Album!.CoverArtUri, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> IsMusicServerFolderAsync(Guid folderId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.MusicServers.AnyAsync(s => s.FolderId == folderId, cancellationToken).ConfigureAwait(false);
    }
}
