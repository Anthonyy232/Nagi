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
    public void ListFolder_RecursesButSkipsSystemMetadataDirectories()
    {
        var nested = Directory.CreateDirectory(Path.Combine(_root, "Album"));
        var excluded = Directory.CreateDirectory(Path.Combine(_root, "$RECYCLE.BIN"));
        var rootSong = Path.Combine(_root, "root.mp3");
        var nestedSong = Path.Combine(nested.FullName, "nested.mp3");
        File.WriteAllText(rootSong, "root");
        File.WriteAllText(nestedSong, "nested");
        File.WriteAllText(Path.Combine(excluded.FullName, "ghost.mp3"), "excluded");

        SafeFileEnumerator.ListFolder(_root).Files.Select(file => file.Path).Should().BeEquivalentTo(rootSong, nestedSong);
    }

    [Fact]
    public void ListFolder_PreservesFullPathsAndUtcTimestampsForHiddenFiles()
    {
        var path = Path.Combine(_root, "folder.jpg");
        File.WriteAllText(path, "cover");
        File.SetLastWriteTimeUtc(path, new DateTime(2025, 8, 9, 10, 11, 12, DateTimeKind.Utc));
        File.SetAttributes(path, FileAttributes.Hidden);

        var listing = SafeFileEnumerator.ListFolder(_root);

        listing.UnlistedDirectories.Should().BeEmpty();
        listing.Files.Should().ContainSingle().Which.Should().Be((path, File.GetLastWriteTimeUtc(path)));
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
