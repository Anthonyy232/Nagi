using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Metadata;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using System.Diagnostics.CodeAnalysis;

namespace Nagi.Core.Artwork;

public sealed class LibraryArtwork
{
    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly IFileSystemService _fileSystem;
    private readonly IPathConfiguration _pathConfig;
    private readonly IImageProcessor _imageProcessor;
    private readonly LibraryNotifier _notifier;
    private readonly ILogger<LibraryArtwork> _logger;

    public LibraryArtwork(
        IDbContextFactory<MusicDbContext> contextFactory,
        IFileSystemService fileSystem,
        IPathConfiguration pathConfig,
        IImageProcessor imageProcessor,
        LibraryNotifier notifier,
        ILogger<LibraryArtwork> logger)
    {
        _contextFactory = contextFactory;
        _fileSystem = fileSystem;
        _pathConfig = pathConfig;
        _imageProcessor = imageProcessor;
        _notifier = notifier;
        _logger = logger;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    internal async Task<int> ClearMissingArtistImagesAsync(Guid folderId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var folderArtistIds = FolderArtistIds(context, folderId);
        var folderAlbumIds = FolderAlbumIds(context, folderId);
        var cachedImages = await context.Artists
            .Where(a => a.LocalImageCachePath != null &&
                        (folderArtistIds.Contains(a.Id) || a.AlbumArtists.Any(aa => folderAlbumIds.Contains(aa.AlbumId))))
            .Select(a => new { a.Id, Path = a.LocalImageCachePath! })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var artistIds = cachedImages.Where(a => !_fileSystem.FileExists(a.Path)).Select(a => a.Id).ToList();
        if (artistIds.Count == 0) return 0;

        await context.Artists.Where(a => artistIds.Contains(a.Id))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(a => a.LocalImageCachePath, (string?)null)
                .SetProperty(a => a.MetadataLastCheckedUtc, (DateTime?)null), cancellationToken)
            .ConfigureAwait(false);
        _logger.LogInformation("Cleared the missing cached image of {Count} artists.", artistIds.Count);
        _notifier.RaiseArtistImagesChanged(artistIds.Select(id => new ArtistImageChange(id, null, null)).ToList());
        return artistIds.Count;
    }

    internal async Task<int> UpdateMissingArtistImagesFromFoldersAsync(Folder folder, MediaFileFinder finder,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var folderId = folder.Id;
        if (!finder.MayHaveArtistImages && !await context.Folders.OnDisk()
                .AnyAsync(f => f.ParentFolderId == null && f.Id != folderId, cancellationToken).ConfigureAwait(false))
        {
            var root = Path.TrimEndingDirectorySeparator(folder.Path);
            var parent = Path.GetDirectoryName(root);
            var rootKey = PathCanonicalizer.LibraryKey(root);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(Path.GetDirectoryName(parent)) ||
                !await context.SongArtists.AnyAsync(sa => sa.Song.FolderId == folderId && sa.Song.DirectoryPathKey == rootKey,
                    cancellationToken).ConfigureAwait(false) || finder.FindArtistImage(parent) is null)
                return 0;
        }

        var folderArtistIds = FolderArtistIds(context, folderId);
        var artistsNeedingImages = await context.Artists
            .Where(a => folderArtistIds.Contains(a.Id))
            .Where(ImageStorageHelper.HasNoUserOrFolderImage())
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (artistsNeedingImages.Count == 0) return 0;

        _logger.LogDebug("Checking local artist images for {Count} artists in folder {FolderId}.",
            artistsNeedingImages.Count, folderId);

        var songDirsByArtistId = await LoadSongDirectoriesByArtistAsync(context,
            artistsNeedingImages.Select(a => a.Id).ToList(), cancellationToken).ConfigureAwait(false);

        var changes = new List<ArtistImageChange>();
        foreach (var artist in artistsNeedingImages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dirs = songDirsByArtistId.GetValueOrDefault(artist.Id, []);
            if (await UseFolderImageAsync(artist, dirs, finder, cancellationToken).ConfigureAwait(false))
                changes.Add(new ArtistImageChange(artist));
        }

        if (changes.Count > 0)
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Updated {Count} artists with local folder images.", changes.Count);
            _notifier.RaiseArtistImagesChanged(changes);
        }

        return changes.Count;
    }

    internal async Task<bool> UseFolderImageAsync(Artist artist, IReadOnlyList<string?> songDirectories,
        MediaFileFinder finder, CancellationToken cancellationToken)
    {
        var imageBytes = await FindArtistImageInDirectoriesAsync(songDirectories, artist.Name, finder, cancellationToken)
            .ConfigureAwait(false);
        if (imageBytes is null) return false;

        try
        {
            var processed = await _imageProcessor.ProcessImageBytesAsync(imageBytes).ConfigureAwait(false);
            var localPath = await ImageStorageHelper.SaveImageBytesAsync(_fileSystem,
                _pathConfig.ArtistImageCachePath, artist.Id.ToString(), CachedImageKind.Folder, processed).ConfigureAwait(false);
            if (string.IsNullOrEmpty(localPath)) return false;

            artist.SetImage(localPath);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to process local artist image for '{ArtistName}'.", artist.Name);
            return false;
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    internal static async Task<Dictionary<Guid, IReadOnlyList<string?>>> LoadSongDirectoriesByArtistAsync(
        MusicDbContext context, List<Guid> artistIds, CancellationToken ct)
    {
        var rows = await context.Songs
            .AsNoTracking()
            .OnDisk()
            .SelectMany(s => s.SongArtists.Where(sa => artistIds.Contains(sa.ArtistId)),
                (s, sa) => new { sa.ArtistId, s.DirectoryPath })
            .Distinct()
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.GroupBy(r => r.ArtistId)
            .ToDictionary(g => g.Key, IReadOnlyList<string?> (g) => g.Select(r => r.DirectoryPath).ToList());
    }

    private async Task<byte[]?> FindArtistImageInDirectoriesAsync(IReadOnlyList<string?> songDirectories, string artistName,
        MediaFileFinder finder, CancellationToken ct)
    {
        var directories = songDirectories.OfType<string>().Where(dir => dir.Length > 0)
            .Distinct(PathCanonicalizer.Comparer).ToArray();
        var parents = directories.Select(Path.GetDirectoryName).OfType<string>()
            .Where(parent => parent.Length > 0 && !string.IsNullOrEmpty(Path.GetDirectoryName(parent)));

        foreach (var dir in parents.Concat(directories).Distinct(PathCanonicalizer.Comparer))
        {
            ct.ThrowIfCancellationRequested();

            if (finder.FindArtistImage(dir) is not { } imagePath) continue;

            try
            {
                var bytes = await _fileSystem.ReadAllBytesAsync(imagePath).ConfigureAwait(false);
                if (bytes.Length > 0)
                {
                    _logger.LogDebug("Found artist image for '{ArtistName}' at '{ImagePath}'.", artistName, imagePath);
                    return bytes;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Failed to read artist image at '{ImagePath}'.", imagePath);
            }
        }

        return null;
    }

    internal void DeleteArtistImages(IEnumerable<Guid> artistIds)
    {
        if (!_fileSystem.DirectoryExists(_pathConfig.ArtistImageCachePath)) return;
        foreach (var artistId in artistIds)
        {
            try
            {
                foreach (var path in _fileSystem.GetFiles(_pathConfig.ArtistImageCachePath, $"{artistId}.*"))
                    if (!ImageStorageHelper.IsCustomImage(Path.GetFileName(path))) _fileSystem.DeleteFile(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Failed to delete images for removed artist {ArtistId}.", artistId);
            }
        }
    }

    internal async Task<bool> NeedsServerCoverSyncAsync(Guid folderId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var mismatches = context.Songs
            .Where(s => s.FolderId == folderId && s.AlbumId != null && s.AlbumArtUriFromTrack != s.Album!.CoverArtUri)
            .Select(s => new { s.AlbumId, NeedsCover = s.AlbumArtUriFromTrack == null || s.RemoteCoverArtId == null })
            .Distinct();
        var sources = AlbumCoverSources(context, server: true);
        var pending = from mismatch in mismatches
                      join album in context.Albums on mismatch.AlbumId equals album.Id
                      where mismatch.NeedsCover || album.CoverArtUri == null ||
                            !sources.Any(s => s.AlbumId == album.Id && s.AlbumArtUriFromTrack == album.CoverArtUri)
                      select album;
        return await pending.AnyAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task<(int Albums, int Tracks)> UpdateAlbumCoversAsync(Guid folderId, IEnumerable<string> replacedCovers,
        bool keepAlbumCovers, CancellationToken cancellationToken, bool server = false)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var hasCovers = await context.Albums.AnyAsync(a => a.CoverArtUri != null, cancellationToken).ConfigureAwait(false);
        var (albums, displaced) = !keepAlbumCovers && (hasCovers ||
            await context.Songs.AnyAsync(s => s.AlbumArtUriFromTrack != null, cancellationToken).ConfigureAwait(false))
            ? await SyncAlbumCoversWithTracksAsync(context, folderId, server, cancellationToken).ConfigureAwait(false)
            : (0, Enumerable.Empty<string>());
        var propagate = hasCovers || albums > 0;
        if (server && propagate)
        {
            var trackCovers = await context.Songs
                .Where(s => s.FolderId == folderId && s.RemoteId != null && s.RemoteCoverArtId == null && s.AlbumArtUriFromTrack != null &&
                            s.Album!.CoverArtUri != null && s.AlbumArtUriFromTrack != s.Album.CoverArtUri)
                .Select(s => s.AlbumArtUriFromTrack!).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
            displaced = displaced.Concat(trackCovers);
        }
        var tracks = propagate
            ? await ApplyAlbumCoversToTracksWithoutArtAsync(context, folderId, cancellationToken).ConfigureAwait(false)
            : 0;
        await DeleteUnreferencedCoverArtAsync(replacedCovers.Concat(displaced), cancellationToken).ConfigureAwait(false);
        return (albums, tracks);
    }

    internal async Task DeleteUnreferencedCoverArtAsync(IEnumerable<string> paths, CancellationToken token)
    {
        var candidates = paths.Distinct(PathCanonicalizer.Comparer).ToArray();
        if (candidates.Length == 0) return;

        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var references = await context.Songs
            .Where(s => s.AlbumArtUriFromTrack != null && candidates.Contains(s.AlbumArtUriFromTrack))
            .Select(s => s.AlbumArtUriFromTrack!)
            .Union(context.Albums
                .Where(a => a.CoverArtUri != null && candidates.Contains(a.CoverArtUri) && a.Songs.Any())
                .Select(a => a.CoverArtUri!))
            .ToListAsync(token).ConfigureAwait(false);

        foreach (var path in candidates.Except(references, PathCanonicalizer.Comparer))
        {
            if (!IsExistingCacheFile(path, _pathConfig.AlbumArtCachePath)) continue;
            try
            {
                _fileSystem.DeleteFile(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Failed to delete unreferenced cover art {FilePath}.", path);
            }
        }
    }

    private static IQueryable<Guid> FolderArtistIds(MusicDbContext context, Guid folderId) =>
        context.SongArtists.Where(sa => sa.Song.FolderId == folderId).Select(sa => sa.ArtistId);

    private static IQueryable<Song> AlbumCoverSources(MusicDbContext context, bool server) =>
        context.Songs.Where(s => s.AlbumArtUriFromTrack != null &&
            (!server || s.RemoteId == null || s.RemoteCoverArtId != null));

    private static IQueryable<Guid> FolderAlbumIds(MusicDbContext context, Guid folderId) =>
        context.Songs.Where(s => s.FolderId == folderId && s.AlbumId != null).Select(s => s.AlbumId!.Value);

    private bool IsExistingCacheFile(string? filePath, string cachePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;

        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cachePath));
            var file = Path.GetFullPath(filePath);
            return root.Equals(Path.GetDirectoryName(file), PathCanonicalizer.Comparison) && _fileSystem.FileExists(filePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not validate cache path for {FilePath}", filePath);
            return false;
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private async Task<(int Updated, IEnumerable<string> Displaced)> SyncAlbumCoversWithTracksAsync(
        MusicDbContext context, Guid folderId, bool server, CancellationToken cancellationToken)
    {
        var folderAlbumIds = FolderAlbumIds(context, folderId);
        var sources = AlbumCoverSources(context, server);
        var candidates = context.Albums
            .Where(a => folderAlbumIds.Contains(a.Id) &&
                        (a.CoverArtUri == null || !sources.Any(s => s.AlbumId == a.Id && s.AlbumArtUriFromTrack == a.CoverArtUri)))
            .Select(a => new
            {
                Album = a,
                TrackArt = sources.Where(s => s.AlbumId == a.Id)
                    .OrderBy(s => s.DiscNumber).ThenBy(s => s.TrackNumber).ThenBy(s => s.FilePath)
                    .Select(s => s.AlbumArtUriFromTrack)
                    .FirstOrDefault()
            });
        var albums = await candidates
            .Where(a => a.TrackArt != null || a.Album.CoverArtUri != null)
            .Select(a => new { a.Album.Id, a.Album.CoverArtUri, a.TrackArt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var changes = albums.Where(a => a.TrackArt != null || !_fileSystem.FileExists(a.CoverArtUri!)).ToList();
        if (changes.Count == 0) return (0, []);
        var ids = changes.Select(a => a.Id).ToArray();
        var updatedCount = await candidates.Where(a => ids.Contains(a.Album.Id))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(a => a.Album.CoverArtUri, a => a.TrackArt)
                .SetProperty(a => a.Album.CoverArtLastCheckedUtc, (DateTime?)null), cancellationToken)
            .ConfigureAwait(false);

        if (updatedCount > 0)
            _logger.LogInformation("Updated the cover of {Count} albums to match their tracks.", updatedCount);
        return (updatedCount, changes.Select(a => a.CoverArtUri).OfType<string>());
    }

    private async Task<int> ApplyAlbumCoversToTracksWithoutArtAsync(MusicDbContext context, Guid folderId, CancellationToken cancellationToken)
    {
        var updatedCount = await context.Database.ExecuteSqlAsync($"""
            WITH missing AS MATERIALIZED (
                SELECT s.rowid AS Track, a.CoverArtUri AS Cover
                FROM Songs s JOIN Albums a ON a.Id = s.AlbumId
                WHERE s.FolderId = {folderId}
                  AND (s.AlbumArtUriFromTrack IS NULL OR
                       (s.RemoteId IS NOT NULL AND s.RemoteCoverArtId IS NULL AND s.AlbumArtUriFromTrack <> a.CoverArtUri
                        AND EXISTS (
                            SELECT 1 FROM Songs owner
                            WHERE owner.AlbumId = a.Id AND owner.AlbumArtUriFromTrack = a.CoverArtUri
                              AND (owner.RemoteId IS NULL OR owner.RemoteCoverArtId IS NOT NULL)
                        )))
                  AND a.CoverArtUri IS NOT NULL AND a.Title <> {Album.UnknownAlbumName}
            ), sources AS (
                SELECT AlbumArtUriFromTrack AS Cover, MIN(rowid) AS Track
                FROM Songs WHERE AlbumArtUriFromTrack IN (SELECT Cover FROM missing)
                GROUP BY AlbumArtUriFromTrack
            )
            UPDATE Songs AS target SET AlbumArtUriFromTrack = missing.Cover,
                LightSwatchId = source.LightSwatchId, DarkSwatchId = source.DarkSwatchId
            FROM missing LEFT JOIN sources ON sources.Cover = missing.Cover
            LEFT JOIN Songs AS source ON source.rowid = sources.Track
            WHERE target.rowid = missing.Track
            """, cancellationToken).ConfigureAwait(false);

        if (updatedCount > 0)
            _logger.LogInformation("Gave {Count} tracks without art their album cover.", updatedCount);
        return updatedCount;
    }
}
