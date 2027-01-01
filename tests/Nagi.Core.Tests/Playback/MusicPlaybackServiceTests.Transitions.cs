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

    private void StartPreparedTrack(Song song)
    {
        _audioPlayer.CurrentPosition.Returns(TimeSpan.Zero);
        _audioPlayer.Duration.Returns(TimeSpan.FromMinutes(4));
        _audioPlayer.NextTrackStarted += Raise.Event<Action<Song, TimeSpan>>(song, TimeSpan.FromMinutes(3));
    }

    [Fact]
    public async Task NextTrackStarted_AdvancesTheQueueAndCreditsBothListensWithoutReloading()
    {
        var album = new PlaybackContext(PlaybackContextType.Album, Guid.NewGuid());
        _library.Listening.StartListenSessionAsync(_testSongs[0].Id, album).Returns(101L);
        _library.Listening.StartListenSessionAsync(_testSongs[1].Id, album).Returns(102L);
        await _service.PlayAsync(Ids(_testSongs), context: album);
        ApproachTrackEnd();
        await _service.AwaitPendingOperationsAsync();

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
        ApproachTrackEnd();
        await _service.AwaitPendingOperationsAsync();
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
        ApproachTrackEnd();
        await _service.AwaitPendingOperationsAsync();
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

        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        ApproachTrackEnd();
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
        ApproachTrackEnd();
        await _service.AwaitPendingOperationsAsync();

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

    [Fact]
    public async Task ServerSongFollowingALocalTrack_UsesTheStreamWhenTheLocalTrackEnds()
    {
        var next = _testSongs[1];
        next.RemoteId = "s1";
        var stream = new Uri("https://music.example.com/rest/stream.view?id=s1");
        _musicServers.GetStreamUriAsync(next).Returns(stream);
        await _service.PlayAsync(Ids(_testSongs));
        ApproachTrackEnd();
        await _service.AwaitPendingOperationsAsync();

        await _audioPlayer.DidNotReceive().SetNextAsync(next, Arg.Any<double>());

        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();
        await _audioPlayer.Received(1).LoadAsync(next, stream);
    }
}
