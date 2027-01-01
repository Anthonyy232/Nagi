using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Library;
using Nagi.Core.Metadata;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Library;

public sealed class LibraryPathIdentityTests : LibraryTestBase
{
    [Fact]
    public async Task Lookup_PreservesUnixCaseAndMatchesWindowsUnicodeWithoutRewritingTheStoredPath()
    {
        var root = new Folder { Name = "Music", Path = "/Music" };
        var first = new Song { Folder = root, FilePath = "/Music/Track.flac" };
        var second = new Song { Folder = root, FilePath = "/Music/track.flac" };
        var windows = new Song { Folder = new Folder { Path = @"C:\Music" }, FilePath = @"C:\Music\Café.flac" };
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        context.AddRange(first, second, windows);
        await context.SaveChangesAsync();

        var ids = await _libraryReader.GetSongIdsByFilePathsAsync(
            [second.FilePath, "/Music/TRACK.flac", first.FilePath, "c:/music/CAFÉ.FLAC"]);

        ids.Should().Equal(second.Id, null, first.Id, windows.Id);
        (await context.Songs.AsNoTracking().SingleAsync(s => s.Id == windows.Id)).FilePath.Should().Be(windows.FilePath);
    }

    [Fact]
    public async Task WindowsFolder_RejectsUnicodeCaseDuplicatesWhenSaving()
    {
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        context.Folders.Add(new Folder { Path = "C:\\Música" });
        await context.SaveChangesAsync();
        context.Folders.Add(new Folder { Path = "C:\\MÚSICA" });

        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        Assert.IsType<SqliteException>(failure.InnerException).SqliteExtendedErrorCode.Should().Be(2067);
    }

    [Fact]
    public async Task Rescan_PreservesDistinctNativeDirectoriesAndOnlyRemovesTheMissingTrack()
    {
        var root = Path.Combine(Path.GetTempPath(), "Music");
        var album = OperatingSystem.IsWindows() ? "Rock[1]" : "Rock[1]*?";
        var directory = Path.Combine(root, album);
        var sibling = OperatingSystem.IsWindows() ? "Rock1" : album.ToLowerInvariant();
        var kept = Path.Combine(directory, "Live", "song.mp3");
        var removed = Path.Combine(root, sibling, "Live", "song.mp3");
        var folder = (await _library.Folders.AddFolderAsync(root))!;
        var modified = DateTime.UtcNow;
        _fileSystem.DirectoryExists(root).Returns(true);
        _fileSystem.ListFolder(root).Returns(new FolderListing([(kept, modified), (removed, modified)], []));
        _metadataService.ExtractMetadataAsync(Arg.Any<string>(), root, true, Arg.Any<MediaFileFinder?>())
            .Returns(call => Normalized(new() { FilePath = call.ArgAt<string>(0), Title = "Track", FileModifiedDate = modified }));

        await _library.Folders.RescanFolderForMusicAsync(folder.Id);
        await _library.Folders.DeduplicateLibraryAsync();
        var ids = await _libraryReader.GetSongIdsByFilePathsAsync([kept, removed]);
        ids.Should().OnlyHaveUniqueItems().And.NotContainNulls();
        var scope = new SongScope.DirectoryTree(folder.Id, directory);
        (await _libraryReader.GetSongIdsAsync(scope, null, SongSortOrder.TitleAsc)).Should().Equal(ids[0]!.Value);

        _fileSystem.ListFolder(root).Returns(new FolderListing([(kept, modified)], []));
        await _library.Folders.RescanFolderForMusicAsync(folder.Id);

        (await _libraryReader.GetSongIdsByFilePathsAsync([kept, removed])).Should().Equal(ids[0], null);
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.Folders.Select(f => f.Path).ToListAsync()).Should().BeEquivalentTo(root, directory, Path.GetDirectoryName(kept)!);
    }
}
