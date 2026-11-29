using AwesomeAssertions;
using Nagi.Core.Platform;
using Xunit;

namespace Nagi.Core.Tests.Platform;

public class FileSystemServiceTests
{
    private readonly FileSystemService _fileSystem = new();

    [Fact]
    public void NormalizePath_WhenThePathIsInvalid_NormalizesItsText()
    {
        const string path = "1:/Music//\0song.mp3";

        _fileSystem.NormalizePath(path).Should().Be(PathCanonicalizer.Normalize(path));
    }

    [Fact]
    public void IsNetworkPath_WhenThePathHasNoDrive_IsFalse()
    {
        _fileSystem.IsNetworkPath(@"\Music").Should().BeFalse();
    }

    [Fact]
    public void IsHiddenOrSystemFile_WhenThePathIsInvalid_IsFalse()
    {
        _fileSystem.IsHiddenOrSystemFile("song\0.jpg").Should().BeFalse();
    }
}
