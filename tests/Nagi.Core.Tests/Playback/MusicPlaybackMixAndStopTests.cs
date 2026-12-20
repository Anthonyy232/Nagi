using AwesomeAssertions;
using Nagi.Core.Metadata;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Playback;

public partial class MusicPlaybackServiceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SupersededMix_DoesNotReplaceTheQueueOrReportAnEmptySelection(bool empty)
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        var lookup = new TaskCompletionSource<IReadOnlyList<MixCandidate>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.Listening.GetMixCandidatesAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<ShuffleMode>(), Arg.Any<int>(),
            Arg.Any<CancellationToken>()).Returns(call =>
        {
            started.SetResult(call.Arg<CancellationToken>());
            return lookup.Task;
        });
        var mixing = _service.PlayMixAsync(_testSongs.Select(s => s.Id), ShuffleMode.Unheard);
        var request = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await _service.NextAsync();
        lookup.SetResult(empty ? [] : _testSongs.Select(s => new MixCandidate(s.Id, "Artist", 1)).ToArray());

        (await mixing).Should().BeTrue();
        request.IsCancellationRequested.Should().BeTrue();
        _service.PlayOrder.Should().Equal(_testSongs.Select(s => s.Id));
        _service.CurrentTrack.Should().BeSameAs(_testSongs[1]);
    }

    [Fact]
    public async Task EmptyMix_LeavesCurrentPlaybackAndQueueUntouched()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        _library.Listening.GetMixCandidatesAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<ShuffleMode>(), Arg.Any<int>(),
            Arg.Any<CancellationToken>())
            .Returns(Array.Empty<MixCandidate>());
        _audioPlayer.ClearReceivedCalls();

        (await _service.PlayMixAsync(_testSongs.Select(s => s.Id), ShuffleMode.Unheard)).Should().BeFalse();

        _service.PlayOrder.Should().Equal(_testSongs.Select(s => s.Id));
        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
        await _audioPlayer.DidNotReceive().StopAsync();
        await _audioPlayer.DidNotReceive().LoadAsync(Arg.Any<Song>());
    }

    [Theory]
    [InlineData(ShuffleMode.Unheard, true)]
    [InlineData(ShuffleMode.MoreVariety, true)]
    [InlineData(ShuffleMode.Rediscover, false)]
    [InlineData(ShuffleMode.Random, true)]
    public async Task Mix_ExternalTracksHaveNoListeningHistory(ShuffleMode mode, bool eligible)
    {
        const string path = "C:\\temp\\mix.mp3";
        _metadataService.ExtractMetadataAsync(path).Returns(Extracted(new SongFileMetadata
        {
            Title = "External",
            Duration = TimeSpan.FromSeconds(90)
        }));
        _library.Listening.GetMixCandidatesAsync(Arg.Any<IEnumerable<Guid>>(), mode, 60, Arg.Any<CancellationToken>())
            .Returns(Array.Empty<MixCandidate>());
        await _service.InitializeAsync();
        await _service.AddTransientFilesToQueueAsync([path]);
        var transientId = _service.PlayOrder.Single();

        (await _service.PlayMixAsync([transientId, transientId], mode, avoidRecentDays: 60)).Should().Be(eligible);

        _service.PlayOrder.Should().Equal(transientId);
        await _library.Listening.Received(1).GetMixCandidatesAsync(
            Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { transientId })), mode, 60, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ClearQueueAsync_AfterAMix_ResetsTheShuffleModeAndSaysSo()
    {
        _library.Listening.GetMixCandidatesAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<ShuffleMode>(), Arg.Any<int>(),
            Arg.Any<CancellationToken>())
            .Returns(_testSongs.Select(s => new MixCandidate(s.Id, "Artist", 1)).ToArray());
        await _service.InitializeAsync();
        (await _service.PlayMixAsync(_testSongs.Select(s => s.Id), ShuffleMode.Unheard)).Should().BeTrue();
        var tracker = new EventTracker(_service);

        await _service.ClearQueueAsync();

        _service.CurrentShuffleMode.Should().Be(ShuffleMode.Random);
        tracker.ShuffleModeChangedCount.Should().Be(1);
    }

    [Fact]
    public async Task TimedMix_KeepsItsGeneratedOrderAndStopsAtQueueEndDespiteRepeat()
    {
        var candidates = _testSongs.Select((song, index) => new MixCandidate(song.Id, $"Artist {index}",
            TimeSpan.FromMinutes(2).Ticks)).ToArray();
        _library.Listening.GetMixCandidatesAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<ShuffleMode>(), Arg.Any<int>(),
            Arg.Any<CancellationToken>()).Returns(candidates);
        await _service.InitializeAsync();

        (await _service.PlayMixAsync(_testSongs.Select(s => s.Id), ShuffleMode.Unheard, TimeSpan.FromMinutes(4))).Should().BeTrue();
        _service.PlayOrder.Should().HaveCount(2);
        _service.CurrentShuffleMode.Should().Be(ShuffleMode.Unheard);
        await _service.SetRepeatModeAsync(RepeatMode.RepeatAll);
        await _service.PlayQueueItemAsync(_service.PlayOrder[1]);
        _audioPlayer.MediaOpened += Raise.Event<Action>();
        _audioPlayer.ClearReceivedCalls();

        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeNull();
        await _audioPlayer.DidNotReceive().LoadAsync(Arg.Any<Song>());
    }

    [Fact]
    public async Task TimedMix_PlaysThroughOnceAndKeepsTheSavedRepeatMode()
    {
        var candidates = _testSongs.Select((song, index) => new MixCandidate(song.Id, $"Artist {index}",
            TimeSpan.FromMinutes(2).Ticks)).ToArray();
        _library.Listening.GetMixCandidatesAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<ShuffleMode>(), Arg.Any<int>(),
            Arg.Any<CancellationToken>()).Returns(candidates);
        await _service.InitializeAsync();
        await _service.SetRepeatModeAsync(RepeatMode.RepeatOne);

        (await _service.PlayMixAsync(_testSongs.Select(s => s.Id), ShuffleMode.Unheard, TimeSpan.FromMinutes(4))).Should().BeTrue();
        var order = _service.PlayOrder.ToList();
        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();
        _service.CurrentTrack!.Id.Should().Be(order[1]);
        _audioPlayer.PlaybackEnded += Raise.Event<Action>();
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeNull();
        _service.CurrentRepeatMode.Should().Be(RepeatMode.RepeatOne);
        _settingsService.Get(PlaybackSettings.RepeatMode).Should().Be(RepeatMode.RepeatOne);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ExpiredTimer_FinishesOnlyAnActivelyPlayingTrack(bool finishTrack, bool playing)
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        _audioPlayer.MediaOpened += Raise.Event<Action>();
        _audioPlayer.IsPlaying.Returns(playing);
        _service.ScheduleStop(PlaybackStopMode.Timer, TimeSpan.FromMinutes(1), finishTrack);
        _clock.Advance(TimeSpan.FromSeconds(59));
        _service.StopMode.Should().Be(PlaybackStopMode.Timer);
        _service.StopTimeRemaining.Should().Be(TimeSpan.FromSeconds(1));

        _clock.Advance(TimeSpan.FromSeconds(1));
        await _service.AwaitPendingOperationsAsync();

        if (finishTrack && playing)
        {
            _service.StopMode.Should().Be(PlaybackStopMode.AfterTrack);
            await _service.SetRepeatModeAsync(RepeatMode.RepeatOne);
            _audioPlayer.PlaybackEnded += Raise.Event<Action>();
            await _service.AwaitPendingOperationsAsync();
        }
        _service.CurrentTrack.Should().BeNull();
        _service.StopMode.Should().Be(PlaybackStopMode.Off);
    }

    [Fact]
    public async Task ExpiredTimer_WaitingForTheUiThread_DoesNotOverrideItsReplacement()
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        var ui = Substitute.For<SynchronizationContext>();
        var posted = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.When(context => context.Post(Arg.Any<SendOrPostCallback>(), Arg.Any<object?>()))
            .Do(call => posted.SetResult(() => call.ArgAt<SendOrPostCallback>(0)(call[1])));
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(ui);
            _service.ScheduleStop(PlaybackStopMode.Timer, TimeSpan.FromMinutes(1), finishCurrentTrack: false);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        _clock.Advance(TimeSpan.FromMinutes(1));
        var expire = await posted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _service.ScheduleStop(PlaybackStopMode.Timer, TimeSpan.FromMinutes(10));
        expire();
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
        _service.StopTimeRemaining.Should().Be(TimeSpan.FromMinutes(10));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledOrReplacedTimer_DoesNotStopPlaybackWhenItsTimeComes(bool replaced)
    {
        await _service.InitializeAsync();
        await _service.PlayAsync(Ids(_testSongs));
        _service.ScheduleStop(PlaybackStopMode.Timer, TimeSpan.FromMinutes(1), finishCurrentTrack: false);

        if (replaced) _service.ScheduleStop(PlaybackStopMode.Timer, TimeSpan.FromMinutes(10), finishCurrentTrack: false);
        else _service.ScheduleStop(PlaybackStopMode.Off);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await _service.AwaitPendingOperationsAsync();

        _service.CurrentTrack.Should().BeSameAs(_testSongs[0]);
        _service.StopTimeRemaining.Should().Be(replaced ? TimeSpan.FromMinutes(9) : null);
    }
}
