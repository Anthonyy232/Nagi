using Nagi.Core.Model;

namespace Nagi.Core.Library;

public interface ILibraryReader
{
    Task<Folder?> GetFolderByIdAsync(Guid folderId);
    Task<bool> HasAnyFolderAsync(CancellationToken token = default);
    Task<IEnumerable<FolderSummary>> GetRootFoldersWithCountsAsync(CancellationToken token = default);
    Task<IReadOnlyList<Folder>> GetRootFoldersOnDiskAsync(CancellationToken token = default);

    Task<Song?> GetSongByIdAsync(Guid songId);
    Task<IReadOnlyList<Guid?>> GetSongIdsByFilePathsAsync(IReadOnlyList<string> paths, CancellationToken token = default);
    Task<IReadOnlySet<Guid>> GetExistingSongIdsAsync(IEnumerable<Guid> songIds);

    Task<IReadOnlyDictionary<Guid, Song>> GetQueueSongsAsync(IEnumerable<Guid> songIds, CancellationToken cancellationToken = default);
    Task<TimeSpan> GetSongsDurationAsync(IEnumerable<Guid> songIds, CancellationToken cancellationToken = default);
    Task<Artist?> GetArtistByNameAsync(string name);

    Task<IEnumerable<Album>> GetAlbumsForArtistAsync(Guid artistId);

    Task<Album?> GetAlbumByIdAsync(Guid albumId);
    Task<IEnumerable<GenreSummary>> GetGenreSummariesAsync(CancellationToken token = default);

    Task<Guid?> GetRandomAlbumIdAsync();
    Task<Guid?> GetRandomArtistIdAsync();
    Task<Guid?> GetRandomFolderIdAsync();
    Task<Guid?> GetRandomGenreIdAsync();

    Task<PagedResult<Song>> GetSongsAsync(SongScope scope, string? searchTerm, SongSortOrder sortOrder, int pageNumber,
        int pageSize, CancellationToken token = default);

    Task<PagedResult<Song>?> TryGetSongPageByIdsAsync(IReadOnlyList<Guid> orderedIds, int pageNumber, int pageSize,
        CancellationToken token = default);

    Task<DirectoryPage> GetDirectoryPageAsync(SongScope.Directory directory, string? searchTerm, SongSortOrder sortOrder,
        int pageNumber, int pageSize, CancellationToken token = default);

    Task<List<Guid>> GetSongIdsAsync(SongScope scope, string? searchTerm, SongSortOrder sortOrder,
        CancellationToken token = default);

    Task<TimeSpan> GetSongsDurationAsync(SongScope scope, string? searchTerm, CancellationToken token = default);

    Task<PagedResult<Artist>> GetArtistsAsync(string? searchTerm, ArtistSortOrder sortOrder, int pageNumber, int pageSize,
        CancellationToken token = default);

    Task<PagedResult<Album>> GetAlbumsAsync(string? searchTerm, AlbumSortOrder sortOrder, int pageNumber, int pageSize,
        CancellationToken token = default);

    Task<IEnumerable<Artist>> GetArtistsForSongAsync(Guid songId);
}
