using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Artwork;
using Nagi.Core.Metadata;
using Nagi.Core.Platform;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Nagi.Core.Tests.Metadata;

public class MediaFileFinderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ListCachedLyrics_IncompleteListingStillChecksFilesIndividually(bool unreadable)
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        var lyrics = Local("Lyrics/song.lrc");
        if (unreadable)
            fileSystem.EnumerateFiles(Local("Lyrics"), "*.lrc").Throws(new UnauthorizedAccessException());
        else
            fileSystem.EnumerateFiles(Local("Lyrics"), "*.lrc").Returns([Local("Lyrics/other.lrc"), lyrics]);
        fileSystem.FileExists(lyrics).Returns(true);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.ListCachedLyrics(Local("Lyrics"), 1);

        finder.CachedLyricsExist(lyrics).Should().BeTrue();
    }

    [Fact]
    public void FindCoverArt_TakesTheNearestVisibleCoverAboveTheSongButNoneAboveTheLibraryFolder()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(Local("Music/Artist"), "*.*")
            .Returns([Local("Music/Artist/notes.jpg"), Local("Music/Artist/folder.jpg"), Local("Music/Artist/cover.jpg")]);
        fileSystem.IsHiddenOrSystemFile(Local("Music/Artist/cover.jpg")).Returns(true);
        fileSystem.GetFiles(Local(""), "*.*").Returns([Local("cover.jpg")]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.FindCoverArt(Local("Music/Artist/Album/Disc 1/song.mp3"), Local("Music/")).Should().Be(Local("Music/Artist/folder.jpg"));
        finder.FindCoverArt(Local("Music/Other/song.mp3"), Local("Music/")).Should().BeNull();
    }

    [Fact]
    public void FindCoverArt_RejectsPathsOutsideTheRequestedRoot()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(Arg.Any<string>(), "*.*").Returns([Local("Music2/cover.jpg")]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.FindCoverArt(Local("Music/../Music2/song.mp3"), Local("Music")).Should().BeNull();
        fileSystem.DidNotReceive().GetFiles(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public void AddListings_AnswersForTheWalkedDirectoriesWithoutListingThem()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(Local(""), "*.*").Returns([Local("artist.jpg")]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.AddListings(Local("Music/"), Listing([Local("Music/cover.jpg"), Local("Music/Artist/Album/song.mp3"), Local("Music/Artist/Album/song.lrc")], []));

        finder.FindCoverArt(Local("Music/Artist/Album/song.mp3"), Local("Music/")).Should().Be(Local("Music/cover.jpg"));
        finder.FindSidecarLyrics(Local("Music/Artist/Album/song.mp3")).Should().Be(Local("Music/Artist/Album/song.lrc"));
        finder.FindArtistImage(Local("Music/Artist")).Should().BeNull();
        finder.FindArtistImage(Local("")).Should().Be(Local("artist.jpg"));
        fileSystem.Received(1).GetFiles(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public void AddListings_AudioOnlyWalkSkipsMediaLookupsInsideTheRootOnly()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(Local("Music2"), "*.*").Returns([Local("Music2/song.lrc"), Local("Music2/folder.jpg")]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);
        finder.AddListings(Local("Music/"), Listing([Local("Music/song.mp3"), Local("Music/back.jpg")], []));

        finder.MayHaveCoverArt.Should().BeFalse();
        finder.MayHaveLyrics.Should().BeFalse();
        finder.MayHaveArtistImages.Should().BeFalse();
        finder.FindSidecarLyrics(Local("Music/song.mp3")).Should().BeNull();
        finder.FindCoverArt(Local("Music/song.mp3"), Local("Music")).Should().BeNull();
        finder.FindSidecarLyrics(Local("Music2/song.mp3")).Should().Be(Local("Music2/song.lrc"));
        finder.FindCoverArt(Local("Music2/song.mp3"), Local("Music2")).Should().Be(Local("Music2/folder.jpg"));
        fileSystem.Received(1).GetFiles(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public void AddListings_PreservesSidecarPriorityAndKeepsArtistImagesSeparateFromCovers()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);
        finder.AddListings(Local("Music"), Listing(
            [Local("Music/artist.PNG"), Local("Music/song.txt"), Local("Music/song.TTML"), Local("Music/Song.Lrc")], []));

        finder.MayHaveCoverArt.Should().BeFalse();
        finder.MayHaveLyrics.Should().BeTrue();
        finder.MayHaveArtistImages.Should().BeTrue();
        if (OperatingSystem.IsWindows())
            finder.FindSidecarLyrics(Local("MUSIC/song.mp3").Replace('\\', '/')).Should().Be(Local("Music/Song.Lrc"));
        finder.FindSidecarLyrics(Local("Music/Song.mp3")).Should().Be(Local("Music/Song.Lrc"));
        finder.FindSidecarLyrics(Local("Music/song.mp3")).Should().Be(
            OperatingSystem.IsWindows() ? Local("Music/Song.Lrc") : Local("Music/song.TTML"));
        finder.FindArtistImage(Local("Music")).Should().Be(Local("Music/artist.PNG"));
        fileSystem.DidNotReceive().GetFiles(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public void FindArtwork_BreaksTiesConsistentlyAcrossListings()
    {
        var files = new[] { Local("Music/cover.png"), Local("Music/cover.jpg"), Local("Music/artist.png"), Local("Music/artist.jpg") };
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(Local("Music"), "*.*").Returns(files);
        var direct = new MediaFileFinder(fileSystem, NullLogger.Instance);
        var scanned = new MediaFileFinder(fileSystem, NullLogger.Instance);
        scanned.AddListings(Local("Music"), Listing([.. files.Reverse()], []));

        var song = Local("Music/song.flac");
        direct.FindCoverArt(song, Local("Music")).Should().Be(scanned.FindCoverArt(song, Local("Music"))).And.NotBeNull();
        direct.FindArtistImage(Local("Music")).Should().Be(scanned.FindArtistImage(Local("Music"))).And.NotBeNull();
    }

    [Fact]
    public void AddListings_ListsADirectoryTheWalkListedOnlyInPart()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(Local("Music/Album"), "*.*").Returns([Local("Music/Album/song.mp3"), Local("Music/Album/song.lrc")]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.AddListings(Local("Music/"), Listing([Local("Music/Album/song.mp3")], [Local("Music/Album/")]));

        finder.MayHaveCoverArt.Should().BeTrue();
        finder.MayHaveLyrics.Should().BeTrue();
        finder.MayHaveArtistImages.Should().BeTrue();
        finder.FindSidecarLyrics(Local("Music/Album/song.mp3")).Should().Be(Local("Music/Album/song.lrc"));
    }

    [Theory]
    [InlineData(typeof(DirectoryNotFoundException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void EveryLookup_WhenTheDirectoryCannotBeListed_FindsNothing(Type failure)
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(Arg.Any<string>(), Arg.Any<string>()).Returns(_ => throw (Exception)Activator.CreateInstance(failure)!);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.FindCoverArt(Local("Music/Album/song.mp3"), Local("Music/")).Should().BeNull();
        finder.FindSidecarLyrics(Local("Music/Album/song.mp3")).Should().BeNull();
        finder.FindArtistImage(Local("Music/Album")).Should().BeNull();
    }

    [Fact]
    public void FindCoverArt_ListsADirectoryAgainAfterAFailedListing()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(Local("Music/Album"), "*.*").Returns(_ => throw new IOException(), _ => [Local("Music/Album/cover.jpg")]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.FindCoverArt(Local("Music/Album/one.mp3"), Local("Music/Album")).Should().BeNull();
        finder.FindCoverArt(Local("Music/Album/two.mp3"), Local("Music/Album")).Should().Be(Local("Music/Album/cover.jpg"));
    }

    [Fact]
    public async Task SaveCoverArtAsync_TriesACoverThatCannotBeStoredOncePerPass()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.ReadAllBytesAsync(Local("Music/cover.jpg")).ThrowsAsync(new IOException());
        var imageProcessor = Substitute.For<IImageProcessor>();
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        (await finder.SaveCoverArtAsync(Local("Music/cover.jpg"), imageProcessor)).Uri.Should().BeNull();
        (await finder.SaveCoverArtAsync(Local("Music/cover.jpg"), imageProcessor)).Uri.Should().BeNull();
        await fileSystem.Received(1).ReadAllBytesAsync(Local("Music/cover.jpg"));
    }

    [Fact]
    public void AddListings_ResolvesCoversUsingNativeDirectoryNames()
    {
        var finder = new MediaFileFinder(Substitute.For<IFileSystemService>(), NullLogger.Instance);
        var cover = Local("Music/Album/cover.jpg");
        finder.AddListings(Local("Music"), Listing([cover], []));

        var found = finder.FindCoverArt(Local("Music/album/song.mp3"), Local("Music"));

        found.Should().Be(OperatingSystem.IsWindows() ? cover : null);
    }

    private static string Local(string path) =>
        Path.Join(Path.GetPathRoot(Path.GetTempPath()), path.Replace('/', Path.DirectorySeparatorChar));

    private static FolderListing Listing(string[] files, string[] unlisted) =>
        new(files.Select(file => (file, DateTime.MinValue)).ToList(), unlisted);
}
