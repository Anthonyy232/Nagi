using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Platform;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Lists;

namespace Nagi.Presentation.Insights;

/// <summary>
///     The Insights "See all" overlay: one category's whole ranking, searchable and paged like the other lists.
/// </summary>
public sealed partial class InsightsSeeAllViewModel : PagedListViewModelBase<InsightsRankedItem>
{
    private readonly Func<TimeRange> _timeRange;

    internal InsightsSeeAllViewModel(Func<TimeRange> timeRange, ILibraryReader libraryReader,
        ILibraryNotifier libraryNotifier, ISettingsService settingsService, IDispatcherService dispatcherService,
        ILogger logger)
        : base(libraryReader, libraryNotifier, settingsService, dispatcherService, logger)
    {
        _timeRange = timeRange;
    }

    /// <summary>The category shown, or <c>null</c> while the overlay is closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    public partial InsightsCategoryViewModel? Category { get; private set; }

    public bool IsOpen => Category is not null;

    public ObservableRangeCollection<InsightsRankedItem> Items { get; } = new();

    internal Task OpenAsync(InsightsCategoryViewModel category)
    {
        Category = category;
        CancelLoad();
        CurrentPage = 1;
        return LoadAsync(CancellationToken.None);
    }

    [RelayCommand]
    private void Close()
    {
        Category = null;
        SearchTerm = string.Empty;
        ResetState();
    }

    protected override async Task<PagedResult<InsightsRankedItem>> LoadPageItemsAsync(int pageNumber, int pageSize,
        CancellationToken token)
    {
        // Page size and sort settings reload the closed overlay too.
        if (Category is not { } category) return new PagedResult<InsightsRankedItem>();

        var page = await category.LoadAsync(_timeRange(), (pageNumber - 1) * pageSize, pageSize, SearchTerm, token);
        return new PagedResult<InsightsRankedItem>
        {
            Items = page.Items,
            TotalCount = page.TotalCount,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
    }

    protected override bool ShouldReloadOnLibraryChange(LibraryChange change) => false;

    protected override string FormatTotalItemsText(PagedResult<InsightsRankedItem> result) => string.Empty;

    protected override void ApplyItemsToCollection(PagedResult<InsightsRankedItem> result, bool append) =>
        Items.AppendOrReplace(result.Items, append);
}
