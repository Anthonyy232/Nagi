using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Metadata;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Scanning;

public sealed class LibraryMoveTests : LibraryTestBase
{
    [Fact]
    public async Task Deduplicate_LeavesPathsFromAnotherOperatingSystemIntactDuringLocalRepairs()
    {
        var foreign = OperatingSystem.IsWindows() ? "/Music" : @"C:\Music";
        var foreignTrack = OperatingSystem.IsWindows() ? "/Music/Track.mp3" : @"C:\Music\Track.mp3";
        var folder = new Folder { Path = foreign };
        var song = new Song { Folder = folder, DirectoryPath = foreign, FilePath = foreignTrack };
        var local = new Folder { Path = Local("Local/./Music") };
        await using (var db = _dbHelper.ContextFactory.CreateDbContext())
        {
            db.AddRange(song, new Song { Folder = local, FilePath = Local("Local/./Music/Track.mp3") });
            await db.SaveChangesAsync();
        }
        _fileSystem.NormalizePath(Arg.Any<string>()).Returns(call => Path.GetFullPath(call.Arg<string>()));

        await _library.Folders.DeduplicateLibraryAsync();

        await using var after = _dbHelper.ContextFactory.CreateDbContext();
        (await after.Folders.FindAsync(local.Id))!.Path.Should().Be(Local("Local/Music"));
        (await after.Folders.FindAsync(folder.Id))!.Path.Should().Be(foreign);
        (await after.Songs.FindAsync(song.Id))!.FilePath.Should().Be(foreignTrack);
    }

    [Fact]
    public async Task Rescan_TracksCaseOnlyRenamesWithoutLosingTheSongOrRereadingUnchangedWindowsTags()
    {
        var modified = DateTime.UtcNow;
        var folder = new Folder { Path = Local("Music") };
        var song = new Song
        {
            Folder = folder,
            FilePath = Local("Music/Album/track.mp3"),
            DirectoryPath = Local("Music/Album"),
            FileModifiedDate = modified,
            LocalFileId = "original"
        };
        await using (var db = _dbHelper.ContextFactory.CreateDbContext())
        {
            db.Songs.Add(song);
            await db.SaveChangesAsync();
        }

        var moved = Local("Music/ALBUM/Track.mp3");
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing([(moved, modified)], []));
        _fileSystem.GetLocalFileId(moved).Returns("original");
        _metadataService.ExtractMetadataAsync(moved, folder.Path, true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new() { FilePath = moved, Title = "Track", FileModifiedDate = modified }));

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        await using var after = _dbHelper.ContextFactory.CreateDbContext();
        var updated = await after.Songs.SingleAsync();
        updated.Id.Should().Be(song.Id);
        updated.FilePath.Should().Be(moved);
        updated.DirectoryPath.Should().Be(Local("Music/ALBUM"));
        if (OperatingSystem.IsWindows())
            await _metadataService.DidNotReceiveWithAnyArgs().ExtractMetadataAsync(default!);
    }

    [Fact]
    public async Task Rescan_ReplacesAnExistingSidecarWhenHigherPriorityLyricsAppear()
    {
        var modified = DateTime.UtcNow;
        var folder = new Folder { Path = Local("Music") };
        var previous = Local("Music/song.txt");
        var preferred = Local("Music/song.LRC");
        var song = new Song
        {
            Folder = folder,
            FilePath = Local("Music/song.mp3"),
            DirectoryPath = folder.Path,
            FileModifiedDate = modified,
            LrcFilePath = previous
        };
        await using (var db = _dbHelper.ContextFactory.CreateDbContext())
        {
            db.Songs.Add(song);
            await db.SaveChangesAsync();
        }
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing(
            [(song.FilePath, modified), (previous, modified), (preferred, modified)], []));

        await _library.Folders.RescanFolderForMusicAsync(folder.Id);

        await using var after = _dbHelper.ContextFactory.CreateDbContext();
        (await after.Songs.SingleAsync()).LrcFilePath.Should().Be(preferred);
        _fileSystem.DidNotReceive().DeleteFile(previous);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rescan_FollowsTheOriginalFileAndKeepsACopySeparate(bool background)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Uses Windows file IDs.");
        var root = Directory.CreateTempSubdirectory("nagi-move-");
        try
        {
            var original = Path.Combine(root.FullName, "song.flac");
            await File.WriteAllTextAsync(original, "audio");
            var folder = new Folder { Name = "Music", Path = root.FullName };
            await using (var db = _dbHelper.ContextFactory.CreateDbContext())
            {
                db.Folders.Add(folder);
                await db.SaveChangesAsync();
            }

            var disk = new FileSystemService();
            _fileSystem.GetLocalFileId(Arg.Any<string>()).Returns(call => disk.GetLocalFileId(call.Arg<string>()));
            _fileSystem.DirectoryExists(folder.Path).Returns(true);
            _fileSystem.ListFolder(folder.Path).Returns(_ => disk.ListFolder(folder.Path));
            _metadataService.ExtractMetadataAsync(Arg.Any<string>(), folder.Path, true, Arg.Any<MediaFileFinder?>())
                .Returns(call => Normalized(new() { FilePath = call.ArgAt<string>(0), Title = "Song" }));
            await _library.Folders.RescanFolderForMusicAsync(folder.Id);
            Guid id;
            await using (var db = _dbHelper.ContextFactory.CreateDbContext())
            {
                var song = await db.Songs.SingleAsync();
                id = song.Id;
                song.IsLoved = true;
                db.PlaylistSongs.Add(new PlaylistSong { Playlist = new Playlist { Name = "Mix" }, Song = song, Order = 3 });
                db.ListenHistory.Add(new ListenHistory { Song = song });
                await db.SaveChangesAsync();
            }

            var destination = background ? root.FullName : root.CreateSubdirectory("Album").FullName;
            var moved = Path.Combine(destination, "renamed.flac");
            var copy = Path.Combine(root.FullName, "copy.flac");
            File.Copy(original, copy);
            File.Move(original, moved);

            if (background) await _library.Folders.RefreshFolderInBackgroundAsync(folder.Id);
            else
            {
                using var reopened = CreateLibrary(_dbHelper);
                await reopened.Folders.RescanFolderForMusicAsync(folder.Id);
            }

            await using var after = _dbHelper.ContextFactory.CreateDbContext();
            var tracked = await after.Songs.SingleAsync(song => song.FilePath == moved);
            tracked.Id.Should().Be(id);
            tracked.DirectoryPath.Should().Be(destination);
            tracked.IsLoved.Should().BeTrue();
            (await after.PlaylistSongs.SingleAsync()).SongId.Should().Be(id);
            (await after.ListenHistory.SingleAsync()).SongId.Should().Be(id);
            (await after.Songs.SingleAsync(song => song.FilePath == copy)).IsLoved.Should().BeFalse();
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData("different")]
    [InlineData(null)]
    public async Task Rescan_AnUnrelatedFileWithIdenticalTagsDoesNotInheritAFavorite(string? newFileId)
    {
        var (_, songs) = await _dbHelper.SeedPlaylistAsync(1);
        var song = songs.Single();
        await using (var db = _dbHelper.ContextFactory.CreateDbContext())
            await db.Songs.ExecuteUpdateAsync(set => set.SetProperty(s => s.LocalFileId, "original")
                .SetProperty(s => s.IsLoved, true));

        const string other = @"C:\Music\other.mp3";
        _fileSystem.DirectoryExists(song.DirectoryPath).Returns(true);
        _fileSystem.ListFolder(song.DirectoryPath).Returns(new FolderListing([(other, DateTime.UtcNow)], []));
        _fileSystem.GetLocalFileId(other).Returns(newFileId);
        _metadataService.ExtractMetadataAsync(other, song.DirectoryPath, true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new() { FilePath = other, Title = song.Title, TrackNumber = song.TrackNumber, Grouping = song.Grouping }));

        await _library.Folders.RescanFolderForMusicAsync(song.FolderId);

        await using var after = _dbHelper.ContextFactory.CreateDbContext();
        var imported = await after.Songs.SingleAsync(s => s.FilePath == other);
        imported.Id.Should().NotBe(song.Id);
        imported.IsLoved.Should().BeFalse();
    }

    [Fact]
    public async Task Rescan_RecognizesAMoveAfterIndexingAnExistingLibraryWithoutRereadingTags()
    {
        var (_, songs) = await _dbHelper.SeedPlaylistAsync(1);
        var song = songs.Single();
        var modified = DateTime.UtcNow;
        await using (var db = _dbHelper.ContextFactory.CreateDbContext())
            await db.Songs.ExecuteUpdateAsync(set => set.SetProperty(s => s.FileModifiedDate, modified));

        const string moved = @"C:\Music\renamed.mp3";
        _fileSystem.DirectoryExists(song.DirectoryPath).Returns(true);
        _fileSystem.ListFolder(song.DirectoryPath).Returns(
            new FolderListing([(song.FilePath, modified)], []), new FolderListing([(moved, modified)], []));
        _fileSystem.GetLocalFileId(Arg.Any<string>()).Returns("original");
        _metadataService.ExtractMetadataAsync(moved, song.DirectoryPath, true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new() { FilePath = moved, Title = "New title" }));

        await _library.Folders.RescanFolderForMusicAsync(song.FolderId);
        await _metadataService.DidNotReceiveWithAnyArgs().ExtractMetadataAsync(default!, default!, default, default);
        await _library.Folders.RescanFolderForMusicAsync(song.FolderId);

        await using var after = _dbHelper.ContextFactory.CreateDbContext();
        var updated = await after.Songs.SingleAsync(s => s.Id == song.Id);
        updated.FilePath.Should().Be(moved);
        updated.Title.Should().Be("New title");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rescan_WhenMovedFileIsUnreadableOrReplacedDuringImport_PreservesTheOriginal(bool replaced)
    {
        var (_, songs) = await _dbHelper.SeedPlaylistAsync(1);
        var song = songs.Single();
        await using (var db = _dbHelper.ContextFactory.CreateDbContext())
            await db.Songs.ExecuteUpdateAsync(set => set.SetProperty(s => s.LocalFileId, "original"));

        const string moved = @"C:\Music\renamed.mp3";
        _fileSystem.DirectoryExists(song.DirectoryPath).Returns(true);
        _fileSystem.ListFolder(song.DirectoryPath).Returns(new FolderListing([(moved, DateTime.UtcNow)], []));
        var identity = "original";
        _fileSystem.GetLocalFileId(moved).Returns(_ => identity);
        _metadataService.ExtractMetadataAsync(moved, song.DirectoryPath, true, Arg.Any<MediaFileFinder?>())
            .Returns(_ =>
            {
                if (!replaced) return new SongFileMetadata { FilePath = moved, Failure = ExtractionFailure.AccessDenied };
                identity = "replacement";
                return Normalized(new() { FilePath = moved, Title = "Unrelated" });
            });

        await _library.Folders.RefreshFolderInBackgroundAsync(song.FolderId);

        await using var after = _dbHelper.ContextFactory.CreateDbContext();
        (await after.Songs.SingleAsync()).FilePath.Should().Be(song.FilePath);
        (await after.PlaylistSongs.SingleAsync()).SongId.Should().Be(song.Id);
    }
}
