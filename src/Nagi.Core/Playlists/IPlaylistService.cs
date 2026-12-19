using Nagi.Core.Model;

namespace Nagi.Core.Playlists;

public interface IPlaylistService
{
    Task<IEnumerable<Playlist>> GetAllPlaylistsAsync(CancellationToken token = default);

    Task<Dictionary<Guid, int>> GetAllSongCountsAsync(CancellationToken token = default);

    Task<Playlist?> GetPlaylistByIdAsync(Guid playlistId);

    Task<IReadOnlyList<PlaylistExportSong>> GetSongsForExportAsync(Guid playlistId, CancellationToken token = default);

    Task<int> GetPlaylistCountAsync();
    Task<Guid?> GetRandomPlaylistIdAsync();

    event EventHandler<PlaylistUpdatedEventArgs>? PlaylistUpdated;

    event EventHandler? PlaylistsChanged;

    Task<Playlist> CreatePlaylistAsync(string name, string? coverImageUri = null);

    Task<string> FindFreeNameAsync(string name);

    Task<bool> DeletePlaylistAsync(Guid playlistId);
    Task<bool> RenamePlaylistAsync(Guid playlistId, string newName);
    Task<bool> UpdatePlaylistCoverAsync(Guid playlistId, string? newCoverImageUri);
    Task<bool> AddSongsToPlaylistAsync(Guid playlistId, IEnumerable<Guid> songIds);
    Task<bool> RemoveSongsFromPlaylistAsync(Guid playlistId, IEnumerable<Guid> songIds);
    Task<bool> UpdatePlaylistOrderAsync(Guid playlistId, IEnumerable<Guid> orderedSongIds);

    Task<bool> MoveSongAsync(Guid playlistId, Guid songId, Guid? previousSongId, Guid? nextSongId);
}
