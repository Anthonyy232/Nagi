using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Library;
using Nagi.Core.Lyrics;
using Nagi.Core.Lyrics.Romanization;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Presentation.Common;
using Nagi.Presentation.Lyrics;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Lyrics;

public class LyricsPageViewModelTests
{
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private readonly ILibraryReader _library = Substitute.For<ILibraryReader>();
    private readonly ILrcService _lyrics = Substitute.For<ILrcService>();
    private readonly ILyricRomanizationService _romanization = Substitute.For<ILyricRomanizationService>();
    private readonly IUIService _ui = Substitute.For<IUIService>();

    public LyricsPageViewModelTests()
    {
        _romanization.ApplyRomanizationAsync(Arg.Any<IEnumerable<LyricLine>>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<LyricLine>>(call.Arg<IEnumerable<LyricLine>>().ToList()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lyrics_ShowTimedLinesOrPlainText(bool timed)
    {
        var song = new Song { Title = "Song" };
        const string raw = "[00:02.00]First";
        LyricLine[] lines = [new(TimeSpan.FromSeconds(2), "First")];
        _lyrics.GetLyricsAsync(song, Arg.Any<CancellationToken>()).Returns(new SongLyrics(raw, lines, timed));
        _library.GetSongByIdAsync(song.Id).Returns(song);
        _playback.CurrentTrack.Returns(song);

        using var viewModel = CreateViewModel();
        await viewModel.PendingLoad;

        viewModel.HasLyrics.Should().Be(timed);
        viewModel.HasUnsyncedLyrics.Should().Be(!timed);
        viewModel.EditableLyrics.Should().Be(raw);
        viewModel.CanEditLyrics.Should().BeTrue();
        viewModel.IsLoading.Should().BeFalse();
        (timed ? viewModel.LyricLines : viewModel.UnsyncedLyricLines).Should().Equal(lines);
    }

    [Fact]
    public async Task NewTimedLyrics_ScrollDirectlyToTheAlreadyActiveLine()
    {
        var song = new Song { Title = "Song" };
        LyricLine[] lines = [new(TimeSpan.FromSeconds(1), "First"), new(TimeSpan.FromSeconds(3), "Second")];
        _lyrics.GetLyricsAsync(song, Arg.Any<CancellationToken>()).Returns(new SongLyrics("raw", lines, true));
        _library.GetSongByIdAsync(song.Id).Returns(song);
        _playback.CurrentTrack.Returns(song);
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(4));
        var dispatcher = new QueuedDispatcher();
        using var viewModel = CreateViewModel(dispatcher);
        var scrolls = new List<(int Index, bool Immediate)>();
        viewModel.LyricsScrollRequested += immediate => scrolls.Add((viewModel.CurrentLineIndex, immediate));
        await viewModel.PendingLoad;
        await dispatcher.DrainAsync();

        scrolls.Should().Equal((1, true));
    }

    [Fact]
    public async Task TimedLyrics_ResetOnReplacementAndRestartWithoutScrollingOnEveryTick()
    {
        var dispatcher = new QueuedDispatcher();
        using var viewModel = CreateViewModel(dispatcher);
        var scrolls = new List<(int Index, bool Immediate)>();
        viewModel.LyricsScrollRequested += immediate => scrolls.Add((viewModel.CurrentLineIndex, immediate));

        async Task MoveTo(int seconds)
        {
            _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(seconds));
            _playback.PositionChanged += Raise.Event<Action>();
            await dispatcher.DrainAsync();
        }

        foreach (var title in new[] { "First", "Next" })
        {
            var song = new Song { Title = title };
            _lyrics.GetLyricsAsync(song, Arg.Any<CancellationToken>())
                .Returns(LyricsParser.Parse("[00:10.00]First\n[00:20.00]Second"));
            ChangeTrack(song);
            await viewModel.PendingLoad;
            await dispatcher.DrainAsync();
        }

        await MoveTo(5);
        await MoveTo(0);
        await MoveTo(10);
        await MoveTo(20);
        await MoveTo(0);

        scrolls.Should().Equal((-1, true), (-1, true), (-1, true), (0, true), (1, false), (-1, true));
        viewModel.CurrentLine.Should().BeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(250)]
    public async Task RestartAfterTappingALaterLine_ClearsThePendingHighlight(int elapsedMilliseconds)
    {
        PlayingSongWithLyrics("[00:10.00]First\n[00:20.00]Second", cached: false);
        using var viewModel = CreateViewModel();
        await viewModel.PendingLoad;
        await viewModel.SeekToLineAsync(viewModel.LyricLines[1]);
        viewModel.CurrentLineIndex.Should().Be(1);
        var scrolls = new List<(int Index, bool Immediate)>();
        viewModel.LyricsScrollRequested += immediate => scrolls.Add((viewModel.CurrentLineIndex, immediate));

        _playback.CurrentPosition.Returns(TimeSpan.FromMilliseconds(elapsedMilliseconds));
        _playback.PositionChanged += Raise.Event<Action>();

        scrolls.Should().Equal((-1, true));
        viewModel.CurrentLine.Should().BeNull();
    }

    [Fact]
    public async Task SeekingBackWithinTheFirstLine_LeavesManualScrollingAlone()
    {
        PlayingSongWithLyrics("[00:10.00]First\n[00:20.00]Second", cached: false);
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(18));
        using var viewModel = CreateViewModel();
        await viewModel.PendingLoad;
        viewModel.CurrentLineIndex.Should().Be(0);
        var scrolls = new List<bool>();
        viewModel.LyricsScrollRequested += scrolls.Add;

        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(17));
        _playback.PositionChanged += Raise.Event<Action>();

        scrolls.Should().BeEmpty();
    }

    [Fact]
    public async Task TappingALineWithAZeroSeekTarget_HighlightsItBeforeItsTimestamp()
    {
        PlayingSongWithLyrics("[00:00.10]First\n[00:20.00]Second", cached: false);
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(25));
        using var viewModel = CreateViewModel();
        await viewModel.PendingLoad;

        await viewModel.SeekToLineAsync(viewModel.LyricLines[0]);
        _playback.CurrentPosition.Returns(TimeSpan.Zero);
        _playback.PositionChanged += Raise.Event<Action>();

        viewModel.CurrentLineIndex.Should().Be(0);
        await _playback.Received(1).SeekAsync(TimeSpan.Zero);
    }

    [Fact]
    public async Task QueuedReset_FromOldTrack_CannotClearNewLyrics()
    {
        var dispatcher = new QueuedDispatcher();
        using var viewModel = CreateViewModel(dispatcher);
        await dispatcher.DrainAsync();
        var oldSong = ConfigureSong("Old");
        ChangeTrack(oldSong);
        dispatcher.TryDequeue(out var oldReset).Should().BeTrue();

        var nextSong = ConfigureSong("Next");
        ChangeTrack(nextSong);
        await viewModel.PendingLoad;
        await dispatcher.DrainAsync();
        await oldReset!();

        viewModel.SongTitle.Should().Be("Next");
        viewModel.LyricLines.Should().ContainSingle().Which.Text.Should().Be("Next");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ObsoleteFetchFailure_CannotChangeLoadingOrEditingState(bool dispose)
    {
        var dispatcher = new QueuedDispatcher();
        using var viewModel = CreateViewModel(dispatcher);
        await dispatcher.DrainAsync();
        var oldSong = new Song { Title = "Old" };
        var pending = new TaskCompletionSource<SongLyrics?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _lyrics.GetLyricsAsync(oldSong, Arg.Any<CancellationToken>()).Returns(pending.Task);
        ChangeTrack(oldSong);
        await dispatcher.DrainAsync();
        var next = new TaskCompletionSource<SongLyrics?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (dispose) viewModel.Dispose();
        else
        {
            var nextSong = new Song { Title = "Next" };
            _lyrics.GetLyricsAsync(nextSong, Arg.Any<CancellationToken>()).Returns(next.Task);
            ChangeTrack(nextSong);
            await dispatcher.DrainAsync();
        }

        pending.SetException(new IOException("Old fetch failed"));
        var failedUpdate = await dispatcher.NextAsync();
        await failedUpdate();

        viewModel.IsLoading.Should().BeTrue();
        viewModel.CanEditLyrics.Should().BeFalse();
        next.SetResult(null);
    }

    [Fact]
    public async Task QueuedPosition_FromOldLyrics_CannotSeekTheNewTrackDisplay()
    {
        var dispatcher = new QueuedDispatcher();
        using var viewModel = CreateViewModel(dispatcher);
        await dispatcher.DrainAsync();
        ChangeTrack(ConfigureSong("Old"));
        await viewModel.PendingLoad;
        await dispatcher.DrainAsync();
        _playback.CurrentPosition.Returns(TimeSpan.FromMinutes(4));
        _playback.PositionChanged += Raise.Event<Action>();
        dispatcher.TryDequeue(out var oldPosition).Should().BeTrue();
        _playback.CurrentPosition.Returns(TimeSpan.FromSeconds(3));
        ChangeTrack(ConfigureSong("Next"));
        await viewModel.PendingLoad;
        await dispatcher.DrainAsync();

        await oldPosition!();

        viewModel.CurrentPosition.Should().Be(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Prefetch_WaitsForCurrentLyricsBeforeFetchingNextTrack()
    {
        var current = new Song { Title = "Current" };
        var next = new Song { Title = "Next" };
        var currentLyrics = new TaskCompletionSource<SongLyrics?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.GetSongByIdAsync(current.Id).Returns(current);
        _library.GetSongByIdAsync(next.Id).Returns(next);
        _lyrics.GetLyricsAsync(current, Arg.Any<CancellationToken>()).Returns(currentLyrics.Task);
        _lyrics.GetLyricsAsync(next, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            nextRequested.SetResult();
            return Task.FromResult<SongLyrics?>(null);
        });
        _playback.NextTrackId.Returns(next.Id);
        _playback.CurrentTrack.Returns(current);
        using var viewModel = CreateViewModel();

        await _lyrics.DidNotReceive().GetLyricsAsync(next, Arg.Any<CancellationToken>());
        currentLyrics.SetResult(null);
        await nextRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        viewModel.IsLoading.Should().BeFalse();
        await _lyrics.Received(1).GetLyricsAsync(next, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Prefetch_FindsANextTrackFromOutsideTheLibraryInTheQueue()
    {
        var current = new Song { Title = "Current" };
        var next = new Song { Title = "Dropped file", FilePath = @"C:\temp\next.mp3" };
        _library.GetSongByIdAsync(current.Id).Returns(current);
        _library.GetSongByIdAsync(next.Id).Returns((Song?)null);
        _playback.GetQueueSongsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, Song> { [next.Id] = next });
        var nextRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _lyrics.GetLyricsAsync(next, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            nextRequested.SetResult();
            return Task.FromResult<SongLyrics?>(null);
        });
        _playback.NextTrackId.Returns(next.Id);
        _playback.CurrentTrack.Returns(current);

        using var viewModel = CreateViewModel();

        await nextRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task PrefetchLookup_CompletesAfterTrackChange_DoesNotBorrowNewTracksCancellationToken()
    {
        var current = new Song { Title = "Current" };
        var next = new Song { Title = "Old next" };
        var pending = new TaskCompletionSource<Song?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _library.GetSongByIdAsync(next.Id).Returns(pending.Task);
        _playback.NextTrackId.Returns(next.Id);
        _playback.CurrentTrack.Returns(current);
        using var viewModel = CreateViewModel();
        var prefetch = viewModel.PendingPrefetch;

        _playback.NextTrackId.Returns((Guid?)null);
        ChangeTrack(new Song { Title = "Replacement" });
        pending.SetResult(next);
        await prefetch.WaitAsync(TimeSpan.FromSeconds(5));

        await _lyrics.DidNotReceive().GetLyricsAsync(next, Arg.Any<CancellationToken>());
        await _library.Received(1).GetSongByIdAsync(next.Id);
    }

    private Song ConfigureSong(string title)
    {
        var song = new Song { Title = title, ArtistName = string.Empty };
        _lyrics.GetLyricsAsync(song, Arg.Any<CancellationToken>())
            .Returns(new SongLyrics(title, [new LyricLine(TimeSpan.Zero, title)], IsSynced: true));
        return song;
    }

    [Fact]
    public async Task EditLyrics_SavesTheEditedTextWithPlatformLineEndings()
    {
        var song = PlayingSongWithLyrics("Old", cached: false);
        using var viewModel = CreateViewModel();
        await viewModel.PendingLoad;
        _ui.ShowLyricsEditorAsync("Old", false).Returns(new LyricsEdit(LyricsEditAction.Save, "First\nSecond"));

        await viewModel.EditLyricsCommand.ExecuteAsync(null);

        await _lyrics.Received(1).SaveLyricsAsync(song, $"First{Environment.NewLine}Second");
    }

    [Fact]
    public async Task EditLyrics_RemovesCachedLyricsWhenAsked()
    {
        var song = PlayingSongWithLyrics("Old", cached: true);
        using var viewModel = CreateViewModel();
        await viewModel.PendingLoad;
        _ui.ShowLyricsEditorAsync("Old", true).Returns(new LyricsEdit(LyricsEditAction.Remove));

        await viewModel.EditLyricsCommand.ExecuteAsync(null);

        await _lyrics.Received(1).RemoveCachedLyricsAsync(song);
        await _lyrics.DidNotReceiveWithAnyArgs().SaveLyricsAsync(default!, default!);
    }

    [Fact]
    public async Task EditLyrics_WhenSavingFails_TellsTheUser()
    {
        var song = PlayingSongWithLyrics("Old", cached: false);
        using var viewModel = CreateViewModel();
        await viewModel.PendingLoad;
        _ui.ShowLyricsEditorAsync("Old", false).Returns(new LyricsEdit(LyricsEditAction.Save, "New"));
        _lyrics.SaveLyricsAsync(song, "New").Returns(Task.FromException(new IOException("Disk full")));

        await viewModel.EditLyricsCommand.ExecuteAsync(null);

        await _ui.Received(1).ShowMessageDialogAsync(Strings.LyricsPage_EditLyrics_Error_Title,
            Strings.LyricsPage_EditLyrics_Error_Message);
    }

    private Song PlayingSongWithLyrics(string raw, bool cached)
    {
        var song = new Song { Title = "Song", EmbeddedLyrics = new() { Text = raw } };
        _lyrics.GetLyricsAsync(song, Arg.Any<CancellationToken>()).Returns(LyricsParser.Parse(raw));
        _lyrics.HasCachedLyrics(song).Returns(cached);
        _library.GetSongByIdAsync(song.Id).Returns(song);
        _playback.CurrentTrack.Returns(song);
        return song;
    }

    private void ChangeTrack(Song song)
    {
        _playback.CurrentTrack.Returns(song);
        _playback.TrackChanged += Raise.Event<Action>();
    }

    [Theory]
    [InlineData(0, 15, 0.5, 5)]
    [InlineData(2, 40, 0.5, 20)]
    [InlineData(1, 25, 1, 0)]
    public void CurrentLineProgress_RunsUntilTheNextLineOrTheSongEnds(int lineIndex, int positionSeconds,
        double fraction, int remainingSeconds)
    {
        using var viewModel = CreateViewModel();
        var lines = new[] { 10, 20, 20 }.Select(start => new LyricLine(TimeSpan.FromSeconds(start), "line")).ToList();
        viewModel.LyricLines.ReplaceRange(lines);
        viewModel.SongDuration = TimeSpan.FromSeconds(60);
        viewModel.CurrentLine = lines[lineIndex];
        viewModel.CurrentPosition = TimeSpan.FromSeconds(positionSeconds);

        viewModel.GetCurrentLineProgress().Should().Be((fraction, TimeSpan.FromSeconds(remainingSeconds)));
    }

    [Fact]
    public void CurrentLineSungText_GivesTheWaitForTheNextWordAtThePlaybackRate()
    {
        _playback.PlaybackRate.Returns(2);
        using var viewModel = CreateViewModel();
        viewModel.CurrentLine = LyricsParser.Parse("[00:10.00]<00:10.00>Hello <00:13.00>world")!.Lines[0];
        viewModel.CurrentPosition = TimeSpan.FromSeconds(11);

        viewModel.GetCurrentLineSungText().Should().Be((6, TimeSpan.FromSeconds(1)));
    }

    private LyricsPageViewModel CreateViewModel(IDispatcherService? dispatcher = null) => new(
        _playback, dispatcher ?? new ImmediateDispatcher(), _lyrics, _library, _romanization,
        TestSettings.Create(), Substitute.For<IRomanizationPackManager>(), _ui,
        NullLogger<LyricsPageViewModel>.Instance);
}
