using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Nagi.Presentation.Player;
using NSubstitute;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class PlaybackPanelBenchmarks : IDisposable
{
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private PlaybackQueueCollection _rows = null!;
    private Guid[] _original = [];
    private Guid[] _moved = [];
    private Guid[] _shuffled = [];
    private ArraySegment<Guid> _upcoming;

    [Params(128, 50_000)]
    public int LoadedCount;

    [GlobalSetup]
    public async Task Setup()
    {
        var songs = Enumerable.Range(0, LoadedCount).Select(_ => new Song()).ToDictionary(song => song.Id);
        _original = songs.Keys.ToArray();
        _moved = [_original[0], .. _original.Skip(2), _original[1]];
        _shuffled = _original.ToArray();
        new Random(42).Shuffle(_shuffled.AsSpan(1));
        _upcoming = _original;
        _playback.UpcomingQueue.Returns(_ => _upcoming);
        _playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(songs);
        _playback.GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(TimeSpan.Zero);
        _rows = new PlaybackQueueCollection(_playback, NullLogger.Instance);
        _rows.SetShowTotalDuration(true);
        _rows.SetActive(true);
        while (_rows.HasMoreItems) await _rows.LoadMoreItemsAsync();
        VerifyOrder();
    }

    [GlobalCleanup]
    public void Dispose() => _rows.Dispose();

    [IterationSetup]
    public void Reset()
    {
        _upcoming = _original;
        _rows.Refresh();
        _playback.ClearReceivedCalls();
    }

    [IterationCleanup]
    public void VerifyOrder()
    {
        if (_rows.HasLoadError || !_rows.Select(row => row.Id).SequenceEqual(_upcoming) ||
            !_rows.Select(row => row.Position).SequenceEqual(Enumerable.Range(1, LoadedCount)))
            throw new InvalidOperationException("The queue panel is out of sync with playback.");
    }

    [Benchmark]
    public void MoveSecondTrackToEnd()
    {
        _upcoming = _moved;
        _rows.Refresh();
    }

    [Benchmark]
    public void Shuffle()
    {
        _upcoming = _shuffled;
        _rows.Refresh();
    }
}
