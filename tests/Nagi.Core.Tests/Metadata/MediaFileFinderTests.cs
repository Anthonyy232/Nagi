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
    [Fact]
    public void FindCoverArt_TakesTheNearestCoverAboveTheSongButNoneAboveTheLibraryFolder()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(@"C:\Music\Artist", "*.*").Returns([@"C:\Music\Artist\notes.jpg", @"C:\Music\Artist\folder.jpg"]);
        fileSystem.GetFiles(@"C:\", "*.*").Returns([@"C:\cover.jpg"]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.FindCoverArt(@"C:\Music\Artist\Album\Disc 1\song.mp3", @"C:\Music\").Should().Be(@"C:\Music\Artist\folder.jpg");
        finder.FindCoverArt(@"C:\Music\Other\song.mp3", @"C:\Music\").Should().BeNull();
    }

    [Fact]
    public void FindCoverArt_ChecksOnlyCoverNamedImagesForHiddenOnesWhenAsked()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.IsHiddenOrSystemFile(@"C:\Music\Album\cover.jpg").Returns(true);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.AddListings(@"C:\Music\", [@"C:\Music\Album\notes.jpg", @"C:\Music\Album\folder.jpg", @"C:\Music\Album\cover.jpg"], []);
        fileSystem.DidNotReceive().IsHiddenOrSystemFile(Arg.Any<string>());

        finder.FindCoverArt(@"C:\Music\Album\one.mp3", @"C:\Music\").Should().Be(@"C:\Music\Album\folder.jpg");
        finder.FindCoverArt(@"C:\Music\Album\two.mp3", @"C:\Music\").Should().Be(@"C:\Music\Album\folder.jpg");
        fileSystem.Received(2).IsHiddenOrSystemFile(Arg.Any<string>());
        fileSystem.DidNotReceive().IsHiddenOrSystemFile(@"C:\Music\Album\notes.jpg");
    }

    [Fact]
    public void AddListings_AnswersForTheWalkedDirectoriesWithoutListingThem()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(@"C:\", "*.*").Returns([@"C:\artist.jpg"]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.AddListings(@"C:\Music\", [@"C:\Music\cover.jpg", @"C:\Music\Artist\Album\song.mp3", @"C:\Music\Artist\Album\song.lrc"], []);

        finder.FindCoverArt(@"C:\Music\Artist\Album\song.mp3", @"C:\Music\").Should().Be(@"C:\Music\cover.jpg");
        finder.FindSidecarLyrics(@"C:\Music\Artist\Album\song.mp3").Should().Be(@"C:\Music\Artist\Album\song.lrc");
        finder.FindArtistImage(@"C:\Music\Artist").Should().BeNull();
        finder.FindArtistImage(@"C:\").Should().Be(@"C:\artist.jpg");
        fileSystem.Received(1).GetFiles(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public void AddListings_ListsADirectoryTheWalkListedOnlyInPart()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.GetFiles(@"C:\Music\Album", "*.*").Returns([@"C:\Music\Album\song.mp3", @"C:\Music\Album\song.lrc"]);
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        finder.AddListings(@"C:\Music\", [@"C:\Music\Album\song.mp3"], [@"C:\Music\Album"]);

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
    public async Task SaveCoverArtAsync_ReadsTheFileAgainAfterAFailedRead()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.ReadAllBytesAsync(@"C:\Music\cover.jpg").Returns(_ => throw new IOException(), _ => Task.FromResult(new byte[] { 1 }));
        var imageProcessor = Substitute.For<IImageProcessor>();
        imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>()).Returns(("cover-uri", "light", "dark"));
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        (await finder.SaveCoverArtAsync(@"C:\Music\cover.jpg", imageProcessor)).Uri.Should().BeNull();
        (await finder.SaveCoverArtAsync(@"C:\Music\cover.jpg", imageProcessor)).Uri.Should().Be("cover-uri");
        (await finder.SaveCoverArtAsync(@"C:\Music\cover.jpg", imageProcessor)).Uri.Should().Be("cover-uri");
        await fileSystem.Received(2).ReadAllBytesAsync(@"C:\Music\cover.jpg");
    }

    [Fact]
    public async Task SaveCoverArtAsync_GivesUpOnAFileAfterTwoFailedReads()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.ReadAllBytesAsync(@"C:\Music\cover.jpg").ThrowsAsync(new UnauthorizedAccessException());
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        for (var song = 0; song < 3; song++)
            (await finder.SaveCoverArtAsync(@"C:\Music\cover.jpg", Substitute.For<IImageProcessor>())).Uri.Should().BeNull();
        await fileSystem.Received(2).ReadAllBytesAsync(@"C:\Music\cover.jpg");
    }

    [Fact]
    public void FindCoverArt_ListsADirectoryOnceForSongsLookingAtTheSameTime()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        using var listing = new ManualResetEventSlim();
        using var secondListing = new ManualResetEventSlim();
        var calls = 0;
        fileSystem.GetFiles(@"C:\Music\Album", "*.*").Returns(_ =>
        {
            if (Interlocked.Increment(ref calls) == 1) listing.Wait();
            else secondListing.Set();
            return [@"C:\Music\Album\cover.jpg"];
        });
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);
        string? first = null, second = null;
        var firstThread = new Thread(() => first = finder.FindCoverArt(@"C:\Music\Album\one.mp3", @"C:\Music\Album"));
        var secondThread = new Thread(() => second = finder.FindCoverArt(@"C:\Music\Album\two.mp3", @"C:\Music\Album"));

        firstThread.Start();
        SpinWait.SpinUntil(() => Volatile.Read(ref calls) == 1);
        secondThread.Start();
        SpinWait.SpinUntil(() => secondListing.IsSet || secondThread.ThreadState.HasFlag(ThreadState.WaitSleepJoin));
        listing.Set();
        firstThread.Join();
        secondThread.Join();

        first.Should().Be(@"C:\Music\Album\cover.jpg");
        second.Should().Be(@"C:\Music\Album\cover.jpg");
        calls.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveCoverArtAsync_ReadsAnEmptyOrBrokenImageOnce(bool empty)
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.ReadAllBytesAsync(@"C:\Music\cover.jpg").Returns(empty ? [] : new byte[] { 1 });
        var imageProcessor = Substitute.For<IImageProcessor>();
        imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>()).ThrowsAsync(new InvalidDataException());
        var finder = new MediaFileFinder(fileSystem, NullLogger.Instance);

        (await finder.SaveCoverArtAsync(@"C:\Music\cover.jpg", imageProcessor)).Uri.Should().BeNull();
        (await finder.SaveCoverArtAsync(@"C:\Music\cover.jpg", imageProcessor)).Uri.Should().BeNull();
        await fileSystem.Received(1).ReadAllBytesAsync(@"C:\Music\cover.jpg");
    }
}
