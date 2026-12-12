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

public sealed partial class InsightsSeeAllViewModel : PagedListViewModelBase<InsightsRankedItem>
{
    private readonly Func<TimeRange> _timeRange;

    internal InsightsSeeAllViewModel(Func<TimeRange> timeRange, ILibraryNotifier libraryNotifier,
        SettingsService settingsService, IDispatcherService dispatcherService, ILogger logger)
        : base(libraryNotifier, settingsService, dispatcherService, logger)
    {
        _timeRange = timeRange;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    public partial InsightsCategoryViewModel? Category { get; private set; }

    public bool IsOpen => Category is not null;

    public ObservableRangeCollection<InsightsRankedItem> Items { get; } = new();

    internal Task OpenAsync(InsightsCategoryViewModel category)
    {
        CancelLoad();
        Items.Clear();
        TotalItemCount = 0;
        TotalPages = 1;
        CurrentPage = 1;
        Category = category;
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
