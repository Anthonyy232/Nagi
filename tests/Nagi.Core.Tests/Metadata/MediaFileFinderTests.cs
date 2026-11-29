using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Metadata;
using Nagi.Core.Platform;
using NSubstitute;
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
}
