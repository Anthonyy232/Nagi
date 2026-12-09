using System.Collections.ObjectModel;
using System.Runtime.InteropServices;

namespace Nagi.Core.Playback;

internal sealed class PlaybackQueue
{
    private List<Guid> _order = [];
    private List<Guid>? _shuffled;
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

    public void Replace(List<Guid> songIds, bool shuffle, Guid? startId, IReadOnlyList<Guid>? shuffledOrder = null)
    {
        _order = songIds;
        _shuffled = shuffle ? shuffledOrder?.ToList() ?? Shuffle(_order) : null;
        if (_shuffled is not null && startId is { } first)
        {
            _shuffled.Remove(first);
            _shuffled.Insert(0, first);
        }
        CurrentId = _shuffled is not null ? _shuffled.FirstOrDefault() : startId ?? _order.FirstOrDefault();
        if (CurrentId == Guid.Empty) CurrentId = null;
        Reindex();
    }

    public void SetShuffled(bool shuffle)
    {
        _shuffled = shuffle ? Shuffle(_order) : null;
        Reindex();
    }

    public void SetCurrent(Guid? songId)
    {
        if (songId is { } id && !Contains(id)) throw new ArgumentException("The song isn't queued.", nameof(songId));
        CurrentId = songId;
    }

    public bool Add(IEnumerable<Guid> songIds)
    {
        var added = songIds.Where(id => id != Guid.Empty).Distinct().Where(id => !Contains(id)).ToList();
        if (added.Count == 0) return false;
        _order.AddRange(added);
        _shuffled?.AddRange(Shuffle(added));
        Reindex();
        return true;
    }

    public void Remove(IReadOnlySet<Guid> songIds)
    {
        if (CurrentId is { } current && songIds.Contains(current))
            CurrentId = FindFromCurrent(id => !songIds.Contains(id), wrap: false)
                        ?? ActiveOrder.LastOrDefault(id => !songIds.Contains(id));
        if (CurrentId == Guid.Empty) CurrentId = null;
        _order.RemoveAll(songIds.Contains);
        _shuffled?.RemoveAll(songIds.Contains);
        Reindex();
    }

    public void Clear()
    {
        _order = [];
        if (_shuffled is not null) _shuffled = [];
        CurrentId = null;
        _positions.Clear();
    }

    public bool Move(Guid songId, Guid? beforeSongId)
    {
        var queue = ActiveOrder;
        var from = PositionOf(songId);
        var target = beforeSongId is { } before ? PositionOf(before) : queue.Count;
        if (from < 0 || target < 0 || from == target || from + 1 == target) return false;

        queue.RemoveAt(from);
        queue.Insert(target > from ? target - 1 : target, songId);
        Reindex();
        return true;
    }

    public void MoveAfterCurrent(IReadOnlyList<Guid> songIds)
    {
        var moved = songIds.Where(id => id != Guid.Empty && id != CurrentId).Distinct().ToList();
        if (moved.Count == 0) return;
        InsertAfterCurrent(_order, moved);
        if (_shuffled is not null) InsertAfterCurrent(_shuffled, moved);
        Reindex();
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

    public Guid[] Upcoming(bool wrap)
    {
        var queue = ActiveOrder;
        var start = Math.Max(0, CurrentPosition);
        return wrap ? [.. queue.Skip(start), .. queue.Take(start)] : [.. queue.Skip(start)];
    }

    private void InsertAfterCurrent(List<Guid> queue, List<Guid> songIds)
    {
        var moving = songIds.ToHashSet();
        queue.RemoveAll(moving.Contains);
        var current = CurrentId is { } id ? queue.IndexOf(id) : -1;
        queue.InsertRange(current + 1, songIds);
    }

    private static List<Guid> Shuffle(List<Guid> songIds)
    {
        var shuffled = new List<Guid>(songIds);
        Random.Shared.Shuffle(CollectionsMarshal.AsSpan(shuffled));
        return shuffled;
    }

    private void Reindex()
    {
        _positions.Clear();
        var queue = ActiveOrder;
        for (var i = 0; i < queue.Count; i++) _positions[queue[i]] = i;
        if (CurrentId is { } id && !_positions.ContainsKey(id)) CurrentId = null;
    }
}
