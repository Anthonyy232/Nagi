using Nagi.Core.Model;

namespace Nagi.Core.Library;

public abstract record SongScope
{
    private SongScope()
    {
    }

    public static SongScope Library { get; } = new LibraryScope();

    public static SongScope Favorites { get; } = new FavoritesScope();

    public sealed record LibraryScope : SongScope;

    public sealed record FavoritesScope : SongScope;

    public sealed record Album(Guid AlbumId) : SongScope;

    public sealed record Artist(Guid ArtistId) : SongScope;

    public sealed record Genre(Guid GenreId) : SongScope;

    public sealed record Playlist(Guid PlaylistId) : SongScope;

    public sealed record Folder(Guid RootFolderId) : SongScope;

    public sealed record Directory(Guid RootFolderId, string Path) : SongScope;

    public sealed record DirectoryTree(Guid RootFolderId, string Path) : SongScope;
}
