using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Presentation.Common;
using Nagi.Presentation.Lists;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Lists;

public class SongListViewModelTests
{
    [Fact]
    public async Task ResolveSelection_ReturnsSelectedSongsInListOrder()
    {
        Song first = new(), second = new(), third = new();
        using var viewModel = new TestSongList((page, size, _) => Task.FromResult(new PagedResult<Song>
        {
            PageNumber = page,
            PageSize = size,
            TotalCount = 3,
            Items = [first, second, third]
        }));
        await viewModel.LoadPageAsync(1);

        viewModel.OnSongsSelectionChanged([third, first]);

        (await viewModel.ResolveSelectionAsync()).Should().Equal(first.Id, third.Id);
        viewModel.SelectedItemsCountText.Should().NotBeEmpty();
        viewModel.PlaySelectedSongsCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task LoadPageAsync_WhenRequestedPageWasRemoved_LoadsLastRemainingPage()
    {
        var song = new Song { Title = "Last song" };
        var pages = new List<int>();
        using var viewModel = new TestSongList((page, size, _) =>
        {
            pages.Add(page);
            return Task.FromResult(new PagedResult<Song>
            {
                PageNumber = page,
                PageSize = size,
                TotalCount = 51,
                Items = page == 2 ? [song] : []
            });
        });

        await viewModel.LoadPageAsync(3);

        pages.Should().Equal(3, 2);
        viewModel.CurrentPage.Should().Be(2);
        viewModel.Songs.Should().Equal(song);
        viewModel.HasNextPage.Should().BeFalse();
    }

    [Fact]
    public async Task Search_StartsFromTheFirstPage()
    {
        var pages = new List<int>();
        using var viewModel = new TestSongList((page, size, _) =>
        {
            pages.Add(page);
            return Task.FromResult(new PagedResult<Song> { PageNumber = page, PageSize = size, TotalCount = 200 });
        });
        await viewModel.LoadPageAsync(3);

        viewModel.SearchTerm = "needle";
        await viewModel.SearchCommand.ExecuteAsync(null);

        pages.Should().Equal(3, 1);
        viewModel.CurrentPage.Should().Be(1);
    }

    [Fact]
    public async Task LoadPageAsync_AfterFailure_ReportsErrorAndAllowsRetry()
    {
        var attempts = 0;
        var song = new Song { Title = "Recovered" };
        using var viewModel = new TestSongList((page, size, _) => ++attempts == 1
            ? Task.FromException<PagedResult<Song>>(new IOException("Temporary failure"))
            : Task.FromResult(new PagedResult<Song> { PageNumber = page, PageSize = size, TotalCount = 1, Items = [song] }));

        await viewModel.LoadPageAsync(1);
        viewModel.HasLoadError.Should().BeTrue();
        viewModel.IsLoading.Should().BeFalse();

        await viewModel.LoadPageAsync(1);
        viewModel.HasLoadError.Should().BeFalse();
        viewModel.Songs.Should().Equal(song);
    }

    [Fact]
    public async Task LoadPageAsync_WhenResetBeforeQueryCompletes_DiscardsResult()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<PagedResult<Song>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var viewModel = new TestSongList((_, _, token) =>
        {
            started.SetResult(token);
            return result.Task;
        });
        var loading = viewModel.LoadPageAsync(1);
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        viewModel.ResetState();
        result.SetResult(new PagedResult<Song> { PageNumber = 1, PageSize = 50, TotalCount = 1, Items = [new Song()] });
        await loading.WaitAsync(TimeSpan.FromSeconds(10));

        token.IsCancellationRequested.Should().BeTrue();
        viewModel.Songs.Should().BeEmpty();
        viewModel.HasLoadError.Should().BeFalse();
    }

    private sealed class TestSongList(Func<int, int, CancellationToken, Task<PagedResult<Song>>> load)
        : SongListViewModelBase(Substitute.For<ILibraryReader>(), Substitute.For<IListeningService>(), Substitute.For<ILibraryNotifier>(), Substitute.For<IPlaylistService>(),
            Substitute.For<IMusicPlaybackService>(),
            Substitute.For<IMusicNavigationService>(), new ImmediateDispatcher(), TestSettings.Create(),
            Substitute.For<IUIService>(), NullLogger.Instance, [SongSortOrder.TitleAsc], null)
    {
        protected override Task<PagedResult<Song>> LoadSongsPagedAsync(int pageNumber, int pageSize,
            SongSortOrder sortOrder, CancellationToken cancellationToken = default) => load(pageNumber, pageSize, cancellationToken);

        protected override Task<List<Guid>> LoadAllSongIdsAsync(SongSortOrder sortOrder, CancellationToken token = default) =>
            Task.FromResult(new List<Guid>());

        public Task<List<Guid>> ResolveSelectionAsync() => GetCurrentSelectionIdsAsync();

        public Task LoadPageAsync(int page)
        {
            CurrentPage = page;
            return LoadAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task PlaySong_WhenViewChangesDuringQuery_DoesNotStartOldTrack()
    {
        var pending = new TaskCompletionSource<List<Guid>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var playback = Substitute.For<IMusicPlaybackService>();
        using var viewModel = new SelectionTestList(pending.Task, playback);
        var song = new Song();
        var playing = viewModel.PlaySongCommand.ExecuteAsync(song);

        viewModel.ResetState();
        pending.SetResult(new List<Guid> { song.Id });
        await playing.WaitAsync(TimeSpan.FromSeconds(10));

        await playback.DidNotReceive().PlayAsync(Arg.Any<Guid>());
        await playback.DidNotReceive().PlayAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<int>(), Arg.Any<bool?>(), Arg.Any<PlaybackContext?>());
    }

    private sealed class SelectionTestList(Task<List<Guid>> ids, IMusicPlaybackService? playback = null, IUIService? ui = null)
        : SongListViewModelBase(Substitute.For<ILibraryReader>(), Substitute.For<IListeningService>(), Substitute.For<ILibraryNotifier>(), Substitute.For<IPlaylistService>(),
            playback ?? Substitute.For<IMusicPlaybackService>(),
            Substitute.For<IMusicNavigationService>(), new ImmediateDispatcher(), TestSettings.Create(),
            ui ?? Substitute.For<IUIService>(), NullLogger.Instance, [SongSortOrder.TitleAsc], null)
    {
        protected override Task<List<Guid>> LoadAllSongIdsAsync(SongSortOrder sortOrder, CancellationToken token = default) => ids;

        protected override Task<PagedResult<Song>> LoadSongsPagedAsync(int pageNumber, int pageSize,
            SongSortOrder sortOrder, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<Song>());
    }

    [Fact]
    public async Task PlaySong_WithMissingTrackInCurrentList_StillPlaysRequestedTrack()
    {
        var playback = Substitute.For<IMusicPlaybackService>();
        using var viewModel = new SelectionTestList(Task.FromResult(new List<Guid>()), playback);
        var song = new Song();

        await viewModel.PlaySongCommand.ExecuteAsync(song);

        await playback.Received(1).PlayAsync(song.Id);
    }

    [Fact]
    public async Task PlaySong_WhenPlaybackFails_TellsTheUserInsteadOfThrowing()
    {
        var playback = Substitute.For<IMusicPlaybackService>();
        playback.PlayAsync(Arg.Any<Guid>()).Returns(Task.FromException(new IOException("database is locked")));
        var ui = Substitute.For<IUIService>();
        using var viewModel = new SelectionTestList(Task.FromResult(new List<Guid>()), playback, ui);

        await viewModel.PlaySongCommand.ExecuteAsync(new Song());

        await ui.Received(1).ShowMessageDialogAsync(Strings.Generic_Error, Strings.Generic_ActionError);
    }
}
