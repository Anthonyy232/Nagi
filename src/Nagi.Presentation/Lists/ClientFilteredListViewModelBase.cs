using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Platform;
using Nagi.Presentation.Common;

namespace Nagi.Presentation.Lists;

public abstract partial class ClientFilteredListViewModelBase<TItem> : LibraryListViewModelBase
{
    private int _loadVersion;

    protected ClientFilteredListViewModelBase(ILibraryNotifier libraryNotifier, IDispatcherService dispatcherService,
        ILogger logger, TimeProvider? timeProvider = null)
        : base(libraryNotifier, dispatcherService, logger, timeProvider)
    {
        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowEmptyState));
    }

    public ObservableRangeCollection<TItem> Items { get; } = new();

    protected override bool IsListEmpty => Items.Count == 0;

    protected List<TItem> AllItems { get; private set; } = [];

    protected abstract Task<IEnumerable<TItem>> LoadItemsAsync(CancellationToken token);

    protected abstract string SearchName(TItem item);

    protected abstract IEnumerable<TItem> Arrange(IEnumerable<TItem> items);

    public override async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (_isDisposed) return;
        var version = ++_loadVersion;
        var token = BeginLoad(cancellationToken);
        IsLoading = true;
        HasLoadError = false;

        try
        {
            // SQLite's async APIs still perform native I/O, so the query is kept off the UI thread.
            var items = await Task.Run(() => LoadItemsAsync(token), token);
            token.ThrowIfCancellationRequested();
            AllItems = items.ToList();
            _hasLoaded = true;
            ApplyFilter();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _logger.LogDebug("List load was canceled.");
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            _logger.LogError(ex, "Failed to load the list");
            HasLoadError = true;
            AllItems = [];
            Items.Clear();
        }
        finally
        {
            if (version == _loadVersion) IsLoading = false;
        }
    }

    protected void ApplyFilter()
    {
        var term = IsSearchActive ? LibrarySearch.Fold(SearchTerm) : string.Empty;
        var matching = term.Length == 0 ? AllItems : AllItems.Where(item =>
            LibrarySearch.Fold(SearchName(item)).Contains(term, StringComparison.Ordinal));
        Items.ReplaceRange(Arrange(matching));
    }

    protected override Task ExecuteSearchAsync(CancellationToken token) =>
        _dispatcherService.EnqueueAsync(() =>
        {
            if (!token.IsCancellationRequested && !_isDisposed) ApplyFilter();
            return Task.CompletedTask;
        });
}
