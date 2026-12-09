using Nagi.Core.Model;

namespace Nagi.Core.Library;

public enum LibraryChangeKind
{
    RootAdded,
    RootRemoved,

    FolderRescanned,

    LibraryRescanned,

    LibraryCleared,

    SongsChanged,

    FavoritesChanged,
    ListenHistoryCleared
}

public sealed record LibraryChange(LibraryChangeKind Kind, Guid? FolderId = null)
{
    public bool AffectsRoots => Kind is LibraryChangeKind.RootAdded or LibraryChangeKind.RootRemoved or LibraryChangeKind.LibraryCleared;

    public bool AddsOrRemovesSongs => Kind is LibraryChangeKind.RootRemoved or LibraryChangeKind.FolderRescanned
        or LibraryChangeKind.LibraryRescanned or LibraryChangeKind.LibraryCleared;

    public bool AffectsSongs => AddsOrRemovesSongs || Kind is LibraryChangeKind.SongsChanged;

    public bool AffectsFolders => AffectsRoots || AddsOrRemovesSongs;

    public bool AffectsFavorites => Kind is LibraryChangeKind.FavoritesChanged;

    public bool AffectsListenHistory => AddsOrRemovesSongs || Kind is LibraryChangeKind.ListenHistoryCleared;
}

public sealed record ArtistImageChange(Guid ArtistId, string? ImagePath, DateTime? ImageModifiedUtc)
{
    public ArtistImageChange(Artist artist) : this(artist.Id, artist.LocalImageCachePath, artist.ImageModifiedUtc)
    {
    }

    public string? ImageUri => ArtworkUri.Versioned(ImagePath, ImageModifiedUtc);
}
