using System.Collections.ObjectModel;
using System.Runtime.InteropServices;

namespace Nagi.Core.Playback;

internal sealed class PlaybackQueue
{
    private List<Guid> _order = [];
    private List<Guid>? _shuffled;
    private Guid[]? _upcoming;
    private int _snapshotStart;
    private readonly Dictionary<Guid, int> _positions = new();

    public ReadOnlyCollection<Guid> Order => _order.AsReadOnly();

    public ReadOnlyCollection<Guid> PlayOrder => ActiveOrder.AsReadOnly();

    public bool IsShuffled => _shuffled is not null;

    public int Count => _order.Count;

    public Guid? CurrentId { get; private set; }

    public int CurrentPosition => CurrentId is { } id ? PositionOf(id) : -1;

    private List<Guid> ActiveOrder => _shuffled ?? _order;

    public int PositionOf(Guid songId) => _positions.GetValueOrDefault(songId, -1);

    public bool Contains(Guid songId) => _positions.ContainsKey(songId);

    public void Replace(IReadOnlyList<Guid> songIds, bool shuffle, Guid? startId, IReadOnlyList<Guid>? shuffledOrder = null)
    {
        _upcoming = null;
        _order = new List<Guid>(InitialCapacity(songIds.Count));
        _positions.Clear();
        _positions.EnsureCapacity(songIds.Count);
        foreach (var id in songIds)
            if (id != Guid.Empty && _positions.TryAdd(id, _order.Count)) _order.Add(id);
        if (startId is { } requested && !Contains(requested)) startId = _order.FirstOrDefault();
        if (startId == Guid.Empty) startId = null;
        _shuffled = shuffle ? CreateShuffledOrder(_order, shuffledOrder) : null;
        if (_shuffled is not null && startId is { } first)
        {
            _shuffled.Remove(first);
            _shuffled.Insert(0, first);
        }
        CurrentId = _shuffled is not null ? _shuffled.FirstOrDefault() : startId ?? _order.FirstOrDefault();
        if (CurrentId == Guid.Empty) CurrentId = null;
        if (shuffle) IndexRange(0, Count);
        TrimIfSparse();
    }

    public Guid? Restore(PlaybackState state, IReadOnlySet<Guid> libraryIds, bool shuffle)
    {
        var saved = state.PlaybackQueueTrackIds;
        var order = saved.Count == libraryIds.Count ? saved : saved.Where(libraryIds.Contains).ToList();
        List<Guid>? shuffled = null;
        if (shuffle && state.ShuffledQueueTrackIds is { Count: > 0 } previous)
        {
            var remaining = previous.Count == libraryIds.Count ? previous : previous.Where(libraryIds.Contains).ToList();
            if (remaining.Count == libraryIds.Count && libraryIds.SetEquals(remaining)) shuffled = remaining;
        }
        Replace(order, shuffle, startId: null, shuffled);
        if (state.PositionId is not { } position || !Contains(position)) return null;
        CurrentId = position;
        return position;
    }

    public void SetShuffled(bool shuffle)
    {
        _shuffled = shuffle ? CreateShuffledOrder(_order) : null;
        Reindex();
    }

    public void SetCurrent(Guid? songId)
    {
        if (songId is { } id && !Contains(id)) throw new ArgumentException("The song isn't queued.", nameof(songId));
        CurrentId = songId;
    }

    public bool Add(IEnumerable<Guid> songIds)
    {
        var start = Count;
        var requested = songIds as IReadOnlyList<Guid> ?? songIds.ToArray();
        if (start == 0)
        {
            _positions.EnsureCapacity(requested.Count);
            _order.EnsureCapacity(InitialCapacity(requested.Count));
            _shuffled?.EnsureCapacity(InitialCapacity(requested.Count));
        }
        foreach (var id in requested)
        {
            if (id == Guid.Empty || !_positions.TryAdd(id, Count)) continue;
            _order.Add(id);
            _shuffled?.Add(id);
        }
        if (Count == start) return false;
        _upcoming = null;
        if (_shuffled is not null)
        {
            Random.Shared.Shuffle(CollectionsMarshal.AsSpan(_shuffled)[start..]);
            IndexRange(start, Count);
        }
        return true;
    }

    public void Remove(IReadOnlySet<Guid> songIds)
    {
        if (CurrentId is { } current && songIds.Contains(current))
            CurrentId = FindFromCurrent(id => !songIds.Contains(id), wrap: false)
                        ?? ActiveOrder.LastOrDefault(id => !songIds.Contains(id));
        if (CurrentId == Guid.Empty) CurrentId = null;
        var start = Count;
        foreach (var id in songIds)
            if (_positions.Remove(id, out var index)) start = Math.Min(start, index);
        if (start == Count) return;
        if (songIds.Count == 1)
        {
            if (_shuffled is not null) _order.Remove(_shuffled[start]);
            ActiveOrder.RemoveAt(start);
        }
        else
        {
            _order.RemoveAll(songIds.Contains);
            _shuffled?.RemoveAll(songIds.Contains);
        }
        IndexRange(start, Count);
        TrimIfSparse();
    }

    private void TrimIfSparse()
    {
        if (_positions.Capacity < 4096 || Count > _positions.Capacity / 4) return;
        _positions.TrimExcess();
        _order.TrimExcess();
        _shuffled?.TrimExcess();
    }

    public void Clear()
    {
        _order = [];
        _upcoming = null;
        if (_shuffled is not null) _shuffled = [];
        CurrentId = null;
        _positions.Clear();
        _positions.TrimExcess();
    }

    public bool Move(Guid songId, Guid? beforeSongId)
    {
        var queue = ActiveOrder;
        var from = PositionOf(songId);
        var target = beforeSongId is { } before ? PositionOf(before) : queue.Count;
        if (from < 0 || target < 0 || from == target || from + 1 == target) return false;

        if (target > from) target--;
        var items = CollectionsMarshal.AsSpan(queue);
        if (from < target)
            items[(from + 1)..(target + 1)].CopyTo(items[from..]);
        else
            items[target..from].CopyTo(items[(target + 1)..]);
        items[target] = songId;
        IndexRange(Math.Min(from, target), Math.Max(from, target) + 1);
        return true;
    }

    public bool MoveAfterCurrent(IEnumerable<Guid> songIds)
    {
        var capacity = songIds.TryGetNonEnumeratedCount(out var count) ? count : 0;
        var selectedIds = new HashSet<Guid>(capacity);
        var selected = new List<Guid>(capacity);
        var next = CurrentPosition + 1;
        var positions = new List<int>(capacity);

        foreach (var id in songIds)
        {
            if (id == Guid.Empty || id == CurrentId || !selectedIds.Add(id)) continue;
            selected.Add(id);
            var index = PositionOf(id);
            if (index < 0) continue;
            positions.Add(index);
        }
        if (selected.Count == 0) return false;

        var originalChanged = IsShuffled && InsertIntoOriginalOrder(selected, selectedIds, positions.Count > 0);
        var active = ActiveOrder;
        if (selected.Count == 1 && positions.Count == 1)
            return Move(selected[0], next < Count ? active[next] : null) || originalChanged;

        var destination = next;
        if (positions.Count > 0)
        {
            if (CollectionsMarshal.AsSpan(active)[next..].StartsWith(CollectionsMarshal.AsSpan(selected)))
                return originalChanged;

            destination = RemoveAtPositions(active, CollectionsMarshal.AsSpan(positions), next);
        }

        active.InsertRange(destination, selected);
        var first = positions.Count == 0 ? next : Math.Min(next, positions[0]);
        var last = positions.Count == selected.Count ? Math.Max(next, positions[^1] + 1) : Count;
        IndexRange(first, last);
        return true;
    }

    public Guid? GetAdjacent(bool forward, bool wrap, Guid? from = null)
    {
        var position = from is { } songId ? PositionOf(songId) : CurrentPosition;
        if (position < 0) return null;
        var queue = ActiveOrder;
        var next = position + (forward ? 1 : -1);
        if (next < 0 || next >= queue.Count)
        {
            if (!wrap) return null;
            next = forward ? 0 : queue.Count - 1;
        }
        return queue[next];
    }

    public Guid? FindFromCurrent(Func<Guid, bool> match, bool wrap)
    {
        var position = CurrentPosition;
        if (position < 0) return null;
        var queue = ActiveOrder;
        for (var i = position + 1; i < queue.Count; i++)
            if (match(queue[i])) return queue[i];
        if (!wrap) return null;
        for (var i = 0; i < position; i++)
            if (match(queue[i])) return queue[i];
        return null;
    }

    public ArraySegment<Guid> Upcoming(bool wrap)
    {
        var queue = ActiveOrder;
        var start = Math.Max(0, CurrentPosition);
        var remaining = queue.Count - start;
        var count = wrap ? queue.Count : remaining;
        if (_upcoming is null)
        {
            _snapshotStart = start;
            _upcoming = new Guid[count];
            queue.CopyTo(start, _upcoming, 0, remaining);
            if (wrap) queue.CopyTo(0, _upcoming, remaining, start);
        }
        else if (start < _snapshotStart || start - _snapshotStart + count > _upcoming.Length)
        {
            _snapshotStart = 0;
            _upcoming = new Guid[wrap ? 2 * queue.Count : queue.Count];
            queue.CopyTo(_upcoming);
            if (wrap) queue.CopyTo(_upcoming, queue.Count);
        }
        return new ArraySegment<Guid>(_upcoming, start - _snapshotStart, count);
    }

    private static int RemoveAtPositions(List<Guid> queue, Span<int> positions, int next)
    {
        if (positions.IsEmpty) return next;
        positions.Sort();
        var destination = next;
        foreach (var index in positions)
            if (index < next) destination--;

        var items = CollectionsMarshal.AsSpan(queue);
        var write = positions[0];
        for (var i = 1; i < positions.Length; i++)
        {
            var kept = items[(positions[i - 1] + 1)..positions[i]];
            kept.CopyTo(items[write..]);
            write += kept.Length;
        }
        queue.RemoveRange(write, positions.Length);
        return destination;
    }

    private bool InsertIntoOriginalOrder(List<Guid> selected, HashSet<Guid> selectedIds, bool anyQueued)
    {
        var next = CurrentId is { } id ? _order.IndexOf(id) + 1 : 0;
        if (anyQueued)
        {
            if (CollectionsMarshal.AsSpan(_order)[next..].StartsWith(CollectionsMarshal.AsSpan(selected))) return false;
            if (selected.Count <= 64)
            {
                Span<int> positions = stackalloc int[selected.Count];
                var count = 0;
                foreach (var songId in selected)
                {
                    var index = _order.IndexOf(songId);
                    if (index >= 0) positions[count++] = index;
                }
                next = RemoveAtPositions(_order, positions[..count], next);
            }
            else
            {
                _order.RemoveAll(selectedIds.Contains);
                next = CurrentId is { } current ? _order.IndexOf(current) + 1 : 0;
            }
        }
        _order.InsertRange(next, selected);
        return true;
    }

    private static int InitialCapacity(int count) => count + Math.Min(256, count / 128);

    private static List<Guid> CreateShuffledOrder(IReadOnlyList<Guid> order, IReadOnlyList<Guid>? existing = null)
    {
        var shuffled = new List<Guid>(InitialCapacity(order.Count));
        shuffled.AddRange(existing ?? order);
        if (existing is null) Random.Shared.Shuffle(CollectionsMarshal.AsSpan(shuffled));
        return shuffled;
    }

    private void Reindex()
    {
        _positions.Clear();
        _positions.EnsureCapacity(ActiveOrder.Count);
        IndexRange(0, ActiveOrder.Count);
        if (CurrentId is { } id && !_positions.ContainsKey(id)) CurrentId = null;
    }

    private void IndexRange(int start, int end)
    {
        _upcoming = null;
        var queue = ActiveOrder;
        for (var i = start; i < end; i++) _positions[queue[i]] = i;
    }
}
