using AwesomeAssertions;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Playback;

public partial class MusicPlaybackServiceTests
{
    private int _eligibilityEvents;
    private TimeSpan _position;

    private void RaisePositionChanged() => _audioPlayer.PositionChanged += Raise.Event<Action>();

    private void RetainSeeks()
    {
        _audioPlayer.CurrentPosition.Returns(_ => _position);
        var firstPlay = false;
        _audioPlayer.When(player => player.LoadAsync(Arg.Any<Song>(), Arg.Any<Uri?>())).Do(_ =>
        {
            _position = TimeSpan.Zero;
            firstPlay = true;
        });
        _audioPlayer.PlayAsync().Returns(_ =>
        {
            TimeSpan? start = firstPlay ? _position : null;
            firstPlay = false;
            return start;
        });
        _audioPlayer.When(player => player.SeekAsync(Arg.Any<TimeSpan>()))
            .Do(call => _position = call.Arg<TimeSpan>());
    }

    private async Task RestoreAtAsync(int seconds)
    {
        RetainSeeks();
        var song = _testSongs[0];
        song.Duration = TimeSpan.FromMinutes(3);
        _playbackStateStore.LoadAsync().Returns(new PlaybackState
        {
            PlaybackQueueTrackIds = [song.Id],
            PositionId = song.Id,
            IsLoaded = true,
            Elapsed = TimeSpan.FromSeconds(seconds)
        });
        _library.Listening.StartListenSessionAsync(song.Id, Arg.Any<PlaybackContext>()).Returns(52L);
        await _service.InitializeAsync();
    }

    [Theory]
    [InlineData(100, 2L, 80)]
    [InlineData(110, 3L, 70)]
    public async Task Resume_OnlyCreditsThePartPlayedInEachSession(
        int resumeAt, long finalListenId, int remainingSeconds)
    {
        RetainSeeks();
        var song = _testSongs[0];
        song.Duration = TimeSpan.FromMinutes(3);
        PlaybackState? saved = null;
        _playbackStateStore.LoadAsync().Returns(_ => saved);
        _playbackStateStore.When(store => store.SaveAsync(Arg.Any<PlaybackState>()))
            .Do(call => saved = call.Arg<PlaybackState>());
        _library.Listening.StartListenSessionAsync(song.Id, Arg.Any<PlaybackContext>()).Returns(1L, 2L, 3L);
        await _service.InitializeAsync();
        await _service.PlayAsync(song.Id);
        _position = TimeSpan.FromSeconds(100);
        RaisePositionChanged();
        await _service.SavePlaybackStateAsync();
        await _service.DisposeAsync();
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            1L, TimeSpan.FromSeconds(100), PlaybackEndReason.PausedAndAbandoned);

        if (resumeAt > 100)
        {
            _position = TimeSpan.Zero;
            await using var middle = CreateService();
            await middle.InitializeAsync();
            await middle.PlayPauseAsync();
            _position = TimeSpan.FromSeconds(resumeAt);
            RaisePositionChanged();
            await middle.SavePlaybackStateAsync();
        }

        _position = TimeSpan.Zero;
        await using var resumed = CreateService();
        await resumed.InitializeAsync();
        resumed.CurrentPosition.Should().Be(TimeSpan.FromSeconds(resumeAt));
        await resumed.PlayPauseAsync();
        _position += TimeSpan.FromSeconds(1);
        RaisePositionChanged();
        _position = TimeSpan.FromSeconds(179);
        RaisePositionChanged();
        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await resumed.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).MarkListenAsEligibleForScrobblingAsync(Arg.Any<long>());
        await _library.Listening.Received().MarkListenAsEligibleForScrobblingAsync(1L);
        if (resumeAt > 100)
            await _library.Listening.Received(1).FinalizeListenSessionAsync(
                2L, TimeSpan.FromSeconds(10), PlaybackEndReason.PausedAndAbandoned);
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            finalListenId, TimeSpan.FromSeconds(remainingSeconds), PlaybackEndReason.Finished);
    }

    [Theory]
    [InlineData(20, 120, 125, 5, 0)]
    [InlineData(120, 20, 115, 95, 1)]
    public async Task SeekBeforeFirstPlay_CountsFromTheChosenPosition(
        int restored, int start, int end, int listened, int eligiblePlays)
    {
        await RestoreAtAsync(restored);
        await _service.SeekAsync(TimeSpan.FromSeconds(start));
        await _service.PlayPauseAsync();
        _position = TimeSpan.FromSeconds(end);
        RaisePositionChanged();
        await _service.PlayAsync(_testSongs[1].Id);
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            52L, TimeSpan.FromSeconds(listened), PlaybackEndReason.Skipped);
        await _library.Listening.Received(eligiblePlays).MarkListenAsEligibleForScrobblingAsync(52L);
    }

    [Fact]
    public async Task SeekWhileLoadingGain_CountsFromWherePlaybackBegins()
    {
        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        await RestoreAtAsync(20);
        var gain = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Reader.GetSongByIdAsync(_testSongs[0].Id).Returns(gain.Task);

        var play = _service.PlayPauseAsync();
        await _service.SeekAsync(TimeSpan.FromSeconds(120));
        gain.SetResult(_testSongs[0]);
        await play;
        _position = TimeSpan.FromSeconds(125);
        await _service.StopAsync();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            52L, TimeSpan.FromSeconds(5), PlaybackEndReason.PausedAndAbandoned);
    }

    [Fact]
    public async Task RejectedPlay_DoesNotCountTheSavedPositionAsListening()
    {
        await RestoreAtAsync(120);
        _audioPlayer.PlayAsync().Returns((TimeSpan?)null);

        await _service.PlayPauseAsync();
        RaisePositionChanged();
        await _service.StopAsync();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.DidNotReceive().MarkListenAsEligibleForScrobblingAsync(52L);
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            52L, TimeSpan.Zero, PlaybackEndReason.PausedAndAbandoned);
    }

    [Fact]
    public async Task RejectedStartSeek_CountsFromThePositionThePlayerAccepted()
    {
        await RestoreAtAsync(120);
        var start = new TaskCompletionSource<TimeSpan?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.PlayAsync().Returns(start.Task);

        var playing = _service.PlayPauseAsync();
        _position = TimeSpan.FromSeconds(2);
        start.SetResult(TimeSpan.Zero);
        await playing;
        _position = TimeSpan.FromSeconds(5);
        await _service.StopAsync();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            52L, TimeSpan.FromSeconds(5), PlaybackEndReason.PausedAndAbandoned);
    }

    [Fact]
    public async Task QueuedSeekDuringLoad_DoesNotCountTheSkippedPartOfANewTrack()
    {
        RetainSeeks();
        var song = _testSongs[0];
        song.Duration = TimeSpan.FromMinutes(3);
        _library.Listening.StartListenSessionAsync(song.Id, Arg.Any<PlaybackContext>()).Returns(52L);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.LoadAsync(song).Returns(loaded.Task);

        var play = _service.PlayAsync(song.Id);
        await _service.SeekAsync(TimeSpan.FromSeconds(120));
        loaded.SetResult();
        await play;
        _position = TimeSpan.FromSeconds(121);
        RaisePositionChanged();
        await _service.StopAsync();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.DidNotReceive().MarkListenAsEligibleForScrobblingAsync(Arg.Any<long>());
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            52L, TimeSpan.FromSeconds(1), PlaybackEndReason.PausedAndAbandoned);
    }

    [Fact]
    public async Task Resume_AcrossPause_QualifiesAfterHalfTheTrackSinceRestore()
    {
        await RestoreAtAsync(20);
        await _service.PlayPauseAsync();
        _position = TimeSpan.FromSeconds(60);
        _audioPlayer.IsPlaying.Returns(true);
        await _service.PlayPauseAsync();
        _audioPlayer.IsPlaying.Returns(false);
        await _service.PlayPauseAsync();

        _position = TimeSpan.FromSeconds(109);
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();
        await _library.Listening.DidNotReceive().MarkListenAsEligibleForScrobblingAsync(Arg.Any<long>());

        _position = TimeSpan.FromSeconds(110);
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();
        await _library.Listening.Received(1).MarkListenAsEligibleForScrobblingAsync(52L);
    }

    [Fact]
    public async Task ReplacingResumedTrack_AppliesOffsetOnlyToOutgoingListen()
    {
        await RestoreAtAsync(100);
        await _service.PlayPauseAsync();
        _position = TimeSpan.FromSeconds(125);
        var next = _testSongs[1];
        next.Duration = TimeSpan.FromMinutes(3);
        _library.Listening.StartListenSessionAsync(next.Id, Arg.Any<PlaybackContext>()).Returns(53L);
        await _service.PlayAsync(next.Id);
        _position = TimeSpan.FromSeconds(90);
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).FinalizeListenSessionAsync(52L, TimeSpan.FromSeconds(25), PlaybackEndReason.Skipped);
        await _library.Listening.Received(1).MarkListenAsEligibleForScrobblingAsync(53L);
    }

    [Fact]
    public async Task Previous_BeforeFirstPlay_RestartsWithNormalizationAndAFullListen()
    {
        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        var song = _testSongs[0];
        song.ReplayGainTrackGain = -6;
        await RestoreAtAsync(20);

        await _service.PreviousAsync();

        _service.CurrentPosition.Should().Be(TimeSpan.Zero);
        Received.InOrder(() =>
        {
            _audioPlayer.SeekAsync(TimeSpan.Zero);
            _library.Listening.StartListenSessionAsync(song.Id, Arg.Any<PlaybackContext>());
            _audioPlayer.SetReplayGainAsync(-6);
            _audioPlayer.PlayAsync();
        });
        _position = TimeSpan.FromSeconds(90);
        RaisePositionChanged();
        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).MarkListenAsEligibleForScrobblingAsync(52L);
        await _library.Listening.Received(1).FinalizeListenSessionAsync(
            52L, TimeSpan.FromMinutes(3), PlaybackEndReason.Finished);
    }

    [Fact]
    public async Task Eligibility_DuringTrackLoad_DoesNotCountThePreviousTracksPosition()
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(1L);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _audioPlayer.LoadAsync(_testSongs[0]).Returns(release.Task);
        var playback = _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(91));
        _audioPlayer.IsPlaying.Returns(true);
        _audioPlayer.StateChanged += Raise.Event<Action>();

        RaisePositionChanged();
        release.SetResult();
        await playback;
        await _service.AwaitPendingOperationsAsync();

        _eligibilityEvents.Should().Be(0);
        await _library.Listening.DidNotReceive().MarkListenAsEligibleForScrobblingAsync(Arg.Any<long>());
    }

    [Fact]
    public async Task Eligibility_WhenTheListenWasClearedFromHistory_IsNotRetried()
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(1L);
        _library.Listening.MarkListenAsEligibleForScrobblingAsync(1L).Returns(false);
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(91));

        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        _eligibilityEvents.Should().Be(0);
        await _library.Listening.Received(1).MarkListenAsEligibleForScrobblingAsync(1L);
    }

    [Fact]
    public async Task Eligibility_WhenDatabaseUpdateFails_RetriesWithoutEmittingSuccess()
    {
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(1L);
        _library.Listening.MarkListenAsEligibleForScrobblingAsync(1L)
            .Returns(Task.FromException<bool>(new InvalidOperationException("Database unavailable")));
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(91));

        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();
        _eligibilityEvents.Should().Be(0);
        _library.Listening.MarkListenAsEligibleForScrobblingAsync(1L).Returns(true);
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        _eligibilityEvents.Should().Be(1);
        await _library.Listening.Received(2).MarkListenAsEligibleForScrobblingAsync(1L);
    }

    [Theory]
    [InlineData(180, 90, true)]
    [InlineData(600, 240, true)]
    [InlineData(30, 20, false)]
    [InlineData(180, 30, false)]
    public async Task OnPositionChanged_RespectsDurationAndListeningThresholds(
        int durationSeconds, int playedSeconds, bool eligible)
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(1L);
        await _service.PlayAsync(_testSongs[0].Id);
        _audioPlayer.Duration.Returns(TimeSpan.FromSeconds(durationSeconds));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(playedSeconds));

        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(eligible ? 1 : 0).MarkListenAsEligibleForScrobblingAsync(1L);
        _eligibilityEvents.Should().Be(eligible ? 1 : 0);
    }

    [Fact]
    public async Task OnPositionChanged_WhenNoActiveSession_DoesNotMarkEligible()
    {
        await _service.InitializeAsync();

        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromMinutes(2));

        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.DidNotReceive().MarkListenAsEligibleForScrobblingAsync(Arg.Any<long>());
    }

    [Fact]
    public async Task OnPositionChanged_AfterEligibilityMet_DoesNotMarkAgain()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(5L);
        await _service.PlayAsync(_testSongs[0].Id);

        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(91));

        RaisePositionChanged();
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).MarkListenAsEligibleForScrobblingAsync(5L);
        _eligibilityEvents.Should().Be(1);
    }

    [Fact]
    public async Task EligibilityEvent_WhenTheMarkFinishesAfterATrackChange_IsStillRaised()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(20L);
        _library.Listening.StartListenSessionAsync(_testSongs[1].Id, Arg.Any<PlaybackContext>()).Returns(21L);
        var markStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseMark = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.MarkListenAsEligibleForScrobblingAsync(20L).Returns(_ =>
        {
            markStarted.TrySetResult();
            return releaseMark.Task;
        });

        await _service.PlayAsync(_testSongs.Select(song => song.Id), startIndex: 0);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(91));
        RaisePositionChanged();
        await markStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await _service.NextAsync();
        releaseMark.TrySetResult(true);
        await _service.AwaitPendingOperationsAsync();

        _eligibilityEvents.Should().Be(1);
        await _library.Listening.DidNotReceive().MarkListenAsEligibleForScrobblingAsync(21L);
    }

    [Fact]
    public async Task OnPositionChanged_AfterTrackChange_ResetsEligibilityAndMarksNewSession()
    {
        await _service.InitializeAsync();
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, Arg.Any<PlaybackContext>()).Returns(10L);
        _library.Listening.StartListenSessionAsync(_testSongs[1].Id, Arg.Any<PlaybackContext>()).Returns(11L);
        await _service.PlayAsync(_testSongs.Select(song => song.Id), startIndex: 0);

        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(3));
        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(91));
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        await _service.NextAsync();
        await _service.AwaitPendingOperationsAsync();

        _audioPlayer.CurrentPosition.Returns(TimeSpan.FromSeconds(91));
        RaisePositionChanged();
        await _service.AwaitPendingOperationsAsync();

        await _library.Listening.Received(1).MarkListenAsEligibleForScrobblingAsync(10L);
        await _library.Listening.Received(1).MarkListenAsEligibleForScrobblingAsync(11L);
    }
}
