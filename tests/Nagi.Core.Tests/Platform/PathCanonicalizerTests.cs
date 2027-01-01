using AwesomeAssertions;
using Nagi.Core.Platform;
using Xunit;

namespace Nagi.Core.Tests.Platform;

public class PathCanonicalizerTests
{
    [Theory]
    [InlineData("c:", "C:")]
    [InlineData("C:/", @"C:\")]
    [InlineData(@"c:\", @"C:\")]
    [InlineData(@"C:\Music\", @"C:\Music")]
    [InlineData(@"\\server\share\", @"\\server\share")]
    [InlineData("C:/Cafe\u0301", @"C:\Café")]
    public void Normalize_TrimsSeparatorsExceptAtDriveRoots(string input, string expected)
    {
        PathCanonicalizer.Normalize(input, '\\').Should().Be(expected);
    }

    [Theory]
    [InlineData("/Users/me/Music/", "/Users/me/Music")]
    [InlineData("/Users//me///Music", "/Users/me/Music")]
    [InlineData("/", "/")]
    [InlineData(@"/Music/AC\DC", @"/Music/AC\DC")]
    [InlineData("/Music/Cafe\u0301/", "/Music/Cafe\u0301")]
    public void Normalize_KeepsUnixPathsInUnixForm(string input, string expected)
    {
        PathCanonicalizer.Normalize(input, '/').Should().Be(expected);
    }

    [Theory]
    [InlineData("Music", "Music", true)]
    [InlineData("Music/Rock", "Music", true)]
    [InlineData("Music", "", true)]
    [InlineData("Musical", "Music", false)]
    [InlineData("Music", "Music/Rock", false)]
    public void IsSameOrInside_MatchesWholeFolderNamesOnly(string path, string directory, bool expected)
    {
        var root = OperatingSystem.IsWindows() ? @"C:\" : "/";
        PathCanonicalizer.IsSameOrInside(Path.GetFullPath(path, root), Path.GetFullPath(directory, root))
            .Should().Be(expected);
    }

    [Fact]
    public void IsSameOrInside_OnlyIgnoresCaseOnWindows()
    {
        PathCanonicalizer.IsSameOrInside(Path.Combine("Music", "Rock"), "music").Should().Be(OperatingSystem.IsWindows());
    }
}
