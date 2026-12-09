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
            var songs = new List<ServerSongMetadata>();
            progress?.Report(FetchingProgress(0));
            await foreach (var page in client.GetSongsAsync(operationToken).ConfigureAwait(false))
            {
                songs.AddRange(page);
                progress?.Report(FetchingProgress(songs.Count));
            }

            var playlists = await client.GetPlaylistsAsync(operationToken).ConfigureAwait(false);

            ServerImport import;
            await _writeLock.WaitAsync(operationToken).ConfigureAwait(false);
            try
            {
                import = await ImportSongsAsync(folderId, songs, progress, operationToken).ConfigureAwait(false);
                await _playlists.SyncServerPlaylistsAsync(folderId, playlists, operationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            var importChanged = import.Added + import.Updated + import.Removed > 0;
            if (importChanged) _notifier.Raise(LibraryChangeKind.FolderRescanned, folderId);

            var covers = await DownloadCoversAsync(folderId, client, import.SongsNeedingCovers, progress, operationToken)
                .ConfigureAwait(false);
            var coverUpdates = covers;
            if (importChanged || covers > 0)
            {
                await _writeLock.WaitAsync(operationToken).ConfigureAwait(false);
                try
                {
                    var albumCovers = await _libraryArtwork.UpdateAlbumCoversAsync(folderId, import.ReplacedCovers, false, operationToken)
                        .ConfigureAwait(false);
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
                folderId, import.Added, import.Updated, import.Removed, covers, playlists.Count);
            progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_SyncComplete, Percentage = 100 });
        }
        catch (OperationCanceledException)
        {
            progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_ScanCancelled, Percentage = 100 });
            throw;
        }
    }

    private static ScanProgress FetchingProgress(int count) => new()
    {
        StatusText = string.Format(Resources.Strings.Format_FetchingServerSongs, count.ToString("N0")),
        IsIndeterminate = true
    };

    private sealed record ServerImport(int Added, int Updated, int Removed, List<ServerSongMetadata> SongsNeedingCovers,
        List<string> ReplacedCovers);

    private async Task<ServerImport> ImportSongsAsync(Guid folderId, List<ServerSongMetadata> songs,
        IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        string rootPath;
        Dictionary<string, StoredSong> existing;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            rootPath = await context.Folders.Where(f => f.Id == folderId).Select(f => f.Path)
                           .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                       ?? throw new OperationCanceledException($"Server folder {folderId} was removed.");
            existing = await context.Songs.Where(s => s.FolderId == folderId)
                .Select(s => new StoredSong(s.FilePath, s.RemoteHash, s.AlbumArtUriFromTrack, s.RemoteCoverArtId))
                .ToDictionaryAsync(s => s.FilePath, StringComparer.OrdinalIgnoreCase, cancellationToken)
                .ConfigureAwait(false);
        }

        var artistSplitCharacters = _settingsService.Get(LibrarySettings.ArtistSplitCharacters);
        var genreSplitCharacters = _settingsService.Get(LibrarySettings.GenreSplitCharacters);
        foreach (var song in songs)
        {
            var extension = song.FileExtension is { } suffix ? "." + Uri.EscapeDataString(suffix.ToLowerInvariant()) : string.Empty;
            song.FilePath = $"{rootPath}{Path.DirectorySeparatorChar}{Uri.EscapeDataString(song.RemoteId).Replace(".", "%2E")}{extension}";
            song.FileCreatedDate = song.AddedUtc;
            song.NormalizeTags(artistSplitCharacters, genreSplitCharacters);
        }
        var listed = songs.DistinctBy(song => song.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        var existingPaths = existing.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var toImport = listed.Where(song => !existing.TryGetValue(song.FilePath, out var stored) || stored.RemoteHash != song.ComputeHash())
            .ToList();
        var added = toImport.Count(song => !existingPaths.Contains(song.FilePath));
        if (toImport.Count > 0)
        {
            await using var import = await _importer.BeginAsync(folderId, existingPaths, _ => true, cancellationToken)
                .ConfigureAwait(false);
            var saved = 0;
            foreach (var batch in toImport.Chunk(SongImport.BatchSize))
            {
                await import.WriteBatchAsync(batch, cancellationToken, ApplyServerDetails).ConfigureAwait(false);
                saved += batch.Length;
                progress?.Report(new ScanProgress
                { StatusText = Resources.Strings.Status_AddingServerSongs, Percentage = saved * 100.0 / toImport.Count });
            }
        }

        var listedPaths = listed.Select(song => song.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var gone = existingPaths.Where(path => !listedPaths.Contains(path)).ToList();
        var removed = 0;
        if (listed.Count == 0 && gone.Count > 0)
            _logger.LogError("Server folder {FolderId} listed no songs. Keeping its {ExistingCount} songs; the server likely has a library offline.",
                folderId, existing.Count);
        else
            removed = await _importer.DeleteSongsAsync(folderId, gone, existing.Count, added, cancellationToken).ConfigureAwait(false);
        if (toImport.Count > added || removed > 0)
            await _importer.CleanUpOrphansAsync(cancellationToken).ConfigureAwait(false);

        var coversOnDisk = existing.Values.Select(song => song.AlbumArtUriFromTrack).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        coversOnDisk.RemoveWhere(uri => !_fileSystem.FileExists(uri));
        var songsNeedingCovers = listed.Where(song => song.CoverArtId is not null &&
                !(existing.TryGetValue(song.FilePath, out var stored) && stored.RemoteCoverArtId == song.CoverArtId &&
                  stored.AlbumArtUriFromTrack is { } uri && coversOnDisk.Contains(uri)))
            .ToList();
        var replacedCovers = songsNeedingCovers.Select(song => existing.GetValueOrDefault(song.FilePath)?.AlbumArtUriFromTrack)
            .OfType<string>().ToList();
        return new ServerImport(added, toImport.Count - added, removed, songsNeedingCovers, replacedCovers);
    }

    private sealed record StoredSong(string FilePath, string? RemoteHash, string? AlbumArtUriFromTrack, string? RemoteCoverArtId);

    private static void ApplyServerDetails(Song song, ServerSongMetadata remote, bool isNew)
    {
        song.RemoteId = remote.RemoteId;
        song.RemoteHash = remote.ComputeHash();
        song.PlayCount = remote.PlayCount;
        song.LastPlayedDate = remote.LastPlayedUtc;
        if (!song.IsLovedSyncPending) song.IsLoved = remote.IsFavorite;
        if (isNew && remote.AddedUtc is { } addedUtc) song.DateAddedToLibrary = addedUtc;
    }

    private async Task<int> DownloadCoversAsync(Guid folderId, IMusicServerClient client,
        List<ServerSongMetadata> songsNeedingCovers, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        const int maxConcurrentDownloads = 4;
        var covers = songsNeedingCovers.GroupBy(song => song.CoverArtId!).ToList();
        var done = 0;
        var updated = 0;
        using var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            await Parallel.ForEachAsync(covers,
                new ParallelOptions { MaxDegreeOfParallelism = maxConcurrentDownloads, CancellationToken = downloadCts.Token },
                async (cover, token) =>
                {
                    try
                    {
                        Interlocked.Add(ref updated, await ApplyCoverAsync(folderId, client, cover.Key,
                            cover.Select(song => song.FilePath).ToList(), token).ConfigureAwait(false));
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
                        _logger.LogDebug(ex, "Couldn't download cover {CoverArtId} for server folder {FolderId}.", cover.Key, folderId);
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

    private async Task<int> ApplyCoverAsync(Guid folderId, IMusicServerClient client, string coverArtId,
        List<string> filePaths, CancellationToken cancellationToken)
    {
        var image = await client.GetCoverArtAsync(coverArtId, cancellationToken).ConfigureAwait(false);
        if (image is null) return 0;

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (uri, lightSwatchId, darkSwatchId) = await _imageProcessor.SaveCoverArtAndExtractColorsAsync(image).ConfigureAwait(false);
            if (uri is null) return 0;

            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            return await context.Songs.Where(s => s.FolderId == folderId && filePaths.Contains(s.FilePath))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(s => s.AlbumArtUriFromTrack, uri)
                    .SetProperty(s => s.LightSwatchId, lightSwatchId)
                    .SetProperty(s => s.DarkSwatchId, darkSwatchId)
                    .SetProperty(s => s.RemoteCoverArtId, coverArtId), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<bool> IsMusicServerFolderAsync(Guid folderId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.MusicServers.AnyAsync(s => s.FolderId == folderId, cancellationToken).ConfigureAwait(false);
    }
}
