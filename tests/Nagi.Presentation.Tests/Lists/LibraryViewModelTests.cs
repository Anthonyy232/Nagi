using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Nagi.Presentation.Common;
using Nagi.Presentation.Lists;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Lists;

public class LibraryViewModelTests
{
    [Fact]
    public async Task FavoritesNavigation_UsesFavoriteSongsAndRestoresLibraryPlaybackOrder()
    {
        var library = new LibraryFakes();
        var settings = TestSettings.Create();
        var playback = Substitute.For<IMusicPlaybackService>();
        var favorite = new Song { Id = Guid.NewGuid(), Title = "Favorite", IsLoved = true };
        var other = new Song { Id = Guid.NewGuid(), Title = "Other" };
        library.Reader.GetSongsAsync(SongScope.Favorites, Arg.Any<string?>(), Arg.Any<SongSortOrder>(),
            Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new PagedResult<Song>
            { PageNumber = 1, PageSize = 50, TotalCount = 1, Items = [favorite] });
        library.Reader.GetSongsAsync(SongScope.Library, Arg.Any<string?>(), Arg.Any<SongSortOrder>(), Arg.Any<int>(), Arg.Any<int>(),
            Arg.Any<CancellationToken>()).Returns(new PagedResult<Song>
            { PageNumber = 1, PageSize = 50, TotalCount = 2, Items = [favorite, other] });
        library.Reader.GetSongIdsAsync(SongScope.Favorites, Arg.Any<string?>(), Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns([favorite.Id]);
        library.Reader.GetSongIdsAsync(SongScope.Library, Arg.Any<string?>(), Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns([favorite.Id, other.Id]);
        using var viewModel = new LibraryViewModel(library.Reader, library.Listening, library.Notifier, library.Playlists, playback,
            Substitute.For<IMusicNavigationService>(), new ImmediateDispatcher(), settings,
            Substitute.For<IUIService>(), NullLogger<LibraryViewModel>.Instance);

        await viewModel.OpenAsync(true);
        viewModel.Songs.Should().ContainSingle().Which.Should().Be(favorite);
        await viewModel.PlayAllSongsCommand.ExecuteAsync(null);
        await playback.Received().PlayAsync(Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { favorite.Id })),
            0, null, Arg.Any<PlaybackContext>());

        await viewModel.OpenAsync(false);
        viewModel.Songs.Should().Equal(favorite, other);
        await viewModel.PlayAllSongsCommand.ExecuteAsync(null);
        await playback.Received().PlayAsync(Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { favorite.Id, other.Id })),
            0, null, Arg.Any<PlaybackContext>());
    }

    [Fact]
    public async Task ArticleSortSetting_RefreshesDisplayedSongsAndPlaybackOrder()
    {
        var library = new LibraryFakes();
        var settings = TestSettings.Create();
        var playback = Substitute.For<IMusicPlaybackService>();
        var apple = new Song { Id = Guid.NewGuid(), Title = "Apple" };
        var moon = new Song { Id = Guid.NewGuid(), Title = "A Moon" };
        Song[] orderedSongs = [apple, moon];
        library.Reader.GetSongsAsync(SongScope.Library, Arg.Any<string?>(), Arg.Any<SongSortOrder>(), Arg.Any<int>(), Arg.Any<int>(),
            Arg.Any<CancellationToken>()).Returns(_ => new PagedResult<Song>
            {
                PageNumber = 1,
                PageSize = 50,
                TotalCount = 2,
                Items = orderedSongs
            });
        library.Reader.GetSongIdsAsync(SongScope.Library, Arg.Any<string?>(), Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns(_ => orderedSongs.Select(song => song.Id).ToList());
        using var viewModel = new LibraryViewModel(library.Reader, library.Listening, library.Notifier, library.Playlists, playback,
            Substitute.For<IMusicNavigationService>(), new ImmediateDispatcher(), settings,
            Substitute.For<IUIService>(), NullLogger<LibraryViewModel>.Instance);
        await viewModel.LoadAsync(CancellationToken.None);
        viewModel.Songs.Select(song => song.Title).Should().Equal("Apple", "A Moon");
        await viewModel.PlayAllSongsCommand.ExecuteAsync(null);
        playback.ClearReceivedCalls();

        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.IsLoading) && !viewModel.IsLoading)
                refreshed.TrySetResult();
        };
        orderedSongs = [moon, apple];
        settings.Set(LibrarySettings.IgnoreLeadingArticlesOnSort, false);
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        viewModel.Songs.Select(song => song.Title).Should().Equal("A Moon", "Apple");
        await viewModel.PlayAllSongsCommand.ExecuteAsync(null);
        await playback.Received().PlayAsync(Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { moon.Id, apple.Id })),
            0, null, Arg.Any<PlaybackContext>());
    }

    [Fact]
    public async Task SearchPages_LoadTheOrderOnceForBothPagingAndPlayback()
    {
        var library = new LibraryFakes();
        var playback = Substitute.For<IMusicPlaybackService>();
        var songs = Enumerable.Range(0, 120).Select(i => new Song { Id = Guid.NewGuid(), Title = $"Song {i}" }).ToList();
        var ids = songs.Select(song => song.Id).ToList();
        library.Reader.GetSongsAsync(SongScope.Library, "Song", Arg.Any<SongSortOrder>(), 1, 50, Arg.Any<CancellationToken>())
            .Returns(new PagedResult<Song> { PageNumber = 1, PageSize = 50, TotalCount = songs.Count, Items = songs.Take(50).ToList() });
        library.Reader.GetSongIdsAsync(SongScope.Library, "Song", Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns(ids);
        library.Reader.TryGetSongPageByIdsAsync(Arg.Is<IReadOnlyList<Guid>>(order => order.SequenceEqual(ids)),
            Arg.Any<int>(), 50, Arg.Any<CancellationToken>()).Returns(call =>
        {
            var page = call.ArgAt<int>(1);
            return new PagedResult<Song>
            {
                PageNumber = page,
                PageSize = 50,
                TotalCount = songs.Count,
                Items = songs.Skip((page - 1) * 50).Take(50).ToList()
            };
        });
        using var viewModel = CreateSearchViewModel(library, playback);

        viewModel.SearchTerm = "Song";
        await viewModel.SearchAsync();
        viewModel.Songs.Should().Equal(songs.Take(50));
        await library.Reader.DidNotReceiveWithAnyArgs().GetSongIdsAsync(default!, default, default);
        await viewModel.NextPageAsync();
        viewModel.Songs.Should().Equal(songs.Skip(50).Take(50));
        await viewModel.NextPageAsync();
        viewModel.Songs.Should().Equal(songs.Skip(100));
        await viewModel.PreviousPageAsync();
        viewModel.Songs.Should().Equal(songs.Skip(50).Take(50));
        await viewModel.PlayAllSongsCommand.ExecuteAsync(null);
        await playback.Received().PlayAsync(Arg.Is<IEnumerable<Guid>>(order => order.SequenceEqual(ids)), 0, null,
            Arg.Any<PlaybackContext>());
        await library.Reader.Received(1).GetSongIdsAsync(SongScope.Library, "Song", Arg.Any<SongSortOrder>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchPage_WhenASongDisappears_ReloadsAndDropsTheStalePlaybackOrder()
    {
        var library = new LibraryFakes();
        var playback = Substitute.For<IMusicPlaybackService>();
        var first = Enumerable.Range(0, 50).Select(i => new Song { Id = Guid.NewGuid(), Title = $"Song {i}" }).ToList();
        var last = new Song { Id = Guid.NewGuid(), Title = "Last" };
        var ids = first.Select(song => song.Id).Append(Guid.NewGuid()).ToList();
        var updated = ids.Take(50).Append(last.Id).ToList();
        library.Reader.GetSongsAsync(SongScope.Library, "Song", Arg.Any<SongSortOrder>(), 1, 50, Arg.Any<CancellationToken>())
            .Returns(new PagedResult<Song> { PageNumber = 1, PageSize = 50, TotalCount = 51, Items = first });
        library.Reader.GetSongsAsync(SongScope.Library, "Song", Arg.Any<SongSortOrder>(), 2, 50, Arg.Any<CancellationToken>())
            .Returns(new PagedResult<Song> { PageNumber = 2, PageSize = 50, TotalCount = 51, Items = [last] });
        library.Reader.GetSongIdsAsync(SongScope.Library, "Song", Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns(ids, updated);
        library.Reader.TryGetSongPageByIdsAsync(Arg.Any<IReadOnlyList<Guid>>(), 2, 50, Arg.Any<CancellationToken>())
            .Returns((PagedResult<Song>?)null);
        using var viewModel = CreateSearchViewModel(library, playback);

        viewModel.SearchTerm = "Song";
        await viewModel.SearchAsync();
        await viewModel.NextPageAsync();
        viewModel.Songs.Should().Equal(last);
        await viewModel.PlayAllSongsCommand.ExecuteAsync(null);
        await playback.Received().PlayAsync(Arg.Is<IEnumerable<Guid>>(order => order.SequenceEqual(updated)), 0, null,
            Arg.Any<PlaybackContext>());
    }

    [Fact]
    public async Task ChangingSearchDuringPageLoad_CancelsTheOldOrderAndPlaysOnlyTheNewMatches()
    {
        var library = new LibraryFakes();
        var playback = Substitute.For<IMusicPlaybackService>();
        var match = new Song { Id = Guid.NewGuid(), Title = "Other" };
        var loading = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        library.Reader.GetSongsAsync(SongScope.Library, "Song", Arg.Any<SongSortOrder>(), 1, 50, Arg.Any<CancellationToken>())
            .Returns(new PagedResult<Song> { PageNumber = 1, PageSize = 50, TotalCount = 51, Items = [new Song { Title = "Song" }] });
        library.Reader.GetSongIdsAsync(SongScope.Library, "Song", Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var token = call.Arg<CancellationToken>();
                loading.SetResult(token);
                await Task.Delay(Timeout.Infinite, token);
                return new List<Guid>();
            });
        library.Reader.GetSongsAsync(SongScope.Library, "Other", Arg.Any<SongSortOrder>(), 1, 50, Arg.Any<CancellationToken>())
            .Returns(new PagedResult<Song> { PageNumber = 1, PageSize = 50, TotalCount = 1, Items = [match] });
        using var viewModel = CreateSearchViewModel(library, playback);

        viewModel.SearchTerm = "Song";
        await viewModel.SearchAsync();
        var pending = viewModel.NextPageAsync();
        var token = await loading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        viewModel.SearchTerm = "Other";
        token.IsCancellationRequested.Should().BeTrue();
        await pending;
        await viewModel.SearchAsync();

        viewModel.HasLoadError.Should().BeFalse();
        viewModel.Songs.Should().Equal(match);
        await viewModel.PlayAllSongsCommand.ExecuteAsync(null);
        await playback.Received().PlayAsync(Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { match.Id })), 0, null,
            Arg.Any<PlaybackContext>());
    }

    private static LibraryViewModel CreateSearchViewModel(LibraryFakes library, IMusicPlaybackService playback) =>
        new(library.Reader, library.Listening, library.Notifier, library.Playlists, playback,
            Substitute.For<IMusicNavigationService>(), new ImmediateDispatcher(), TestSettings.Create(),
            Substitute.For<IUIService>(), NullLogger<LibraryViewModel>.Instance);

    [Fact]
    public async Task Open_AfterQueryFailure_LoadsAgainOnTheNextVisit()
    {
        var library = new LibraryFakes();
        var settings = TestSettings.Create();
        var attempts = 0;
        library.Reader.GetSongsAsync(SongScope.Library, Arg.Any<string?>(), Arg.Any<SongSortOrder>(), Arg.Any<int>(), Arg.Any<int>(),
            Arg.Any<CancellationToken>()).Returns(_ => attempts++ == 0
                ? Task.FromException<PagedResult<Song>>(new IOException("Library unavailable"))
                : Task.FromResult(new PagedResult<Song>
                {
                    PageNumber = 1,
                    PageSize = 50,
                    TotalCount = 1,
                    Items = [new Song { Title = "Recovered" }]
                }));
        using var viewModel = new LibraryViewModel(library.Reader, library.Listening, library.Notifier, library.Playlists,
            Substitute.For<IMusicPlaybackService>(),
            Substitute.For<IMusicNavigationService>(), new ImmediateDispatcher(), settings,
            Substitute.For<IUIService>(), NullLogger<LibraryViewModel>.Instance);

        await viewModel.OpenAsync(false);
        viewModel.Songs.Should().BeEmpty();

        await viewModel.OpenAsync(false);

        viewModel.Songs.Should().ContainSingle().Which.Title.Should().Be("Recovered");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LibraryRefresh_RespectsResetAfterReachingTheUiQueue(bool reset)
    {
        var library = new LibraryFakes();
        var settings = TestSettings.Create();
        library.Reader.GetSongsAsync(SongScope.Library, Arg.Any<string?>(), Arg.Any<SongSortOrder>(), Arg.Any<int>(), Arg.Any<int>(),
            Arg.Any<CancellationToken>()).Returns(new PagedResult<Song>
            {
                PageNumber = 1,
                PageSize = 50,
                TotalCount = 1,
                Items = [new Song { Title = "New song" }]
            });
        var dispatcher = new QueuedDispatcher();
        var time = new FakeTimeProvider();
        using var viewModel = new LibraryViewModel(library.Reader, library.Listening, library.Notifier, library.Playlists,
            Substitute.For<IMusicPlaybackService>(),
            Substitute.For<IMusicNavigationService>(), dispatcher, settings, Substitute.For<IUIService>(),
            NullLogger<LibraryViewModel>.Instance, time);

        library.Notifier.Changed += Raise.Event<EventHandler<LibraryChange>>(
            library.Notifier, new LibraryChange(LibraryChangeKind.LibraryRescanned));
        time.Advance(TimeSpan.FromSeconds(1));
        var update = await dispatcher.NextAsync();
        dispatcher.Hold = false;
        if (reset) viewModel.ResetState();
        await update();

        if (reset)
        {
            await library.Reader.DidNotReceive().GetSongsAsync(SongScope.Library, Arg.Any<string?>(), Arg.Any<SongSortOrder>(),
                Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
            viewModel.Songs.Should().BeEmpty();
        }
        else
        {
            viewModel.Songs.Should().ContainSingle().Which.Title.Should().Be("New song");
        }
    }
}
