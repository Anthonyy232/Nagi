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
        const string lyrics = @"C:\Lyrics\song.lrc";
        if (unreadable)
            fileSystem.EnumerateFiles(@"C:\Lyrics", "*.lrc").Throws(new UnauthorizedAccessException());
        else
            fileSystem.EnumerateFiles(@"C:\Lyrics", "*.lrc").Returns([@"C:\Lyrics\other.lrc", lyrics]);
        fileSystem.FileExists(lyrics).Returns(true);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.ListCachedLyrics(@"C:\Lyrics", 1);

        finder.CachedLyricsExist(lyrics).Should().BeTrue();
    }

    [Fact]
    public void FindCoverArt_TakesTheNearestVisibleCoverAboveTheSongButNoneAboveTheLibraryFolder()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(@"C:\Music\Artist", "*.*")
            .Returns([@"C:\Music\Artist\notes.jpg", @"C:\Music\Artist\folder.jpg", @"C:\Music\Artist\cover.jpg"]);
        fileSystem.IsHiddenOrSystemFile(@"C:\Music\Artist\cover.jpg").Returns(true);
        fileSystem.GetFiles(@"C:\", "*.*").Returns([@"C:\cover.jpg"]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.FindCoverArt(@"C:\Music\Artist\Album\Disc 1\song.mp3", @"C:\Music\").Should().Be(@"C:\Music\Artist\folder.jpg");
        finder.FindCoverArt(@"C:\Music\Other\song.mp3", @"C:\Music\").Should().BeNull();
    }

    [Fact]
    public void AddListings_AnswersForTheWalkedDirectoriesWithoutListingThem()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(@"C:\", "*.*").Returns([@"C:\artist.jpg"]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.AddListings(@"C:\Music\", Listing([@"C:\Music\cover.jpg", @"C:\Music\Artist\Album\song.mp3", @"C:\Music\Artist\Album\song.lrc"], []));

        finder.FindCoverArt(@"C:\Music\Artist\Album\song.mp3", @"C:\Music\").Should().Be(@"C:\Music\cover.jpg");
        finder.FindSidecarLyrics(@"C:\Music\Artist\Album\song.mp3").Should().Be(@"C:\Music\Artist\Album\song.lrc");
        finder.FindArtistImage(@"C:\Music\Artist").Should().BeNull();
        finder.FindArtistImage(@"C:\").Should().Be(@"C:\artist.jpg");
        fileSystem.Received(1).GetFiles(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public void AddListings_AudioOnlyWalkSkipsMediaLookupsInsideTheRootOnly()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(@"C:\Music2", "*.*").Returns([@"C:\Music2\song.lrc", @"C:\Music2\folder.jpg"]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);
        finder.AddListings(@"C:\Music\", Listing([@"C:\Music\song.mp3", @"C:\Music\back.jpg"], []));

        finder.MayHaveCoverArt.Should().BeFalse();
        finder.MayHaveLyrics.Should().BeFalse();
        finder.MayHaveArtistImages.Should().BeFalse();
        finder.FindSidecarLyrics(@"C:\Music\song.mp3").Should().BeNull();
        finder.FindCoverArt(@"C:\Music\song.mp3", @"C:\Music").Should().BeNull();
        finder.FindSidecarLyrics(@"C:\Music2\song.mp3").Should().Be(@"C:\Music2\song.lrc");
        finder.FindCoverArt(@"C:\Music2\song.mp3", @"C:\Music2").Should().Be(@"C:\Music2\folder.jpg");
        fileSystem.Received(1).GetFiles(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public void AddListings_PreservesSidecarPriorityAndKeepsArtistImagesSeparateFromCovers()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);
        finder.AddListings(@"C:\Music", Listing(
            [@"C:\Music\artist.PNG", @"C:\Music\song.txt", @"C:\Music\song.TTML", @"C:\Music\Song.Lrc"], []));

        finder.MayHaveCoverArt.Should().BeFalse();
        finder.MayHaveLyrics.Should().BeTrue();
        finder.MayHaveArtistImages.Should().BeTrue();
        finder.FindSidecarLyrics("C:/MUSIC/song.mp3").Should().Be(@"C:\Music\Song.Lrc");
        finder.FindSidecarLyrics(@"C:\Music\song.mp3").Should().Be(@"C:\Music\Song.Lrc");
        finder.FindArtistImage(@"C:\Music").Should().Be(@"C:\Music\artist.PNG");
        fileSystem.DidNotReceive().GetFiles(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public void AddListings_ListsADirectoryTheWalkListedOnlyInPart()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(@"C:\Music\Album", "*.*").Returns([@"C:\Music\Album\song.mp3", @"C:\Music\Album\song.lrc"]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.AddListings(@"C:\Music\", Listing([@"C:\Music\Album\song.mp3"], [@"C:\Music\Album\"]));

        finder.MayHaveCoverArt.Should().BeTrue();
        finder.MayHaveLyrics.Should().BeTrue();
        finder.MayHaveArtistImages.Should().BeTrue();
        finder.FindSidecarLyrics(@"C:\Music\Album\song.mp3").Should().Be(@"C:\Music\Album\song.lrc");
    }

    [Theory]
    [InlineData(typeof(DirectoryNotFoundException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void EveryLookup_WhenTheDirectoryCannotBeListed_FindsNothing(Type failure)
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(Arg.Any<string>(), Arg.Any<string>()).Returns(_ => throw (Exception)Activator.CreateInstance(failure)!);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.FindCoverArt(@"C:\Music\Album\song.mp3", @"C:\Music\").Should().BeNull();
        finder.FindSidecarLyrics(@"C:\Music\Album\song.mp3").Should().BeNull();
        finder.FindArtistImage(@"C:\Music\Album").Should().BeNull();
    }

    [Fact]
    public void FindCoverArt_ListsADirectoryAgainAfterAFailedListing()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(@"C:\Music\Album", "*.*").Returns(_ => throw new IOException(), _ => [@"C:\Music\Album\cover.jpg"]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.FindCoverArt(@"C:\Music\Album\one.mp3", @"C:\Music\Album").Should().BeNull();
        finder.FindCoverArt(@"C:\Music\Album\two.mp3", @"C:\Music\Album").Should().Be(@"C:\Music\Album\cover.jpg");
    }

    [Fact]
    public async Task SaveCoverArtAsync_TriesACoverThatCannotBeStoredOncePerPass()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.ReadAllBytesAsync(@"C:\Music\cover.jpg").ThrowsAsync(new IOException());
        var imageProcessor = Substitute.For<IImageProcessor>();
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        (await finder.SaveCoverArtAsync(@"C:\Music\cover.jpg", imageProcessor)).Uri.Should().BeNull();
        (await finder.SaveCoverArtAsync(@"C:\Music\cover.jpg", imageProcessor)).Uri.Should().BeNull();
        await fileSystem.Received(1).ReadAllBytesAsync(@"C:\Music\cover.jpg");
    }

    private static FolderListing Listing(string[] files, string[] unlisted) =>
        new(files.Select(file => (file, DateTime.MinValue)).ToList(), unlisted);
}
