using Nagi.Core.Model;

namespace Nagi.Core.Playlists;

/// <summary>Changing a music server's playlist returns false.</summary>
public interface IPlaylistService
{
    Task<IEnumerable<Playlist>> GetAllPlaylistsAsync(CancellationToken token = default);

    /// <summary>Leaves out empty playlists.</summary>
    Task<Dictionary<Guid, int>> GetAllSongCountsAsync(CancellationToken token = default);

    Task<Playlist?> GetPlaylistByIdAsync(Guid playlistId);

    /// <summary>Rows without lyrics.</summary>
    Task<IEnumerable<Song>> GetSongsInPlaylistOrderedAsync(Guid playlistId, CancellationToken token = default);

    Task<int> GetPlaylistCountAsync();
    Task<Guid?> GetRandomPlaylistIdAsync();

    event EventHandler<PlaylistUpdatedEventArgs>? PlaylistUpdated;

    event EventHandler? PlaylistsChanged;

    /// <exception cref="PlaylistNameTakenException">Another playlist already has the name.</exception>
    Task<Playlist> CreatePlaylistAsync(string name, string? coverImageUri = null);

    /// <summary>Once taken, the first free "Name (2)", "Name (3)"….</summary>
    Task<string> FindFreeNameAsync(string name);

    Task<bool> DeletePlaylistAsync(Guid playlistId);
    /// <exception cref="PlaylistNameTakenException">Another playlist already has the name.</exception>
    Task<bool> RenamePlaylistAsync(Guid playlistId, string newName);
    Task<bool> UpdatePlaylistCoverAsync(Guid playlistId, string? newCoverImageUri);
    Task<bool> AddSongsToPlaylistAsync(Guid playlistId, IEnumerable<Guid> songIds);
    Task<bool> RemoveSongsFromPlaylistAsync(Guid playlistId, IEnumerable<Guid> songIds);
    Task<bool> UpdatePlaylistOrderAsync(Guid playlistId, IEnumerable<Guid> orderedSongIds);

    /// <summary>A null neighbour means the start or the end.</summary>
    Task<bool> MoveSongAsync(Guid playlistId, Guid songId, Guid? previousSongId, Guid? nextSongId);
}
