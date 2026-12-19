using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Platform;
using Nagi.Core.Playback;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class PlaybackStateBenchmarks
{
    private string _root = null!;
    private PlaybackStateStore _store = null!;
    private PlaybackState _state = null!;

    [Params(100, 100_000)]
    public int SongCount;

    [GlobalSetup]
    public async Task Setup()
    {
        _root = Directory.CreateTempSubdirectory("NagiPlaybackBenchmarks-").FullName;
        _store = new PlaybackStateStore(new PathConfiguration(_root), NullLogger<PlaybackStateStore>.Instance);
        var ids = Enumerable.Range(0, SongCount).Select(_ => Guid.NewGuid()).ToList();
        var shuffled = ids.ToArray();
        new Random(42).Shuffle(shuffled);
        _state = new PlaybackState { PlaybackQueueTrackIds = ids, ShuffledQueueTrackIds = shuffled.ToList(), PositionId = shuffled[0] };
        await Save();
        var restored = await Load();
        if (restored is null || restored.PositionId != _state.PositionId || !restored.PlaybackQueueTrackIds.SequenceEqual(ids) ||
            !restored.ShuffledQueueTrackIds.SequenceEqual(shuffled))
            throw new InvalidOperationException("The queue did not round-trip.");
    }

    [GlobalCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [Benchmark]
    public Task Save() => _store.SaveAsync(_state);

    [Benchmark]
    public Task<PlaybackState?> Load() => _store.LoadAsync();
}
