using AwesomeAssertions;
using Nagi.Core.Platform;
using Xunit;

namespace Nagi.Core.Tests.Platform;

public sealed class SafeFileEnumeratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"NagiFileEnumeration_{Guid.NewGuid():N}");

    public SafeFileEnumeratorTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void EnumerateFiles_RecursesButSkipsSystemMetadataDirectories()
    {
        var nested = Directory.CreateDirectory(Path.Combine(_root, "Album"));
        var excluded = Directory.CreateDirectory(Path.Combine(_root, "$RECYCLE.BIN"));
        var rootSong = Path.Combine(_root, "root.mp3");
        var nestedSong = Path.Combine(nested.FullName, "nested.mp3");
        File.WriteAllText(rootSong, "root");
        File.WriteAllText(nestedSong, "nested");
        File.WriteAllText(Path.Combine(excluded.FullName, "ghost.mp3"), "excluded");
        File.WriteAllText(Path.Combine(nested.FullName, "notes.txt"), "not audio");

        SafeFileEnumerator.EnumerateFiles(_root, "*.mp3", SearchOption.AllDirectories)
            .Should().BeEquivalentTo(rootSong, nestedSong);
    }

    [Fact]
    public void EnumerateFiles_DescendsIntoADirectoryTheSearchPatternMatchesWithoutReturningIt()
    {
        var nested = Directory.CreateDirectory(Path.Combine(_root, "Live.mp3"));
        var nestedSong = Path.Combine(nested.FullName, "song.mp3");
        File.WriteAllText(nestedSong, "nested");

        SafeFileEnumerator.EnumerateFiles(_root, "*.mp3", SearchOption.AllDirectories).Should().Equal(nestedSong);
    }

    [Fact]
    public void EnumerateFiles_TopDirectoryOnlyDoesNotDescend()
    {
        var nested = Directory.CreateDirectory(Path.Combine(_root, "Album"));
        var rootSong = Path.Combine(_root, "root.flac");
        File.WriteAllText(rootSong, "root");
        File.WriteAllText(Path.Combine(nested.FullName, "nested.flac"), "nested");

        SafeFileEnumerator.EnumerateFiles(_root, "*.flac", SearchOption.TopDirectoryOnly).Should().Equal(rootSong);
    }

    [Fact]
    public void ListFolder_ReportsAMissingRootUnlisted()
    {
        var missing = Path.Combine(_root, "missing");

        var listing = SafeFileEnumerator.ListFolder(missing);

        listing.Files.Should().BeEmpty();
        listing.UnlistedDirectories.Should().Equal(missing);
    }

    [Theory]
    [InlineData(FileAttributes.ReparsePoint, true)]
    [InlineData(FileAttributes.Hidden | FileAttributes.System, true)]
    [InlineData(FileAttributes.Hidden, false)]
    [InlineData(FileAttributes.System, false)]
    [InlineData(FileAttributes.Directory, false)]
    public void IsExcludedAttributes_RejectsCycleAndOperatingSystemDirectories(
        FileAttributes attributes,
        bool expected)
    {
        SafeFileEnumerator.IsExcludedAttributes(attributes).Should().Be(expected);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
