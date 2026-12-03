using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;

namespace Nagi.Presentation.Lists;

public partial class GenreViewModel : ClientFilteredListViewModelBase<GenreSummary>, ICollectionViewModel
{
    private static readonly GenreSortOrder[] SortOrders =
        [GenreSortOrder.NameAsc, GenreSortOrder.NameDesc, GenreSortOrder.SongCountAsc, GenreSortOrder.SongCountDesc];

    private readonly ILibraryReader _libraryReader;
    private readonly IMusicPlaybackService _musicPlaybackService;
    private readonly IMusicNavigationService _navigationService;
    private readonly IUIService _uiService;

    public GenreViewModel(ILibraryReader libraryReader, ILibraryNotifier libraryNotifier, IMusicPlaybackService musicPlaybackService,
        IMusicNavigationService navigationService, SettingsService settingsService, IDispatcherService dispatcherService, IUIService uiService,
        ILogger<GenreViewModel> logger, TimeProvider? timeProvider = null)
        : base(libraryNotifier, dispatcherService, logger, timeProvider)
    {
        _libraryReader = libraryReader;
        _musicPlaybackService = musicPlaybackService;
        _navigationService = navigationService;
        _uiService = uiService;
        Sort = new SortOrderSelection<GenreSortOrder>(SortOrders, ListSettings.GenresSortOrder, settingsService, () =>
        {
            ApplyFilter();
            return Task.CompletedTask;
        }, logger);
    }

    public SortOrderSelection<GenreSortOrder> Sort { get; }

    // Song counts per genre change only when songs do.
    protected override bool ShouldReloadOnLibraryChange(LibraryChange change) => change.AffectsSongs;

    protected override async Task<IEnumerable<GenreSummary>> LoadItemsAsync(CancellationToken token) =>
        await _libraryReader.GetGenreSummariesAsync(token);

    protected override bool MatchesSearch(GenreSummary genre, string searchTerm) =>
        genre.Name.Contains(searchTerm, StringComparison.OrdinalIgnoreCase);

    protected override IEnumerable<GenreSummary> Arrange(IEnumerable<GenreSummary> items) => Sort.Current switch
    {
        GenreSortOrder.NameDesc => items.OrderByDescending(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Id),
        GenreSortOrder.SongCountDesc => items.OrderByDescending(g => g.SongCount).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Id),
        GenreSortOrder.SongCountAsc => items.OrderBy(g => g.SongCount).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Id),
        _ => items.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Id)
    };

    public void OpenGenre(GenreSummary genre) => _navigationService.OpenGenre(genre.Id, genre.Name);

    void ICollectionViewModel.Open(object item) => OpenGenre((GenreSummary)item);

    ISortOrderSelection? ICollectionViewModel.Sort => Sort;

    [RelayCommand]
    private async Task PlayGenreAsync(Guid genreId)
    {
        if (IsLoading || genreId == Guid.Empty) return;

        await UserAction.RunAsync(() => _musicPlaybackService.PlayScopeAsync(new SongScope.Genre(genreId)), _logger, _uiService);
    }

    [RelayCommand]
    private async Task PlayRandomAsync()
    {
        if (IsLoading) return;

        await UserAction.RunAsync(async () =>
        {
            if (await _libraryReader.GetRandomGenreIdAsync() is { } id) await _musicPlaybackService.PlayScopeAsync(new SongScope.Genre(id));
        }, _logger, _uiService);
    }
}
