using AwesomeAssertions;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Playback;

public partial class MusicPlaybackServiceTests
{
    private void ApproachTrackEnd()
    {
        _audioPlayer.IsPlaying.Returns(true);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(178));
        RaisePositionChanged();
    }

    private async Task PrepareNextTrackAsync()
    {
        ApproachTrackEnd();
        await _service.AwaitPendingOperationsAsync();
    }

    private void StartPreparedTrack(Song song)
    {
        _audioPlayer.CurrentPosition.Returns(TimeSpan.Zero);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(4));
        _audioPlayer.NextTrackStarted += Raise.Event<Action<Song, TimeSpan>>(song, TimeSpan.FromMinutes(3));
    }

    private void FailPreparedTrack(Song song)
    {
        _audioPlayer.IsPlaying.Returns(false);
        _audioPlayer.NextTrackFailed += Raise.Event<Action<Song, TimeSpan>>(song, TimeSpan.FromMinutes(3));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlaybackError_DuringAPlaylistLookup_StopsOnlyIfNoReplacementPlays(bool hasMatch)
    {
        await _service.PlayAsync(Ids(_testSongs));
        var playlist = Guid.NewGuid();
        var lookup = new TaskCompletionSource<List<Guid>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _smartPlaylists.GetMatchingSongIdsAsync(playlist, token: Arg.Any<CancellationToken>()).Returns(lookup.Task);
        var selecting = _service.PlaySmartPlaylistAsync(playlist);

        _audioPlayer.ErrorOccurred += Raise.Event<Action>();
        lookup.SetResult(hasMatch ? [_testSongs[1].Id] : []);
        await selecting;
        await _service.AwaitPendingOperationsAsync();

        if (hasMatch)
        {
            _service.CurrentTrack.Should().BeSameAs(_testSongs[1]);
            await _audioPlayer.Received(1).LoadAsync(_testSongs[1]);
            await _audioPlayer.DidNotReceive().StopAsync();
        }
        else
        {
            _service.CurrentTrack.Should().BeNull();
            await _audioPlayer.Received(1).StopAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeekFinishingAfterAGaplessTransition_DoesNotMoveTheNewSongsTimeline(bool repeatOne)
    {
        await _service.PlayAsync(Ids(_testSongs));
        if (repeatOne) await _service.SetRepeatModeAsync(RepeatMode.RepeatOne);
        await PrepareNextTrackAsync();
        var target = TimeSpan.FromSeconds(90);
        var seek = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.SeekAsync(target).Returns(seek.Task);

        var seeking = _service.SeekAsync(target);
        StartPreparedTrack(_testSongs[repeatOne ? 0 : 1]);
        seek.SetResult();
        await seeking;

        _mediaControls.DidNotReceive().SetTimeline(target, Arg.Any<TimeSpan>());
    }

    [Fact]
    public async Task TrackChanged_ReportsTheIncomingSongsTimelineBeforeThePlayerOpensIt()
    {
        await _service.PlayAsync(Ids(_testSongs));
        _testSongs[1].Duration = TimeSpan.FromMinutes(4);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(80));
        (TimeSpan Position, TimeSpan Duration) timeline = default;
        _service.TrackChanged += () => timeline = (_service.CurrentPosition, _service.Duration);

        await _service.NextAsync();

        timeline.Should().Be((TimeSpan.Zero, _testSongs[1].Duration));
    }

    [Fact]
    public async Task PlaybackEnded_StartsTheNextSongWhileThePreviousListenIsBeingSaved()
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(101L);
        await _service.PlayAsync(Ids(_testSongs));
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.FinalizeListenSessionAsync(101L, Arg.Any<TimeSpan>(), PlaybackEndReason.Finished)
            .Returns(saving.Task);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.PlayAsync().Returns(_ =>
        {
            started.TrySetResult();
            return (TimeSpan?)TimeSpan.Zero;
        });

        try
        {
            _audioPlayer.PlaybackEnded += Raise.Event<Action>();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            _service.CurrentTrack.Should().BeSameAs(_testSongs[1]);
        }
        finally
        {
            saving.SetResult();
        }
    }

    [Fact]
    public async Task NextTrackFailed_CompletesOnlyThePreviousListenAndLeavesTheQueueAtTheFailedSong()
    {
        var next = _testSongs[1];
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(101L);
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();
        FailPreparedTrack(next);
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeNull();
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            101L, TimeSpan.FromMinutes(3), PlaybackEndReason.Finished);
        await _library.Listening.DidNotReceive().StartListenSessionAsync(next.Id, Arg.Any<PlaybackContext>());

        await _service.PlayPauseAsync();
        _service.CurrentTrack.Should().BeSameAs(next);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectingThePreparedSong_WhileItStartsOrFails_DoesNotReloadIt(bool starts)
    {
        var next = _testSongs[1];
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();
        var lookup = new TaskCompletionSource<Uri?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _musicServers.GetStreamUriAsync(next).Returns(lookup.Task);
        var selecting = _service.NextAsync();

        if (starts) StartPreparedTrack(next);
        else FailPreparedTrack(next);
        lookup.SetResult(null);
        await selecting;
        await _service.AwaitPendingOperationsAsync();

        if (starts) _service.CurrentTrack.Should().BeSameAs(next);
        else _service.CurrentTrack.Should().BeNull();
        await _audioPlayer.DidNotReceive().LoadAsync(next, Arg.Any<Uri?>());
        await _library.Listening.Received(starts ? 1 : 0).StartListenSessionAsync(next.Id, Arg.Any<PlaybackContext>());
    }

    [Fact]
    public async Task NextTrackStarted_ReusesThePendingListenEvenWhenStoppedBeforeItIsSaved()
    {
        var next = _testSongs[1];
        var listen = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.StartListenSessionAsync(next.Id, Arg.Any<PlaybackContext>()).Returns(listen.Task);
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();
        var selecting = _service.NextAsync();

        StartPreparedTrack(next);
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(7));
        await _service.StopAsync();
        listen.SetResult(102L);
        await selecting;
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).StartListenSessionAsync(next.Id, Arg.Any<PlaybackContext>());
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            102L, TimeSpan.FromSeconds(7), PlaybackEndReason.PausedAndAbandoned);
        await _library.Listening.DidNotReceive().FinalizeListenSessionAsync(102L, TimeSpan.Zero, Arg.Any<PlaybackEndReason>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectingADifferentSong_DuringTheTransition_PreservesThatRequest(bool starts)
    {
        var requested = _testSongs[3];
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();
        var lookup = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(requested.Id).Returns(lookup.Task);
        var selecting = _service.PlayQueueItemAsync(requested.Id);

        if (starts) StartPreparedTrack(_testSongs[1]);
        else FailPreparedTrack(_testSongs[1]);
        lookup.SetResult(requested);
        await selecting;
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(requested);
        await _audioPlayer.Received(1).LoadAsync(requested);
    }

    [Fact]
    public async Task InvalidatedTransition_DuringEmptyPlaylistLookup_PlaysTheUpdatedSuccessor()
    {
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();
        var playlist = Guid.NewGuid();
        var lookup = new TaskCompletionSource<List<Guid>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _smartPlaylists.GetMatchingSongIdsAsync(playlist, token: Arg.Any<CancellationToken>()).Returns(lookup.Task);
        var selecting = _service.PlaySmartPlaylistAsync(playlist);

        await _service.PlayNextAsync([_testSongs[3].Id]);
        StartPreparedTrack(_testSongs[1]);
        lookup.SetResult([]);
        await selecting;
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[3]);
        await _audioPlayer.Received(1).LoadAsync(_testSongs[3]);
    }

    [Fact]
    public async Task NextTrackFailed_AfterTheQueueChanges_FollowsTheUpdatedOrder()
    {
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();
        await _service.PlayNextAsync([_testSongs[3].Id]);

        FailPreparedTrack(_testSongs[1]);
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[3]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LateTransition_DuringAnotherLoad_DoesNotEndTheNewListen(bool starts)
    {
        var requested = _testSongs[3];
        var load = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.LoadAsync(requested).Returns(load.Task);
        _library.Listening.StartListenSessionAsync(requested.Id, Arg.Any<PlaybackContext>()).Returns(103L);
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();
        var selecting = _service.PlayQueueItemAsync(requested.Id);

        if (starts) StartPreparedTrack(_testSongs[1]);
        else FailPreparedTrack(_testSongs[1]);
        load.SetResult();
        await selecting;
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(requested);
        _service.CurrentListenHistoryId.Should().Be(103L);
        await _library.Listening.DidNotReceive().FinalizeListenSessionAsync(
            103L, Arg.Any<TimeSpan>(), Arg.Any<PlaybackEndReason>());
    }

    [Fact]
    public async Task NextAsync_ReusesPreparedMetadataAndStartsTheSelectedSong()
    {
        var next = _testSongs[1];
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();

        await _service.NextAsync();

        await _library.Reader.Received(1).GetSongByIdAsync(next.Id);
        await _audioPlayer.Received(1).LoadAsync(next);
        _service.CurrentTrack.Should().BeSameAs(next);
    }

    [Fact]
    public async Task QueueEditsAfterTheNextSong_PreserveItsPendingLookupAndPreparedAudio()
    {
        var next = _testSongs[1];
        await _service.PlayAsync(Ids(_testSongs.Take(3)));
        var lookup = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(next.Id).Returns(lookup.Task);
        ApproachTrackEnd();
        await _service.AddRangeToQueueAsync([_testSongs[3].Id]);
        lookup.SetResult(next);
        await _service.AwaitPendingOperationsAsync();

        await _service.RemoveFromQueueAsync(_testSongs[2].Id);
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        await _library.Reader.Received(1).GetSongByIdAsync(next.Id);
        await _audioPlayer.Received(1).SetNextAsync(next);
        await _audioPlayer.DidNotReceive().SetNextAsync(null);
    }

    [Fact]
    public async Task EnablingNormalization_ReplacesThePreparedTrackWithItsTaggedGain()
    {
        var next = _testSongs[1];
        next.ReplayGainTrackGain = -6;
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();

        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        Received.InOrder(() =>
        {
            _audioPlayer.SetNextAsync(next, 0);
            _audioPlayer.SetNextAsync(null);
            _audioPlayer.SetNextAsync(next, -6);
        });
    }

    [Fact]
    public async Task NextTrackStarted_AdvancesTheQueueAndCreditsBothListensWithoutReloading()
    {
        var album = new PlaybackContext(PlaybackContextType.Album, Guid.NewGuid());
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, album).Returns(101L);
        _library.Listening.StartListenSessionAsync(_testSongs[1].Id, album).Returns(102L);
        await _service.PlayAsync(Ids(_testSongs), context: album);
        await PrepareNextTrackAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
        await _library.Listening.DidNotReceive().StartListenSessionAsync(_testSongs[1].Id, Arg.Any<PlaybackContext>());

        StartPreparedTrack(_testSongs[1]);
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[1]);
        _service.NextTrackId.Should().Be(_testSongs[2].Id);
        await _audioPlayer.DidNotReceive().LoadAsync(_testSongs[1], Arg.Any<Uri?>());
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            101L, TimeSpan.FromMinutes(3), PlaybackEndReason.Finished);

        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(14));
        await _service.StopAsync();
        await _service.AwaitPendingOperationsAsync();
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            102L, TimeSpan.FromSeconds(14), PlaybackEndReason.PausedAndAbandoned);
    }

    [Fact]
    public async Task NextTrackStarted_NotifiesObserversWhenTheNewListenIdArrivesAfterTheTrackChange()
    {
        var next = _testSongs[1];
        var listen = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.StartListenSessionAsync(next.Id, Arg.Any<PlaybackContext>()).Returns(listen.Task);
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();
        Song? announced = null;
        _service.TrackChanged += () => announced = _service.CurrentTrack;

        StartPreparedTrack(next);
        var trackBeforeListen = announced;
        long? observedListen = null;
        _service.PlaybackStateChanged += () => observedListen = _service.CurrentListenHistoryId;
        listen.SetResult(102L);
        await _service.AwaitPendingOperationsAsync();

        trackBeforeListen.Should().BeSameAs(next);
        observedListen.Should().Be(102L);
    }

    [Fact]
    public async Task StopAsync_WhileTheNextListenIsBeingSaved_FinalizesItWithoutReopeningTheSession()
    {
        var next = _testSongs[1];
        var listen = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.StartListenSessionAsync(next.Id, Arg.Any<PlaybackContext>()).Returns(listen.Task);
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();
        StartPreparedTrack(next);

        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(2));
        await _service.StopAsync();
        listen.SetResult(102L);
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentListenHistoryId.Should().BeNull();
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            102L, TimeSpan.FromSeconds(2), PlaybackEndReason.PausedAndAbandoned);
    }

    [Fact]
    public async Task PlayNextAsync_DuringPreparation_DiscardsTheOldLookupWhenItFinishesLast()
    {
        await _service.PlayAsync(Ids(_testSongs));
        var lookup = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(_testSongs[1].Id).Returns(lookup.Task);
        ApproachTrackEnd();

        await _service.PlayNextAsync([_testSongs[3].Id]);
        RaisePositionChanged();
        lookup.SetResult(_testSongs[1]);
        await _service.AwaitPendingOperationsAsync();

        await _audioPlayer.Received(1).SetNextAsync(_testSongs[3]);
        await _audioPlayer.DidNotReceive().SetNextAsync(_testSongs[1], Arg.Any<double>());
    }

    [Fact]
    public async Task NextTrackStarted_UsesTheNextTracksPeakLimitAndIgnoresLateGainFromThePreviousTrack()
    {
        var next = _testSongs[1];
        next.ReplayGainTrackGain = 6;
        next.ReplayGainTrackPeak = 0.9;
        await _service.PlayAsync(Ids(_testSongs));
        var gain = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(_testSongs[0].Id).Returns(gain.Task);
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.SetNextAsync(next, Arg.Any<double>()).Returns(_ =>
        {
            prepared.SetResult();
            return Task.CompletedTask;
        });

        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        ApproachTrackEnd();
        await prepared.Task.WaitAsync(TimeSpan.FromSeconds(5));
        StartPreparedTrack(next);
        gain.SetResult(new Song { Id = _testSongs[0].Id, ReplayGainTrackGain = -8 });
        await _service.AwaitPendingOperationsAsync();

        await _audioPlayer.Received(1).SetNextAsync(next, Arg.Is<double>(db => Math.Abs(db - 0.915) < 0.001));
        await _audioPlayer.DidNotReceive().SetReplayGainAsync(-8);
    }

    [Theory]
    [InlineData(RepeatMode.RepeatOne, PlaybackStopMode.AfterTrack, 0)]
    [InlineData(RepeatMode.RepeatAll, PlaybackStopMode.EndOfQueue, 1)]
    public async Task ScheduleStop_ClearsAPreparedRepeatAndPreventsRequeuing(
        RepeatMode repeat, PlaybackStopMode stop, int startIndex)
    {
        await _service.PlayAsync(Ids(_testSongs.Take(2)), startIndex);
        await _service.SetRepeatModeAsync(repeat);
        await PrepareNextTrackAsync();

        _service.ScheduleStop(stop);
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        Received.InOrder(() =>
        {
            _audioPlayer.SetNextAsync(_testSongs[0]);
            _audioPlayer.SetNextAsync(null);
        });
        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();
        _service.CurrentTrack.Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopAtQueueEnd_DoesNotWrapWhenTheLastSongIsMissing(bool scheduleDuringLookup)
    {
        await _service.PlayAsync(Ids(_testSongs.Take(2)));
        await _service.SetRepeatModeAsync(RepeatMode.RepeatAll);
        _library.Reader.GetSongByIdAsync(_testSongs[1].Id).Returns((Song?)null);
        var lookup = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(_testSongs[0].Id).Returns(lookup.Task);

        if (!scheduleDuringLookup) _service.ScheduleStop(PlaybackStopMode.EndOfQueue);
        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        if (scheduleDuringLookup) _service.ScheduleStop(PlaybackStopMode.EndOfQueue);
        lookup.SetResult(_testSongs[0]);
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeNull();
        _service.CurrentRepeatMode.Should().Be(RepeatMode.RepeatAll);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlaybackEnded_WhileStartingAListen_FollowsTheEditedQueue(bool remove)
    {
        await _service.PlayAsync(Ids(_testSongs));
        var pending = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.StartListenSessionAsync(_testSongs[1].Id, Arg.Any<PlaybackContext>()).Returns(pending.Task);

        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        if (remove) await _service.RemoveFromQueueAsync(_testSongs[1].Id);
        else await _service.PlayNextAsync([_testSongs[2].Id]);
        pending.SetResult(202L);
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[2]);
        await _audioPlayer.DidNotReceive().LoadAsync(_testSongs[1]);
        await _library.Listening.Received(1).FinalizeListenSessionAsync(202L, TimeSpan.Zero, PlaybackEndReason.PausedAndAbandoned);
    }

    [Fact]
    public async Task ServerSongFollowingALocalTrack_UsesTheStreamWhenTheLocalTrackEnds()
    {
        var next = _testSongs[1];
        next.RemoteId = "s1";
        var stream = new Uri("https://music.example.com/rest/stream.view?id=s1");
        _musicServers.GetStreamUriAsync(next).Returns(stream);
        await _service.PlayAsync(Ids(_testSongs));
        await PrepareNextTrackAsync();

        await _audioPlayer.DidNotReceive().SetNextAsync(next, Arg.Any<double>());

        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();
        await _audioPlayer.Received(1).LoadAsync(next, stream);
    }
}
