using Nagi.Core.Model;

namespace Nagi.Core.Library;

/// <summary>A search term matches the same song details in every list; a blank one matches all.</summary>
public interface ILibraryReader
{
    /// <returns>The folder with its <see cref="Folder.MusicServer" />, or null.</returns>
    Task<Folder?> GetFolderByIdAsync(Guid folderId);
    Task<bool> HasAnyFolderAsync(CancellationToken token = default);
    Task<IEnumerable<FolderSummary>> GetRootFoldersWithCountsAsync(CancellationToken token = default);
    Task<IReadOnlyList<Folder>> GetRootFoldersOnDiskAsync(CancellationToken token = default);

    /// <summary>With lyrics and artists, for playback.</summary>
    Task<Song?> GetSongByIdAsync(Guid songId);
    Task<Song?> GetSongByFilePathAsync(string filePath);
    Task<IReadOnlySet<Guid>> GetExistingSongIdsAsync(IEnumerable<Guid> songIds);

    Task<IReadOnlyDictionary<Guid, Song>> GetQueueSongsAsync(IEnumerable<Guid> songIds, CancellationToken cancellationToken = default);
    Task<TimeSpan> GetSongsDurationAsync(IEnumerable<Guid> songIds, CancellationToken cancellationToken = default);
    Task<Artist?> GetArtistByNameAsync(string name);

    /// <summary>Most played first.</summary>
    Task<IEnumerable<Album>> GetAlbumsForArtistAsync(Guid artistId);

    Task<Album?> GetAlbumByIdAsync(Guid albumId);
    Task<IEnumerable<GenreSummary>> GetGenreSummariesAsync(CancellationToken token = default);

    Task<Guid?> GetRandomAlbumIdAsync();
    Task<Guid?> GetRandomArtistIdAsync();
    Task<Guid?> GetRandomFolderIdAsync();
    Task<Guid?> GetRandomGenreIdAsync();

    /// <summary>Rows without lyrics.</summary>
    Task<PagedResult<Song>> GetSongsAsync(SongScope scope, string? searchTerm, SongSortOrder sortOrder, int pageNumber,
        int pageSize, CancellationToken token = default);

    /// <summary>Matching sub-folders by name, then matching songs by <paramref name="sortOrder" />.</summary>
    Task<DirectoryPage> GetDirectoryPageAsync(SongScope.Directory directory, string? searchTerm, SongSortOrder sortOrder,
        int pageNumber, int pageSize, CancellationToken token = default);

    /// <summary>In <see cref="GetSongsAsync" />'s order.</summary>
    Task<List<Guid>> GetSongIdsAsync(SongScope scope, string? searchTerm, SongSortOrder sortOrder,
        CancellationToken token = default);

    Task<TimeSpan> GetSongsDurationAsync(SongScope scope, string? searchTerm, CancellationToken token = default);

    Task<PagedResult<Artist>> GetArtistsAsync(string? searchTerm, ArtistSortOrder sortOrder, int pageNumber, int pageSize,
        CancellationToken token = default);

    Task<PagedResult<Album>> GetAlbumsAsync(string? searchTerm, AlbumSortOrder sortOrder, int pageNumber, int pageSize,
        CancellationToken token = default);

    /// <summary>In credit order; only Id and Name.</summary>
    Task<IEnumerable<Artist>> GetArtistsForSongAsync(Guid songId);
}
