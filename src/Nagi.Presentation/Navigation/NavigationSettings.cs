using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Navigation;

public static class NavigationSettings
{
    /// <summary>Every destination in menu order, shown or not.</summary>
    public static readonly Setting<List<NavigationItemSetting>> NavigationItems =
        Setting.Json("NavigationItems", DefaultNavigationItems,
            saved => IToggleItem.MergeWithDefaults(saved, DefaultNavigationItems(), item => item.Tag));

    public static readonly Setting<bool> RememberPaneState = Setting.Value("RememberPaneStateEnabled", true);

    /// <summary>Null until the pane state is saved.</summary>
    public static readonly Setting<bool?> LastPaneOpen = new("LastPaneOpen", () => null, stored => stored switch
    {
        bool isOpen => isOpen,
        // Older versions saved the state as text.
        string legacy when bool.TryParse(legacy, out var isOpen) => isOpen,
        _ => null
    }, isOpen => isOpen);

    private static List<NavigationItemSetting> DefaultNavigationItems() =>
    [
        new() { DisplayName = Strings.Settings_Nav_Library, Tag = NavigationTags.Library, Icon = AppIcon.Library, IsEnabled = true },
        new() { DisplayName = Strings.Settings_Nav_Folders, Tag = NavigationTags.Folders, Icon = AppIcon.Folders, IsEnabled = true },
        new() { DisplayName = Strings.Settings_Nav_Playlists, Tag = NavigationTags.Playlists, Icon = AppIcon.Playlists, IsEnabled = true },
        new() { DisplayName = Strings.Settings_Nav_Artists, Tag = NavigationTags.Artists, Icon = AppIcon.Artists, IsEnabled = true },
        new() { DisplayName = Strings.Settings_Nav_Albums, Tag = NavigationTags.Albums, Icon = AppIcon.Albums, IsEnabled = true },
        new() { DisplayName = Strings.Settings_Nav_Genres, Tag = NavigationTags.Genres, Icon = AppIcon.Genres, IsEnabled = true },
        new() { DisplayName = Strings.Settings_Nav_Insights, Tag = NavigationTags.Insights, Icon = AppIcon.Insights, IsEnabled = false },
        new() { DisplayName = Strings.Listening_Favorites, Tag = NavigationTags.Favorites, Icon = AppIcon.Favorites, IsEnabled = false }
    ];
}
