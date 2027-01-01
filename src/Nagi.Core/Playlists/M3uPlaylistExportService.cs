using Nagi.Core.Model;
using System.Text;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Platform;

namespace Nagi.Core.Playlists;

public class M3uPlaylistExportService : IPlaylistExportService
{
    private readonly ILibraryReader _libraryReader;
    private readonly IPlaylistService _playlistService;
    private readonly ILogger<M3uPlaylistExportService> _logger;

    public M3uPlaylistExportService(
        ILibraryReader libraryReader,
        IPlaylistService playlistService,
        ILogger<M3uPlaylistExportService> logger)
    {
        _libraryReader = libraryReader;
        _playlistService = playlistService;
        _logger = logger;
    }

    private async Task<PlaylistImportResult> ImportPlaylistAsync(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                _logger.LogWarning("M3U file not found: {FilePath}", filePath);
                return new PlaylistImportResult(false, 0, 0);
            }

            var m3uDirectory = Path.GetDirectoryName(Path.GetFullPath(filePath))!;

            var matchedSongIds = new List<Guid>();
            var seen = new HashSet<Guid>();
            var unmatchedCount = 0;

            var entries = File.ReadLinesAsync(filePath, Encoding.UTF8)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0 && !line.StartsWith('#'));
            await foreach (var batch in entries.Chunk(512).ConfigureAwait(false))
            {
                var paths = new List<string>(batch.Length);
                foreach (var entry in batch)
                {
                    if (ResolveSongPath(entry, m3uDirectory) is { } path)
                        paths.Add(path);
                    else
                        unmatchedCount++;
                }

                if (paths.Count == 0) continue;
                var ids = await _libraryReader.GetSongIdsByFilePathsAsync(paths).ConfigureAwait(false);
                for (var i = 0; i < ids.Count; i++)
                {
                    if (ids[i] is { } id)
                    {
                        if (seen.Add(id)) matchedSongIds.Add(id);
                    }
                    else
                    {
                        unmatchedCount++;
                        _logger.LogDebug("Could not match path to library: {Path}", paths[i]);
                    }
                }
            }

            if (matchedSongIds.Count == 0)
            {
                _logger.LogWarning("No songs matched during import of {FilePath}", filePath);
                return new PlaylistImportResult(false, 0, unmatchedCount);
            }

            var name = await _playlistService.FindFreeNameAsync(Path.GetFileNameWithoutExtension(filePath)).ConfigureAwait(false);
            var playlist = await _playlistService.CreatePlaylistAsync(name).ConfigureAwait(false);
            var songsAdded = false;
            try
            {
                songsAdded = await _playlistService.AddSongsToPlaylistAsync(playlist.Id, matchedSongIds).ConfigureAwait(false);
            }
            finally
            {
                if (!songsAdded) await _playlistService.DeletePlaylistAsync(playlist.Id).ConfigureAwait(false);
            }

            if (!songsAdded)
            {
                _logger.LogWarning("Failed to add imported songs to playlist {PlaylistId}", playlist.Id);
                return new PlaylistImportResult(false, matchedSongIds.Count, unmatchedCount);
            }

            _logger.LogInformation(
                "Imported playlist '{PlaylistName}' from {FilePath}: {Matched} matched, {Unmatched} unmatched",
                name, filePath, matchedSongIds.Count, unmatchedCount);

            return new PlaylistImportResult(true, matchedSongIds.Count, unmatchedCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import playlist from {FilePath}", filePath);
            return new PlaylistImportResult(false, 0, 0);
        }
    }

    private string? ResolveSongPath(string entry, string playlistDirectory)
    {
        try
        {
            // Decode only explicit URIs. Literal file paths may contain '%' or '#'.
            if (!Path.IsPathRooted(entry) && (entry.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
                entry.Contains("://", StringComparison.Ordinal)))
            {
                if (!Uri.TryCreate(entry, UriKind.Absolute, out var uri) || !uri.IsFile)
                    return null;

                entry = uri.LocalPath;
                if (!Path.IsPathFullyQualified(entry) || string.IsNullOrEmpty(Path.GetFileName(entry)))
                    return null;
            }

            return Path.GetFullPath(entry, playlistDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _logger.LogDebug(ex, "Skipping invalid playlist entry {Path}", entry);
            return null;
        }
    }

    public async Task<BatchExportResult> ExportAllPlaylistsAsync(string directoryPath)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);

            var playlists = await _playlistService.GetAllPlaylistsAsync().ConfigureAwait(false);
            var playlistList = playlists.ToList();

            if (playlistList.Count == 0)
            {
                return new BatchExportResult(false, 0, 0, Resources.Strings.Error_NoPlaylistsToExport);
            }

            var exportedCount = 0;
            var totalSongs = 0;
            var portableFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var playlist in playlistList)
            {
                var songs = await _playlistService.GetSongsForExportAsync(playlist.Id).ConfigureAwait(false);

                if (songs.Count == 0)
                {
                    _logger.LogDebug("Skipping playlist '{PlaylistName}': it has no songs on this PC", playlist.Name);
                    continue;
                }

                var filePath = GetUniqueBatchExportPath(directoryPath, playlist.Name, portableFileNames);

                if (await ExportLoadedPlaylistAsync(playlist, songs, filePath).ConfigureAwait(false))
                {
                    exportedCount++;
                    totalSongs += songs.Count;
                }
            }

            _logger.LogInformation("Batch exported {Count} playlists with {Songs} total songs to {Directory}",
                exportedCount, totalSongs, directoryPath);

            return new BatchExportResult(exportedCount > 0, exportedCount, totalSongs);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to batch export playlists to {DirectoryPath}", directoryPath);
            return new BatchExportResult(false, 0, 0, Resources.Strings.Error_PlaylistsExportFailed);
        }
    }

    private async Task<bool> ExportLoadedPlaylistAsync(
        Playlist playlist,
        IReadOnlyList<PlaylistExportSong> songs,
        string filePath)
    {
        try
        {
            await File.WriteAllLinesAsync(filePath, GetPlaylistLines(playlist, songs), Encoding.UTF8).ConfigureAwait(false);

            _logger.LogInformation("Exported playlist '{PlaylistName}' with {SongCount} songs to {FilePath}",
                playlist.Name, songs.Count, filePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Failed to export playlist {PlaylistId} to {FilePath}", playlist.Id, filePath);
            return false;
        }
    }

    private static IEnumerable<string> GetPlaylistLines(Playlist playlist, IEnumerable<PlaylistExportSong> songs)
    {
        yield return "#EXTM3U";
        yield return $"#PLAYLIST:{playlist.Name.ReplaceLineEndings(" ")}";
        foreach (var song in songs)
        {
            yield return $"#EXTINF:{song.DurationTicks / TimeSpan.TicksPerSecond},{song.ArtistName.ReplaceLineEndings(" ")} - {song.Title.ReplaceLineEndings(" ")}";
            yield return song.FilePath;
        }
    }

    internal static string GetUniqueBatchExportPath(
        string directoryPath,
        string playlistName,
        HashSet<string> reservedFileNames)
    {
        var safeName = FileNameHelper.SanitizeFileName(playlistName, "playlist");
        var stem = safeName.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && stem[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(stem[3]))
            safeName = "_" + safeName;

        const int maxBaseNameLength = 200;
        if (safeName.Length > maxBaseNameLength)
        {
            safeName = safeName[..maxBaseNameLength].TrimEnd();
        }

        var fileName = $"{safeName}.m3u8";
        for (var suffix = 2; !reservedFileNames.Add(fileName); suffix++)
        {
            fileName = $"{safeName} ({suffix}).m3u8";
        }

        return Path.Combine(directoryPath, fileName);
    }

    public async Task<BatchImportResult> ImportMultiplePlaylistsAsync(IEnumerable<string> filePaths)
    {
        var importedCount = 0;
        var totalMatched = 0;
        var totalUnmatched = 0;
        var failedCount = 0;

        foreach (var filePath in filePaths)
        {
            var result = await ImportPlaylistAsync(filePath).ConfigureAwait(false);
            totalUnmatched += result.UnmatchedSongs;

            if (result.Success)
            {
                importedCount++;
                totalMatched += result.MatchedSongs;
            }
            else
            {
                failedCount++;
            }
        }

        _logger.LogInformation(
            "Batch imported {Count} playlists: {Matched} matched, {Unmatched} unmatched, {Failed} failed",
            importedCount, totalMatched, totalUnmatched, failedCount);

        return new BatchImportResult(importedCount, totalMatched, totalUnmatched, failedCount);
    }
}
