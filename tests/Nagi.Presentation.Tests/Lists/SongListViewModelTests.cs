using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Settings;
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
    public async Task LoadAll_RowsOfOneAlbumShareItAcrossPages()
    {
        var settings = TestSettings.Create();
        settings.Set(ListSettings.SongsPerPage, 0);
        var albumId = Guid.NewGuid();
        using var viewModel = new TestSongList((page, size, _) => Task.FromResult(new PagedResult<Song>
        {
            PageNumber = page,
            PageSize = size,
            TotalCount = size + 1,
            Items =
            [
                new Song
                {
                    Album = new Album { Id = albumId },
                    Title = $"Song {page}",
                    SortTitle = $"Song {page}",
                    DirectoryPath = new string('x', 50),
                    ArtistName = page == 1 ? "One" : "ONE",
                    PrimaryArtistName = page == 1 ? "One" : "ONE",
                    PrimaryArtistSortName = page == 1 ? "One" : "Different",
                    RemoteCoverArtId = $"cover-{page}",
                    AlbumArtUriFromTrack = $"art-{page}",
                    MusicBrainzReleaseId = new string('y', 30)
                }
            ]
        }), settings);
        var bothPagesLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.Songs.CollectionChanged += (_, _) =>
        {
            if (viewModel.Songs.Count == 2) bothPagesLoaded.TrySetResult();
        };

        await viewModel.LoadPageAsync(1);
        await bothPagesLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var first = viewModel.Songs[0];
        var second = viewModel.Songs[1];
        second.Album.Should().BeSameAs(first.Album);
        second.SortTitle.Should().BeSameAs(second.Title);
        second.DirectoryPath.Should().BeSameAs(first.DirectoryPath);
        second.MusicBrainzReleaseId.Should().BeSameAs(first.MusicBrainzReleaseId);
        second.ArtistName.Should().Be("ONE");
        second.PrimaryArtistName.Should().Be("ONE");
        second.PrimaryArtistSortName.Should().Be("Different");
        second.RemoteCoverArtId.Should().Be("cover-2");
        second.AlbumArtUriFromTrack.Should().Be("art-2");
    }

    private sealed class TestSongList(Func<int, int, CancellationToken, Task<PagedResult<Song>>> load, SettingsService? settings = null)
        : SongListViewModelBase(Substitute.For<ILibraryReader>(), Substitute.For<IListeningService>(), Substitute.For<ILibraryNotifier>(), Substitute.For<IPlaylistService>(),
            Substitute.For<IMusicPlaybackService>(),
            Substitute.For<IMusicNavigationService>(), new ImmediateDispatcher(), settings ?? TestSettings.Create(),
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
