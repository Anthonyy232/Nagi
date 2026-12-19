using Nagi.Core.Model;
using System.Collections.Specialized;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Playback;
using Nagi.Presentation.Player;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Player;

public class PlaybackQueueCollectionTests
{
    [Fact]
    public async Task Refresh_RepeatedNotificationsForTheSameSnapshotShareThePendingLoad()
    {
        var song = new Song();
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(new ArraySegment<Guid>([song.Id]));
        var pending = new TaskCompletionSource<IReadOnlyDictionary<Guid, Song>>(TaskCreationOptions.RunContinuationsAsynchronously);
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetActive(true);
        queue.Refresh();

        var loading = queue.LoadMoreItemsAsync();
        pending.SetResult(new Dictionary<Guid, Song> { [song.Id] = song });
        await loading.WaitAsync(TimeSpan.FromSeconds(5));

        queue.Should().ContainSingle().Which.Should().BeEquivalentTo(new { song.Id, song.Title });
        await playback.Received(1).GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void SkipAndPrevious_RemoveAndInsertRowsWithoutReplacingRemainingSongs()
    {
        var songs = Enumerable.Range(0, 4).Select(index => new Song { Title = $"Song {index}" }).ToArray();
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(songs.Select(song => song.Id).ToArray());
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(songs.ToDictionary(song => song.Id));
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetActive(true);
        var originalRows = queue.ToArray();
        var changes = new List<NotifyCollectionChangedAction>();
        queue.CollectionChanged += (_, args) => changes.Add(args.Action);

        playback.UpcomingQueue.Returns(songs.Skip(1).Select(song => song.Id).ToArray());
        queue.Refresh();

        changes.Should().Equal(NotifyCollectionChangedAction.Remove);
        queue.Should().Equal(originalRows.Skip(1));
        changes.Clear();

        playback.UpcomingQueue.Returns(songs.Select(song => song.Id).ToArray());
        queue.Refresh();

        changes.Should().Equal(NotifyCollectionChangedAction.Add);
        queue[0].Id.Should().Be(songs[0].Id);
        queue.Skip(1).Should().Equal(originalRows.Skip(1));
    }

    [Fact]
    public async Task Refresh_ReusesDurationForReordersButRecalculatesForSameLengthReplacements()
    {
        var songs = Enumerable.Range(0, 6).Select(_ => new Song()).ToArray();
        var ids = songs.Select(song => song.Id).ToArray();
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(ids[..5]);
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(songs.ToDictionary(song => song.Id));
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetShowTotalDuration(true);
        queue.SetActive(true);

        playback.UpcomingQueue.Returns(new[] { ids[0], ids[2], ids[1], ids[3], ids[4] });
        queue.Refresh();
        queue.Refresh();
        await playback.Received(1).GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());

        playback.UpcomingQueue.Returns(new[] { ids[0], ids[2], ids[5], ids[3], ids[4] });
        queue.Refresh();
        await playback.Received(2).GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
        queue.Select(entry => entry.Id).Should().Equal(playback.UpcomingQueue);
    }

    [Fact]
    public async Task Refresh_AdvancingAndRemovingVisibleSongsSubtractsTheirDurationsUntilMetadataChanges()
    {
        var songs = Enumerable.Range(1, 5).Select(i => new Song { Duration = TimeSpan.FromMinutes(i) }).ToArray();
        var ids = songs.Select(s => s.Id).ToArray();
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(ids);
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(songs.ToDictionary(s => s.Id));
        playback.GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(11));
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetShowTotalDuration(true);
        queue.SetActive(true);

        playback.UpcomingQueue.Returns(ids[2..]);
        queue.Refresh();
        queue.TotalDurationText.Should().Be("12:00");
        playback.UpcomingQueue.Returns(new[] { ids[2], ids[4] });
        queue.Refresh();
        queue.TotalDurationText.Should().Be("8:00");
        playback.UpcomingQueue.Returns(new[] { ids[4], ids[2] });
        queue.Refresh();
        queue.TotalDurationText.Should().Be("8:00");
        await playback.Received(1).GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());

        queue.Refresh(reloadMetadata: true);
        queue.TotalDurationText.Should().Be("11:00");
    }

    [Fact]
    public async Task Refresh_DoesNotSubtractUnloadedSongsOrReuseAPendingTotalAfterASkip()
    {
        var songs = Enumerable.Range(0, 130).Select(_ => new Song { Duration = TimeSpan.FromSeconds(1) }).ToArray();
        var ids = songs.Select(s => s.Id).ToArray();
        var pending = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(ids);
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(songs.ToDictionary(s => s.Id));
        playback.GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(pending.Task, Task.FromResult(TimeSpan.FromSeconds(129)), Task.FromResult(TimeSpan.FromSeconds(128)));
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetShowTotalDuration(true);
        queue.SetActive(true);

        playback.UpcomingQueue.Returns(ids[1..]);
        queue.Refresh();
        pending.SetResult(TimeSpan.FromSeconds(130));
        queue.TotalDurationText.Should().Be("2:09");
        playback.UpcomingQueue.Returns(ids[1..^1]);
        queue.Refresh();
        queue.TotalDurationText.Should().Be("2:08");
        await playback.Received(3).GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpNext_AsksThePlaybackServiceToReorderAndUsesUpcomingSongsForDuration()
    {
        var songs = Enumerable.Range(0, 5).Select(index => new Song { Title = $"Song {index}" }).ToArray();
        var ids = songs.Select(song => song.Id).ToArray();
        var upcoming = ids.Skip(2).ToArray();
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(upcoming);
        playback.CurrentTrack.Returns(songs[2]);
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(songs.ToDictionary(song => song.Id));
        playback.GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(TimeSpan.FromMinutes(3));
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetShowTotalDuration(true);
        queue.SetActive(true);
        var current = queue[0];
        var next = queue[1];

        queue.Move(queue[2], -1);
        playback.Received(1).MoveQueueItem(ids[4], ids[3]);

        queue.Move(1, 0);
        queue.CompleteReorder(next, queue.Version);
        playback.Received(1).MoveQueueItem(next.Id, current.Id);
        queue.Select(entry => entry.Id).Should().Equal(upcoming);
        await playback.Received(1).GetQueueDurationAsync(Arg.Is<IEnumerable<Guid>>(requested => requested.SequenceEqual(upcoming)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void EmptyQueue_ShowsHelpfulEmptyState()
    {
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(Array.Empty<Guid>());
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);

        queue.SetActive(true);

        queue.ShowEmptyState.Should().BeTrue();
        queue.IsLoading.Should().BeFalse();
        queue.HasLoadError.Should().BeFalse();
        queue.HasMoreItems.Should().BeFalse();
    }

    [Fact]
    public async Task LoadingQueue_DistinguishesPendingWorkFromAnEmptyQueue()
    {
        var song = new Song { Title = "Pending" };
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(new[] { song.Id });
        var result = new TaskCompletionSource<IReadOnlyDictionary<Guid, Song>>(TaskCreationOptions.RunContinuationsAsynchronously);
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(result.Task);
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);

        queue.SetActive(true);
        var loading = queue.LoadMoreItemsAsync();
        queue.IsLoading.Should().BeTrue();
        queue.ShowInitialLoading.Should().BeTrue();
        queue.ShowMoreLoading.Should().BeFalse();
        queue.ShowEmptyState.Should().BeFalse();
        result.SetResult(new Dictionary<Guid, Song> { [song.Id] = song });
        await loading.WaitAsync(TimeSpan.FromSeconds(10));

        queue.IsLoading.Should().BeFalse();
        queue.ShowEmptyState.Should().BeFalse();
        queue.Should().ContainSingle().Which.Should().BeEquivalentTo(new { song.Id, song.Title });
    }

    [Fact]
    public void FailedLoad_ShowsErrorAndCanBeRetried()
    {
        var song = new Song { Title = "Recovered" };
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(new[] { song.Id });
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromException<IReadOnlyDictionary<Guid, Song>>(new IOException("Unavailable")),
            Task.FromResult<IReadOnlyDictionary<Guid, Song>>(new Dictionary<Guid, Song> { [song.Id] = song }));
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);

        queue.SetActive(true);

        queue.HasLoadError.Should().BeTrue();
        queue.IsLoading.Should().BeFalse();
        queue.ShowEmptyState.Should().BeFalse();
        queue.HasMoreItems.Should().BeFalse("incremental loading should wait for the user to retry");

        queue.Refresh(reloadMetadata: true);

        queue.HasLoadError.Should().BeFalse();
        queue.Should().ContainSingle().Which.Should().BeEquivalentTo(new { song.Id, song.Title });
    }

    [Fact]
    public async Task Refresh_WhenPreviousLoadFinishesLate_KeepsLatestQueueAndState()
    {
        var oldSong = new Song { Title = "Old" };
        var newSong = new Song { Title = "New" };
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(new[] { oldSong.Id });
        var oldResult = new TaskCompletionSource<IReadOnlyDictionary<Guid, Song>>(TaskCreationOptions.RunContinuationsAsynchronously);
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(
            oldResult.Task,
            Task.FromResult<IReadOnlyDictionary<Guid, Song>>(new Dictionary<Guid, Song> { [newSong.Id] = newSong }));
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetActive(true);
        var oldLoad = queue.LoadMoreItemsAsync();

        playback.UpcomingQueue.Returns(new[] { newSong.Id });
        queue.Refresh();
        oldResult.SetResult(new Dictionary<Guid, Song> { [oldSong.Id] = oldSong });
        await oldLoad.WaitAsync(TimeSpan.FromSeconds(10));

        queue.Should().ContainSingle().Which.Should().BeEquivalentTo(new { newSong.Id, newSong.Title });
        queue.IsLoading.Should().BeFalse();
        queue.HasLoadError.Should().BeFalse();
    }

    [Fact]
    public async Task IncrementalLoad_AfterFailure_RetryLoadsAllTracksWithoutDuplicates()
    {
        var songs = Enumerable.Range(0, 130).Select(i => new Song { Title = $"Track {i}" }).ToDictionary(song => song.Id);
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(songs.Keys.ToArray());
        var attempts = 0;
        var pending = new TaskCompletionSource<IReadOnlyDictionary<Guid, Song>>(TaskCreationOptions.RunContinuationsAsynchronously);
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(call =>
            ++attempts == 2
                ? pending.Task
                : Task.FromResult<IReadOnlyDictionary<Guid, Song>>(call.Arg<IEnumerable<Guid>>().ToDictionary(id => id, id => songs[id])));
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetActive(true);

        var loading = queue.LoadMoreItemsAsync();
        queue.ShowInitialLoading.Should().BeFalse();
        queue.ShowMoreLoading.Should().BeTrue();
        pending.SetException(new IOException("Unavailable"));
        await loading.WaitAsync(TimeSpan.FromSeconds(10));

        queue.HasLoadError.Should().BeTrue();
        queue.Should().HaveCount(128);
        queue.Refresh(reloadMetadata: true);
        await queue.LoadMoreItemsAsync();

        queue.HasLoadError.Should().BeFalse();
        queue.HasMoreItems.Should().BeFalse();
        queue.Select(entry => entry.Id).Should().Equal(songs.Keys);
    }

    [Fact]
    public async Task Reopening_ReusesRowsUntilLibraryMetadataChanges()
    {
        var song = new Song { Title = "Original" };
        var updated = new Song { Id = song.Id, Title = "Updated" };
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(new[] { song.Id });
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<IReadOnlyDictionary<Guid, Song>>(new Dictionary<Guid, Song> { [song.Id] = song }),
            Task.FromResult<IReadOnlyDictionary<Guid, Song>>(new Dictionary<Guid, Song> { [song.Id] = updated }));
        playback.GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(TimeSpan.FromSeconds(90));
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetShowTotalDuration(true);
        queue.SetActive(true);
        var originalEntry = queue.Single();

        queue.SetActive(false);
        queue.SetActive(true);
        queue.Should().ContainSingle().Which.Should().BeSameAs(originalEntry);
        queue.TotalDurationText.Should().Be("1:30");
        await playback.Received(1).GetQueueDurationAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
        await playback.Received(1).GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());

        queue.SetActive(false);
        queue.Refresh(reloadMetadata: true);
        queue.SetActive(true);
        queue.Should().ContainSingle().Which.Should().BeEquivalentTo(new { updated.Id, updated.Title });
        await playback.Received(2).GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HiddenQueue_KeepsOnePageUntilTheQueueChangesAndContinuesPagingOnReopen()
    {
        var songs = Enumerable.Range(0, 300).Select(_ => new Song()).ToDictionary(song => song.Id);
        var ids = songs.Keys.ToArray();
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(new ArraySegment<Guid>(ids));
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(songs);
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetActive(true);
        var firstPage = queue.ToArray();
        while (queue.HasMoreItems) await queue.LoadMoreItemsAsync();
        queue.Should().HaveCount(ids.Length);

        queue.SetActive(false);
        queue.Should().Equal(firstPage);
        playback.ClearReceivedCalls();
        queue.SetActive(true);
        queue.Should().Equal(firstPage);
        await playback.DidNotReceive().GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
        while (queue.HasMoreItems) await queue.LoadMoreItemsAsync();
        queue.Select(entry => entry.Id).Should().Equal(ids);

        queue.SetActive(false);
        playback.UpcomingQueue.Returns(new ArraySegment<Guid>([ids[^1]]));
        playback.ClearReceivedCalls();
        queue.Refresh();
        queue.Should().BeEmpty();
        _ = playback.DidNotReceive().UpcomingQueue;
        queue.SetActive(true);
        queue.Should().ContainSingle().Which.Id.Should().Be(ids[^1]);
    }

    [Fact]
    public async Task LongMovesNotifyOnceAndAFullShuffleReusesRowsWithOneReset()
    {
        var songs = Enumerable.Range(0, 256).Select(_ => new Song()).ToDictionary(s => s.Id);
        var ids = songs.Keys.ToArray();
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(new ArraySegment<Guid>(ids));
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(songs);
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetActive(true);
        var changes = new List<NotifyCollectionChangedAction>();
        queue.CollectionChanged += (_, args) => changes.Add(args.Action);
        (await queue.LoadMoreItemsAsync()).Should().Be(128);
        changes.Should().Equal(NotifyCollectionChangedAction.Add);
        changes.Clear();
        var original = queue.ToArray();

        playback.UpcomingQueue.Returns(new ArraySegment<Guid>([ids[0], .. ids.Skip(2), ids[1]]));
        queue.Refresh();
        queue.Select(e => e.Id).Should().Equal(playback.UpcomingQueue);
        queue.Select(e => e.Position).Should().Equal(Enumerable.Range(1, ids.Length));
        playback.UpcomingQueue.Returns(new ArraySegment<Guid>(ids));
        queue.Refresh();
        queue.Should().Equal(original);
        changes.Should().Equal(NotifyCollectionChangedAction.Move, NotifyCollectionChangedAction.Move);

        changes.Clear();
        playback.UpcomingQueue.Returns(new ArraySegment<Guid>(ids.Reverse().ToArray()));
        queue.Refresh();
        queue.Should().Equal(original.Reverse());
        queue.Select(e => e.Position).Should().Equal(Enumerable.Range(1, ids.Length));
        changes.Should().Equal(NotifyCollectionChangedAction.Reset);
        await playback.Received(2).GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());

        changes.Clear();
        queue.Refresh(reloadMetadata: true);
        changes.Should().Equal(NotifyCollectionChangedAction.Reset);
        queue.Select(e => e.Id).Should().Equal(ids.Reverse());
        queue[0].Should().NotBeSameAs(original[^1]);
    }

    [Fact]
    public void SkipOnAPartialQueue_RemovesTheFirstRowAndAddsOneAtTheBoundary()
    {
        var songs = Enumerable.Range(0, 130).Select(_ => new Song()).ToDictionary(s => s.Id);
        var ids = songs.Keys.ToArray();
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(new ArraySegment<Guid>(ids));
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(songs);
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetActive(true);
        var changes = new List<NotifyCollectionChangedAction>();
        queue.CollectionChanged += (_, args) => changes.Add(args.Action);
        playback.UpcomingQueue.Returns(new ArraySegment<Guid>(ids, 1, ids.Length - 1));

        queue.Refresh();

        changes.Should().Equal(NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add);
        queue.Select(e => e.Id).Should().Equal(ids.Skip(1).Take(128));
        queue.HasMoreItems.Should().BeTrue();
    }

    [Fact]
    public async Task Reorder_ReusesMetadataAndUpdatesDisplayedPositions()
    {
        var songs = Enumerable.Range(0, 3).Select(i => new Song { Title = $"Track {i}" }).ToDictionary(song => song.Id);
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.UpcomingQueue.Returns(songs.Keys.ToArray());
        playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(songs);
        using var queue = new PlaybackQueueCollection(playback, NullLogger.Instance);
        queue.SetActive(true);
        var originalEntries = queue.ToArray();

        playback.UpcomingQueue.Returns(songs.Keys.Reverse().ToArray());
        queue.Refresh();

        queue.Should().Equal(originalEntries.Reverse());
        queue.Select(entry => entry.Position).Should().Equal(1, 2, 3);
        await playback.Received(1).GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }
}
