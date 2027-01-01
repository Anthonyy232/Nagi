using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Player;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Shell;
using Nagi.Presentation.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Player;

public partial class PlayerViewModelTests : IDisposable
{
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private readonly SettingsService _settings = TestSettings.Create();
    private readonly QueuedDispatcher _dispatcher = new() { Hold = false };
    private readonly FakeTimeProvider _time = new();
    private readonly IWindowService _window = Substitute.For<IWindowService>();
    private readonly PlayerViewModel _viewModel;
    private readonly LibraryFakes _library = new LibraryFakes();

    public PlayerViewModelTests()
    {
        _window.IsVisible.Returns(true);
        _playback.PlayOrder.Returns(Array.Empty<Guid>());
        _settings.Set(PlayerSettings.PlayerButtons, new[] { "Volume", "Shuffle", "Previous", "PlayPause", "Next", "Repeat", "Separator", "Lyrics", "Queue" }
            .Select(id => new PlayerButtonSetting { Id = id, DisplayName = id, IsEnabled = true }).ToList());
        _viewModel = new PlayerViewModel(_playback, Substitute.For<IMusicNavigationService>(),
            _dispatcher, _settings, _window,
            _library.Reader, _library.Listening, _library.Notifier, NullLogger<PlayerViewModel>.Instance, Substitute.For<IUIService>(), _time);
    }

    public void Dispose() => _viewModel.Dispose();

    [Fact]
    public async Task OpeningIndicator_ShowsOnlyForASongSlowToOpen()
    {
        _playback.IsOpening.Returns(true);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _time.Advance(TimeSpan.FromMilliseconds(250));
        _playback.IsOpening.Returns(false);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _time.Advance(TimeSpan.FromMilliseconds(500));
        await _viewModel.PendingOpeningIndicator.WaitAsync(TimeSpan.FromSeconds(5));
        _viewModel.IsOpening.Should().BeFalse("a song that opens at once shouldn't flash the indicator");

        _playback.IsOpening.Returns(true);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _time.Advance(TimeSpan.FromMilliseconds(500));
        await _viewModel.PendingOpeningIndicator.WaitAsync(TimeSpan.FromSeconds(5));
        _viewModel.IsOpening.Should().BeTrue();
        _viewModel.PlayPauseButtonToolTip.Should().Be(Strings.Status_Loading);

        _playback.IsOpening.Returns(false);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _viewModel.IsOpening.Should().BeFalse();
    }

    [Fact]
    public async Task OpeningIndicator_QueuedForAnEarlierLoad_DoesNotSkipTheNewDelay()
    {
        _playback.IsOpening.Returns(true);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _dispatcher.Hold = true;
        _time.Advance(TimeSpan.FromMilliseconds(500));
        var showPrevious = await _dispatcher.NextAsync();

        _dispatcher.Hold = false;
        _playback.CurrentTrack.Returns(new Song { Title = "Next" });
        _playback.TrackChanged += Raise.Event<Action>();
        await showPrevious();

        _viewModel.IsOpening.Should().BeFalse();
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _time.Advance(TimeSpan.FromMilliseconds(500));
        await _viewModel.PendingOpeningIndicator.WaitAsync(TimeSpan.FromSeconds(5));
        _viewModel.IsOpening.Should().BeTrue();
    }

    [Fact]
    public void ASongRestoredAfterThePlayerIsCreated_ShowsItsDurationBeforeItPlays()
    {
        _playback.CurrentTrack.Returns(new Song { Title = "Restored" });
        _playback.Duration.Returns(TimeSpan.FromSeconds(248));
        _playback.TrackChanged += Raise.Event<Action>();

        _viewModel.TotalDuration.Should().Be(248);
    }

    [Fact]
    public void ServiceVolumeChanges_UpdateBothIconsAndMuteTooltip()
    {
        var volumeButton = _viewModel.MainTransportButtons.Single(button => button.Id == PlayerButtonIds.Volume);
        _playback.Volume.Returns(.9);
        _playback.VolumeStateChanged += Raise.Event<Action>();
        _viewModel.VolumeIcon.Should().Be(AppIcon.VolumeHigh);
        volumeButton.DynamicIcon.Should().Be(_viewModel.VolumeIcon);

        _playback.Volume.Returns(0);
        _playback.VolumeStateChanged += Raise.Event<Action>();
        var muteTooltip = volumeButton.DynamicToolTip;
        _playback.IsMuted.Returns(true);
        _playback.VolumeStateChanged += Raise.Event<Action>();

        _viewModel.VolumeIcon.Should().Be(AppIcon.Mute);
        volumeButton.DynamicIcon.Should().Be(_viewModel.VolumeIcon);
        volumeButton.DynamicToolTip.Should().NotBe(muteTooltip);
        _playback.DidNotReceive().SetVolumeAsync(Arg.Any<double>());
    }

    [Fact]
    public async Task Queue_LoadsOnlyWhileSomeViewShowsIt()
    {
        var first = new Song { Title = "First" };
        var next = new Song { Title = "Next" };
        _playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, Song> { [first.Id] = first, [next.Id] = next });
        _playback.UpcomingQueue.Returns(new[] { first.Id });
        _playback.QueueChanged += Raise.Event<Action>();
        _playback.TrackChanged += Raise.Event<Action>();
        await _playback.DidNotReceive().GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());

        _viewModel.SetCompactQueueShown(true);
        _viewModel.SetCompactQueueShown(true);
        _viewModel.Queue.Should().ContainSingle().Which.Should().BeEquivalentTo(new { first.Id, first.Title });

        _viewModel.SetCompactQueueShown(false);
        _playback.UpcomingQueue.Returns(new[] { next.Id });
        _playback.QueueChanged += Raise.Event<Action>();
        _viewModel.Queue.Should().ContainSingle().Which.Should().BeEquivalentTo(new { next.Id, next.Title });

        _viewModel.IsQueuePanelOpen = true;
        _viewModel.SetCompactQueueShown(false);
        _playback.UpcomingQueue.Returns(new[] { first.Id });
        _playback.QueueChanged += Raise.Event<Action>();
        _viewModel.Queue.Should().ContainSingle().Which.Should().BeEquivalentTo(new { first.Id, first.Title });

        _viewModel.IsQueuePanelOpen = false;
        _playback.ClearReceivedCalls();
        _playback.UpcomingQueue.Returns(new[] { next.Id });
        _playback.QueueChanged += Raise.Event<Action>();
        await _playback.DidNotReceive().GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ShownQueue_IsReloadedWhenSongsChangeButNotWhenAFavoriteDoes()
    {
        var first = new Song { Title = "First" };
        _playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, Song> { [first.Id] = first });
        _playback.UpcomingQueue.Returns(new[] { first.Id });
        _viewModel.SetCompactQueueShown(true);
        _playback.ClearReceivedCalls();

        _library.Notifier.Changed += Raise.Event<EventHandler<LibraryChange>>(_library.Notifier, new LibraryChange(LibraryChangeKind.FavoritesChanged));
        await _playback.DidNotReceive().GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());

        _library.Notifier.Changed += Raise.Event<EventHandler<LibraryChange>>(_library.Notifier, new LibraryChange(LibraryChangeKind.SongsChanged));
        await _playback.Received().GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Position_FollowsTheClockBetweenNotificationsAndAfterARestart()
    {
        _playback.IsPlaying.Returns(true);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(8));
        _playback.PositionChanged += Raise.Event<Action>();

        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(9));
        _time.Advance(TimeSpan.FromMilliseconds(300));
        _viewModel.CurrentTimeText.Should().Be("0:09");

        _playback.CurrentPosition.Returns(TimeSpan.Zero);
        _time.Advance(TimeSpan.FromMilliseconds(300));
        _viewModel.CurrentTimeText.Should().Be("0:00");
        _viewModel.CurrentPosition.Should().Be(0);
        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
    }

    [Fact]
    public void Position_ResumesAfterADragAndShowsTheFinalClockReadingOnPause()
    {
        _playback.IsPlaying.Returns(true);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _viewModel.IsUserDraggingSlider = true;
        _viewModel.CurrentPosition = 45;
        _time.Advance(TimeSpan.FromSeconds(1));
        _viewModel.IsUserDraggingSlider = false;
        _playback.Received(1).SeekAsync(TimeSpan.FromSeconds(45));

        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(46));
        _time.Advance(TimeSpan.FromSeconds(1));
        _viewModel.CurrentPosition.Should().Be(46);

        _playback.CurrentPosition.Returns(TimeSpan.Zero);
        _playback.IsPlaying.Returns(false);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _viewModel.CurrentPosition.Should().Be(0);
        _playback.ClearReceivedCalls();
        _time.Advance(TimeSpan.FromSeconds(1));
        _ = _playback.DidNotReceive().CurrentPosition;
    }

    [Fact]
    public void Position_FollowsVisiblePlayersAndCatchesUpAfterBeingHidden()
    {
        _playback.IsPlaying.Returns(true);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(10));
        _playback.PositionChanged += Raise.Event<Action>();
        _viewModel.CurrentPosition.Should().Be(10);

        _window.IsMinimized.Returns(true);
        _window.UIStateChanged += Raise.Event<Action>();
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(25));
        _playback.ClearReceivedCalls();
        _playback.PositionChanged += Raise.Event<Action>();
        _time.Advance(TimeSpan.FromSeconds(1));
        _viewModel.CurrentPosition.Should().Be(10);
        _ = _playback.DidNotReceive().CurrentPosition;

        _window.IsMiniPlayerActive.Returns(true);
        _window.UIStateChanged += Raise.Event<Action>();
        _viewModel.CurrentPosition.Should().Be(25);
        _viewModel.SetTrayPopupVisible(true);
        _window.IsMiniPlayerActive.Returns(false);
        _window.IsVisible.Returns(false);
        _window.UIStateChanged += Raise.Event<Action>();
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(30));
        _playback.PositionChanged += Raise.Event<Action>();
        _viewModel.CurrentPosition.Should().Be(30);

        _viewModel.SetTrayPopupVisible(false);
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(75));
        _playback.PositionChanged += Raise.Event<Action>();
        _viewModel.CurrentPosition.Should().Be(30);
        _viewModel.SetTrayPopupVisible(true);
        _viewModel.CurrentPosition.Should().Be(75);
        _viewModel.SetTrayPopupVisible(false);

        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(90));
        _window.IsMinimized.Returns(false);
        _window.IsVisible.Returns(true);
        _window.UIStateChanged += Raise.Event<Action>();
        _viewModel.CurrentPosition.Should().Be(90);
        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
    }

    [Fact]
    public void Position_WhenTheTrackChangesBetweenReads_DoesNotSeekIntoTheNextSong()
    {
        _playback.CurrentPosition.Returns(TimeSpan.FromMinutes(4), TimeSpan.Zero);
        _playback.ClearReceivedCalls();

        _playback.PositionChanged += Raise.Event<Action>();

        _viewModel.CurrentPosition.Should().Be(240);
        _ = _playback.Received(1).CurrentPosition;
        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
        _playback.TrackChanged += Raise.Event<Action>();
        _viewModel.CurrentPosition.Should().Be(0);
    }

    [Fact]
    public void TrackChange_NeverSeeks()
    {
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(10));
        _playback.PositionChanged += Raise.Event<Action>();
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.SongTitle))
                _playback.VolumeStateChanged += Raise.Event<Action>();
        };
        _playback.CurrentTrack.Returns(new Song { Title = "Next track" });

        _playback.TrackChanged += Raise.Event<Action>();
        _playback.CurrentPosition.Returns(TimeSpan.Zero);
        _playback.PositionChanged += Raise.Event<Action>();

        _viewModel.CurrentPosition.Should().Be(0);
        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShorterDuration_DoesNotTurnASliderClampIntoASeek(bool trackChanged)
    {
        _playback.Duration.Returns(TimeSpan.FromSeconds(2210));
        _playback.DurationChanged += Raise.Event<Action>();
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(1998));
        _playback.PositionChanged += Raise.Event<Action>();
        _viewModel.CurrentPosition.Should().Be(1998);
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.TotalDuration) && _viewModel.CurrentPosition > _viewModel.TotalDuration)
                _viewModel.CurrentPosition = _viewModel.TotalDuration;
        };

        _playback.Duration.Returns(TimeSpan.FromSeconds(221));
        if (trackChanged)
        {
            _playback.CurrentTrack.Returns(new Song { Title = "Shorter song" });
            _playback.TrackChanged += Raise.Event<Action>();
        }
        else
        {
            _playback.DurationChanged += Raise.Event<Action>();
        }

        _viewModel.TotalDuration.Should().Be(221);
        _viewModel.CurrentPosition.Should().Be(trackChanged ? 0 : 221);
        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
    }

    [Theory]
    [InlineData(10.35)]
    [InlineData(10.75)]
    [InlineData(10.0)]
    public void SeekSlider_WhilePaused_AppliesSmallMoves(double target)
    {
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(10.25));
        _playback.PositionChanged += Raise.Event<Action>();

        _viewModel.CurrentPosition = target;

        _playback.Received(1).SeekAsync(TimeSpan.FromSeconds(target));
    }

    [Fact]
    public void Position_WhilePaused_ReportsFineSeeksWithoutSeekingBack()
    {
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(10.25));
        _playback.PositionChanged += Raise.Event<Action>();
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(10.28));
        _playback.PositionChanged += Raise.Event<Action>();

        _viewModel.CurrentPosition.Should().Be(10.28);
        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
    }

    [Fact]
    public void SeekSlider_WhilePlaying_IgnoresSmallDifferencesFromThePlaybackClock()
    {
        _playback.IsPlaying.Returns(true);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(10.25));
        _playback.PositionChanged += Raise.Event<Action>();

        _viewModel.CurrentPosition = 10.75;

        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
    }

    [Fact]
    public void SeekSlider_DragAcrossATrackRestart_DoesNotSeekTheNewListen()
    {
        _playback.CurrentTrack.Returns(new Song { Title = "On repeat" });
        _playback.TrackChanged += Raise.Event<Action>();
        _viewModel.IsUserDraggingSlider = true;
        _viewModel.CurrentPosition = 45;

        _playback.TrackChanged += Raise.Event<Action>();
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(2));
        _viewModel.CurrentPosition = 90;
        _viewModel.IsUserDraggingSlider = false;

        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
        _viewModel.CurrentPosition.Should().Be(2);
    }

    [Fact]
    public void SeekSlider_SeeksOnceWhenADragEndsAndNotWhenItOnlyFollowsPlayback()
    {
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(10));

        _viewModel.IsUserDraggingSlider = true;
        _viewModel.CurrentPosition = 40;
        _viewModel.CurrentPosition = 90;
        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());
        _viewModel.IsUserDraggingSlider = false;

        _playback.Received(1).SeekAsync(TimeSpan.FromSeconds(90));
        _playback.ClearReceivedCalls();
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(90.4));
        _viewModel.CurrentPosition = 90;
        _playback.DidNotReceive().SeekAsync(Arg.Any<TimeSpan>());

        _viewModel.CurrentPosition = 120;
        _playback.Received(1).SeekAsync(TimeSpan.FromSeconds(120));
    }

    [Fact]
    public async Task AddFilesToQueue_QueuesDroppedItemsByFileNameNotByFolder()
    {
        IEnumerable<string>? queued = null;
        _playback.AddTransientFilesToQueueAsync(Arg.Do<IEnumerable<string>>(paths => queued = paths.ToList()))
            .Returns(Task.CompletedTask);

        var alpha = Path.Combine("c", "Alpha");
        var bravo = Path.Combine("a", "bravo.mp3");
        var charlie = Path.Combine("b", "Charlie.mp3");
        await _viewModel.AddFilesToQueueAsync([charlie, bravo, alpha]);

        queued.Should().Equal(alpha, bravo, charlie);
    }

    [Fact]
    public void ArtworkFullScreenControlFollowsTheWindowWithTheToolbarButtonHidden()
    {
        var buttons = _settings.Get(PlayerSettings.PlayerButtons);
        buttons.Single(button => button.Id == PlayerButtonIds.FullScreen).IsEnabled = false;
        _settings.Set(PlayerSettings.PlayerButtons, buttons);
        _playback.CurrentTrack.Returns(new Song { AlbumArtUriFromTrack = "cover.jpg" });
        _playback.TrackChanged += Raise.Event<Action>();

        var icon = _viewModel.FullScreenIcon;
        var label = _viewModel.FullScreenButtonToolTip;
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.FullScreenIcon)) icon = _viewModel.FullScreenIcon;
            if (e.PropertyName == nameof(PlayerViewModel.FullScreenButtonToolTip)) label = _viewModel.FullScreenButtonToolTip;
        };

        _window.IsFullScreen.Returns(true);
        _window.UIStateChanged += Raise.Event<Action>();
        icon.Should().Be(AppIcon.ExitFullScreen);
        label.Should().Be(Strings.Player_ExitFullScreenButton_ToolTip);

        _viewModel.ToggleFullScreenCommand.Execute(null);
        _window.Received().SetFullScreen(false);
    }

    [Fact]
    public void FullScreen_FollowsTheWindowAndEndsWhenNoSongIsLeft()
    {
        _playback.CurrentTrack.Returns(new Song());
        _playback.TrackChanged += Raise.Event<Action>();
        _viewModel.ToggleFullScreenCommand.Execute(null);
        _window.Received(1).SetFullScreen(true);
        _window.IsFullScreen.Returns(true);
        _window.UIStateChanged += Raise.Event<Action>();
        _viewModel.IsFullScreen.Should().BeTrue();

        _playback.CurrentTrack.Returns((Song?)null);
        _playback.TrackChanged += Raise.Event<Action>();

        _window.Received(1).SetFullScreen(false);
    }
}
