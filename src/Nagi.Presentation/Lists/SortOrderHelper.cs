using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Model;
using Nagi.Core.Playlists;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Lists;

public static class SortOrderHelper
{
    /// <summary>The order as a sort menu lists it.</summary>
    public static string GetLabel(Enum sortOrder) => sortOrder switch
    {
        SongSortOrder.TitleAsc => Strings.SortOrder_TitleAsc,
        SongSortOrder.TitleDesc => Strings.SortOrder_TitleDesc,
        SongSortOrder.AlbumAsc => Strings.SortOrder_AlbumAsc,
        SongSortOrder.AlbumDesc => Strings.SortOrder_AlbumDesc,
        SongSortOrder.YearAsc => Strings.SortOrder_YearOldest,
        SongSortOrder.YearDesc => Strings.SortOrder_YearNewest,
        SongSortOrder.FileCreatedDateAsc => Strings.SortOrder_DateCreatedOldest,
        SongSortOrder.FileCreatedDateDesc => Strings.SortOrder_DateCreatedNewest,
        SongSortOrder.FileModifiedDateAsc => Strings.SortOrder_DateModifiedOldest,
        SongSortOrder.FileModifiedDateDesc => Strings.SortOrder_DateModifiedNewest,
        SongSortOrder.ArtistAsc => Strings.SortOrder_ArtistAsc,
        SongSortOrder.ArtistDesc => Strings.SortOrder_ArtistDesc,
        SongSortOrder.TrackNumberAsc => Strings.SortOrder_TrackNumberAsc,
        SongSortOrder.TrackNumberDesc => Strings.SortOrder_TrackNumberDesc,
        SongSortOrder.PlayCountAsc => Strings.SortOrder_FewestPlays,
        SongSortOrder.PlayCountDesc => Strings.SortOrder_MostPlays,
        SongSortOrder.LastPlayedAsc => Strings.SortOrder_LastPlayedOldest,
        SongSortOrder.LastPlayedDesc => Strings.SortOrder_LastPlayedNewest,
        SongSortOrder.DateAddedAsc => Strings.SortOrder_DateAddedOldest,
        SongSortOrder.DateAddedDesc => Strings.SortOrder_DateAddedNewest,
        SongSortOrder.DurationAsc => Strings.SortOrder_DurationShortest,
        SongSortOrder.DurationDesc => Strings.SortOrder_DurationLongest,
        SongSortOrder.BpmAsc => Strings.SortOrder_BpmSlowest,
        SongSortOrder.BpmDesc => Strings.SortOrder_BpmFastest,
        SongSortOrder.TagAsc => Strings.SortOrder_CustomTagAsc,
        SongSortOrder.TagDesc => Strings.SortOrder_CustomTagDesc,
        SongSortOrder.Random => Strings.Label_Random,
        SongSortOrder.PlaylistOrder => Strings.Label_ManualOrder,

        PlaylistSortOrder.NameDesc => Strings.SortOrder_TitleDesc,
        PlaylistSortOrder.DateCreatedDesc => Strings.SortOrder_DateCreatedNewest,
        PlaylistSortOrder.DateCreatedAsc => Strings.SortOrder_DateCreatedOldest,
        PlaylistSortOrder.DateModifiedDesc => Strings.SortOrder_DateModifiedNewest,
        PlaylistSortOrder.DateModifiedAsc => Strings.SortOrder_DateModifiedOldest,
        PlaylistSortOrder => Strings.SortOrder_TitleAsc,

        GenreSortOrder.NameDesc => Strings.SortOrder_TitleDesc,
        GenreSortOrder.SongCountDesc => Strings.SortOrder_MostSongs,
        GenreSortOrder.SongCountAsc => Strings.SortOrder_FewestSongs,
        GenreSortOrder => Strings.SortOrder_TitleAsc,

        ArtistSortOrder.NameDesc => Strings.SortOrder_ArtistDesc,
        ArtistSortOrder.SongCountDesc => Strings.SortOrder_MostSongs,
        ArtistSortOrder.SongCountAsc => Strings.SortOrder_FewestSongs,
        ArtistSortOrder => Strings.SortOrder_ArtistAsc,

        AlbumSortOrder.ArtistDesc => Strings.SortOrder_ArtistDesc,
        AlbumSortOrder.AlbumTitleAsc => Strings.SortOrder_AlbumAsc,
        AlbumSortOrder.AlbumTitleDesc => Strings.SortOrder_AlbumDesc,
        AlbumSortOrder.YearDesc => Strings.SortOrder_YearNewest,
        AlbumSortOrder.YearAsc => Strings.SortOrder_YearOldest,
        AlbumSortOrder.SongCountDesc => Strings.SortOrder_MostSongs,
        AlbumSortOrder.SongCountAsc => Strings.SortOrder_FewestSongs,
        AlbumSortOrder => Strings.SortOrder_ArtistAsc,

        SortMetric.PlayCount => Strings.InsightsPage_SortBy_PlayCount,
        SortMetric.Duration => Strings.InsightsPage_SortBy_Duration,

        _ => Strings.SortOrder_TitleAsc
    };

    /// <summary>The order as a list's sort button names it.</summary>
    public static string GetDisplayName(Enum sortOrder) =>
        sortOrder is SongSortOrder.PlaylistOrder ? Strings.Label_ManualOrder : ResourceFormatter.Format(Strings.SortBy_Format, GetLabel(sortOrder));
}
