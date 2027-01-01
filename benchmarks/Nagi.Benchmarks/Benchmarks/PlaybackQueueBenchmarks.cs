using BenchmarkDotNet.Attributes;
using Nagi.Core.Playback;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class PlaybackQueueBenchmarks
{
    private readonly PlaybackQueue _queue = new();
    private readonly TransientTrackCache _tracks = new();
    private readonly Guid[] _album = new Guid[12];
    private IReadOnlyList<Guid> _order = [];

    [Params(10_000, 100_000)]
    public int SongCount;

    [GlobalSetup]
    public void Setup()
    {
        var ids = Enumerable.Range(0, SongCount).Select(_ => Guid.NewGuid()).ToList();
        _queue.Replace(ids, false, ids[SongCount / 2]);
        _order = _queue.PlayOrder;
    }

    [Benchmark]
    public void MoveNextSongDown()
    {
        var next = _queue.CurrentPosition + 1;
        _queue.Move(_order[next + 1], _order[next]);
        _tracks.RetainOnly(_queue);
    }

    [Benchmark]
    public void PlayNextAlbum()
    {
        var start = _queue.CurrentPosition + 1 + _album.Length;
        for (var i = 0; i < _album.Length; i++) _album[i] = _order[start + i];
        _queue.MoveAfterCurrent(_album);
    }

    [Benchmark]
    public bool AddExistingSongs() => _queue.Add(_order);

    [Benchmark]
    public void ReplaceQueue() => _queue.Replace(_order, false, _order[SongCount / 2]);

    [Benchmark]
    [Arguments(false)]
    [Arguments(true)]
    public ArraySegment<Guid> AdvanceAndReadUpcoming(bool repeatAll)
    {
        _queue.SetCurrent(_queue.GetAdjacent(true, true));
        return _queue.Upcoming(repeatAll);
    }
}
