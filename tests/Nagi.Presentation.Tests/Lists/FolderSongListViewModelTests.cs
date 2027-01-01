using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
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

public class FolderSongListViewModelTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Open_ObsoleteFolderLookupCannotUpdateThePage(bool dispose, bool fails)
    {
        var library = new LibraryFakes();
        var oldFolder = new Folder { Name = "Old", Path = Local("Old") };
        var pending = new TaskCompletionSource<Folder?>(TaskCreationOptions.RunContinuationsAsynchronously);
        library.Reader.GetFolderByIdAsync(oldFolder.Id).Returns(pending.Task);
        using var viewModel = CreateViewModel(library);
        var loading = viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = oldFolder.Name, FolderId = oldFolder.Id });
        if (dispose) viewModel.Dispose();
        else
        {
            var next = ConfigureRoot(library);
            await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = next.Name, FolderId = next.Id });
        }
        var title = viewModel.PageTitle;
        var breadcrumbs = viewModel.Breadcrumbs.ToArray();

        if (fails) pending.SetException(new IOException("Obsolete lookup failed"));
        else pending.SetResult(oldFolder);
        await loading.WaitAsync(TimeSpan.FromSeconds(5));

        viewModel.PageTitle.Should().Be(title);
        viewModel.Breadcrumbs.Should().Equal(breadcrumbs);
        await library.Reader.DidNotReceive().GetDirectoryPageAsync(
            new SongScope.Directory(oldFolder.Id, oldFolder.Path), Arg.Any<string?>(),
            Arg.Any<SongSortOrder>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlaySubfolder_PlaysEverythingUnderIt()
    {
        var library = new LibraryFakes();
        var root = ConfigureRoot(library);
        var folder = new Folder { Name = "Album", Path = Local("Music/Album") };
        var playback = Substitute.For<IMusicPlaybackService>();
        using var viewModel = CreateViewModel(library, playback);
        await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = root.Name, FolderId = root.Id });

        await viewModel.PlaySubfolderCommand.ExecuteAsync(folder);

        await playback.Received(1).PlayScopeAsync(new SongScope.DirectoryTree(root.Id, folder.Path));
    }

    [Fact]
    public async Task SearchPlayback_UsesTheNavigatedDirectoryAndBreadcrumbReturnsToRoot()
    {
        var library = new LibraryFakes();
        var root = ConfigureRoot(library);
        var child = new Folder { Name = "Album", Path = Local("Music/Album") };
        var song = new Song { Title = "Match" };
        library.Reader.GetDirectoryPageAsync(new SongScope.Directory(root.Id, child.Path), Arg.Any<string?>(), Arg.Any<SongSortOrder>(),
            Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new DirectoryPage { Items = [song], TotalCount = 1 });
        library.Reader.GetSongIdsAsync(new SongScope.Directory(root.Id, child.Path), "Match", Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns(new List<Guid> { song.Id });
        var playback = Substitute.For<IMusicPlaybackService>();
        using var viewModel = CreateViewModel(library, playback);
        await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = root.Name, FolderId = root.Id });
        await viewModel.NavigateToSubfolderCommand.ExecuteAsync(child);
        viewModel.IsAtRootLevel.Should().BeFalse();
        viewModel.SearchTerm = "Match";
        await viewModel.SearchAsync();

        await viewModel.PlayAllSongsCommand.ExecuteAsync(null);

        await playback.Received(1).PlayAsync(Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { song.Id })),
            0, null, Arg.Any<PlaybackContext?>());
        viewModel.SearchTerm = string.Empty;
        await viewModel.SearchAsync();
        await viewModel.NavigateToBreadcrumbCommand.ExecuteAsync(viewModel.Breadcrumbs[0]);
        viewModel.IsAtRootLevel.Should().BeTrue();
        viewModel.Breadcrumbs.Should().ContainSingle().Which.Path.Should().Be(root.Path);
    }

    private static string Local(string path) =>
        Path.Join(Path.GetPathRoot(Path.GetTempPath()), path.Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public async Task Breadcrumbs_OnlySplitOnDirectorySeparators()
    {
        var library = new LibraryFakes();
        var root = ConfigureRoot(library);
        using var viewModel = CreateViewModel(library);
        await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = root.Name, FolderId = root.Id });
        var path = Path.Combine(root.Path, @"AC\DC");

        await viewModel.NavigateToSubfolderCommand.ExecuteAsync(new Folder { Path = path });

        viewModel.Breadcrumbs[^1].Name.Should().Be(Path.GetFileName(path));
    }

    [Theory]
    [InlineData("", "Album")]
    [InlineData("Music/", "Music/Album")]
    [InlineData("Music", "Music/")]
    public async Task Breadcrumbs_HandleRootAndTrailingSeparators(string folder, string directory)
    {
        var rootPath = Local(folder);
        var rootName = folder.Length == 0 ? rootPath : "Music";
        var directoryPath = Local(directory);
        var library = new LibraryFakes();
        var root = new Folder { Name = "Library", Path = rootPath };
        library.Reader.GetFolderByIdAsync(root.Id).Returns(root);
        using var viewModel = CreateViewModel(library);

        await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = root.Name, FolderId = root.Id });
        await viewModel.NavigateToSubfolderCommand.ExecuteAsync(new Folder { Path = directoryPath });

        viewModel.Breadcrumbs[0].Name.Should().Be(rootName);
        viewModel.Breadcrumbs[0].Path.Should().Be(rootPath);
        viewModel.Breadcrumbs.Count(item => item.IsLast).Should().Be(1);
        viewModel.Breadcrumbs[^1].IsLast.Should().BeTrue();
        viewModel.Breadcrumbs.Select(item => item.Name).Should().Equal(
            directoryPath.EndsWith("Album", StringComparison.Ordinal) ? new[] { rootName, "Album" } : new[] { rootName });
        viewModel.Breadcrumbs[^1].Path.TrimEnd(Path.DirectorySeparatorChar).Should().Be(directoryPath.TrimEnd(Path.DirectorySeparatorChar));
        viewModel.IsAtRootLevel.Should().Be(!directoryPath.EndsWith("Album", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task Load_WhenSongsWereRemoved_UpdatesPageAndContents(int remainingSongs)
    {
        var library = new LibraryFakes();
        var folder = new Folder { Id = Guid.NewGuid(), Path = Local("Music"), Name = "Music" };
        library.Reader.GetFolderByIdAsync(folder.Id).Returns(folder);
        var count = 151;
        var song = new Song { Title = "Last song" };
        library.Reader.GetDirectoryPageAsync(new SongScope.Directory(folder.Id, folder.Path), Arg.Any<string?>(), Arg.Any<SongSortOrder>(),
                Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => new DirectoryPage
            {
                TotalCount = count,
                PageNumber = call.ArgAt<int>(3),
                PageSize = call.ArgAt<int>(4),
                Items = (call.ArgAt<int>(3) - 1) * call.ArgAt<int>(4) < count ? [song] : []
            });
        using var viewModel = CreateViewModel(library);
        await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = folder.Name, FolderId = folder.Id });
        count = remainingSongs;

        viewModel.CurrentPage = 3;
        await viewModel.LoadAsync(CancellationToken.None);

        viewModel.CurrentPage.Should().Be(remainingSongs == 0 ? 1 : 2);
        viewModel.TotalPages.Should().Be(remainingSongs == 0 ? 1 : 2);
        viewModel.HasNextPage.Should().BeFalse();
        viewModel.HasPreviousPage.Should().Be(remainingSongs > 0);
        viewModel.Songs.Should().HaveCount(remainingSongs == 0 ? 0 : 1);
        viewModel.FolderContents.Should().HaveCount(remainingSongs == 0 ? 0 : 1);
    }

    private static FolderSongListViewModel CreateViewModel(LibraryFakes library, IMusicPlaybackService? playback = null) =>
        new(library.Reader, library.Listening, library.Notifier, library.Playlists, playback ?? Substitute.For<IMusicPlaybackService>(),
            Substitute.For<IMusicNavigationService>(),
            new ImmediateDispatcher(), TestSettings.Create(), Substitute.For<IUIService>(),
            NullLogger<FolderSongListViewModel>.Instance);

    [Fact]
    public async Task ResolveSelection_OverlappingFoldersAppendOnlyNewSongsInOrder()
    {
        var library = new LibraryFakes();
        var root = ConfigureRoot(library);
        var first = new Folder { Name = "First", Path = Local("Music/First") };
        var second = new Folder { Name = "Second", Path = Local("Music/Second") };
        var direct = new Song { Title = "Direct" };
        library.Reader.GetDirectoryPageAsync(new SongScope.Directory(root.Id, root.Path), Arg.Any<string?>(), Arg.Any<SongSortOrder>(),
            Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new DirectoryPage { Items = [direct], TotalCount = 1 });
        var shared = Guid.NewGuid();
        var last = Guid.NewGuid();
        library.Reader.GetSongIdsAsync(new SongScope.DirectoryTree(root.Id, first.Path), null, Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns(new List<Guid> { shared, direct.Id, shared });
        library.Reader.GetSongIdsAsync(new SongScope.DirectoryTree(root.Id, second.Path), null, Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns(new List<Guid> { shared, last });
        using var viewModel = new SelectionFolderList(library);
        await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = root.Name, FolderId = root.Id });
        viewModel.OnSongsSelectionChanged([FolderContentItem.FromSong(direct), FolderContentItem.FromFolder(first), FolderContentItem.FromFolder(second)]);

        (await viewModel.ResolveSelectionAsync()).Should().Equal(direct.Id, shared, last);
    }

    [Fact]
    public async Task ResolveSelection_WhenFolderSelectionChangesDuringQuery_ExpandsOriginalFolder()
    {
        var library = new LibraryFakes();
        var root = ConfigureRoot(library);
        var selectedFolder = new Folder { Name = "First", Path = Local("Music/First") };
        var nextFolder = new Folder { Name = "Second", Path = Local("Music/Second") };
        var songId = Guid.NewGuid();
        var pending = new TaskCompletionSource<List<Guid>>(TaskCreationOptions.RunContinuationsAsynchronously);
        library.Reader.GetSongIdsAsync(new SongScope.DirectoryTree(root.Id, selectedFolder.Path), null, Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns(pending.Task);
        using var viewModel = new SelectionFolderList(library);
        await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = root.Name, FolderId = root.Id });
        viewModel.OnSongsSelectionChanged([FolderContentItem.FromFolder(selectedFolder)]);

        var resolving = viewModel.ResolveSelectionAsync();
        viewModel.OnSongsSelectionChanged([FolderContentItem.FromFolder(nextFolder)]);
        pending.SetResult([songId]);

        (await resolving.WaitAsync(TimeSpan.FromSeconds(10))).Should().Equal(songId);
        await library.Reader.DidNotReceive().GetSongIdsAsync(new SongScope.DirectoryTree(root.Id, nextFolder.Path), null,
            Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResolveSelection_WhenViewResetsDuringFolderExpansion_DiscardsResult()
    {
        var library = new LibraryFakes();
        var root = ConfigureRoot(library);
        var selectedFolder = new Folder { Name = "First", Path = Local("Music/First") };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<List<Guid>>(TaskCreationOptions.RunContinuationsAsynchronously);
        library.Reader.GetSongIdsAsync(new SongScope.DirectoryTree(root.Id, root.Path), null, Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns(new List<Guid>());
        library.Reader.GetSongIdsAsync(new SongScope.DirectoryTree(root.Id, selectedFolder.Path), null, Arg.Any<SongSortOrder>(), Arg.Any<CancellationToken>())
            .Returns(_ => { started.SetResult(); return pending.Task; });
        using var viewModel = new SelectionFolderList(library);
        await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = root.Name, FolderId = root.Id });
        viewModel.OnSongsSelectionChanged([FolderContentItem.FromFolder(selectedFolder)]);
        var resolving = viewModel.ResolveSelectionAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        viewModel.ResetState();
        pending.SetResult(new List<Guid> { Guid.NewGuid() });

        (await resolving.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeEmpty();
    }

    [Fact]
    public async Task FolderWithOnlySubfolders_CanPlayAll()
    {
        var library = new LibraryFakes();
        var root = ConfigureRoot(library);
        library.Reader.GetDirectoryPageAsync(Arg.Any<SongScope.Directory>(), Arg.Any<string?>(), Arg.Any<SongSortOrder>(),
                Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new DirectoryPage { Folders = [new Folder { Name = "Album", Path = Local("Music/Album") }], FolderCount = 1, TotalCount = 1 });
        using var viewModel = CreateViewModel(library);

        await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = root.Name, FolderId = root.Id });

        viewModel.Songs.Should().BeEmpty();
        viewModel.PlayAllSongsCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task NavigatingWhileThePageLoads_OpensTheNewDirectoryOnceThatLoadEnds()
    {
        var library = new LibraryFakes();
        var root = ConfigureRoot(library);
        var child = new Folder { Name = "Album", Path = Local("Music/Album") };
        var song = new Song { Title = "Track" };
        library.Reader.GetDirectoryPageAsync(new SongScope.Directory(root.Id, child.Path), Arg.Any<string?>(), Arg.Any<SongSortOrder>(),
            Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new DirectoryPage { Items = [song], TotalCount = 1 });
        using var viewModel = CreateViewModel(library);
        await viewModel.OpenAsync(new FolderSongViewNavigationParameter { Title = root.Name, FolderId = root.Id });
        var slowReload = new TaskCompletionSource<DirectoryPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        library.Reader.GetDirectoryPageAsync(new SongScope.Directory(root.Id, root.Path), Arg.Any<string?>(), Arg.Any<SongSortOrder>(),
            Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(slowReload.Task);
        var childShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.Songs.CollectionChanged += (_, _) =>
        {
            if (viewModel.Songs.Contains(song)) childShown.TrySetResult();
        };
        var reloading = viewModel.LoadAsync(CancellationToken.None);

        await viewModel.NavigateToSubfolderCommand.ExecuteAsync(child);
        slowReload.SetResult(new DirectoryPage());
        await reloading.WaitAsync(TimeSpan.FromSeconds(5));

        await childShown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        viewModel.Breadcrumbs[^1].Path.Should().Be(child.Path);
    }

    private static Folder ConfigureRoot(LibraryFakes library)
    {
        var root = new Folder { Name = "Music", Path = Local("Music") };
        library.Reader.GetFolderByIdAsync(root.Id).Returns(root);
        library.Reader.GetDirectoryPageAsync(new SongScope.Directory(root.Id, root.Path), Arg.Any<string?>(), Arg.Any<SongSortOrder>(),
            Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new DirectoryPage());
        return root;
    }

    private sealed class SelectionFolderList(LibraryFakes library)
        : FolderSongListViewModel(library.Reader, library.Listening, library.Notifier, library.Playlists, Substitute.For<IMusicPlaybackService>(),
            Substitute.For<IMusicNavigationService>(), new ImmediateDispatcher(),
            TestSettings.Create(), Substitute.For<IUIService>(), NullLogger<FolderSongListViewModel>.Instance)
    {
        public Task<List<Guid>> ResolveSelectionAsync() => GetCurrentSelectionIdsAsync();
    }
}
