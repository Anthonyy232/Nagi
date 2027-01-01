using Nagi.Core.Library;
using Nagi.Core.Model;
using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Data;
using Nagi.Core.Lyrics;
using Nagi.Core.Metadata;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using System.Diagnostics.CodeAnalysis;

namespace Nagi.Core.Scanning;

public sealed class LibraryFolderService : ILibraryFolderService
{
    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly IFileSystemService _fileSystem;
    private readonly IMetadataService _metadataService;
    private readonly IImageProcessor _imageProcessor;
    private readonly IPathConfiguration _pathConfig;
    private readonly IReplayGainService _replayGainService;
    private readonly SettingsService _settingsService;
    private readonly LibraryImporter _importer;
    private readonly IArtworkService _artwork;
    private readonly LibraryArtwork _libraryArtwork;
    private readonly LibraryNotifier _notifier;
    private readonly LibraryWriteLock _writeLock;
    private readonly ILogger<LibraryFolderService> _logger;
    private readonly TimeProvider _timeProvider;

    public LibraryFolderService(
        IDbContextFactory<MusicDbContext> contextFactory,
        IFileSystemService fileSystem,
        IMetadataService metadataService,
        IImageProcessor imageProcessor,
        IPathConfiguration pathConfig,
        IReplayGainService replayGainService,
        SettingsService settingsService,
        LibraryImporter importer,
        IArtworkService artwork,
        LibraryArtwork libraryArtwork,
        LibraryNotifier notifier,
        LibraryWriteLock writeLock,
        ILogger<LibraryFolderService> logger,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory;
        _fileSystem = fileSystem;
        _metadataService = metadataService;
        _imageProcessor = imageProcessor;
        _pathConfig = pathConfig;
        _replayGainService = replayGainService;
        _settingsService = settingsService;
        _importer = importer;
        _artwork = artwork;
        _libraryArtwork = libraryArtwork;
        _notifier = notifier;
        _writeLock = writeLock;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private enum ScanKind
    {
        Manual,

        Background,

        All,

        Forced
    }

    public async Task<Folder?> AddFolderAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);

        var normalizedPath = _fileSystem.NormalizePath(path);

        var roots = await context.Folders.AsNoTracking().Where(f => f.ParentFolderId == null).ToListAsync().ConfigureAwait(false);
        if (roots.FirstOrDefault(f => f.Path.Equals(normalizedPath, PathCanonicalizer.Comparison)) is { } existingFolder)
            return existingFolder;

        if (roots.Any(f => PathCanonicalizer.IsSameOrInside(normalizedPath, f.Path) || PathCanonicalizer.IsSameOrInside(f.Path, normalizedPath)))
            throw new FolderOverlapsException(normalizedPath);

        var folderName = Path.GetFileName(normalizedPath);
        var folder = new Folder
        {
            Path = normalizedPath,
            Name = folderName.Length == 0 ? normalizedPath : folderName
        };
        try
        {
            folder.LastModifiedDate = _fileSystem.GetLastWriteTimeUtc(normalizedPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not get LastWriteTimeUtc for folder {FolderPath}", normalizedPath);
            folder.LastModifiedDate = null;
        }

        context.Folders.Add(folder);
        await context.SaveChangesAsync().ConfigureAwait(false);
        _notifier.Raise(LibraryChangeKind.RootAdded, folder.Id);
        return folder;
    }

    public async Task<bool> RemoveFolderAsync(Guid folderId)
    {
        _writeLock.CancelActiveScan("folder removal");
        await _writeLock.WaitAsync(_writeLock.ShutdownToken).ConfigureAwait(false);
        try
        {
            if (!await IsFolderOnDiskAsync(folderId, _writeLock.ShutdownToken).ConfigureAwait(false))
            {
                _logger.LogWarning("Not removing folder {FolderId}: it isn't a folder on disk in the library.", folderId);
                return false;
            }

            return await _importer.RemoveRootAsync(folderId, _writeLock.ShutdownToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task<bool> RescanFolderForMusicAsync(Guid folderId, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ScanAsync(ScanKind.Manual, folderId, progress, cancellationToken);

    public Task<bool> RefreshFolderInBackgroundAsync(Guid folderId, CancellationToken cancellationToken = default) =>
        ScanAsync(ScanKind.Background, folderId, null, cancellationToken);

    internal Task<bool> RefreshAllFoldersAsync() =>
        ScanAsync(ScanKind.All, null, null, CancellationToken.None);

    public Task<bool> ForceRescanMetadataAsync(IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ScanAsync(ScanKind.Forced, null, progress, cancellationToken);

    private async Task<bool> ScanAsync(ScanKind kind, Guid? folderId, IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _writeLock.ShutdownToken);
        var token = operationCts.Token;
        try
        {
            if (kind != ScanKind.Background) _writeLock.ReplaceActiveScan(operationCts, $"{kind} scan");

            bool changed;
            if (folderId is { } id)
            {
                changed = await ScanFolderAsync(kind, id, progress, token).ConfigureAwait(false);
            }
            else
            {
                var folders = await GetRootFoldersAsync(token).ConfigureAwait(false);
                if (folders.Count == 0)
                {
                    _logger.LogDebug("No folders found in the library to refresh.");
                    progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_NoFoldersToRefresh, Percentage = 100 });
                    return false;
                }

                changed = false;
                try
                {
                    foreach (var (index, folder) in folders.Index())
                    {
                        token.ThrowIfCancellationRequested();
                        var folderProgress = progress is null ? null : new FolderProgress(progress, index, folders.Count, folder.Name);
                        changed |= await ScanFolderAsync(kind, folder.Id, folderProgress, token).ConfigureAwait(false);
                    }
                }
                catch
                {
                    changed = true;
                    throw;
                }
                finally
                {
                    if (changed) _notifier.Raise(LibraryChangeKind.LibraryRescanned);
                }
            }

            token.ThrowIfCancellationRequested();
            if (changed && _settingsService.Get(PlaybackSettings.VolumeNormalization))
                await RunReplayGainAnalysisAsync(progress, token).ConfigureAwait(false);

            if (folderId is null)
                progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_LibraryRefreshComplete, Percentage = 100 });

            if (changed) _ = _artwork.StartMetadataBackgroundFetchAsync();
            return changed;
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Library scan ({Kind}) was cancelled.", kind);
            progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_ScanCancelled, Percentage = 100 });
            return false;
        }
        catch (Exception ex) when (kind != ScanKind.Forced)
        {
            _logger.LogError(ex, "Library scan ({Kind}) failed.", kind);
            return false;
        }
        finally
        {
            if (kind != ScanKind.Background) _writeLock.ClearActiveScan(operationCts);
        }
    }

    // Progress<T> can reorder reports by posting them to the thread pool.
    private sealed class FolderProgress(IProgress<ScanProgress> progress, int folderIndex, int folderCount, string folderName)
        : IProgress<ScanProgress>
    {
        public void Report(ScanProgress p) => progress.Report(new ScanProgress
        {
            StatusText = folderCount > 1
                ? string.Format(Resources.Strings.Format_ScanFolderProgress, folderIndex + 1, folderCount, folderName, p.StatusText)
                : p.StatusText,
            Percentage = (folderIndex + p.Percentage / 100.0) / folderCount * 100.0,
            IsIndeterminate = p.IsIndeterminate
        });
    }

    private async Task<bool> ScanFolderAsync(ScanKind kind, Guid folderId, IProgress<ScanProgress>? progress,
        CancellationToken token)
    {
        await _writeLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ScanFolderCoreAsync(kind, folderId, progress, token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (kind is ScanKind.Manual or ScanKind.Background)
        {
            _notifier.Raise(LibraryChangeKind.FolderRescanned, folderId);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Rescan for folder ID {FolderId} failed.", folderId);
            progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_ScanFailed, Percentage = 100 });
            if (kind == ScanKind.Forced) throw;
            _notifier.Raise(LibraryChangeKind.FolderRescanned, folderId);
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<bool> ScanFolderCoreAsync(ScanKind kind, Guid folderId, IProgress<ScanProgress>? progress,
        CancellationToken token)
    {
        Folder? folder;
        await using (var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false))
            folder = await context.Folders.AsNoTracking().OnDisk()
                .FirstOrDefaultAsync(f => f.Id == folderId, token).ConfigureAwait(false);
        if (folder is null)
            return Fail(new InvalidOperationException($"Folder {folderId} isn't a folder on disk in the library."),
                string.Format(Resources.Strings.Format_NotFound, Resources.Strings.Label_Folder));

        _logger.LogInformation("Scanning folder '{FolderName}' (path={FolderPath}, network={IsNetwork}, kind={Kind}).",
            folder.Name, folder.Path, _fileSystem.IsNetworkPath(folder.Path), kind);
        token.ThrowIfCancellationRequested();

        if (!_fileSystem.DirectoryExists(folder.Path))
        {
            await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
            if (kind != ScanKind.Manual || await context.Songs.AnyAsync(s => s.FolderId == folderId, token).ConfigureAwait(false))
                return Fail(new DirectoryNotFoundException($"Library folder was not found: {folder.Path}"), Resources.Strings.Status_ScanFailed);

            progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_ScanFailed, Percentage = 100 });
            _logger.LogWarning("Folder path '{FolderPath}' no longer exists. Removing folder {FolderId} from library.",
                folder.Path, folder.Id);
            return await _importer.RemoveRootAsync(folderId, token).ConfigureAwait(false);
        }

        progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_PreparingScanCaches, IsIndeterminate = true });
        var mediaFiles = new MediaFileFinder(_fileSystem, _logger);
        var changes = await TryAnalyzeFolderChangesAsync(folderId, folder.Path, kind == ScanKind.Forced, mediaFiles, token)
            .ConfigureAwait(false);
        if (changes is null)
            return Fail(new IOException($"Could not list library folder: {folder.Path}"), Resources.Strings.Status_ScanFailed);
        if (changes.ReadCount > 0 || changes.Removed.Count > 0)
            _logger.LogInformation("Changes detected: +{New} ~{Updated} -{Removed}",
                changes.Added.Count, changes.Updated.Count, changes.Removed.Count);
        token.ThrowIfCancellationRequested();

        var clearedArtistImages = await _libraryArtwork.ClearMissingArtistImagesAsync(folderId, token).ConfigureAwait(false);

        var import = changes.ReadCount > 0
            ? await ImportFilesAsync(folderId, folder.Path, changes, mediaFiles, progress, token).ConfigureAwait(false)
            : new FileImport(0, 0, [], [], []);
        token.ThrowIfCancellationRequested();
        _importer.DeleteCachedLyrics(import.ReplacedLyrics);

        var removed = 0;
        if (changes.Removed.Count > 0)
        {
            if (!_fileSystem.DirectoryExists(folder.Path))
                throw new DirectoryNotFoundException($"Library folder became unavailable: {folder.Path}");

            if (!_importer.IsSuspiciousDrop(folderId, changes.ExistingCount, changes.Removed.Count, import.AddedCount))
            {
                progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_CleaningUpLibrary, IsIndeterminate = true });
                removed = await _importer.DeleteSongsAsync(folderId, changes.Removed, token).ConfigureAwait(false);
            }
        }

        var mediaTask = ApplyFileUpdatesAsync(changes, mediaFiles, token);
        var artistImageTask = _libraryArtwork.UpdateMissingArtistImagesFromFoldersAsync(folder, mediaFiles, token);
        var folderTask = EnsureSubFoldersExistAsync(folderId, folder.Path, import.Directories, token);
        await Task.WhenAll(mediaTask, artistImageTask, folderTask).ConfigureAwait(false);
        var onlyAdded = changes.Added.Count > 0 && changes.Updated.Count == 0 && removed == 0;
        var covers = await _libraryArtwork.UpdateAlbumCoversAsync(folderId, import.ReplacedCovers, onlyAdded, token).ConfigureAwait(false);

        if (removed > 0 || changes.Updated.Count > 0)
        {
            progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_Finalizing, IsIndeterminate = true });
            await _importer.CleanUpOrphansAsync(token).ConfigureAwait(false);
        }

        if (kind == ScanKind.Forced && changes.HasInaccessibleFiles)
            throw new IOException($"Could not read all music files in {folder.Path}.");

        var lrcUpdates = mediaTask.Result.Lyrics;
        var coverArtUpdates = mediaTask.Result.Covers + covers.Tracks;
        var artistImageUpdates = artistImageTask.Result;
        progress?.Report(new ScanProgress
        {
            StatusText = ScanSummary(import.SongCount, lrcUpdates, coverArtUpdates, artistImageUpdates),
            Percentage = 100
        });

        var changed = removed > 0 || import.SongCount > 0 || changes.Renamed.Count > 0 || lrcUpdates > 0 || coverArtUpdates > 0 ||
                      artistImageUpdates > 0 || covers.Albums > 0 || clearedArtistImages > 0 || folderTask.Result;
        if (changed && kind is ScanKind.Manual or ScanKind.Background) _notifier.Raise(LibraryChangeKind.FolderRescanned, folderId);
        return changed;

        bool Fail(Exception error, string status)
        {
            _logger.LogWarning("Cannot scan folder {FolderId}: {Reason}", folderId, error.Message);
            progress?.Report(new ScanProgress { StatusText = status, Percentage = 100 });
            return kind == ScanKind.Forced ? throw error : false;
        }
    }

    private static string ScanSummary(int songsRead, int lrcUpdates, int coverArtUpdates, int artistImageUpdates)
    {
        if (songsRead > 0)
            return FormatCount(songsRead, Resources.Strings.Format_ScanAddedSongs_Singular, Resources.Strings.Format_ScanAddedSongs_Plural);

        var updates = new List<string>();
        if (lrcUpdates > 0)
            updates.Add(FormatCount(lrcUpdates, Resources.Strings.Format_ScanFoundLyrics_Singular, Resources.Strings.Format_ScanFoundLyrics_Plural));
        if (coverArtUpdates > 0)
            updates.Add(FormatCount(coverArtUpdates, Resources.Strings.Format_ScanFoundCoverArt_Singular, Resources.Strings.Format_ScanFoundCoverArt_Plural));
        if (artistImageUpdates > 0)
            updates.Add(FormatCount(artistImageUpdates, Resources.Strings.Format_ScanFoundArtistImages_Singular, Resources.Strings.Format_ScanFoundArtistImages_Plural));

        return updates.Count > 0
            ? string.Join(" ", [Resources.Strings.Status_ScanComplete, .. updates])
            : Resources.Strings.Status_ScanCompleteUpToDate;
    }

    private static string FormatCount(int count, string singular, string plural) =>
        string.Format(count == 1 ? singular : plural, count.ToString("N0"));

    private async Task RunReplayGainAnalysisAsync(IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Volume normalization is enabled. Starting ReplayGain analysis.");

        try
        {
            await _replayGainService.ScanLibraryAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("ReplayGain analysis was cancelled.");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ReplayGain analysis failed.");
            progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_NormalizationFailed, Percentage = 100 });
        }
    }

    private async Task<List<Folder>> GetRootFoldersAsync(CancellationToken token)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        return await context.Folders.AsNoTracking().OnDisk()
            .Where(f => f.ParentFolderId == null)
            .OrderBy(f => f.Name)
            .ThenBy(f => f.Path)
            .ThenBy(f => f.Id)
            .ToListAsync(token).ConfigureAwait(false);
    }

    private async Task<bool> IsFolderOnDiskAsync(Guid folderId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.Folders.OnDisk().AnyAsync(f => f.Id == folderId, cancellationToken).ConfigureAwait(false);
    }

    private sealed class FolderChanges(bool isNetworkFolder)
    {
        private readonly Dictionary<string, string?> _missingById = [];

        public bool IsNetworkFolder => isNetworkFolder;
        public bool HasInaccessibleFiles { get; set; }
        public List<string> Added { get; } = [];
        public Dictionary<string, string> Updated { get; } = new(PathCanonicalizer.Comparer);
        public HashSet<string> KeepMediaAssets { get; } = new(PathCanonicalizer.Comparer);
        public HashSet<string> Removed { get; } = [];
        public List<(Guid Id, string Path)> Renamed { get; } = [];
        public List<(Guid SongId, string FileId)> IdentityBackfill { get; } = [];
        public List<(Guid Id, string? Previous, string Path)> Sidecars { get; } = [];
        public Dictionary<string, List<Guid>> Covers { get; } = new(PathCanonicalizer.Comparer);
        public int ExistingCount { get; set; }
        public int ReadCount => Added.Count + Updated.Count;

        public void RecordMissing(string path, string? fileId)
        {
            Removed.Add(path);
            if (fileId is { Length: > 0 } && !_missingById.TryAdd(fileId, path))
                _missingById[fileId] = null;
        }

        public void RecordNewPath(string path, IFileSystemService fileSystem)
        {
            if (!IsNetworkFolder && _missingById.Count > 0 && fileSystem.GetLocalFileId(path) is { } id &&
                _missingById.Remove(id, out var previous) && previous is not null)
            {
                Removed.Remove(previous);
                Updated.Add(path, previous);
            }
            else Added.Add(path);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private async Task<FolderChanges?> TryAnalyzeFolderChangesAsync(Guid folderId, string folderPath, bool readAllFiles,
        MediaFileFinder mediaFiles, CancellationToken cancellationToken)
    {
        var listing = _fileSystem.ListFolder(folderPath);
        cancellationToken.ThrowIfCancellationRequested();
        if (listing.UnlistedDirectories.Contains(folderPath, PathCanonicalizer.Comparer)) return null;
        mediaFiles.AddListings(folderPath, listing);
        const int notAudio = -1;
        const int matched = -2;
        var files = new Dictionary<string, int>(listing.Files.Count, PathCanonicalizer.Comparer);
        for (var i = 0; i < listing.Files.Count; i++)
        {
            var path = listing.Files[i].Path;
            files.TryAdd(path, FileExtensions.IsMusicFile(path) ? i : notAudio);
        }

        var changes = new FolderChanges(_fileSystem.IsNetworkPath(folderPath));
        var covers = new Dictionary<string, bool>(PathCanonicalizer.Comparer);
        var cacheRoot = _pathConfig.LrcCachePath;
        var paths = files.GetAlternateLookup<ReadOnlySpan<char>>();
        var buffer = new char[1024];
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = await SongQuery.PreferScanAsync(context, files.Count, cancellationToken).ConfigureAwait(false)
            ? context.Songs.FromSqlRaw("SELECT * FROM Songs NOT INDEXED")
            : context.Songs;
        var songs = source.Where(s => s.FolderId == folderId)
            .Select(s => new { s.FilePath, s.FileModifiedDate, s.AlbumArtUriFromTrack, s.LrcFilePath, s.Id, s.LocalFileId });
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = songs.CreateDbCommand();
        await using var reader = (SqliteDataReader)await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            changes.ExistingCount++;
            var storedPath = reader.ReadText(0, buffer);
            if (!paths.TryGetValue(storedPath, out var path, out var index) || index == notAudio)
            {
                var missing = storedPath.ToString();
                if (listing.UnlistedDirectories.Any(dir => PathCanonicalizer.IsSameOrInside(missing, dir)))
                {
                    changes.HasInaccessibleFiles = true;
                    continue;
                }
                changes.RecordMissing(missing, reader.IsDBNull(5) ? null : reader.GetString(5));
                continue;
            }

            if (index == matched) continue;
            files[path] = matched;
            var sameSpelling = storedPath.SequenceEqual(path);
            var modified = listing.Files[index].LastWriteTimeUtc;
            var hasCover = !reader.IsDBNull(2);
            var lyrics = reader.IsDBNull(3) ? null : reader.GetString(3);
            var cachedLyrics = lyrics is not null && LrcCache.Contains(cacheRoot, lyrics);
            var needsAssets = reader.IsDBNull(1) || modified != reader.ReadTimestamp(1) ||
                hasCover && !CoverExists(reader.ReadText(2, buffer)) ||
                lyrics is not null && !cachedLyrics && !files.ContainsKey(lyrics);
            if (needsAssets || readAllFiles)
            {
                changes.Updated.Add(path, sameSpelling ? path : reader.GetString(0));
                if (needsAssets) continue;
                changes.KeepMediaAssets.Add(path);
            }
            else
            {
                if (!sameSpelling) changes.Renamed.Add((reader.ReadGuid(4), path));
                if (!changes.IsNetworkFolder && reader.IsDBNull(5) && _fileSystem.GetLocalFileId(path) is { Length: > 0 } fileId)
                    changes.IdentityBackfill.Add((reader.ReadGuid(4), fileId));
            }

            if (mediaFiles.MayHaveLyrics && (lyrics is null || !cachedLyrics || !LrcCache.IsOverride(lyrics)) &&
                mediaFiles.FindSidecarLyrics(path) is { } sidecar && sidecar != lyrics)
                changes.Sidecars.Add((reader.ReadGuid(4), lyrics, sidecar));
            if (!hasCover && mediaFiles.MayHaveCoverArt && mediaFiles.FindCoverArt(path, folderPath) is { } image)
            {
                if (!changes.Covers.TryGetValue(image, out var tracks)) changes.Covers.Add(image, tracks = []);
                tracks.Add(reader.ReadGuid(4));
            }
        }

        foreach (var index in files.Values)
        {
            if (index < 0) continue;
            cancellationToken.ThrowIfCancellationRequested();
            changes.RecordNewPath(listing.Files[index].Path, _fileSystem);
        }
        return changes;

        bool CoverExists(ReadOnlySpan<char> path)
        {
            if (covers.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path, out var exists)) return exists;
            var key = path.ToString();
            exists = _fileSystem.FileExists(key);
            covers.Add(key, exists);
            return exists;
        }
    }

    private sealed record FileImport(int SongCount, int AddedCount, HashSet<string> Directories, IReadOnlyCollection<string> ReplacedCovers,
        IReadOnlyCollection<string> ReplacedLyrics);

    private async Task<FileImport> ImportFilesAsync(Guid folderId, string baseFolderPath, FolderChanges changes,
        MediaFileFinder mediaFiles, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<SongFileMetadata>(new BoundedChannelOptions(2 * SongImport.BatchSize)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        using var pipelineCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pipelineToken = pipelineCts.Token;

        var totalFiles = changes.ReadCount;
        var processedCount = 0;
        const int progressReportingBatchSize = 25;
        var discoveredDirectories = new HashSet<string>(PathCanonicalizer.Comparer);

        progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_PreparingScanCaches, Percentage = 0 });

        if (changes.Added.Count >= SongImport.BatchSize && changes.Updated.Count == 0)
            mediaFiles.ListCachedLyrics(_pathConfig.LrcCachePath, changes.Added.Count);

        await using var import = await _importer.BeginAsync(folderId, path => changes.Updated.GetValueOrDefault(path),
            changes.KeepMediaAssets.Contains, cancellationToken).ConfigureAwait(false);

        progress?.Report(new ScanProgress { StatusText = Resources.Strings.Status_ReadingSongDetails, Percentage = 0 });

        var totalSaved = 0;
        var addedCount = 0;
        var failureSummary = new ConcurrentDictionary<ExtractionFailure, int>();
        var producerTask = Task.Run(async () =>
        {
            try
            {
                var degreeOfParallelism = changes.IsNetworkFolder
                    ? Math.Min(4, Environment.ProcessorCount)
                    : Environment.ProcessorCount;

                await Parallel.ForEachAsync(
                    changes.Added.Concat(changes.Updated.Keys),
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = degreeOfParallelism,
                        CancellationToken = pipelineToken
                    },
                    async (filePath, ct) =>
                    {
                        try
                        {
                            var includeMediaAssets = !changes.KeepMediaAssets.Contains(filePath);
                            var metadata = await _metadataService.ExtractMetadataAsync(filePath, baseFolderPath, includeMediaAssets, mediaFiles)
                                .WaitAsync(ct).ConfigureAwait(false);

                            if (metadata.Failure is ExtractionFailure.Timeout or ExtractionFailure.FileAccess)
                            {
                                await Task.Delay(500, ct).ConfigureAwait(false);
                                metadata = await _metadataService.ExtractMetadataAsync(filePath, baseFolderPath, includeMediaAssets, mediaFiles)
                                    .WaitAsync(ct).ConfigureAwait(false);
                            }

                            if (metadata.Failure is not { } failure)
                            {
                                if (!changes.IsNetworkFolder) metadata.LocalFileId = _fileSystem.GetLocalFileId(filePath);
                                await channel.Writer.WriteAsync(metadata, ct).ConfigureAwait(false);
                            }
                            else
                            {
                                failureSummary.AddOrUpdate(failure, 1, (_, n) => n + 1);
                                _logger.LogDebug("Failed to extract metadata ({Failure}) from file: {FilePath}", failure, filePath);
                            }
                        }
                        finally
                        {
                            var currentCount = Interlocked.Increment(ref processedCount);

                            if (currentCount % progressReportingBatchSize == 0 || currentCount == totalFiles)
                            {
                                progress?.Report(new ScanProgress
                                {
                                    StatusText = Resources.Strings.Status_ReadingSongDetails,
                                    Percentage = (currentCount + Volatile.Read(ref totalSaved)) / (double)(totalFiles * 2) * 100,
                                });
                            }
                        }
                    }).ConfigureAwait(false);

                channel.Writer.Complete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
                throw;
            }
        }, pipelineToken);

        var consumerTask = Task.Run(async () =>
        {
            try
            {
                var batchSize = changes.IsNetworkFolder || changes.Updated.Count > 0 ? SongImport.BatchSize : SongImport.InsertBatchSize;
                await foreach (var batch in channel.Reader.ReadAllAsync(pipelineToken).Chunk(batchSize).ConfigureAwait(false))
                {
                    foreach (var metadata in batch)
                    {
                        var dir = Path.GetDirectoryName(metadata.FilePath);
                        if (dir != null) discoveredDirectories.Add(dir);
                    }
                    progress?.Report(new ScanProgress
                    {
                        StatusText = Resources.Strings.Status_ReadingSongDetails,
                        Percentage = (Volatile.Read(ref processedCount) + totalSaved) / (double)(totalFiles * 2) * 100,
                    });

                    addedCount += await import.WriteBatchAsync(batch, pipelineToken).ConfigureAwait(false);
                    totalSaved += batch.Length;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                pipelineCts.Cancel();
                channel.Writer.TryComplete(ex);
                throw;
            }
        }, pipelineToken);

        await Task.WhenAll(producerTask, consumerTask).ConfigureAwait(false);

        if (!failureSummary.IsEmpty)
        {
            changes.HasInaccessibleFiles |= failureSummary.Keys.Any(failure =>
                failure is ExtractionFailure.AccessDenied or ExtractionFailure.FileAccess or ExtractionFailure.Timeout);
            var breakdown = string.Join(", ", failureSummary.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}"));
            _logger.LogWarning("Metadata extraction completed with {TotalFailures} failures ({Breakdown}). Individual paths logged at Debug level.",
                failureSummary.Values.Sum(), breakdown);
        }

        return new FileImport(totalSaved, addedCount, discoveredDirectories, import.ReplacedCovers, import.ReplacedLyrics);
    }

    public async Task RefreshOnStartupAsync()
    {
        try
        {
            await DeduplicateLibraryAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Library deduplication pass failed during startup.");
        }

        await RefreshAllFoldersAsync().ConfigureAwait(false);
    }

    internal async Task<int> DeduplicateLibraryAsync()
    {
        var cancellationToken = _writeLock.ShutdownToken;
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int foldersCollapsed, songsCollapsed;
            await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                foldersCollapsed = await CollapseDuplicateFoldersAsync(context, cancellationToken).ConfigureAwait(false);
                songsCollapsed = await CollapseDuplicateSongsAsync(context, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            var removed = foldersCollapsed + songsCollapsed;
            if (removed > 0)
            {
                await _importer.CleanUpOrphansAsync(cancellationToken).ConfigureAwait(false);
                _notifier.Raise(LibraryChangeKind.LibraryRescanned);
                _logger.LogInformation("Library deduplication merged {FolderDupes} folder duplicates and {SongDupes} song duplicates.",
                    foldersCollapsed, songsCollapsed);
            }

            return removed;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<bool> NeedsPathRepairAsync(IQueryable<string> paths, CancellationToken ct)
    {
        await foreach (var path in paths.AsAsyncEnumerable().WithCancellation(ct).ConfigureAwait(false))
        {
            if (Path.IsPathFullyQualified(path) && _fileSystem.NormalizePath(path) != path) return true;
        }

        return false;
    }

    private async Task<int> CollapseDuplicateFoldersAsync(MusicDbContext context, CancellationToken ct)
    {
        var onDisk = context.Folders.AsNoTracking().OnDisk();
        if (!await NeedsPathRepairAsync(onDisk.Select(f => f.Path), ct).ConfigureAwait(false)) return 0;

        var folders = await onDisk.ToListAsync(ct).ConfigureAwait(false);
        var groups = folders
            .Where(f => Path.IsPathFullyQualified(f.Path))
            .GroupBy(f => _fileSystem.NormalizePath(f.Path), PathCanonicalizer.Comparer);

        var removed = 0;
        foreach (var group in groups)
        {
            var survivor = group
                .OrderBy(f => f.ParentFolderId.HasValue)
                .ThenBy(f => f.LastModifiedDate ?? DateTime.MaxValue)
                .ThenBy(f => f.Id)
                .First();

            foreach (var dup in group.Where(f => f.Id != survivor.Id))
            {
                await context.Folders
                    .Where(f => f.ParentFolderId == dup.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(f => f.ParentFolderId, survivor.Id), ct)
                    .ConfigureAwait(false);

                await context.Songs
                    .Where(s => s.FolderId == dup.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.FolderId, survivor.Id), ct)
                    .ConfigureAwait(false);

                await context.ListenHistory
                    .Where(history => history.ContextType == PlaybackContextType.Folder && history.ContextId == dup.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(history => history.ContextId, survivor.Id), ct)
                    .ConfigureAwait(false);

                removed += await context.Folders.Where(f => f.Id == dup.Id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            }

            if (survivor.Path != group.Key)
                await context.Folders.Where(f => f.Id == survivor.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(f => f.Path, group.Key), ct).ConfigureAwait(false);
        }

        return removed;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private async Task<int> CollapseDuplicateSongsAsync(MusicDbContext context, CancellationToken ct)
    {
        var onDisk = context.Songs.AsNoTracking().OnDisk();
        if (!await NeedsPathRepairAsync(onDisk.Select(s => s.FilePath), ct).ConfigureAwait(false)) return 0;

        var songs = await onDisk
            .Select(s => new
            {
                s.Id,
                s.FilePath,
                s.PlayCount,
                s.SkipCount,
                s.TotalListenTimeTicks,
                s.IsLoved,
                s.Rating,
                s.DateAddedToLibrary,
                s.LastPlayedDate
            })
            .ToListAsync(ct).ConfigureAwait(false);

        var removed = 0;
        var groups = songs
            .Where(s => Path.IsPathFullyQualified(s.FilePath))
            .GroupBy(s => _fileSystem.NormalizePath(s.FilePath), PathCanonicalizer.Comparer);
        foreach (var group in groups)
        {
            if (group.Count() == 1 && group.First().FilePath == group.Key) continue;

            var survivor = group
                .OrderByDescending(s => s.PlayCount)
                .ThenByDescending(s => s.IsLoved)
                .ThenByDescending(s => s.DateAddedToLibrary ?? DateTime.MinValue)
                .First();
            var duplicateIds = group.Where(s => s.Id != survivor.Id).Select(s => s.Id).ToArray();
            if (duplicateIds.Length > 0)
            {
                var ids = group.Select(s => s.Id).ToArray();
                var playlistEntries = await context.PlaylistSongs.AsNoTracking()
                    .Where(entry => ids.Contains(entry.SongId)).ToListAsync(ct).ConfigureAwait(false);
                await context.PlaylistSongs.Where(entry => ids.Contains(entry.SongId)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
                context.PlaylistSongs.AddRange(playlistEntries.GroupBy(entry => entry.PlaylistId)
                    .Select(playlist => new PlaylistSong
                    {
                        PlaylistId = playlist.Key,
                        SongId = survivor.Id,
                        Order = playlist.Min(entry => entry.Order)
                    }));
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                context.ChangeTracker.Clear();

                await context.ListenHistory.Where(history => duplicateIds.Contains(history.SongId))
                    .ExecuteUpdateAsync(setters => setters.SetProperty(history => history.SongId, survivor.Id), ct)
                    .ConfigureAwait(false);
                removed += await context.Songs.Where(s => duplicateIds.Contains(s.Id)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            }

            var directory = Path.GetDirectoryName(group.Key) ?? string.Empty;
            var playCount = group.Sum(s => s.PlayCount);
            var skipCount = group.Sum(s => s.SkipCount);
            var listenTicks = group.Sum(s => s.TotalListenTimeTicks);
            var loved = group.Any(s => s.IsLoved);
            var rating = group.Max(s => s.Rating);
            var added = group.Min(s => s.DateAddedToLibrary);
            var lastPlayed = group.Max(s => s.LastPlayedDate);
            await context.Songs.Where(s => s.Id == survivor.Id).ExecuteUpdateAsync(setters => setters
                .SetProperty(s => s.FilePath, group.Key)
                .SetProperty(s => s.DirectoryPath, directory)
                .SetProperty(s => s.PlayCount, playCount)
                .SetProperty(s => s.SkipCount, skipCount)
                .SetProperty(s => s.TotalListenTimeTicks, listenTicks)
                .SetProperty(s => s.IsLoved, loved)
                .SetProperty(s => s.Rating, rating)
                .SetProperty(s => s.DateAddedToLibrary, added)
                .SetProperty(s => s.LastPlayedDate, lastPlayed), ct).ConfigureAwait(false);
        }

        return removed;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private async Task<bool> EnsureSubFoldersExistAsync(Guid rootFolderId, string rootFolderPath,
        HashSet<string> discoveredDirectories, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var songs = context.Songs.Where(s => s.FolderId == rootFolderId);
        var missing = await songs.Select(s => s.DirectoryPathKey)
            .Except(context.Folders.Select(f => f.PathKey))
            .Select(key => songs.Where(s => s.DirectoryPathKey == key).Select(s => s.DirectoryPath).First())
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        discoveredDirectories.UnionWith(missing);
        if (discoveredDirectories.Count == 0) return false;

        var normalizedRootPath = PathCanonicalizer.NormalizeDirectoryPath(rootFolderPath);
        var paths = new HashSet<string>(PathCanonicalizer.Comparer);

        foreach (var directory in discoveredDirectories)
        {
            var currentPath = PathCanonicalizer.NormalizeDirectoryPath(directory);
            if (!PathCanonicalizer.IsSameOrInside(currentPath, normalizedRootPath)) continue;
            while (currentPath.Length > normalizedRootPath.Length && paths.Add(currentPath))
            {
                var parent = Path.GetDirectoryName(currentPath);
                if (string.IsNullOrEmpty(parent)) break;
                currentPath = PathCanonicalizer.NormalizeDirectoryPath(parent);
            }
        }

        if (paths.Count == 0) return false;
        var keys = paths.Select(PathCanonicalizer.LibraryKey).ToArray();
        var foldersByPath = await context.Folders.Where(f => keys.Contains(f.PathKey))
            .ToDictionaryAsync(f => PathCanonicalizer.NormalizeDirectoryPath(f.Path), PathCanonicalizer.Comparer,
                cancellationToken).ConfigureAwait(false);

        foreach (var path in paths.OrderBy(p => p.Length))
        {
            var parentPath = Path.GetDirectoryName(path);
            var parentId = !string.IsNullOrEmpty(parentPath) &&
                           foldersByPath.TryGetValue(PathCanonicalizer.NormalizeDirectoryPath(parentPath), out var parent)
                ? parent.Id
                : rootFolderId;

            if (foldersByPath.TryGetValue(path, out var existing))
            {
                existing.ParentFolderId = parentId;
                continue;
            }

            var folder = new Folder
            {
                Name = Path.GetFileName(path),
                Path = path,
                ParentFolderId = parentId,
                LastModifiedDate = _timeProvider.GetUtcNow().UtcDateTime
            };
            context.Folders.Add(folder);
            foldersByPath.Add(path, folder);
        }

        return await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private async Task<(int Lyrics, int Covers)> ApplyFileUpdatesAsync(FolderChanges changes,
        MediaFileFinder mediaFiles, CancellationToken token)
    {
        if (changes.Sidecars.Count == 0 && changes.Covers.Count == 0 && changes.IdentityBackfill.Count == 0 &&
            changes.Renamed.Count == 0) return default;

        var covers = new List<(List<Guid> Tracks, string Uri, string? Light, string? Dark)>();
        foreach (var (path, tracks) in changes.Covers)
        {
            token.ThrowIfCancellationRequested();
            var cover = await mediaFiles.SaveCoverArtAsync(path, _imageProcessor).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(cover.Uri))
                covers.Add((tracks, cover.Uri, cover.LightSwatchId, cover.DarkSwatchId));
        }

        var replacedLyrics = new List<string>();
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(token).ConfigureAwait(false);
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction.GetDbTransaction();
        var id = command.Parameters.Add("$id", SqliteType.Text);
        command.CommandText = "UPDATE Songs SET LocalFileId = $fileId WHERE Id = $id AND LocalFileId IS NULL";
        var fileId = command.Parameters.Add("$fileId", SqliteType.Text);
        foreach (var identity in changes.IdentityBackfill)
        {
            token.ThrowIfCancellationRequested();
            id.Value = identity.SongId;
            fileId.Value = identity.FileId;
            command.ExecuteNonQuery();
        }
        command.Parameters.Remove(fileId);
        var pathValue = command.Parameters.Add("$path", SqliteType.Text);
        var directory = command.Parameters.Add("$directory", SqliteType.Text);
        command.CommandText = "UPDATE Songs SET FilePath = $path, DirectoryPath = $directory WHERE Id = $id";
        foreach (var rename in changes.Renamed)
        {
            token.ThrowIfCancellationRequested();
            id.Value = rename.Id;
            pathValue.Value = rename.Path;
            directory.Value = Path.GetDirectoryName(rename.Path) ?? string.Empty;
            command.ExecuteNonQuery();
        }
        command.Parameters.Remove(directory);
        var previous = command.Parameters.Add("$previous", SqliteType.Text);
        command.CommandText = "UPDATE Songs SET LrcFilePath = $path WHERE Id = $id AND LrcFilePath IS $previous";
        var lyricsUpdated = 0;
        foreach (var sidecar in changes.Sidecars)
        {
            token.ThrowIfCancellationRequested();
            id.Value = sidecar.Id;
            pathValue.Value = sidecar.Path;
            previous.Value = (object?)sidecar.Previous ?? DBNull.Value;
            if (command.ExecuteNonQuery() == 0) continue;
            lyricsUpdated++;
            if (sidecar.Previous is not null) replacedLyrics.Add(sidecar.Previous);
        }

        command.Parameters.Remove(previous);
        var light = command.Parameters.Add("$light", SqliteType.Text);
        var dark = command.Parameters.Add("$dark", SqliteType.Text);
        command.CommandText = """
            UPDATE Songs SET AlbumArtUriFromTrack = $path, LightSwatchId = $light, DarkSwatchId = $dark
            WHERE Id = $id AND AlbumArtUriFromTrack IS NULL
            """;
        var coversUpdated = 0;
        foreach (var cover in covers)
        {
            pathValue.Value = cover.Uri;
            light.Value = (object?)cover.Light ?? DBNull.Value;
            dark.Value = (object?)cover.Dark ?? DBNull.Value;
            foreach (var track in cover.Tracks)
            {
                token.ThrowIfCancellationRequested();
                id.Value = track;
                coversUpdated += command.ExecuteNonQuery();
            }
        }
        await transaction.CommitAsync(token).ConfigureAwait(false);
        _importer.DeleteCachedLyrics(replacedLyrics);
        return (lyricsUpdated, coversUpdated);
    }
}
