using Nagi.Presentation.Navigation;
using Nagi.WinUI.Pages;

namespace Nagi.WinUI.Services.Implementations;

internal static class AppDestinations
{
    public const string SettingsTag = "Settings";

    private static readonly Dictionary<string, (Type Page, object? Parameter)> MenuPages = new()
    {
        [NavigationTags.Library] = (typeof(LibraryPage), null),
        [NavigationTags.Favorites] = (typeof(LibraryPage), NavigationTags.Favorites),
        [NavigationTags.Folders] = (typeof(FolderPage), null),
        [NavigationTags.Playlists] = (typeof(PlaylistPage), null),
        [NavigationTags.Artists] = (typeof(ArtistPage), null),
        [NavigationTags.Albums] = (typeof(AlbumPage), null),
        [NavigationTags.Genres] = (typeof(GenrePage), null),
        [NavigationTags.Insights] = (typeof(InsightsPage), null),
        [SettingsTag] = (typeof(SettingsPage), null)
    };

    private static readonly (Type Parameter, Type Page, string MenuTag)[] DetailPages =
    [
        (typeof(AlbumViewNavigationParameter), typeof(AlbumViewPage), NavigationTags.Albums),
        (typeof(ArtistViewNavigationParameter), typeof(ArtistViewPage), NavigationTags.Artists),
        (typeof(FolderSongViewNavigationParameter), typeof(FolderSongViewPage), NavigationTags.Folders),
        (typeof(GenreViewNavigationParameter), typeof(GenreViewPage), NavigationTags.Genres),
        (typeof(PlaylistSongViewNavigationParameter), typeof(PlaylistSongViewPage), NavigationTags.Playlists),
        (typeof(SmartPlaylistSongViewNavigationParameter), typeof(SmartPlaylistSongViewPage), NavigationTags.Playlists)
    ];

    public static bool TryGetMenuPage(string tag, out Type page, out object? parameter)
    {
        var found = MenuPages.TryGetValue(tag, out var destination);
        (page, parameter) = destination;
        return found;
    }

    public static string? GetMenuTag(Type? page, object? parameter) =>
        MenuPages.FirstOrDefault(entry => entry.Value.Page == page && Equals(entry.Value.Parameter, parameter)).Key
        ?? DetailPages.FirstOrDefault(entry => entry.Page == page).MenuTag;

    public static bool ShowsBackButton(Type page) =>
        page == typeof(LyricsPage) || DetailPages.Any(entry => entry.Page == page);

    public static Type GetDetailPage(INavigationParameter parameter) =>
        DetailPages.FirstOrDefault(entry => entry.Parameter == parameter.GetType()).Page
        ?? throw new ArgumentException($"No page accepts {parameter.GetType().Name}.", nameof(parameter));
}
