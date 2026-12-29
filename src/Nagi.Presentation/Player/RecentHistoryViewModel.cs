using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Platform;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Player;

public partial class RecentHistoryViewModel : SearchableViewModelBase
{
    private readonly ILibraryReader _library;
    private readonly IListeningService _listening;
    private readonly TimeProvider _timeProvider;
    private readonly HistoryEntries _entries;
    private CancellationTokenSource? _loadCts;
    private DateTime _headerReferenceDay;
    private bool _isDisposed;
    private bool _isActive;
    public ObservableRangeCollection<object> Entries => _entries;

    public RecentHistoryViewModel(ILibraryReader library, IListeningService listening, IDispatcherService dispatcher,
        ILogger logger, TimeProvider? timeProvider = null)
        : base(dispatcher, logger)
    {
        _library = library;
        _listening = listening;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _entries = new HistoryEntries(this);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowInitialLoading))]
    [NotifyPropertyChangedFor(nameof(ShowMoreLoading))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial bool HasLoadError { get; set; }

    public bool HasMore { get; private set; }

    public string EmptyStateText => IsSearchActive ? Strings.Listening_HistoryNoMatches : Strings.Listening_HistoryEmpty;

    public bool ShowEmptyState => !IsLoading && !HasLoadError && Entries.Count == 0;
    public bool ShowInitialLoading => IsLoading && Entries.Count == 0;
    public bool ShowMoreLoading => IsLoading && Entries.Count > 0;

    public void SetActive(bool active)
    {
        _isActive = active;
        if (active) _ = SearchAsync();
        else
        {
            CancelPendingSearch();
            _loadCts?.Cancel();
        }
    }

    protected override void OnSearchTermChangedInternal(string value)
    {
        _loadCts?.Cancel();
        OnPropertyChanged(nameof(EmptyStateText));
    }

    protected override Task ExecuteSearchAsync(CancellationToken token) =>
        _dispatcherService.EnqueueAsync(async () => { await LoadAsync(true, token); });

    public Task RefreshAsync() => _dispatcherService.EnqueueAsync(async () =>
    {
        if (!IsLoading) await LoadAsync(true, CancellationToken.None, preserveRows: true);
    });

    private async Task<int> LoadAsync(bool reset, CancellationToken token, bool preserveRows = false)
    {
        if (_isDisposed || !_isActive || token.IsCancellationRequested) return 0;
        if (reset) _entries.ResetLoading();
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = _loadCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var loadToken = cts.Token;
        var searchTerm = SearchTerm;
        var newestListenId = preserveRows ? Entries.OfType<RecentListenEntry>().FirstOrDefault()?.Listen.Id : null;
        var offset = reset ? 0 : Entries.OfType<RecentListenEntry>().Count();
        IsLoading = true;
        HasLoadError = false;
        try
        {
            var (listens, songs) = await Task.Run(async () =>
            {
                var listens = await _listening.GetRecentListensAsync(searchTerm, offset, RecentListen.MaxPageSize, loadToken);
                if (preserveRows) listens = listens.TakeWhile(listen => listen.Id != newestListenId).ToArray();
                var songs = await _library.GetQueueSongsAsync(listens.Select(listen => listen.SongId), loadToken);
                return (listens, songs);
            }, loadToken);
            if (cts.IsCancellationRequested || _isDisposed) return 0;
            var lastListen = reset ? null : Entries.OfType<RecentListenEntry>().LastOrDefault()?.Listen;
            DateTime? previousDay = lastListen is null ? null : LocalDay(lastListen);
            var today = _timeProvider.GetLocalNow().Date;
            var rows = new List<object>();
            foreach (var listen in listens)
            {
                var day = LocalDay(listen);
                if (previousDay != day)
                {
                    rows.Add(new RecentListenDateHeader(day, HeaderTitle(day, today)));
                }
                rows.Add(new RecentListenEntry(listen, songs.GetValueOrDefault(listen.SongId)));
                previousDay = day;
            }
            if (preserveRows)
            {
                if (rows.Count > 0 && Entries.FirstOrDefault() is RecentListenDateHeader header && header.Date == previousDay)
                    Entries.RemoveAt(0);
                for (var index = rows.Count - 1; index >= 0; index--) Entries.Insert(0, rows[index]);
            }
            else Entries.AppendOrReplace(rows, !reset);
            if ((preserveRows || !reset) && today != _headerReferenceDay) RefreshHeaderTitles(today);
            _headerReferenceDay = today;
            if (newestListenId is null) HasMore = listens.Count == RecentListen.MaxPageSize;
            return rows.Count;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && !_isDisposed)
            {
                HasLoadError = true;
                _logger.LogError(ex, "Failed to load recent listening history");
            }
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                IsLoading = false;
            }
        }
        return 0;
    }

    private static string HeaderTitle(DateTime day, DateTime today) =>
        day == today ? Strings.Listening_Today
        : day == today.AddDays(-1) ? Strings.Listening_Yesterday : day.ToString("D");

    private void RefreshHeaderTitles(DateTime today)
    {
        for (var index = 0; index < Entries.Count; index++)
        {
            if (Entries[index] is not RecentListenDateHeader header) continue;
            var title = HeaderTitle(header.Date, today);
            if (title != header.Title) Entries[index] = header with { Title = title };
        }
    }

    private DateTime LocalDay(RecentListen listen) =>
        TimeZoneInfo.ConvertTimeFromUtc(listen.TimestampUtc, _timeProvider.LocalTimeZone).Date;

    public override void Dispose()
    {
        _isDisposed = true;
        ResetState();
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        base.Dispose();
    }

    private sealed class HistoryEntries(RecentHistoryViewModel owner)
        : ObservableRangeCollection<object>, IIncrementalItemSource
    {
        private Task<int>? _loadTask;
        public bool HasMoreItems => owner._isActive && !owner._isDisposed && owner.HasMore && !owner.IsLoading && !owner.HasLoadError;
        public void ResetLoading() => _loadTask = null;

        public Task<int> LoadMoreItemsAsync()
        {
            if (_loadTask?.IsCompleted != false) _loadTask = LoadPageAsync();
            return _loadTask;
        }

        private Task<int> LoadPageAsync() =>
            HasMoreItems ? owner.LoadAsync(false, CancellationToken.None) : Task.FromResult(0);
    }
}
