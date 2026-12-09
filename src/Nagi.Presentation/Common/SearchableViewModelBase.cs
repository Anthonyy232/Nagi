using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;

namespace Nagi.Presentation.Common;

public abstract partial class SearchableViewModelBase : ObservableObject, IDisposable
{
    protected readonly IDispatcherService _dispatcherService;
    protected readonly ILogger _logger;
    private readonly Debouncer _searchDebouncer = new(TimeSpan.FromMilliseconds(300));

    protected SearchableViewModelBase(IDispatcherService dispatcherService, ILogger logger)
    {
        _dispatcherService = dispatcherService;
        _logger = logger;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchActive))]
    public partial string SearchTerm { get; set; } = string.Empty;

    public bool IsSearchActive => !string.IsNullOrWhiteSpace(SearchTerm);

    partial void OnSearchTermChanged(string value)
    {
        OnSearchTermChangedInternal(value);
        _searchDebouncer.Trigger(ExecuteSearchWithErrorHandlingAsync);
    }

    protected virtual void OnSearchTermChangedInternal(string value)
    {
    }

    [RelayCommand]
    public Task SearchAsync() => _searchDebouncer.RunAsync(ExecuteSearchWithErrorHandlingAsync, immediate: true);

    private async Task ExecuteSearchWithErrorHandlingAsync(CancellationToken token)
    {
        try
        {
            await ExecuteSearchAsync(token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Search failed.");
        }
    }

    protected void CancelPendingSearch() => _searchDebouncer.Cancel();

    protected abstract Task ExecuteSearchAsync(CancellationToken token);

    public virtual void ResetState()
    {
        CancelPendingSearch();
    }

    public virtual void Dispose() => _searchDebouncer.Dispose();
}
