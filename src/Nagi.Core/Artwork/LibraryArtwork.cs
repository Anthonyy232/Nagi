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

    internal async Task<int> UpdateMissingArtistImagesFromFoldersAsync(Guid folderId, MediaFileFinder finder,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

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
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var parents = directories.Select(Path.GetDirectoryName).OfType<string>()
            .Where(parent => parent.Length > 0 && !string.IsNullOrEmpty(Path.GetDirectoryName(parent)));

        foreach (var dir in parents.Concat(directories).Distinct(StringComparer.OrdinalIgnoreCase))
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
                    _fileSystem.DeleteFile(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Failed to delete images for removed artist {ArtistId}.", artistId);
            }
        }
    }

    internal async Task<(int Albums, int Tracks)> UpdateAlbumCoversAsync(Guid folderId, IEnumerable<string> replacedCovers,
        bool keepAlbumCovers, CancellationToken cancellationToken)
    {
        var albums = keepAlbumCovers ? 0 : await SyncAlbumCoversWithTracksAsync(folderId, cancellationToken).ConfigureAwait(false);
        var tracks = await ApplyAlbumCoversToTracksWithoutArtAsync(folderId, cancellationToken).ConfigureAwait(false);
        await DeleteUnreferencedCoverArtAsync(replacedCovers, cancellationToken).ConfigureAwait(false);
        return (albums, tracks);
    }

    internal async Task DeleteUnreferencedCoverArtAsync(IEnumerable<string> paths, CancellationToken token)
    {
        var candidates = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        await using var context = await _contextFactory.CreateDbContextAsync(token).ConfigureAwait(false);
        var references = await context.Songs
            .Where(s => s.AlbumArtUriFromTrack != null && candidates.Contains(s.AlbumArtUriFromTrack))
            .Select(s => s.AlbumArtUriFromTrack!)
            .Union(context.Albums
                .Where(a => a.CoverArtUri != null && candidates.Contains(a.CoverArtUri) && a.Songs.Any())
                .Select(a => a.CoverArtUri!))
            .ToListAsync(token).ConfigureAwait(false);

        foreach (var path in candidates.Except(references, StringComparer.OrdinalIgnoreCase))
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

    private static IQueryable<Guid> FolderAlbumIds(MusicDbContext context, Guid folderId) =>
        context.Songs.Where(s => s.FolderId == folderId && s.AlbumId != null).Select(s => s.AlbumId!.Value);

    private bool IsExistingCacheFile(string? filePath, string cachePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;

        try
        {
            return PathCanonicalizer.IsSameOrInside(Path.GetFullPath(filePath), Path.GetFullPath(cachePath))
                   && _fileSystem.FileExists(filePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not validate cache path for {FilePath}", filePath);
            return false;
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private async Task<int> SyncAlbumCoversWithTracksAsync(Guid folderId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var folderAlbumIds = FolderAlbumIds(context, folderId);
        var albums = await context.Albums
            .Where(a => folderAlbumIds.Contains(a.Id) &&
                        (a.CoverArtUri == null || !a.Songs.Any(s => s.AlbumArtUriFromTrack == a.CoverArtUri)))
            .Select(a => new
            {
                a.Id,
                a.CoverArtUri,
                TrackArt = a.Songs
                    .Where(s => s.AlbumArtUriFromTrack != null)
                    .OrderBy(s => s.DiscNumber).ThenBy(s => s.TrackNumber).ThenBy(s => s.FilePath)
                    .Select(s => s.AlbumArtUriFromTrack)
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var updatedCount = 0;
        var replacedCovers = new List<string>();
        foreach (var album in albums)
        {
            if (album.TrackArt is null && (album.CoverArtUri is null || _fileSystem.FileExists(album.CoverArtUri)))
                continue;

            updatedCount += await context.Albums.Where(a => a.Id == album.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(a => a.CoverArtUri, album.TrackArt)
                    .SetProperty(a => a.CoverArtLastCheckedUtc, (DateTime?)null), cancellationToken)
                .ConfigureAwait(false);
            if (album.CoverArtUri is not null) replacedCovers.Add(album.CoverArtUri);
        }

        await DeleteUnreferencedCoverArtAsync(replacedCovers, cancellationToken).ConfigureAwait(false);
        if (updatedCount > 0)
            _logger.LogInformation("Updated the cover of {Count} albums to match their tracks.", updatedCount);
        return updatedCount;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.QueryExpressionsAreKept)]
    private async Task<int> ApplyAlbumCoversToTracksWithoutArtAsync(Guid folderId, CancellationToken cancellationToken)
    {
        var unknownAlbum = Album.UnknownAlbumName;
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var tracksWithoutArt = context.Songs.Where(s => s.FolderId == folderId && s.AlbumArtUriFromTrack == null &&
                                                        s.Album != null && s.Album.CoverArtUri != null &&
                                                        s.Album.Title != unknownAlbum);
        var covers = await tracksWithoutArt.Select(s => s.Album!.CoverArtUri!).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var updatedCount = 0;
        foreach (var cover in covers)
        {
            var swatches = await context.Songs.Where(s => s.AlbumArtUriFromTrack == cover)
                .Select(s => new { s.LightSwatchId, s.DarkSwatchId })
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var lightSwatchId = swatches?.LightSwatchId;
            var darkSwatchId = swatches?.DarkSwatchId;

            updatedCount += await tracksWithoutArt.Where(s => s.Album!.CoverArtUri == cover)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(s => s.AlbumArtUriFromTrack, cover)
                    .SetProperty(s => s.LightSwatchId, lightSwatchId)
                    .SetProperty(s => s.DarkSwatchId, darkSwatchId), cancellationToken)
                .ConfigureAwait(false);
        }

        if (updatedCount > 0)
            _logger.LogInformation("Gave {Count} tracks without art their album cover.", updatedCount);
        return updatedCount;
    }
}
