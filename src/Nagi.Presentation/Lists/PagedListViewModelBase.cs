using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Platform;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Lists;

public abstract partial class PagedListViewModelBase<TItem> : LibraryListViewModelBase, IPagedListViewModel
{
    protected readonly SettingsService _settingsService;

    private readonly Lock _loadLock = new();

    private bool _pendingReload;

    [ObservableProperty] public partial string TotalItemsText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNextPage), nameof(HasPreviousPage))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand), nameof(PreviousPageCommand))]
    public partial int CurrentPage { get; set; } = 1;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNextPage))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    public partial int TotalPages { get; set; } = 1;

    public PageSizeSelection PageSize { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPaginate), nameof(ShowEmptyState))]
    public partial int TotalItemCount { get; set; }

    protected override bool IsListEmpty => TotalItemCount == 0;

    public bool CanPaginate => PageSizeSelection.IsUsefulFor(TotalItemCount);

    public bool HasNextPage => IsPaged && CurrentPage < TotalPages;
    public bool HasPreviousPage => IsPaged && CurrentPage > 1;

    protected virtual bool IsPaged => PageSize.Size != 0;

    private int FetchSize => IsPaged ? PageSize.Size : Paging.MaxPageSize;

    protected PagedListViewModelBase(
        ILibraryNotifier libraryNotifier,
        SettingsService settingsService,
        IDispatcherService dispatcherService,
        ILogger logger,
        TimeProvider? timeProvider = null)
        : base(libraryNotifier, dispatcherService, logger, timeProvider)
    {
        _settingsService = settingsService;
        PageSize = new PageSizeSelection(settingsService, dispatcherService);
        PageSize.Changed += ReloadFromFirstPage;
        _settingsService.SettingChanged += OnSettingChanged;
    }

    protected abstract Task<PagedResult<TItem>> LoadPageItemsAsync(int pageNumber, int pageSize, CancellationToken token);

    protected abstract string FormatTotalItemsText(PagedResult<TItem> result);

    protected virtual string LoadErrorText => Strings.Generic_Error;

    protected virtual void OnPageLoaded() { }

    protected virtual Task OnAuxiliaryLoadAsync(CancellationToken token) => Task.CompletedTask;

    protected virtual void ApplyItemsToCollection(PagedResult<TItem> result, bool append) { }

    protected void ProcessPagedResult(PagedResult<TItem> result, CancellationToken token)
    {
        if (token.IsCancellationRequested || _isDisposed) return;

        _dispatcherService.TryEnqueue(() => ApplyPagedResult(result, append: false, token));
    }

    private void ApplyPagedResult(PagedResult<TItem> result, bool append, CancellationToken token)
    {
        if (token.IsCancellationRequested || _isDisposed || _pendingReload) return;

        _hasLoaded = true;
        TotalPages = IsPaged ? Math.Max(1, result.TotalPages) : 1;
        CurrentPage = IsPaged
            ? Math.Clamp(result.PageNumber > 0 ? result.PageNumber : CurrentPage, 1, TotalPages)
            : 1;
        TotalItemCount = result.TotalCount;
        TotalItemsText = FormatTotalItemsText(result);
        ApplyItemsToCollection(result, append);
    }

    private void OnSettingChanged(Setting setting)
    {
        if (setting == LibrarySettings.IgnoreLeadingArticlesOnSort) _dispatcherService.TryEnqueue(ReloadFromFirstPage);
    }

    private void ReloadFromFirstPage()
    {
        if (_isDisposed) return;
        OnPropertyChanged(nameof(HasNextPage));
        OnPropertyChanged(nameof(HasPreviousPage));
        NextPageCommand.NotifyCanExecuteChanged();
        PreviousPageCommand.NotifyCanExecuteChanged();
        CancelLoad();
        CurrentPage = 1;
        _ = LoadAsync(CancellationToken.None);
    }

    [RelayCommand(CanExecute = nameof(HasNextPage))]
    public async Task NextPageAsync()
    {
        if (_isDisposed || IsLoading) return;
        await StepToPageAsync(CurrentPage + 1);
    }

    [RelayCommand(CanExecute = nameof(HasPreviousPage))]
    public async Task PreviousPageAsync()
    {
        if (_isDisposed || IsLoading) return;
        await StepToPageAsync(CurrentPage - 1);
    }

    private async Task StepToPageAsync(int requestedPage)
    {
        var previousPage = CurrentPage;
        CurrentPage = requestedPage;
        await RunLoadAsync(stepsPage: true, CancellationToken.None);
        _dispatcherService.TryEnqueue(() =>
        {
            if (!_isDisposed && HasLoadError && CurrentPage == requestedPage)
                CurrentPage = previousPage;
        });
    }

    public override Task LoadAsync(CancellationToken cancellationToken) => RunLoadAsync(stepsPage: false, cancellationToken);

    private async Task RunLoadAsync(bool stepsPage, CancellationToken cancellationToken)
    {
        lock (_loadLock)
        {
            if (_isDisposed) return;
            if (IsLoading) { _pendingReload = true; return; }
            IsLoading = true;
        }

        var token = BeginLoad(cancellationToken);
        HasLoadError = false;

        try
        {
            var pageToLoad = CurrentPage;
            var pageSize = FetchSize;

            // SQLite's async APIs still perform native I/O, so keep page loads off the UI thread.
            var pagedResult = await Task.Run(async () =>
            {
                var auxTask = stepsPage ? Task.CompletedTask : OnAuxiliaryLoadAsync(token);
                var pageTask = LoadValidPageAsync(pageToLoad, pageSize, token);
                await Task.WhenAll(auxTask, pageTask);
                token.ThrowIfCancellationRequested();

                return pageTask.Result;
            }, token);

            ProcessPagedResult(pagedResult, token);

            if (token.IsCancellationRequested) return;

            OnPageLoaded();

            if (!IsPaged && pagedResult.HasNextPage)
                _ = LoadRemainingPagesAsync(pagedResult.PageNumber + 1, pageSize, token);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Paged load was canceled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An error occurred while loading a page");
            if (!token.IsCancellationRequested && !_isDisposed)
            {
                HasLoadError = true;
                if (!stepsPage) TotalItemsText = LoadErrorText;
            }
        }
        finally
        {
            EndLoadAndDrainPendingReload();
        }
    }

    private async Task<PagedResult<TItem>> LoadValidPageAsync(int pageNumber, int pageSize, CancellationToken token)
    {
        var result = await LoadPageItemsAsync(pageNumber, pageSize, token);
        token.ThrowIfCancellationRequested();
        var totalPages = Math.Max(1, result.TotalPages);
        if (pageNumber > totalPages && result.TotalCount > 0)
        {
            result = await LoadPageItemsAsync(totalPages, pageSize, token);
            token.ThrowIfCancellationRequested();
        }
        return result;
    }

    private void EndLoadAndDrainPendingReload()
    {
        _dispatcherService.TryEnqueue(() =>
        {
            bool rerun;
            lock (_loadLock)
            {
                IsLoading = false;
                rerun = _pendingReload;
                _pendingReload = false;
            }
            if (rerun && !_isDisposed) _ = LoadAsync(CancellationToken.None);
        });
    }

    private async Task LoadRemainingPagesAsync(int pageNumber, int pageSize, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var result = await Task.Run(() => LoadPageItemsAsync(pageNumber, pageSize, token), token);
                await _dispatcherService.EnqueueAsync(() =>
                {
                    ApplyPagedResult(result, append: true, token);
                    return Task.CompletedTask;
                }).WaitAsync(token);
                if (!result.HasNextPage) break;
                pageNumber++;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load remaining items");
            _dispatcherService.TryEnqueue(() =>
            {
                if (!token.IsCancellationRequested && !_isDisposed) HasLoadError = true;
            });
        }
    }

    protected override void OnSearchTermChangedInternal(string value) => CancelLoad();

    protected override async Task ExecuteSearchAsync(CancellationToken token)
    {
        await _dispatcherService.EnqueueAsync(async () =>
        {
            if (token.IsCancellationRequested) return;
            CurrentPage = 1;
            await LoadAsync(token);
        });
    }

    public override void ResetState()
    {
        base.ResetState();
        lock (_loadLock) _pendingReload = false;
    }

    public override void Dispose()
    {
        if (_isDisposed) return;
        base.Dispose();

        _settingsService.SettingChanged -= OnSettingChanged;
        PageSize.Changed -= ReloadFromFirstPage;
        PageSize.Dispose();
    }
}
