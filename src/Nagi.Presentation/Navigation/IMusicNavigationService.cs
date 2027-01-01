using Nagi.Core.Model;

namespace Nagi.Presentation.Navigation;

public interface IMusicNavigationService
{
    void OpenAlbum(Guid albumId);

    Task OpenAlbumAsync(Song song);

    void OpenArtist(Guid artistId);

    Task OpenArtistAsync(ArtistNavigationRequest request);

    void OpenGenre(Guid genreId, string name);

    void OpenFolder(Guid folderId, string name);

    Task ShowInFolderAsync(Song song);

    void OpenPlaylist(Guid playlistId, string name, string? coverImageUri);

    void OpenSmartPlaylist(Guid smartPlaylistId, string name, string? coverImageUri);
}
