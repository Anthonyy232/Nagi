using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Xunit;

namespace Nagi.Core.Tests.Playback;

public class PlaybackStateStoreTests : IDisposable
{
    private readonly PathConfiguration _paths = new(Directory.CreateTempSubdirectory("Nagi-playback-").FullName);
    private readonly PlaybackStateStore _store;

    public PlaybackStateStoreTests() => _store = new PlaybackStateStore(_paths, NullLogger<PlaybackStateStore>.Instance);

    public void Dispose() => Directory.Delete(_paths.AppDataRoot, recursive: true);

    [Fact]
    public async Task PositionUpdatesLeaveTheQueueIntactAndCannotOverrideAReplacementQueue()
    {
        var first = Guid.NewGuid();
        var next = Guid.NewGuid();
        var queue = new PlaybackState { QueueId = Guid.NewGuid(), PlaybackQueueTrackIds = [first, next], PositionId = first };
        await _store.SaveAsync(queue);
        var elapsed = TimeSpan.FromSeconds(83);
        using (File.OpenRead(_paths.PlaybackStateFilePath))
            await _store.SavePositionAsync(new PlaybackPosition(queue.QueueId, next, true, elapsed));

        var restored = await _store.LoadAsync();
        restored!.PlaybackQueueTrackIds.Should().Equal(first, next);
        restored.PositionId.Should().Be(next);
        restored.IsLoaded.Should().BeTrue();
        restored.Elapsed.Should().Be(elapsed);

        await _store.SaveAsync(new PlaybackState { QueueId = Guid.NewGuid(), PlaybackQueueTrackIds = [next, first], PositionId = first });
        var replacement = await _store.LoadAsync();
        replacement!.PositionId.Should().Be(first);
        replacement.Elapsed.Should().Be(TimeSpan.Zero);
        _store.Clear();
        Directory.GetFiles(_paths.AppDataRoot).Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnreadablePositionDoesNotDiscardTheSavedQueue()
    {
        var song = Guid.NewGuid();
        await _store.SaveAsync(new PlaybackState { QueueId = Guid.NewGuid(), PlaybackQueueTrackIds = [song], PositionId = song });
        await File.WriteAllTextAsync(_paths.PlaybackPositionFilePath, "{broken");

        (await _store.LoadAsync())!.PlaybackQueueTrackIds.Should().Equal(song);
    }

    [Fact]
    public async Task FailedReplacementPreservesSavedQueueAndCleansTemporaryFile()
    {
        var songId = Guid.NewGuid();
        await _store.SaveAsync(new PlaybackState { PositionId = songId, PlaybackQueueTrackIds = [songId] });

        using (File.Open(_paths.PlaybackStateFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var failure = await Record.ExceptionAsync(() => _store.SaveAsync(new PlaybackState()));
            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        }

        var state = await _store.LoadAsync();
        state!.PositionId.Should().Be(songId);
        state.PlaybackQueueTrackIds.Should().Equal(songId);
        Directory.GetFiles(_paths.AppDataRoot).Should().Equal(_paths.PlaybackStateFilePath);
        _store.Clear();
        (await _store.LoadAsync()).Should().BeNull();
        File.Exists(_paths.PlaybackStateFilePath).Should().BeFalse();
    }

    [Fact]
    public async Task ReadFailurePreservesFile()
    {
        await _store.SaveAsync(new PlaybackState());
        using (File.Open(_paths.PlaybackStateFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            (await _store.LoadAsync()).Should().BeNull();
            _store.Clear();
        }
        File.Exists(_paths.PlaybackStateFilePath).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("{broken")]
    [InlineData("""{"PlaybackQueueTrackIds":"AA=="}""")]
    [InlineData("""{"ShuffledQueueTrackIds":"not base64"}""")]
    public async Task MalformedStateIsDiscarded(string json)
    {
        await File.WriteAllTextAsync(_paths.PlaybackStateFilePath, json);

        (await _store.LoadAsync()).Should().BeNull();
        File.Exists(_paths.PlaybackStateFilePath).Should().BeFalse();
    }

    [Fact]
    public async Task StartingWithAnArrayQueueClearsItAndAllowsANewSession()
    {
        await File.WriteAllTextAsync(_paths.PlaybackStateFilePath, """
            {"PlaybackQueueTrackIds":["0f8fad5b-d9cb-469f-a165-70867728950e"],"ShuffledQueueTrackIds":[],
             "ShuffleMode":3,"PositionId":"0f8fad5b-d9cb-469f-a165-70867728950e","IsLoaded":true}
            """);

        (await _store.LoadAsync()).Should().BeNull();
        File.Exists(_paths.PlaybackStateFilePath).Should().BeFalse();

        var next = Guid.NewGuid();
        await _store.SaveAsync(new PlaybackState { PlaybackQueueTrackIds = [next], PositionId = next });
        (await _store.LoadAsync())!.PlaybackQueueTrackIds.Should().Equal(next);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4097)]
    public async Task SavesBothOrdersCompactlyAndRestoresTheSession(int count)
    {
        var ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();
        var state = new PlaybackState
        {
            PlaybackQueueTrackIds = ids,
            ShuffledQueueTrackIds = ids.AsEnumerable().Reverse().ToList(),
            PositionId = count == 0 ? null : ids[^1],
            ShuffleMode = ShuffleMode.Rediscover,
            IsLoaded = count > 0
        };

        await _store.SaveAsync(state);

        using var saved = JsonDocument.Parse(await File.ReadAllBytesAsync(_paths.PlaybackStateFilePath));
        saved.RootElement.GetProperty("PlaybackQueueTrackIds").GetBytesFromBase64().Should().HaveCount(16 * count);
        saved.RootElement.GetProperty("ShuffledQueueTrackIds").GetBytesFromBase64().Should().HaveCount(16 * count);
        saved.RootElement.GetProperty("ShuffleMode").GetString().Should().Be("Rediscover");
        var restored = await _store.LoadAsync();
        restored.Should().BeEquivalentTo(state, options => options.WithStrictOrdering());
    }
}
