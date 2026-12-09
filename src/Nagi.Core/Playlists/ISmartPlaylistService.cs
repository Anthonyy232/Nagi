using Nagi.Core.Library;
using Nagi.Core.Model;

namespace Nagi.Core.Playlists;

public interface ISmartPlaylistService
{
    event EventHandler<PlaylistUpdatedEventArgs>? PlaylistUpdated;

    event EventHandler? PlaylistsChanged;

    Task<SmartPlaylist> CreateSmartPlaylistAsync(SmartPlaylist playlist);
    Task<bool> DeleteSmartPlaylistAsync(Guid smartPlaylistId);
    Task<SmartPlaylist?> UpdateSmartPlaylistAsync(SmartPlaylist playlist);
    Task<SmartPlaylist?> GetSmartPlaylistByIdAsync(Guid smartPlaylistId);
    Task<IEnumerable<SmartPlaylist>> GetAllSmartPlaylistsAsync();

    Task<IReadOnlyList<SmartPlaylist>> GetPinnedSmartPlaylistsAsync();
    Task<bool> RenameSmartPlaylistAsync(Guid smartPlaylistId, string newName);
    Task<bool> UpdateSmartPlaylistCoverAsync(Guid smartPlaylistId, string? newCoverImageUri);

    Task<Guid?> GetRandomSmartPlaylistIdAsync();
    Task<int> GetSmartPlaylistCountAsync();

    Task<bool> SetSortOrderAsync(Guid smartPlaylistId, SongSortOrder sortOrder);

    Task<PagedResult<Song>> GetMatchingSongsPagedAsync(Guid smartPlaylistId, int pageNumber, int pageSize, string? searchTerm = null, SongSortOrder? sortOrder = null, int? shuffleSeed = null, CancellationToken token = default);

    Task<int> GetMatchingSongCountAsync(SmartPlaylist smartPlaylist, CancellationToken token = default);

    Task<List<Guid>> GetMatchingSongIdsAsync(Guid smartPlaylistId, string? searchTerm = null, SongSortOrder? sortOrder = null, int? shuffleSeed = null, CancellationToken token = default);

    Task<Dictionary<Guid, int>> GetAllMatchingSongCountsAsync();
}
