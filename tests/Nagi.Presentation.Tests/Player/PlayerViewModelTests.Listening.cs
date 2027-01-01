using AwesomeAssertions;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Nagi.Presentation.Player;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Player;

public partial class PlayerViewModelTests
{
    [Fact]
    public void UpNext_ShowsTheUpcomingQueueAndFollowsItWhenGoingBackOrRepeating()
    {
        var songs = Enumerable.Range(0, 6).Select(index => new Song { Title = $"Song {index}" }).ToArray();
        var ids = songs.Select(song => song.Id).ToArray();
        _playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(songs.ToDictionary(song => song.Id));
        _viewModel.IsQueuePanelOpen = true;

        foreach (var index in new[] { 3, 4, 2, 0 })
        {
            var upcoming = ids.Skip(index).Concat(ids.Take(index)).ToArray();
            _playback.UpcomingQueue.Returns(upcoming);
            _playback.TrackChanged += Raise.Event<Action>();

            _viewModel.Queue.Select(entry => entry.Id).Should().Equal(upcoming);
            _viewModel.Queue.Select(entry => entry.Position).Should().Equal(Enumerable.Range(1, ids.Length));
        }

        var shuffled = ids.Reverse().ToArray();
        _playback.UpcomingQueue.Returns(shuffled);
        _playback.ShuffleModeChanged += Raise.Event<Action>();
        _viewModel.Queue.Select(entry => entry.Id).Should().Equal(shuffled);

        var withoutWrapping = shuffled.Take(2).ToArray();
        _playback.UpcomingQueue.Returns(withoutWrapping);
        _playback.RepeatModeChanged += Raise.Event<Action>();
        _viewModel.Queue.Select(entry => entry.Id).Should().Equal(withoutWrapping);
    }

    [Fact]
    public async Task TrackChanged_PrependsTheLatestListenWhileHistoryIsVisible()
    {
        var original = new RecentListen(1, Guid.NewGuid(), "Original", "Artist", _time.GetUtcNow().UtcDateTime);
        var latest = new RecentListen(2, Guid.NewGuid(), "Latest", "Artist", original.TimestampUtc.AddMinutes(1));
        _library.Listening.GetRecentListensAsync("", 0, 100, Arg.Any<CancellationToken>()).Returns([original]);
        _viewModel.IsQueuePanelOpen = true;
        _viewModel.IsHistoryVisible = true;
        var history = _viewModel.History;
        await history.SearchAsync();
        var retained = history.Entries.OfType<RecentListenEntry>().Single();
        _library.Listening.GetRecentListensAsync("", 0, 100, Arg.Any<CancellationToken>()).Returns([latest, original]);
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        history.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(history.IsLoading) && !history.IsLoading) refreshed.TrySetResult();
        };

        _playback.TrackChanged += Raise.Event<Action>();
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var tracks = history.Entries.OfType<RecentListenEntry>().ToArray();
        tracks[0].Listen.Should().Be(latest);
        tracks[1].Should().BeSameAs(retained);
    }

    [Fact]
    public async Task HistoryPlayback_PreservesTheQueueAndSelectsTheRequestedTrackEvenWithRepeatOne()
    {
        var historical = Guid.NewGuid();
        _playback.CurrentRepeatMode.Returns(RepeatMode.RepeatOne);
        var entry = new RecentListenEntry(new RecentListen(1, historical, "Historical", "Artist", DateTime.UtcNow));

        await _viewModel.PlayHistoryNowCommand.ExecuteAsync(entry);

        await _playback.Received(1).PlayNextAsync(Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { historical })));
        await _playback.Received(1).PlayQueueItemAsync(historical);
        await _playback.DidNotReceive().PlayAsync(Arg.Any<Guid>());
        await _playback.DidNotReceive().NextAsync();
    }

    [Fact]
    public async Task FavoriteWriteFinishingAfterDisposal_LeavesThePlayerAndTrackUntouched()
    {
        var song = new Song { FolderId = Guid.NewGuid() };
        _playback.CurrentTrack.Returns(song);
        _playback.TrackChanged += Raise.Event<Action>();
        var write = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.SetSongsLovedAsync(Arg.Any<IEnumerable<Guid>>(), true).Returns(write.Task);

        var favoriting = _viewModel.ToggleFavoriteCommand.ExecuteAsync(null);
        _viewModel.Dispose();
        write.SetResult(true);
        await favoriting;

        song.IsLoved.Should().BeFalse();
        _viewModel.IsCurrentTrackFavorite.Should().BeFalse();
    }

    [Fact]
    public async Task FavoriteWriteFinishingAfterANewerLibraryChange_PreservesTheLatestFavorite()
    {
        var song = new Song { FolderId = Guid.NewGuid() };
        _playback.CurrentTrack.Returns(song);
        _playback.TrackChanged += Raise.Event<Action>();
        var write = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.SetSongsLovedAsync(Arg.Any<IEnumerable<Guid>>(), true).Returns(write.Task);
        _library.Reader.GetSongByIdAsync(song.Id).Returns(new Song { Id = song.Id, IsLoved = false });

        var favoriting = _viewModel.ToggleFavoriteCommand.ExecuteAsync(null);
        _library.Notifier.Changed += Raise.Event<EventHandler<LibraryChange>>(_library.Notifier, new LibraryChange(LibraryChangeKind.FavoritesChanged));
        write.SetResult(true);
        await favoriting;

        _viewModel.IsCurrentTrackFavorite.Should().BeFalse();
    }

    [Fact]
    public async Task FavoriteWriteFinishingAfterTrackChange_DoesNotMarkTheNewTrack()
    {
        var original = new Song { Title = "Original", FolderId = Guid.NewGuid() };
        var next = new Song { Title = "Next" };
        _playback.CurrentTrack.Returns(original);
        _playback.TrackChanged += Raise.Event<Action>();
        var write = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.SetSongsLovedAsync(Arg.Any<IEnumerable<Guid>>(), true).Returns(write.Task);

        var favoriting = _viewModel.ToggleFavoriteCommand.ExecuteAsync(null);
        _playback.CurrentTrack.Returns(next);
        _playback.TrackChanged += Raise.Event<Action>();
        write.SetResult(true);
        await favoriting;

        _viewModel.IsCurrentTrackFavorite.Should().BeFalse();
        await _library.Listening.Received(1).SetSongsLovedAsync(Arg.Is<IEnumerable<Guid>>(ids => ids.Single() == original.Id), true);
    }
}
