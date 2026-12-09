using AwesomeAssertions;
using Nagi.Core.Lyrics;
using Nagi.Core.Platform;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Nagi.Core.Tests.Lyrics;

public class LyricsStorageHelperTests
{
    private const string LyricsPath = @"C:\Lyrics\Song.lrc";

    [Fact]
    public async Task SaveAsync_WhenWritingTheNewLyricsFails_LeavesTheExistingLyricsInPlace()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.WriteAllTextAsync(Arg.Any<string>(), Arg.Any<string>()).ThrowsAsync(new IOException("Disk full"));

        var save = () => LyricsStorageHelper.SaveAsync(fileSystem, LyricsPath, "[00:01.00]New");

        await save.Should().ThrowAsync<IOException>();
        fileSystem.DidNotReceive().MoveFile(Arg.Any<string>(), LyricsPath, Arg.Any<bool>());
        fileSystem.DidNotReceive().DeleteFile(LyricsPath);
        await fileSystem.DidNotReceive().WriteAllTextAsync(LyricsPath, Arg.Any<string>());
    }

    [Fact]
    public async Task SaveAsync_ReplacesTheLyricsWithTheCompletelyWrittenFile()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        string? written = null;
        fileSystem.When(fs => fs.WriteAllTextAsync(Arg.Any<string>(), Arg.Any<string>()))
            .Do(call => written = call.ArgAt<string>(0));

        await LyricsStorageHelper.SaveAsync(fileSystem, LyricsPath, "[00:01.00]New");

        written.Should().NotBe(LyricsPath);
        Received.InOrder(() =>
        {
            fileSystem.WriteAllTextAsync(written!, "[00:01.00]New");
            fileSystem.MoveFile(written!, LyricsPath, true);
        });
    }
}
