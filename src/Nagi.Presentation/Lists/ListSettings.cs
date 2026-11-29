using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.Playlists;
using Nagi.Core.Settings;

namespace Nagi.Presentation.Lists;

public static class ListSettings
{
    public static readonly Setting<SongListColumns> SongListColumns = new("SongListColumns", DefaultSongListColumns,
        stored => stored is int columns ? (SongListColumns)columns : DefaultSongListColumns(),
        columns => (int)columns);

    public static readonly Setting<bool> ShowSongListHeader = Setting.Value("ShowSongListHeader", true);

    /// <summary>0 shows every song on one page.</summary>
    public static readonly Setting<int> SongsPerPage = Setting.Value("SongsPerPage", 50);

    /// <summary>The values <see cref="SongsPerPage" /> offers, smallest first.</summary>
    public static IReadOnlyList<int> PageSizeOptions { get; } = [25, 50, 100, 250, 500, 0];

    public static readonly Setting<SongSortOrder> LibrarySortOrder = Setting.EnumName("SortOrder_Library", SongSortOrder.TitleAsc);
    public static readonly Setting<AlbumSortOrder> AlbumsSortOrder = Setting.EnumName("SortOrder_Albums", AlbumSortOrder.ArtistAsc);
    public static readonly Setting<ArtistSortOrder> ArtistsSortOrder = Setting.EnumName("SortOrder_Artists", ArtistSortOrder.NameAsc);
    public static readonly Setting<GenreSortOrder> GenresSortOrder = Setting.EnumName("SortOrder_Genres", GenreSortOrder.NameAsc);
    public static readonly Setting<PlaylistSortOrder> PlaylistsSortOrder = Setting.EnumName("SortOrder_Playlists", PlaylistSortOrder.NameAsc);
    public static readonly Setting<SongSortOrder> FolderViewSortOrder = Setting.EnumName("SortOrder_FolderView", SongSortOrder.TitleAsc);
    public static readonly Setting<SongSortOrder> AlbumViewSortOrder = Setting.EnumName("SortOrder_AlbumView", SongSortOrder.TrackNumberAsc);
    public static readonly Setting<SongSortOrder> ArtistViewSortOrder = Setting.EnumName("SortOrder_ArtistView", SongSortOrder.AlbumAsc);
    public static readonly Setting<SongSortOrder> GenreViewSortOrder = Setting.EnumName("SortOrder_GenreView", SongSortOrder.TitleAsc);

    private static SongListColumns DefaultSongListColumns() =>
        Lists.SongListColumns.Title | Lists.SongListColumns.Artist | Lists.SongListColumns.Album |
        Lists.SongListColumns.Year | Lists.SongListColumns.Duration;
}
