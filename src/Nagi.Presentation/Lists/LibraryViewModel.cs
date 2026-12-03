using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Lists;

public partial class LibraryViewModel : SongListViewModelBase
{
    public LibraryViewModel(
        ILibraryReader libraryReader,
        IListeningService listening,
        ILibraryNotifier libraryNotifier,
        IPlaylistService playlistService,
        IMusicPlaybackService playbackService,
        IMusicNavigationService musicNavigationService,
        IDispatcherService dispatcherService,
        SettingsService settingsService,
        IUIService uiService,
        ILogger<LibraryViewModel> logger,
        TimeProvider? timeProvider = null)
        : base(libraryReader, listening, libraryNotifier, playlistService, playbackService, musicNavigationService, dispatcherService, settingsService, uiService, logger, CommonSortOrders, ListSettings.LibrarySortOrder, timeProvider)
    {
        PageTitle = Strings.LibraryPage_Title;
    }

    protected override SongScope Scope => ShowFavoritesOnly ? SongScope.Favorites : SongScope.Library;
}
