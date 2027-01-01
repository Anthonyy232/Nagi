using BenchmarkDotNet.Attributes;
using Nagi.Core.Playback;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class PlaybackMixBenchmarks
{
    private MixCandidate[] _tracks = [];

    [GlobalSetup]
    public void Setup()
    {
        _tracks = Enumerable.Range(0, 100_000).Select(i =>
            new MixCandidate(Guid.NewGuid(), $"Artist {i / 50}", TimeSpan.FromMinutes(3).Ticks)).ToArray();
        if (Variety().Distinct().Count() != 100_000 || OneHour().Distinct().Count() != 20)
            throw new InvalidOperationException("The mix has the wrong number of tracks.");
    }

    [Benchmark]
    public List<Guid> Variety() => PlaybackMixBuilder.Build(_tracks, ShuffleMode.MoreVariety);

    [Benchmark]
    public List<Guid> OneHour() => PlaybackMixBuilder.Build(_tracks, ShuffleMode.MoreVariety, TimeSpan.FromHours(1));
}
