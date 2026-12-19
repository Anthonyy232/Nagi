using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Player;

public sealed class PlaybackQueueCollection(IMusicPlaybackService playbackService, ILogger logger)
    : ObservableRangeCollection<QueueEntry>, IIncrementalItemSource, IDisposable
{
    private const int PageSize = 128;
    private ArraySegment<Guid> _ids = ArraySegment<Guid>.Empty;
    private int _loadedCount;
    private CancellationTokenSource _refreshCts = new();
    private CancellationTokenSource _durationCts = new();
    private Task<int>? _loadTask;
    private Task? _durationTask;
    private TimeSpan? _totalDuration;
    private bool _isActive;
    private bool _showTotalDuration;
    private bool _isDisposed;
    private bool _reloadMetadata;
    private bool _isLoading;
    private bool _hasLoadError;

    public int Version { get; private set; }
    public bool HasMoreItems => !_isDisposed && _isActive && !HasLoadError && _loadedCount < _ids.Count;
    public bool IsLoading => _isLoading;
    public bool ShowInitialLoading => IsLoading && Count == 0;
    public bool ShowMoreLoading => IsLoading && Count > 0;
    public bool HasLoadError => _hasLoadError;
    public bool ShowEmptyState => _isActive && !IsLoading && !HasLoadError && Count == 0;
    public string TotalDurationText => _totalDuration is { } duration ? DurationFormatter.Format(duration) : string.Empty;
    public string TrackCountText => ResourceFormatter.Format(Strings.QueuePanel_TrackCount, _ids.Count);

    public void SetActive(bool active)
    {
        if (_isDisposed) return;
        _isActive = active;
        if (active) Refresh();
        else
        {
            _refreshCts.Cancel();
            _durationCts.Cancel();
            if (Count > PageSize)
            {
                Version++;
                _loadedCount = this[PageSize - 1].Position;
                ReplaceRange(this.Take(PageSize));
            }
            if (Items is List<QueueEntry> rows) rows.TrimExcess();
            SetLoadState(false, false);
        }
    }

    public void SetShowTotalDuration(bool show)
    {
        if (_isDisposed) return;
        _showTotalDuration = show;
        if (show && _isActive && _totalDuration is null && _durationTask?.IsCompleted != false)
            _durationTask = UpdateDurationAsync(_durationCts.Token);
    }

    public void Refresh(bool reloadMetadata = false)
    {
        if (_isDisposed) return;
        _reloadMetadata |= reloadMetadata;
        if (!_isActive)
        {
            if (_reloadMetadata || _ids.Array is { Length: > PageSize })
            {
                _ids = ArraySegment<Guid>.Empty;
                _totalDuration = null;
                _loadedCount = 0;
                if (Count > 0) Clear();
            }
            return;
        }
        var upcoming = playbackService.UpcomingQueue;
        if (!reloadMetadata && upcoming is ArraySegment<Guid> snapshot && snapshot.Equals(_ids) &&
            _loadedCount == 0 && _loadTask is { IsCompleted: false } && !_refreshCts.IsCancellationRequested) return;
        var pageSize = Math.Max(PageSize, Math.Max(_loadedCount, Count));
        Version++;
        _refreshCts.Cancel();
        _refreshCts.Dispose();
        _refreshCts = new CancellationTokenSource();
        var ids = upcoming is ArraySegment<Guid> segment ? segment : new ArraySegment<Guid>(upcoming.ToArray());
        var durationChanged = _reloadMetadata || !TryReuseDuration(ids);
        _ids = ids;
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(TrackCountText)));
        _loadTask = null;
        var visibleCount = Math.Min(pageSize, ids.Count);
        var canReuse = !_reloadMetadata && !HasLoadError && _loadedCount == Count && Count > 0 &&
                       Count - visibleCount is 0 or 1 && TryUpdateRows(ids.AsSpan(0, visibleCount));
        _loadedCount = canReuse ? Count : 0;
        SetLoadState(false, false);
        if (durationChanged)
        {
            _durationCts.Cancel();
            _durationCts.Dispose();
            _durationCts = new CancellationTokenSource();
            _durationTask = null;
            _totalDuration = null;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(TotalDurationText)));
        }
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(HasMoreItems)));
        if (!canReuse)
        {
            var cachedEntries = !_reloadMetadata ? this.ToDictionary(entry => entry.Id) : new Dictionary<Guid, QueueEntry>();
            _loadTask = LoadPageAsync(_refreshCts.Token, pageSize, cachedEntries);
        }
        if (_showTotalDuration && durationChanged) _durationTask = UpdateDurationAsync(_durationCts.Token);
    }

    private bool TryUpdateRows(ReadOnlySpan<Guid> next)
    {
        var first = 0;
        while (first < next.Length && this[first].Id == next[first]) first++;
        if (next.Length < Count)
        {
            for (var i = first; i < next.Length; i++)
                if (this[i + 1].Id != next[i]) return false;
            RemoveAt(first);
        }
        else if (first < Count)
        {
            var last = Count - 1;
            while (this[last].Id == next[last]) last--;
            var movingDown = this[first].Id == next[last];
            if (!movingDown && this[last].Id != next[first]) return false;
            for (var i = first; i < last; i++)
            {
                if (movingDown ? this[i + 1].Id != next[i] : this[i].Id != next[i + 1]) return false;
            }
            if (movingDown) Move(first, last);
            else Move(last, first);
        }
        for (var i = 0; i < Count; i++) this[i].Position = i + 1;
        return true;
    }

    private bool TryReuseDuration(ArraySegment<Guid> next)
    {
        if (_totalDuration is null && (_durationCts.IsCancellationRequested || _durationTask?.IsCompleted != false))
            return false;

        var removed = _ids.Count - next.Count;
        if (removed < 0 || removed > Count) return false;
        var start = _ids.AsSpan().CommonPrefixLength(next.AsSpan());
        if (removed > 0)
        {
            if (_totalDuration is not { } total || start + removed > Count ||
                !_ids.AsSpan(start + removed).SequenceEqual(next.AsSpan(start)))
                return false;
            for (var i = start; i < start + removed; i++)
            {
                if (this[i].Id != _ids[i]) return false;
                total -= this[i].Duration;
            }
            _totalDuration = total;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(TotalDurationText)));
            return true;
        }

        if (start == next.Count) return true;
        var end = next.Count;
        while (end > start && _ids[end - 1] == next[end - 1]) end--;
        var previous = _ids.AsSpan(start, end - start);
        var current = next.AsSpan(start, end - start);
        var pivot = previous.IndexOf(current[0]);
        if (pivot < 0) return false;
        if (previous[pivot..].SequenceEqual(current[..^pivot]) && previous[..pivot].SequenceEqual(current[^pivot..]))
            return true;
        return _ids.Slice(start, previous.Length).ToHashSet().SetEquals(next.Slice(start, current.Length));
    }

    public Task<int> LoadMoreItemsAsync()
    {
        if (_isDisposed || !_isActive || HasLoadError) return Task.FromResult(0);
        if (_loadTask is null || _loadTask.IsCompleted)
            _loadTask = LoadPageAsync(_refreshCts.Token);
        return _loadTask;
    }

    private async Task<int> LoadPageAsync(CancellationToken token, int pageSize = PageSize,
        Dictionary<Guid, QueueEntry>? cachedEntries = null)
    {
        var entries = new List<QueueEntry>(Math.Min(pageSize, _ids.Count - _loadedCount));
        SetLoadState(true, false);
        try
        {
            while (HasMoreItems && entries.Count == 0)
            {
                var offset = _loadedCount;
                var ids = _ids.Slice(offset, Math.Min(pageSize, _ids.Count - offset));
                var missingIds = cachedEntries is null ? ids : ids.Where(id => !cachedEntries.ContainsKey(id)).ToArray();
                var songs = missingIds.Count > 0 ? await playbackService.GetQueueSongsAsync(missingIds, token) : null;
                token.ThrowIfCancellationRequested();
                _loadedCount += ids.Count;
                for (var i = 0; i < ids.Count; i++)
                {
                    QueueEntry? entry;
                    if (cachedEntries is null || !cachedEntries.Remove(ids[i], out entry))
                    {
                        if (songs is null || !songs.TryGetValue(ids[i], out var song)) continue;
                        entry = new QueueEntry(song, offset + i + 1);
                    }
                    entry.Position = offset + i + 1;
                    entries.Add(entry);
                }
            }
            if (cachedEntries is null) AddRange(entries);
            else
            {
                ApplyRefresh(entries, cachedEntries);
                _reloadMetadata = false;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !_isDisposed)
            {
                if (cachedEntries is not null) Clear();
                SetLoadState(false, true);
            }
            logger.LogError(ex, "Failed to load the playback queue.");
        }
        finally
        {
            if (!token.IsCancellationRequested && !_isDisposed) SetLoadState(false, HasLoadError);
        }
        return entries.Count;
    }

    private void ApplyRefresh(List<QueueEntry> entries, Dictionary<Guid, QueueEntry> removed)
    {
        var kept = Count - removed.Count;
        if (_reloadMetadata || removed.Count > 1 || entries.Count - kept > 1)
        {
            ReplaceRange(entries);
            return;
        }

        if (removed.Count == 1) Remove(removed.Values.First());
        if (Count < entries.Count)
        {
            var index = 0;
            while (index < Count && this[index] == entries[index]) index++;
            Insert(index, entries[index]);
        }
        if (!this.SequenceEqual(entries)) ReplaceRange(entries);
    }

    private void SetLoadState(bool isLoading, bool hasLoadError)
    {
        _isLoading = isLoading;
        _hasLoadError = hasLoadError;
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsLoading)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(HasLoadError)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowEmptyState)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowInitialLoading)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowMoreLoading)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(HasMoreItems)));
    }

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnCollectionChanged(e);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowEmptyState)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowInitialLoading)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowMoreLoading)));
    }

    private async Task UpdateDurationAsync(CancellationToken token)
    {
        try
        {
            var duration = await playbackService.GetQueueDurationAsync(_ids, token);
            token.ThrowIfCancellationRequested();
            _totalDuration = duration;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(TotalDurationText)));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { logger.LogError(ex, "Failed to calculate queue duration."); }
    }

    public bool CanMove(QueueEntry entry) => entry.Id != playbackService.CurrentTrack?.Id;

    public void CompleteReorder(QueueEntry entry, int version)
    {
        var index = IndexOf(entry);
        Guid? beforeId = index + 1 < Count ? this[index + 1].Id
            : _loadedCount < _ids.Count ? _ids[_loadedCount] : null;
        if (version != Version || index < 0 || !playbackService.MoveQueueItem(entry.Id, beforeId)) Refresh();
    }

    public void Move(QueueEntry entry, int direction)
    {
        var index = _ids.AsSpan().IndexOf(entry.Id);
        if (index < 0 || index + direction < 0 || index + direction >= _ids.Count) return;
        var beforeIndex = direction < 0 ? index - 1 : index + 2;
        playbackService.MoveQueueItem(entry.Id, beforeIndex < _ids.Count ? _ids[beforeIndex] : null);
    }

    public async Task RemoveAsync(QueueEntry entry)
    {
        try { await playbackService.RemoveFromQueueAsync(entry.Id); }
        catch (Exception ex) { logger.LogError(ex, "Failed to remove queue entry."); }
    }

    public async Task PlayAsync(QueueEntry entry)
    {
        try { await playbackService.PlayQueueItemAsync(entry.Id); }
        catch (Exception ex) { logger.LogError(ex, "Failed to play queue entry."); }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _isActive = false;
        _refreshCts.Cancel();
        _refreshCts.Dispose();
        _durationCts.Cancel();
        _durationCts.Dispose();
        _ids = ArraySegment<Guid>.Empty;
        SetLoadState(false, false);
    }
}
