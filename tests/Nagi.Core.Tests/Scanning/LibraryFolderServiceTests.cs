using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Library;
using Nagi.Core.Lyrics;
using Nagi.Core.Metadata;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Scanning;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Scanning;

public class LibraryFolderServiceTests : LibraryTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dispose_DuringScanOrReplayGain_AllowsWorkerToReleaseItsGate(bool duringReplayGain)
    {
        var folder = new Folder { Path = @"C:\Music", Name = "Music" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
        }
        const string songPath = @"C:\Music\song.mp3";
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([(songPath, DateTime.UtcNow)], []));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var metadata = new TaskCompletionSource<SongFileMetadata>(TaskCreationOptions.RunContinuationsAsynchronously);
        var songMetadata = Normalized(new() { FilePath = songPath, Title = "Song", Artists = ["Artist"] });
        _settingsService.Set(PlaybackSettings.VolumeNormalization, duringReplayGain);
        _replayGainService.ScanLibraryAsync(Arg.Any<IProgress<ScanProgress>?>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, call.Arg<CancellationToken>());
        });
        _metadataService.ExtractMetadataAsync(songPath, folder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(_ =>
        {
            if (duringReplayGain) return Task.FromResult(songMetadata);
            started.TrySetResult();
            return metadata.Task;
        });

        var scan = _library.Folders.RescanFolderForMusicAsync(folder.Id);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _library.Dispose();
        metadata.SetResult(songMetadata);

        (await scan.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeFalse();
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Songs.CountAsync()).Should().Be(duringReplayGain ? 1 : 0);
    }

    [Fact]
    public async Task RefreshAllFoldersAsync_WhenReplacingAnActiveRefresh_RunsReplayGainOnceAfterAllFolders()
    {
        var firstFolder = new Folder { Path = @"C:\Music\A", Name = "A" };
        var secondFolder = new Folder { Path = @"C:\Music\B", Name = "B" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.AddRange(firstFolder, secondFolder);
            await context.SaveChangesAsync();
        }

        var firstPath = firstFolder.Path + @"\first.mp3";
        var secondPath = secondFolder.Path + @"\second.mp3";
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(true);
        _fileSystem.ListFolder(firstFolder.Path)
            .Returns(new FolderListing([(firstPath, DateTime.UtcNow)], []));
        _fileSystem.ListFolder(secondFolder.Path)
            .Returns(new FolderListing([(secondPath, DateTime.UtcNow)], []));

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacementStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstMetadata = new TaskCompletionSource<SongFileMetadata>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacementMetadata = new TaskCompletionSource<SongFileMetadata>(TaskCreationOptions.RunContinuationsAsynchronously);
        var extractionCount = 0;
        _metadataService.ExtractMetadataAsync(firstPath, firstFolder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(_ =>
        {
            if (Interlocked.Increment(ref extractionCount) == 1)
            {
                firstStarted.SetResult();
                return firstMetadata.Task;
            }
            replacementStarted.SetResult();
            return replacementMetadata.Task;
        });
        _metadataService.ExtractMetadataAsync(secondPath, secondFolder.Path, true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new() { FilePath = secondPath, Title = "Second" }));
        _settingsService.Set(PlaybackSettings.VolumeNormalization, true);
        var songCountsAtAnalysis = new List<int>();
        _replayGainService.ScanLibraryAsync(Arg.Any<IProgress<ScanProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await using var context = _dbHelper.ContextFactory.CreateDbContext();
                songCountsAtAnalysis.Add(await context.Songs.CountAsync());
            });

        var firstRefresh = _library.Folders.RefreshAllFoldersAsync();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var replacementRefresh = _library.Folders.RefreshAllFoldersAsync();
        firstMetadata.SetResult(Normalized(new() { FilePath = firstPath, Title = "First" }));
        (await firstRefresh.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeFalse();
        await replacementStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        replacementMetadata.SetResult(Normalized(new() { FilePath = firstPath, Title = "First" }));

        (await replacementRefresh.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        songCountsAtAnalysis.Should().Equal(2);
    }

    [Fact]
    public async Task RemoveFolderAsync_CleansEmptyBranchesAndPreservesOccupiedAncestors()
    {
        var removed = new Folder { Name = "Removed", Path = Local("Removed") };
        var root = new Folder { Name = "Music", Path = Local("Music") };
        var artist = new Folder { Name = "École", Path = Local("Music/École"), ParentFolder = root };
        var album = new Folder { Name = "Album", Path = Local("Music/École/Album"), ParentFolder = artist };
        var empty = new Folder { Name = "Empty", Path = Local("Music/Empty"), ParentFolder = root };
        var leaf = new Folder { Name = "Leaf", Path = Local("Music/Empty/Leaf"), ParentFolder = empty };
        var similarPrefix = new Folder { Name = "Écolerie", Path = Local("Music/Écolerie"), ParentFolder = root };
        var storedPath = OperatingSystem.IsWindows() ? Local("Music/école/Album") : album.Path;
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.AddRange(removed, album, leaf, similarPrefix);
            context.Songs.Add(new Song
            {
                Folder = root,
                FilePath = Path.Combine(storedPath, "song.mp3"),
                DirectoryPath = storedPath + Path.DirectorySeparatorChar
            });
            context.Albums.Add(new Album { Title = "Empty album" });
            context.Genres.Add(new Genre { Name = "Empty genre" });
            await context.SaveChangesAsync();
        }

        (await _library.Folders.RemoveFolderAsync(removed.Id)).Should().BeTrue();

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Folders.Select(f => f.Id).ToListAsync()).Should().BeEquivalentTo(new[] { root.Id, artist.Id, album.Id });
        (await assertContext.Albums.CountAsync()).Should().Be(0);
        (await assertContext.Genres.CountAsync()).Should().Be(0);
        (await assertContext.Songs.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoveFolderAsync_CleansLocalArtistImageAfterRemovingOrphan(bool imageLocked)
    {
        var folder = new Folder { Path = @"C:\Music" };
        var artist = new Artist { Name = "Orphan" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Artists.Add(artist);
            await context.SaveChangesAsync();
        }
        var imagePath = Path.Combine(_pathConfig.ArtistImageCachePath, $"{artist.Id}.local.jpg");
        var customPath = Path.Combine(_pathConfig.ArtistImageCachePath, $"{artist.Id}.custom.jpg");
        _fileSystem.DirectoryExists(_pathConfig.ArtistImageCachePath).Returns(true);
        _fileSystem.GetFiles(_pathConfig.ArtistImageCachePath, $"{artist.Id}.*").Returns([customPath, imagePath]);
        if (imageLocked)
            _fileSystem.When(fs => fs.DeleteFile(imagePath)).Do(_ => throw new IOException("File is locked"));

        (await _library.Folders.RemoveFolderAsync(folder.Id)).Should().BeTrue();

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Artists.CountAsync()).Should().Be(0);
        _fileSystem.Received(1).DeleteFile(imagePath);
        _fileSystem.DidNotReceive().DeleteFile(customPath);
    }

    [Fact]
    public async Task Rescan_AfterAnInterruptedImport_RestoresTheUnchangedSongsFolderChainOnce()
    {
        var root = new Folder { Name = "Music", Path = Local("Music") };
        var modified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var song = new Song
        {
            Folder = root,
            FilePath = Local("Music/Artist/Album/song.mp3"),
            DirectoryPath = Local("Music/Artist/Album"),
            FileModifiedDate = modified
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }
        _fileSystem.DirectoryExists(root.Path).Returns(true);
        _fileSystem.ListFolder(root.Path).Returns(new FolderListing([(song.FilePath, modified)], []));
        var changes = new List<LibraryChange>();
        _library.Notifier.Changed += (_, change) => changes.Add(change);

        (await _library.Folders.RescanFolderForMusicAsync(root.Id)).Should().BeTrue();
        await CheckTreeAsync();
        (await _library.Folders.RescanFolderForMusicAsync(root.Id)).Should().BeFalse();
        await CheckTreeAsync();
        changes.Should().Equal(new LibraryChange(LibraryChangeKind.FolderRescanned, root.Id));
        await _metadataService.DidNotReceiveWithAnyArgs().ExtractMetadataAsync(default!);

        async Task CheckTreeAsync()
        {
            var artist = (await BrowseAsync(root.Path)).Folders.Single();
            artist.Name.Should().Be("Artist");
            var album = (await BrowseAsync(artist.Path)).Folders.Single();
            album.Name.Should().Be("Album");
            (await BrowseAsync(album.Path)).Items.Single().Id.Should().Be(song.Id);
        }

        Task<DirectoryPage> BrowseAsync(string path) =>
            _libraryReader.GetDirectoryPageAsync(new SongScope.Directory(root.Id, path), null, SongSortOrder.TitleAsc, 1, 10);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("École")]
    [InlineData("école")]
    public async Task RescanFolderForMusicAsync_RepairsAlbumParentWithoutDuplicatingArtistFolder(string? storedArtist)
    {
        var root = new Folder { Name = "Music", Path = Local("Music") };
        var album = new Folder { Name = "Album", Path = Local("Music/École/Album"), ParentFolder = root };
        var filePath = Local("Music/École/Album/song.mp3");
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(album);
            if (storedArtist != null)
                context.Folders.Add(new Folder { Name = storedArtist, Path = Path.Combine(root.Path, storedArtist), ParentFolder = root });
            await context.SaveChangesAsync();
        }
        _fileSystem.DirectoryExists(root.Path).Returns(true);
        _fileSystem.ListFolder(root.Path)
            .Returns(new FolderListing([(filePath, DateTime.UtcNow)], []));
        _metadataService.ExtractMetadataAsync(filePath, root.Path, true, Arg.Any<MediaFileFinder?>()).Returns(Normalized(new()
        {
            FilePath = filePath,
            Title = "Song",
            Artists = ["Artist"],
            Album = "Album"
        }));

        await _library.Folders.RescanFolderForMusicAsync(root.Id);

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var artistPath = Path.Combine(root.Path, (OperatingSystem.IsWindows() ? storedArtist : null) ?? "École");
        var artistFolder = await assertContext.Folders.SingleAsync(f => f.Path == artistPath);
        artistFolder.ParentFolderId.Should().Be(root.Id);
        (await assertContext.Folders.FindAsync(album.Id))!.ParentFolderId.Should().Be(artistFolder.Id);
        var separateArtist = !OperatingSystem.IsWindows() && storedArtist == "école";
        (await assertContext.Folders.CountAsync()).Should().Be(separateArtist ? 4 : 3);
    }

    [Theory]
    [InlineData("Music/Vol. 1", "Vol. 1")]
    [InlineData("", null)]
    public async Task AddFolderAsync_WithValidNewPath_PreservesFolderName(string path, string? expectedName)
    {
        var folderPath = Local(path);
        var lastWriteTime = DateTime.UtcNow;
        _fileSystem.GetLastWriteTimeUtc(folderPath).Returns(lastWriteTime);

        var result = await _library.Folders.AddFolderAsync(folderPath);

        result.Should().NotBeNull();
        result!.Path.Should().Be(folderPath);
        result.Name.Should().Be(expectedName ?? folderPath);
        result.LastModifiedDate.Should().Be(lastWriteTime);

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Folders.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task AddFolderAsync_WithExistingPath_ReturnsExistingFolderWithoutAdding()
    {
        const string folderPath = "C:\\Music\\Pop";
        var existingFolder = new Folder { Path = folderPath, Name = "Pop" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(existingFolder);
            await context.SaveChangesAsync();
        }

        var result = await _library.Folders.AddFolderAsync(folderPath);

        result.Should().NotBeNull();
        result!.Id.Should().Be(existingFolder.Id);

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Folders.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData("Music/Pop/80s")]
    [InlineData("Music")]
    public async Task AddFolderAsync_OverlappingAnExistingRoot_ThrowsAndAddsNothing(string folderPath)
    {
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(new Folder { Path = Local("Music/Pop"), Name = "Pop" });
            await context.SaveChangesAsync();
        }

        var add = () => _library.Folders.AddFolderAsync(Local(folderPath));

        await add.Should().ThrowAsync<FolderOverlapsException>();
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Folders.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoveFolderAsync_WithExistingFolder_RemovesFolderAndAssociatedData(bool cachedFilesLocked)
    {
        var folder = new Folder { Path = Local("Music/Jazz"), Name = "Jazz" };
        var artist = new Artist { Name = "Jazz Artist" };
        var album = new Album { Title = "Jazz Album" };
        album.AlbumArtists.Add(new AlbumArtist { Artist = artist, Order = 0 });
        var song = new Song
        {
            FilePath = Local("Music/Jazz/track1.mp3"),
            Title = "Jazz Track",
            Folder = folder,
            Album = album,
            AlbumArtUriFromTrack = CoverPath("art1.jpg"),
            LrcFilePath = Local("cache/lrc/lyrics1.lrc")
        };
        song.SongArtists.Add(new SongArtist { Artist = artist, Order = 0 });
        album.SyncDenormalizedFields();
        song.SyncDenormalizedFields();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        _fileSystem.FileExists(CoverPath("art1.jpg")).Returns(true);
        _fileSystem.FileExists(Local("cache/lrc/lyrics1.lrc")).Returns(true);
        _pathConfig.LrcCachePath.Returns(Local("cache/lrc"));
        if (cachedFilesLocked)
            _fileSystem.When(fs => fs.DeleteFile(Arg.Any<string>())).Do(_ => throw new UnauthorizedAccessException("File is locked"));

        var result = await _library.Folders.RemoveFolderAsync(folder.Id);

        result.Should().BeTrue();

        await using (var assertContext = _dbHelper.ContextFactory.CreateDbContext())
        {
            (await assertContext.Folders.CountAsync()).Should().Be(0);
            (await assertContext.Songs.CountAsync()).Should().Be(0);
            (await assertContext.Albums.CountAsync()).Should().Be(0);
            (await assertContext.Artists.CountAsync()).Should().Be(0);
        }

        _fileSystem.Received(1).DeleteFile(CoverPath("art1.jpg"));
        _fileSystem.Received(1).DeleteFile(Local("cache/lrc/lyrics1.lrc"));
    }

    [Fact]
    public async Task Rescan_MatchesLongUnicodePathsAndKeepsSongsUnderUnlistedDirectoriesOnly()
    {
        var folder = new Folder { Path = Local("Music"), Name = "Music" };
        var segment = new string('歌', 150);
        var path = Path.Combine(folder.Path, segment, segment, segment, "Café.mp3");
        var modified = new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc).AddTicks(12345);
        var track = new Song { Folder = folder, FilePath = path, FileModifiedDate = modified };
        var hidden = new Song { Folder = folder, FilePath = Local("Music/Offline/song.mp3") };
        var deleted = new Song { Folder = folder, FilePath = Local("Music/Offline2/song.mp3") };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.AddRange(track, hidden, deleted);
            await context.SaveChangesAsync();
        }

        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing([(OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path, modified)],
            [Local(OperatingSystem.IsWindows() ? "Music/offline/" : "Music/Offline/")]));

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        await using var check = _dbHelper.ContextFactory.CreateDbContext();
        (await check.Songs.Select(song => song.Id).ToListAsync()).Should().BeEquivalentTo(new[] { track.Id, hidden.Id });
        await _metadataService.DidNotReceiveWithAnyArgs().ExtractMetadataAsync(default!);
    }

    [Fact]
    public async Task Rescan_UpdatingANonAsciiPathWithDifferentCaseRespectsNativeIdentity()
    {
        var folder = new Folder { Name = "Music", Path = Path.Combine(Path.GetTempPath(), "Music") };
        var song = new Song { Folder = folder, FilePath = Path.Combine(folder.Path, "Café.mp3"), PlayCount = 13 };
        var playlist = new Playlist { Name = "Test" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.PlaylistSongs.Add(new PlaylistSong { Song = song, Playlist = playlist, Order = 1 });
            await context.SaveChangesAsync();
        }

        var modified = DateTime.UtcNow;
        var metadata = Normalized(new SongFileMetadata
        {
            FilePath = Path.Combine(folder.Path, "CAFÉ.mp3"),
            FileModifiedDate = modified,
            Title = "Retagged",
            Artists = ["Artist"]
        });
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing([(metadata.FilePath, modified)], []));
        _metadataService.ExtractMetadataAsync(metadata.FilePath, folder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(metadata);

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        await using var check = _dbHelper.ContextFactory.CreateDbContext();
        var updated = await check.Songs.SingleAsync();
        updated.FilePath.Should().Be(metadata.FilePath);
        updated.Title.Should().Be(metadata.Title);
        if (!OperatingSystem.IsWindows())
        {
            updated.Id.Should().NotBe(song.Id);
            updated.PlayCount.Should().Be(0);
            return;
        }

        updated.Id.Should().Be(song.Id);
        updated.PlayCount.Should().Be(13);
        (await check.PlaylistSongs.SingleAsync()).SongId.Should().Be(updated.Id);
    }

    [Fact]
    public async Task RescanFolderForMusicAsync_WithMixedChanges_CorrectlyUpdatesLibrary()
    {
        var folder = new Folder { Id = Guid.NewGuid(), Path = "C:\\Music\\Scan", Name = "Scan" };
        var artist = new Artist { Id = Guid.NewGuid(), Name = "Artist" };
        var existingSongUnchanged = new Song
        {
            FilePath = "C:\\Music\\Scan\\unchanged.mp3",
            FileModifiedDate = new DateTime(2023, 1, 1),
            FolderId = folder.Id
        };
        existingSongUnchanged.SongArtists.Add(new SongArtist { ArtistId = artist.Id, Order = 0 });
        var existingSongToUpdate = new Song
        {
            FilePath = "C:\\Music\\Scan\\updated.mp3",
            FileModifiedDate = new DateTime(2023, 1, 1),
            FolderId = folder.Id
        };
        existingSongToUpdate.SongArtists.Add(new SongArtist { ArtistId = artist.Id, Order = 0 });
        var existingSongToDelete = new Song
        {
            FilePath = "C:\\Music\\Scan\\deleted.mp3",
            FileModifiedDate = new DateTime(2023, 1, 1),
            FolderId = folder.Id
        };
        existingSongToDelete.SongArtists.Add(new SongArtist { ArtistId = artist.Id, Order = 0 });
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Artists.Add(artist);
            context.Songs.AddRange(existingSongUnchanged, existingSongToUpdate, existingSongToDelete);
            await context.SaveChangesAsync();
        }

        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing([
            ("C:\\Music\\Scan\\unchanged.mp3", new DateTime(2023, 1, 1)),
            ("C:\\Music\\Scan\\updated.mp3",   new DateTime(2023, 2, 2)),
            ("C:\\Music\\Scan\\new.mp3",       new DateTime(2023, 3, 3)),
        ], []));

        _metadataService.ExtractMetadataAsync("C:\\Music\\Scan\\updated.mp3", Arg.Any<string?>(), true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new()
            { FilePath = "C:\\Music\\Scan\\updated.mp3", Title = "Updated Song", Artists = new List<string> { "Artist" } }));
        _metadataService.ExtractMetadataAsync("C:\\Music\\Scan\\new.mp3", Arg.Any<string?>(), true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new()
            { FilePath = "C:\\Music\\Scan\\new.mp3", Title = "New Song", Artists = new List<string> { "Artist" } }));

        var result = await _library.Folders.RescanFolderForMusicAsync(folder.Id);

        result.Should().BeTrue();

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var songs = await assertContext.Songs.ToListAsync();
        songs.Should().HaveCount(3);
        songs.Should().Contain(s => s.FilePath == "C:\\Music\\Scan\\unchanged.mp3");
        songs.Should().Contain(s => s.FilePath == "C:\\Music\\Scan\\updated.mp3" && s.Title == "Updated Song");
        songs.Should().Contain(s => s.FilePath == "C:\\Music\\Scan\\new.mp3" && s.Title == "New Song");
        songs.Should().NotContain(s => s.FilePath == "C:\\Music\\Scan\\deleted.mp3");
    }

    [Fact]
    public async Task Rescan_SmallBatchReusesUnicodeCreditsAndReplacesAFormerAlbumArtist()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var artist = new Artist { Name = "Björk" };
        var guest = new Artist { Name = "Guest" };
        var album = new Album { Title = "Félix" };
        album.AlbumArtists.Add(new AlbumArtist { Artist = artist, Order = 0 });
        album.AlbumArtists.Add(new AlbumArtist { Artist = guest, Order = 1 });
        var genre = new Genre { Name = "Électro" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.AddRange(folder, album, genre);
            await context.SaveChangesAsync();
        }

        var modified = DateTime.UtcNow;
        var metadata = Normalized(new SongFileMetadata
        {
            FilePath = @"C:\Music\new.flac",
            FileModifiedDate = modified,
            Title = "New",
            Artists = ["BJÖRK", "Singer"],
            AlbumArtists = ["BJÖRK", "Singer"],
            AlbumArtistSortNames = ["Artist, First", "Singer, Second"],
            Album = "FÉLIX",
            Genres = ["ÉLECTRO"]
        });
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing([(metadata.FilePath, modified)], []));
        _metadataService.ExtractMetadataAsync(metadata.FilePath, folder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(metadata);

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        await using var check = _dbHelper.ContextFactory.CreateDbContext();
        var track = await check.Songs.Include(s => s.Album).ThenInclude(a => a!.AlbumArtists)
            .Include(s => s.SongArtists).Include(s => s.Genres).AsSplitQuery().SingleAsync();
        track.AlbumId.Should().Be(album.Id);
        track.Genres.Single().Id.Should().Be(genre.Id);
        var singer = await check.Artists.SingleAsync(a => a.Name == "Singer");
        track.SongArtists.OrderBy(c => c.Order).Select(c => c.ArtistId).Should().Equal(artist.Id, singer.Id);
        track.Album!.AlbumArtists.OrderBy(c => c.Order).Select(c => c.ArtistId).Should().Equal(artist.Id, singer.Id);
        track.Album.AlbumArtists.Single(c => c.Order == 1).SortName.Should().Be(SortKeyHelper.Normalize("Singer, Second"));
    }

    [Fact]
    public async Task Rescan_AcrossInsertBatches_PreservesExistingPlaylistEntriesAndSharedArtistSortTags()
    {
        var modified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var original = new Song
        {
            Id = Guid.NewGuid(),
            Folder = folder,
            FilePath = @"C:\Music\original.flac",
            FileModifiedDate = modified,
            PlayCount = 13
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.PlaylistSongs.Add(new PlaylistSong { Song = original, Playlist = new Playlist { Name = "Test" }, Order = 1 });
            await context.SaveChangesAsync();
        }

        var paths = Enumerable.Range(0, SongImport.InsertBatchSize + 1)
            .Select(index => Path.Combine(folder.Path, $"{index}.flac")).ToArray();
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing(
            paths.Append(original.FilePath).Select(path => (path, modified)).ToList(), []));
        _metadataService.ExtractMetadataAsync(Arg.Any<string>(), folder.Path, true, Arg.Any<MediaFileFinder?>())
            .Returns(call => Normalized(new SongFileMetadata
            {
                FilePath = call.ArgAt<string>(0),
                FileModifiedDate = modified,
                Title = Path.GetFileNameWithoutExtension(call.ArgAt<string>(0)),
                Artists = ["The Band"],
                ArtistSortNames = call.ArgAt<string>(0) == paths[0] ? ["Band, The"] : [],
                Album = "Collection"
            }));

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        await using var check = _dbHelper.ContextFactory.CreateDbContext();
        var retained = await check.PlaylistSongs.Select(entry => entry.Song).SingleAsync();
        retained.Id.Should().Be(original.Id);
        retained.PlayCount.Should().Be(13);
        var album = await check.Albums.SingleAsync();
        var artist = await check.Artists.SingleAsync();
        var added = await check.Songs.Where(song => song.AlbumId == album.Id).ToListAsync();
        added.Should().HaveCount(paths.Length);
        added.Should().OnlyContain(song => song.PrimaryArtistSortName == artist.SortName);
        artist.SortName.Should().Be(SortKeyHelper.Normalize("Band, The"));
    }

    [Fact]
    public async Task RescanFolderForMusicAsync_PreservesCreditsLyricsTagsAndNullsAcrossNewSongs()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        context.Folders.Add(folder);
        await context.SaveChangesAsync();
        var modified = new DateTime(2026, 1, 5, 2, 3, 4, DateTimeKind.Utc).AddTicks(123);
        var first = Normalized(new SongFileMetadata
        {
            FilePath = @"C:\Music\first.flac",
            FileModifiedDate = modified,
            Title = "The Title",
            SortTitle = "Tagged title",
            Artists = ["The Band", "Guest"],
            ArtistSortNames = ["Band, The", null],
            Album = "Album",
            Genres = ["Folk", "Rock"],
            Duration = TimeSpan.FromSeconds(234.56),
            ReplayGainTrackGain = -3.25,
            Tags = new Dictionary<string, string> { ["SPECIAL"] = "A & B" },
            Comment = string.Empty,
            Copyright = "\uFEFFÉté 🎵",
            Lyrics = "First\n" + new string('月', 1024)
        });
        var second = Normalized(new SongFileMetadata
        {
            FilePath = @"C:\Music\second.mp3",
            FileModifiedDate = modified,
            Title = "Second",
            Artists = ["Guest"]
        });
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing([(first.FilePath, modified), (second.FilePath, modified)], []));
        foreach (var metadata in new[] { first, second })
            _metadataService.ExtractMetadataAsync(metadata.FilePath, folder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(metadata);

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        var tracks = await context.Songs.Include(s => s.SongArtists).ThenInclude(sa => sa.Artist)
            .Include(s => s.Genres).Include(s => s.EmbeddedLyrics).Include(s => s.Album).AsSplitQuery()
            .OrderBy(s => s.FilePath).ToListAsync();
        tracks.Should().HaveCount(2);
        tracks[0].GetCreditedArtists().Select(a => a.Name).Should().Equal(first.Artists);
        tracks[0].PrimaryArtistSortName.Should().Be(SortKeyHelper.Normalize("Band, The"));
        tracks[0].SortTitle.Should().Be(SortKeyHelper.Normalize(first.SortTitle!));
        tracks[0].Album!.Title.Should().Be(first.Album);
        tracks[0].Genres.Select(g => g.Name).Should().BeEquivalentTo(first.Genres);
        tracks[0].EmbeddedLyrics!.Text.Should().Be(first.Lyrics);
        tracks[0].FileModifiedDate.Should().Be(modified);
        (await context.Songs.AnyAsync(s => s.Id == tracks[0].Id && s.FileModifiedDate == modified)).Should().BeTrue();
        tracks[0].Comment.Should().BeEmpty();
        tracks[0].Copyright.Should().Be(first.Copyright);
        tracks[0].Duration.Should().Be(first.Duration);
        tracks[0].ReplayGainTrackGain.Should().Be(first.ReplayGainTrackGain);
        SongTags.Parse(tracks[0].Tags).Should().BeEquivalentTo(first.Tags);
        tracks[1].ArtistName.Should().Be("Guest");
        tracks[1].Genres.Should().BeEmpty();
        tracks[1].EmbeddedLyrics.Should().BeNull();
        tracks[1].ReplayGainTrackGain.Should().BeNull();
        tracks[1].Comment.Should().BeNull();
        tracks[1].Tags.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refresh_WhenTheDriveDisconnectsDuringTheScan_KeepsMissingSongs(bool forced)
    {
        var (_, songs) = await _dbHelper.SeedPlaylistAsync(1);
        var song = songs.Single();
        var online = true;
        _fileSystem.DirectoryExists(song.DirectoryPath).Returns(_ => online);
        _fileSystem.ListFolder(song.DirectoryPath).Returns(_ =>
        {
            online = false;
            return new FolderListing([], []);
        });

        if (forced)
        {
            var scan = () => _library.Folders.ForceRescanMetadataAsync();
            await scan.Should().ThrowAsync<DirectoryNotFoundException>();
        }
        else
            (await _library.Folders.RefreshFolderInBackgroundAsync(song.FolderId)).Should().BeFalse();

        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.PlaylistSongs.SingleAsync()).SongId.Should().Be(song.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rescan_OnlySuccessfulAdditionsAllowMassRemoval(bool additionsReadable)
    {
        var folder = new Folder { Path = @"C:\Music", Name = "Music" };
        var songs = Enumerable.Range(1, 66).Select(i => new Song
        {
            Folder = folder,
            FilePath = $@"C:\Music\{i}.mp3",
            DirectoryPath = folder.Path
        }).ToList();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        var updated = songs.Take(6).Select(s => s.FilePath).ToList();
        var added = Enumerable.Range(1, 6).Select(i => $@"C:\Music\new{i}.mp3").ToList();
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing(
            updated.Concat(added).Select(path => (path, DateTime.UtcNow)).ToList(), []));
        _metadataService.ExtractMetadataAsync(Arg.Any<string>(), folder.Path, true, Arg.Any<MediaFileFinder?>())
            .Returns(call =>
            {
                var path = call.ArgAt<string>(0);
                return !additionsReadable && added.Contains(path)
                    ? new SongFileMetadata { FilePath = path, Failure = ExtractionFailure.AccessDenied }
                    : Normalized(new() { FilePath = path, Title = "Updated" });
            });

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        await using var after = _dbHelper.ContextFactory.CreateDbContext();
        var expected = additionsReadable ? updated.Concat(added) : songs.Select(s => s.FilePath);
        (await after.Songs.Select(s => s.FilePath).ToListAsync()).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task RescanFolderForMusicAsync_KeepsTheSongsUnderADirectoryThatCouldNotBeListed()
    {
        var folder = new Folder { Id = Guid.NewGuid(), Path = Local("Music/Scan"), Name = "Scan" };
        var paths = new[] { Local("Music/Scan/kept.mp3"), Local("Music/Scan/deleted.mp3"), Local("Music/Scan/Disc/Bonus/song.mp3") };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.AddRange(paths.Select(path =>
                new Song { FilePath = path, FileModifiedDate = new DateTime(2023, 1, 1), FolderId = folder.Id }));
            await context.SaveChangesAsync();
        }

        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([(Local("Music/Scan/kept.mp3"), new DateTime(2023, 1, 1))], [Local("Music/Scan/Disc")]));

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Songs.Select(s => s.FilePath).ToListAsync())
            .Should().BeEquivalentTo(paths.Where(path => path != Local("Music/Scan/deleted.mp3")));
    }

    [Fact]
    public async Task RescanFolderForMusicAsync_WhenFolderPathNoLongerExists_RemovesFolderFromLibrary()
    {
        var folder = new Folder { Id = Guid.NewGuid(), Path = "C:\\Music\\DeletedFolder", Name = "Deleted" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
        }

        _fileSystem.DirectoryExists(folder.Path).Returns(false);

        var result = await _library.Folders.RescanFolderForMusicAsync(folder.Id);

        result.Should().BeTrue();
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Folders.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("background")]
    [InlineData("all")]
    public async Task Refresh_WhenFolderPathIsMissing_KeepsTheFolderAndItsSongs(string scan)
    {
        var folder = new Folder { Id = Guid.NewGuid(), Path = "Z:\\Offline", Name = "Offline" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(new Song { FilePath = "Z:\\Offline\\song.mp3", FolderId = folder.Id });
            await context.SaveChangesAsync();
        }
        _fileSystem.DirectoryExists(folder.Path).Returns(false);

        var changed = scan switch
        {
            "manual" => await _library.Folders.RescanFolderForMusicAsync(folder.Id),
            "background" => await _library.Folders.RefreshFolderInBackgroundAsync(folder.Id),
            _ => await _library.Folders.RefreshAllFoldersAsync()
        };

        changed.Should().BeFalse();
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Folders.CountAsync()).Should().Be(1);
        (await assertContext.Songs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task RescanFolderForMusicAsync_GivesUnchangedSongsTheLyricsAndCoverFilesAddedBesideThem()
    {
        var lastWriteTime = DateTime.UtcNow;
        var folder = new Folder { Id = Guid.NewGuid(), Path = Local("Music/Scan"), Name = "Scan" };
        var song = new Song
        {
            Id = Guid.NewGuid(),
            FilePath = Local("Music/Scan/song.mp3"),
            FolderId = folder.Id,
            FileModifiedDate = lastWriteTime
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        var lyricsPath = Local("Music/Scan/song.txt");
        var coverPath = Local("Music/Scan/cover.jpg");
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([(song.FilePath, lastWriteTime), (lyricsPath, lastWriteTime), (coverPath, lastWriteTime)], []));
        _fileSystem.ReadAllBytesAsync(coverPath).Returns(new byte[] { 1, 2, 3 });
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>())
            .Returns((CoverPath("cover.jpg"), "light", "dark"));
        _fileSystem.FileExists(CoverPath("cover.jpg")).Returns(true);

        var result = await _library.Folders.RescanFolderForMusicAsync(folder.Id);

        result.Should().BeTrue();
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var updatedSong = await assertContext.Songs.FindAsync(song.Id);
        updatedSong.Should().NotBeNull();
        updatedSong!.LrcFilePath.Should().Be(lyricsPath);
        updatedSong.AlbumArtUriFromTrack.Should().Be(CoverPath("cover.jpg"));
        _fileSystem.DidNotReceive().GetFiles(Arg.Any<string>(), Arg.Any<string>());
        await _metadataService.DidNotReceive().ExtractMetadataAsync(Arg.Any<string>(), Arg.Any<string?>(), true, Arg.Any<MediaFileFinder?>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rescan_AppliesSharedArtAndSidecarsAtomicallyAndKeepsConcurrentEdits(bool failCoverWrite)
    {
        var cacheRoot = Local("cache/lyrics");
        var sidecar = Local("Music/one.lrc");
        var image = Local("Music/cover.jpg");
        var custom = Local("cache/custom.jpg");
        var modified = DateTime.UtcNow;
        var folder = new Folder { Path = Local("Music"), Name = "Music" };
        var first = new Song { Folder = folder, FilePath = Local("Music/one.mp3"), FileModifiedDate = modified };
        var second = new Song { Folder = folder, FilePath = Local("Music/two.mp3"), FileModifiedDate = modified };
        var cached = new LrcCache(cacheRoot, first.FilePath).CachedPath("Artist", "Album", "One");
        first.LrcFilePath = cached;
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.AddRange(first, second);
            await context.SaveChangesAsync();
            if (failCoverWrite)
                await context.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER FailCover BEFORE UPDATE OF AlbumArtUriFromTrack ON Songs
                    WHEN NEW.AlbumArtUriFromTrack = 'folder.jpg'
                    BEGIN SELECT RAISE(ABORT, 'disk full'); END;
                    """);
        }
        _pathConfig.LrcCachePath.Returns(cacheRoot);
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.FileExists(cached).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing(
            [(first.FilePath, modified), (second.FilePath, modified), (sidecar, modified), (image, modified)], []));
        _fileSystem.ReadAllBytesAsync(image).Returns(new byte[] { 1, 2 });
        _imageProcessor.SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>()).Returns(_ =>
        {
            using var context = _dbHelper.ContextFactory.CreateDbContext();
            context.Songs.Find(first.Id)!.AlbumArtUriFromTrack = custom;
            context.SaveChanges();
            return ("folder.jpg", "light", "dark");
        });

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().Be(!failCoverWrite);

        await using var check = _dbHelper.ContextFactory.CreateDbContext();
        var one = await check.Songs.SingleAsync(s => s.Id == first.Id);
        var two = await check.Songs.SingleAsync(s => s.Id == second.Id);
        one.AlbumArtUriFromTrack.Should().Be(custom);
        one.LightSwatchId.Should().BeNull();
        one.LrcFilePath.Should().Be(failCoverWrite ? cached : sidecar);
        two.AlbumArtUriFromTrack.Should().Be(failCoverWrite ? null : "folder.jpg");
        two.DarkSwatchId.Should().Be(failCoverWrite ? null : "dark");
        _fileSystem.Received(failCoverWrite ? 0 : 1).DeleteFile(cached);
        await _imageProcessor.Received(1).SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>());
    }

    [Theory]
    [InlineData("song", "ttml")]
    [InlineData("song.override", "lrc")]
    public async Task RescanFolderForMusicAsync_RereadsAnUnchangedSongWhoseLyricsFileWasDeleted(string name, string extension)
    {
        var lastWriteTime = DateTime.UtcNow;
        var folder = new Folder { Id = Guid.NewGuid(), Path = Local("Music/Scan"), Name = "Scan" };
        var songPath = Path.Combine(folder.Path, $"{name}.mp3");
        var song = new Song
        {
            Id = Guid.NewGuid(),
            FilePath = songPath,
            FolderId = folder.Id,
            FileModifiedDate = lastWriteTime,
            LrcFilePath = Path.Combine(folder.Path, $"{name}.{extension}")
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([(songPath, lastWriteTime)], []));
        _pathConfig.LrcCachePath.Returns(Local("cache/lrc"));
        var embeddedLyricsPath = Local("cache/lrc/embedded.lrc");
        _metadataService.ExtractMetadataAsync(songPath, folder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(Normalized(new()
        {
            FilePath = songPath,
            FileModifiedDate = lastWriteTime,
            Title = "Song",
            Artists = ["Artist"],
            AlbumArtists = ["Artist"],
            LrcFilePath = embeddedLyricsPath
        }));

        await _library.Folders.RescanFolderForMusicAsync(folder.Id);

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Songs.SingleAsync()).LrcFilePath.Should().Be(embeddedLyricsPath);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RescanFolderForMusicAsync_SidecarAddedBesideAnUnchangedSongReplacesCachedLyricsButNotTheUsersEdit(
        bool isOverride, bool editSavedDuringScan)
    {
        var cacheRoot = Local("cache/lrc");
        var lastWriteTime = DateTime.UtcNow;
        var folder = new Folder { Id = Guid.NewGuid(), Path = Local("Music/Scan"), Name = "Scan" };
        var songPath = Local("Music/Scan/song.mp3");
        var overridePath = new LrcCache(cacheRoot, songPath).OverridePath;
        var lrcPath = isOverride ? overridePath : new LrcCache(cacheRoot, songPath).CachedPath("Artist", "Album", "Song");
        var song = new Song
        {
            Id = Guid.NewGuid(),
            FilePath = songPath,
            FolderId = folder.Id,
            FileModifiedDate = lastWriteTime,
            LrcFilePath = lrcPath
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        var sidecarPath = Local("Music/Scan/song.ttml");
        var files = new List<(string, DateTime)> { (songPath, lastWriteTime), (sidecarPath, lastWriteTime) };
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing(files, []));
        _pathConfig.LrcCachePath.Returns(cacheRoot);
        if (editSavedDuringScan)
        {
            var newTrack = Local("Music/Scan/new.mp3");
            files.Add((newTrack, lastWriteTime));
            _metadataService.ExtractMetadataAsync(newTrack, folder.Path, true, Arg.Any<MediaFileFinder?>())
                .Returns(_ =>
                {
                    using var context = _dbHelper.ContextFactory.CreateDbContext();
                    context.Songs.Find(song.Id)!.LrcFilePath = overridePath;
                    context.SaveChanges();
                    return Normalized(new() { FilePath = newTrack, Title = "New Song", Artists = ["Artist"] });
                });
        }
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);

        await _library.Folders.RescanFolderForMusicAsync(folder.Id);

        var keepsEdit = isOverride || editSavedDuringScan;
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Songs.FindAsync(song.Id))!.LrcFilePath.Should().Be(keepsEdit ? overridePath : sidecarPath);
        _fileSystem.Received(keepsEdit ? 0 : 1).DeleteFile(lrcPath);
        _fileSystem.DidNotReceive().DeleteFile(overridePath);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task RescanFolderForMusicAsync_ChangedSongDeletesCachedLyricsItStopsUsingButNotTheUsersEdit(
        bool isOverride, bool readsThePathInOtherCase, bool deleted)
    {
        var cacheRoot = Path.Combine(Path.GetTempPath(), "lrc");
        _pathConfig.LrcCachePath.Returns(cacheRoot);
        var folder = new Folder { Id = Guid.NewGuid(), Path = Path.Combine(Path.GetTempPath(), "Scan"), Name = "Scan" };
        var songPath = Path.Combine(folder.Path, "song.mp3");
        var lrcPath = isOverride
            ? new LrcCache(cacheRoot, songPath).OverridePath
            : new LrcCache(cacheRoot, songPath).CachedPath("Artist", "Album", "Song");
        var song = new Song
        {
            Id = Guid.NewGuid(),
            FilePath = songPath,
            FolderId = folder.Id,
            FileModifiedDate = DateTime.UtcNow.AddDays(-1),
            LrcFilePath = lrcPath
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        var lastWriteTime = DateTime.UtcNow;
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([(songPath, lastWriteTime)], []));
        _fileSystem.FileExists(lrcPath).Returns(true);
        _metadataService.ExtractMetadataAsync(songPath, folder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(Normalized(new()
        {
            FilePath = songPath,
            FileModifiedDate = lastWriteTime,
            Title = "Song",
            Artists = ["Artist"],
            AlbumArtists = ["Artist"],
            LrcFilePath = readsThePathInOtherCase ? lrcPath.ToLowerInvariant() : null
        }));

        await _library.Folders.RescanFolderForMusicAsync(folder.Id);

        var replaced = deleted || readsThePathInOtherCase && !OperatingSystem.IsWindows();
        _fileSystem.Received(replaced ? 1 : 0).DeleteFile(lrcPath);
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Songs.SingleAsync()).LrcFilePath.Should()
            .Be(isOverride ? lrcPath : readsThePathInOtherCase ? lrcPath.ToLowerInvariant() : null);
    }

    [Fact]
    public async Task DeduplicateLibraryAsync_NormalizesThePathOfASingleSong()
    {
        var folder = new Folder { Name = "Music", Path = Local("Music") };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var directory = OperatingSystem.IsWindows() ? char.ToLowerInvariant(folder.Path[0]) + folder.Path[1..] : folder.Path + "/";
            context.Songs.Add(new Song
            {
                Folder = folder,
                FilePath = directory + Path.DirectorySeparatorChar + "song.mp3",
                DirectoryPath = directory
            });
            await context.SaveChangesAsync();
        }

        await _library.Folders.DeduplicateLibraryAsync();

        await using var db = _dbHelper.ContextFactory.CreateDbContext();
        var song = await db.Songs.SingleAsync();
        song.FilePath.Should().Be(Local("Music/song.mp3"));
        song.DirectoryPath.Should().Be(folder.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeduplicateLibraryAsync_PreservesUserDataAndRollsBackFailedMerges(bool failDuringSongMerge)
    {
        var alias = OperatingSystem.IsWindows() ? @"Z:\Music" : "/mnt/music";
        var canonical = OperatingSystem.IsWindows() ? @"\\server\share\Music" : "/srv/share/Music";
        var aliasRoot = new Folder { Path = alias, Name = "Music", LastModifiedDate = DateTime.UtcNow.AddDays(-2) };
        var root = new Folder { Path = canonical, Name = "Music", LastModifiedDate = DateTime.UtcNow };
        var aliasChild = new Folder { Path = Path.Combine(alias, "Album"), Name = "Album", ParentFolder = aliasRoot, LastModifiedDate = aliasRoot.LastModifiedDate };
        var child = new Folder { Path = Path.Combine(canonical, "Album"), Name = "Album", ParentFolder = root, LastModifiedDate = root.LastModifiedDate };
        var first = new Song
        {
            FilePath = Path.Combine(aliasChild.Path, "song.mp3"),
            DirectoryPath = aliasChild.Path,
            Folder = aliasChild,
            PlayCount = 5,
            SkipCount = 2,
            TotalListenTimeTicks = 100,
            DateAddedToLibrary = DateTime.UtcNow.AddDays(-10)
        };
        var second = new Song
        {
            FilePath = Path.Combine(child.Path, "song.mp3"),
            DirectoryPath = child.Path,
            Folder = child,
            PlayCount = 3,
            SkipCount = 1,
            TotalListenTimeTicks = 50,
            IsLoved = true,
            Rating = 4,
            LastPlayedDate = DateTime.UtcNow
        };
        var shared = new Playlist { Name = "Shared" };
        var duplicateOnly = new Playlist { Name = "Duplicate only" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(first, second);
            context.ListenHistory.AddRange(new ListenHistory { Song = first },
                new ListenHistory { Song = second, ContextType = PlaybackContextType.Folder, ContextId = child.Id });
            context.PlaylistSongs.AddRange(
                new PlaylistSong { Playlist = shared, Song = first, Order = 5 },
                new PlaylistSong { Playlist = shared, Song = second, Order = 2 },
                new PlaylistSong { Playlist = duplicateOnly, Song = second, Order = 7 });
            await context.SaveChangesAsync();
        }
        _fileSystem.NormalizePath(Arg.Any<string>()).Returns(call =>
        {
            var path = call.Arg<string>();
            if (failDuringSongMerge && path.EndsWith(".mp3", StringComparison.Ordinal)) throw new IOException("Normalization failed");
            return path.Replace(alias, canonical, StringComparison.OrdinalIgnoreCase);
        });
        var notifications = 0;
        _library.Notifier.Changed += (_, _) => notifications++;

        if (failDuringSongMerge)
        {
            Func<Task> merge = () => _library.Folders.DeduplicateLibraryAsync();
            await merge.Should().ThrowAsync<IOException>();
            await using var context = _dbHelper.ContextFactory.CreateDbContext();
            (await context.Folders.CountAsync()).Should().Be(4);
            (await context.Songs.CountAsync()).Should().Be(2);
            (await context.PlaylistSongs.CountAsync()).Should().Be(3);
            (await context.Songs.FindAsync(second.Id))!.FolderId.Should().Be(child.Id);
            notifications.Should().Be(0);
            failDuringSongMerge = false;
        }

        (await _library.Folders.DeduplicateLibraryAsync()).Should().Be(3);
        (await _library.Folders.DeduplicateLibraryAsync()).Should().Be(0);
        notifications.Should().Be(1);
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var survivor = await assertContext.Songs.SingleAsync();
        survivor.Id.Should().Be(first.Id);
        survivor.FilePath.Should().Be(second.FilePath);
        survivor.DirectoryPath.Should().Be(child.Path);
        survivor.FolderId.Should().Be(aliasChild.Id);
        survivor.PlayCount.Should().Be(8);
        survivor.SkipCount.Should().Be(3);
        survivor.TotalListenTimeTicks.Should().Be(150);
        survivor.IsLoved.Should().BeTrue();
        survivor.Rating.Should().Be(4);
        survivor.DateAddedToLibrary.Should().Be(first.DateAddedToLibrary);
        survivor.LastPlayedDate.Should().Be(second.LastPlayedDate);
        (await assertContext.Folders.CountAsync()).Should().Be(2);
        (await assertContext.Folders.FindAsync(aliasChild.Id))!.ParentFolderId.Should().Be(aliasRoot.Id);
        (await assertContext.ListenHistory.Select(history => history.SongId).ToListAsync()).Should().Equal(first.Id, first.Id);
        (await assertContext.ListenHistory.SingleAsync(history => history.ContextType == PlaybackContextType.Folder))
            .ContextId.Should().Be(aliasChild.Id);
        var entries = await assertContext.PlaylistSongs.ToListAsync();
        entries.Should().HaveCount(2).And.OnlyContain(entry => entry.SongId == first.Id);
        entries.Single(entry => entry.PlaylistId == shared.Id).Order.Should().Be(2);
        entries.Single(entry => entry.PlaylistId == duplicateOnly.Id).Order.Should().Be(7);
    }

    [Theory]
    [InlineData("Users/Music/song.lrc")]
    [InlineData("cache/lrc-backup/song.lrc")]
    [InlineData("cache/lrc/../song.lrc")]
    [InlineData("cache/lrc/track.override.lrc")]
    public async Task RemoveFolderAsync_PreservesSidecarsAndEditedLyrics(string relativePath)
    {
        _pathConfig.LrcCachePath.Returns(Local("cache/lrc"));
        var userLrcPath = Local(relativePath);
        _fileSystem.FileExists(userLrcPath).Returns(true);

        var folder = new Folder { Name = "F", Path = Local("Music") };
        var song = new Song { Title = "S", Folder = folder, FilePath = Local("Music/s.mp3"), LrcFilePath = userLrcPath };
        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Folders.Add(folder);
            ctx.Songs.Add(song);
            await ctx.SaveChangesAsync();
        }

        (await _library.Folders.RemoveFolderAsync(folder.Id)).Should().BeTrue();

        _fileSystem.DidNotReceive().DeleteFile(userLrcPath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovingLibrarySongs_PreservesSharedAndExternalCoverArt(bool removeFolder)
    {
        var folder = new Folder { Path = Local("Music"), Name = "Music" };
        var otherFolder = new Folder { Path = Local("Other"), Name = "Other" };
        var sharedSongArt = CoverPath("shared-song.jpg");
        var sharedAlbumArt = CoverPath("shared-album.jpg");
        var orphanArt = CoverPath("orphan.jpg");
        var externalArt = Local("Music/cover.jpg");
        var nestedArt = CoverPath(Path.Combine("linked", "other.jpg"));
        var remainingAlbum = new Album { Title = "Remaining", CoverArtUri = sharedAlbumArt };
        var removedAlbum = new Album { Title = "Removed", CoverArtUri = orphanArt };

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            foreach (var art in new[] { sharedSongArt, sharedAlbumArt, orphanArt, externalArt, nestedArt })
                context.Songs.Add(new Song
                {
                    Folder = folder,
                    FilePath = Path.Combine(folder.Path, Path.GetFileName(art) + ".mp3"),
                    DirectoryPath = folder.Path,
                    AlbumArtUriFromTrack = art,
                    Album = removedAlbum
                });
            context.Songs.Add(new Song
            {
                Folder = otherFolder,
                FilePath = Local("Other/remaining.mp3"),
                DirectoryPath = otherFolder.Path,
                Album = remainingAlbum,
                AlbumArtUriFromTrack = sharedSongArt
            });
            await context.SaveChangesAsync();
        }
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([], []));

        var changed = removeFolder
            ? await _library.Folders.RemoveFolderAsync(folder.Id)
            : await _library.Folders.RescanFolderForMusicAsync(folder.Id);

        changed.Should().BeTrue();
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Songs.CountAsync()).Should().Be(1);
        _fileSystem.Received(1).DeleteFile(orphanArt);
        _fileSystem.DidNotReceive().DeleteFile(sharedSongArt);
        _fileSystem.DidNotReceive().DeleteFile(sharedAlbumArt);
        _fileSystem.DidNotReceive().DeleteFile(externalArt);
        _fileSystem.DidNotReceive().DeleteFile(nestedArt);
    }

    [Fact]
    public async Task Rescan_GivesTracksWithoutArtTheirAlbumCoverExceptInUnknownAlbum()
    {
        var timestamp = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var albumCover = CoverPath("hash.aaaaaa.bbbbbb.fetched.jpg");
        var manualCover = CoverPath("manual.jpg");
        var folder = new Folder { Path = Local("Music"), Name = "Music" };
        var album = new Album { Title = "Album", CoverArtUri = albumCover };
        var manual = new Album { Title = "Manual", CoverArtUri = manualCover };
        var unknownAlbum = new Album { Title = Album.UnknownAlbumName, CoverArtUri = albumCover };
        Song Track(string name, Album trackAlbum, string? art = null) => new()
        {
            Folder = folder,
            FilePath = Local($"Music/{name}.mp3"),
            DirectoryPath = folder.Path,
            FileModifiedDate = timestamp,
            Album = trackAlbum,
            AlbumArtUriFromTrack = art,
            LightSwatchId = art is null ? null : "aaaaaa",
            DarkSwatchId = art is null ? null : "bbbbbb"
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var outside = Track("outside", album);
            outside.Folder = new Folder { Path = Local("Other"), Name = "Other" };
            outside.FilePath = Local("Other/outside.mp3");
            outside.DirectoryPath = outside.Folder.Path;
            context.Songs.AddRange(Track("with-art", album, albumCover), Track("without-art", album),
                Track("unknown", unknownAlbum), Track("manual", manual), outside);
            await context.SaveChangesAsync();
        }
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.FileExists(albumCover).Returns(true);
        _fileSystem.FileExists(manualCover).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing([
            (Local("Music/with-art.mp3"), timestamp), (Local("Music/without-art.mp3"), timestamp),
            (Local("Music/unknown.mp3"), timestamp), (Local("Music/manual.mp3"), timestamp)
        ], []));

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var songs = await assertContext.Songs.ToDictionaryAsync(s => Path.GetFileNameWithoutExtension(s.FilePath));
        songs["without-art"].AlbumArtUriFromTrack.Should().Be(albumCover);
        songs["without-art"].LightSwatchId.Should().Be("aaaaaa");
        songs["without-art"].DarkSwatchId.Should().Be("bbbbbb");
        songs["manual"].AlbumArtUriFromTrack.Should().Be(manualCover);
        songs["manual"].LightSwatchId.Should().BeNull();
        songs["manual"].DarkSwatchId.Should().BeNull();
        songs["outside"].AlbumArtUriFromTrack.Should().BeNull();
        songs["unknown"].AlbumArtUriFromTrack.Should().BeNull();
        await _imageProcessor.DidNotReceive().SaveCoverArtAndExtractColorsAsync(Arg.Any<byte[]>());
    }

    [Fact]
    public async Task Rescan_KeepsAlbumCoversInStepWithTheirTracks()
    {
        var timestamp = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        const string oldCover = @"C:\cache\albumart\old.jpg";
        const string newCover = @"C:\cache\albumart\new.jpg";
        var folder = new Folder { Path = @"C:\Music", Name = "Music" };
        var artist = new Artist { Name = "Artist" };
        var albums = new Dictionary<string, Album>();
        Song Track(string albumTitle, int trackNumber, string? albumCover = oldCover, string? art = oldCover)
        {
            if (!albums.TryGetValue(albumTitle, out var album))
            {
                album = new Album { Title = albumTitle, CoverArtUri = albumCover };
                album.AlbumArtists.Add(new AlbumArtist { Artist = artist, Order = 0 });
                albums.Add(albumTitle, album);
            }
            var song = new Song
            {
                Folder = folder,
                FilePath = $@"C:\Music\{albumTitle}{trackNumber}.mp3",
                DirectoryPath = folder.Path,
                FileModifiedDate = timestamp,
                Album = album,
                TrackNumber = trackNumber,
                AlbumArtUriFromTrack = art
            };
            song.SongArtists.Add(new SongArtist { Artist = artist, Order = 0 });
            return song;
        }
        var retagged = new[] { Track("Retagged", 1), Track("Retagged", 2) };
        var bonus = new[] { Track("Bonus", 1), Track("Bonus", 2) };
        var online = new[] { Track("Online", 1), Track("Online", 2) };
        var uncovered = Track("Uncovered", 1, albumCover: null, art: newCover);
        var changed = retagged.Append(bonus[1]).Concat(online).ToArray();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(retagged.Concat(bonus).Concat(online).Append(uncovered));
            await context.SaveChangesAsync();
        }
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing(retagged.Concat(bonus).Concat(online).Append(uncovered)
                .Select(s => (s.FilePath, changed.Contains(s) ? timestamp.AddDays(1) : timestamp)).ToArray(), []));
        foreach (var song in changed)
            _metadataService.ExtractMetadataAsync(song.FilePath, folder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(Normalized(new()
            {
                FilePath = song.FilePath,
                FileModifiedDate = timestamp.AddDays(1),
                Title = song.FilePath,
                Album = song.Album!.Title,
                TrackNumber = song.TrackNumber,
                Artists = ["Artist"],
                AlbumArtists = ["Artist"],
                CoverArtUri = online.Contains(song) ? null : newCover
            }));

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var covers = await assertContext.Albums.ToDictionaryAsync(a => a.Title, a => a.CoverArtUri);
        covers["Retagged"].Should().Be(newCover);
        covers["Bonus"].Should().Be(oldCover, because: "another track still uses the album's cover");
        covers["Online"].Should().Be(oldCover, because: "re-reading tracks without art doesn't make the cover stale");
        covers["Uncovered"].Should().Be(newCover);
        (await assertContext.Songs.Where(s => s.Album!.Title == "Online").Select(s => s.AlbumArtUriFromTrack).ToListAsync())
            .Should().AllBe(oldCover);
    }

    [Fact]
    public async Task Rescan_RebuildsCoversWhoseCachedImageIsMissing()
    {
        var timestamp = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var embeddedCover = CoverPath("embedded.jpg");
        var onlineCover = CoverPath("online.jpg");
        var splitCover = CoverPath("split.jpg");
        var folder = new Folder { Path = Local("Music"), Name = "Music" };
        var otherFolder = new Folder { Path = Local("Other"), Name = "Other" };
        var artist = new Artist { Name = "Artist" };
        Song Track(string title, string cover)
        {
            var album = new Album { Title = title, CoverArtUri = cover, CoverArtLastCheckedUtc = timestamp };
            album.AlbumArtists.Add(new AlbumArtist { Artist = artist, Order = 0 });
            var song = new Song
            {
                Folder = folder,
                FilePath = Local($"Music/{title}.mp3"),
                DirectoryPath = folder.Path,
                FileModifiedDate = timestamp,
                Album = album,
                AlbumArtUriFromTrack = cover
            };
            song.SongArtists.Add(new SongArtist { Artist = artist, Order = 0 });
            return song;
        }
        SongFileMetadata Metadata(string title, string? cover) => new()
        {
            FilePath = Local($"Music/{title}.mp3"),
            FileModifiedDate = timestamp,
            Title = title,
            Album = title,
            Artists = ["Artist"],
            AlbumArtists = ["Artist"],
            CoverArtUri = cover
        };
        var split = Track("Split", splitCover);
        var otherFolderTrack = new Song
        {
            Folder = otherFolder,
            FilePath = Local("Other/SplitOther.mp3"),
            DirectoryPath = otherFolder.Path,
            FileModifiedDate = timestamp,
            Album = split.Album,
            AlbumArtUriFromTrack = splitCover
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(Track("Embedded", embeddedCover), Track("Online", onlineCover), split, otherFolderTrack);
            await context.SaveChangesAsync();
        }
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing([
            (Local("Music/Embedded.mp3"), timestamp), (Local("Music/Online.mp3"), timestamp), (Local("Music/Split.mp3"), timestamp)
        ], []));
        _metadataService.ExtractMetadataAsync(Local("Music/Split.mp3"), folder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(Metadata("Split", null));
        var embeddedCoverRecreated = false;
        _fileSystem.FileExists(embeddedCover).Returns(_ => embeddedCoverRecreated);
        _metadataService.ExtractMetadataAsync(Local("Music/Embedded.mp3"), folder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(_ =>
        {
            embeddedCoverRecreated = true;
            return Metadata("Embedded", embeddedCover);
        });
        _metadataService.ExtractMetadataAsync(Local("Music/Online.mp3"), folder.Path, true, Arg.Any<MediaFileFinder?>())
            .Returns(Metadata("Online", null));

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var songs = await assertContext.Songs.Include(s => s.Album)
            .ToDictionaryAsync(s => Path.GetFileNameWithoutExtension(s.FilePath));
        songs["Embedded"].AlbumArtUriFromTrack.Should().Be(embeddedCover);
        songs["Embedded"].Album!.CoverArtUri.Should().Be(embeddedCover);
        songs["Online"].AlbumArtUriFromTrack.Should().BeNull();
        songs["Online"].Album!.CoverArtUri.Should().BeNull();
        songs["Online"].Album!.CoverArtLastCheckedUtc.Should().BeNull();
        songs["Split"].Album!.CoverArtUri.Should().Be(splitCover, because: "scanning the other folder recreates it");
    }

    [Fact]
    public async Task Rescan_DeletesReplacedCoversThatNoSongStillUses()
    {
        var timestamp = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var orphanedCover = CoverPath("orphaned.jpg");
        var sharedCover = CoverPath("shared.jpg");
        var newCover = CoverPath("new.jpg");
        var staleAlbumCover = CoverPath("stale.jpg");
        var folder = new Folder { Path = Local("Music"), Name = "Music" };
        Song Track(string name, string cover, Album? album = null) => new()
        {
            Folder = folder,
            FilePath = Local($"Music/{name}.mp3"),
            DirectoryPath = folder.Path,
            FileModifiedDate = timestamp,
            AlbumArtUriFromTrack = cover,
            Album = album
        };
        var staleAlbum = new Album { Title = "Stale", CoverArtUri = staleAlbumCover };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(Track("first", orphanedCover), Track("second", sharedCover),
                Track("unchanged", sharedCover, staleAlbum));
            await context.SaveChangesAsync();
        }
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.FileExists(Arg.Any<string>()).Returns(true);
        _fileSystem.ListFolder(folder.Path).Returns(new FolderListing([
            (Local("Music/first.mp3"), timestamp.AddDays(1)), (Local("Music/second.mp3"), timestamp.AddDays(1)),
            (Local("Music/unchanged.mp3"), timestamp)
        ], []));
        foreach (var name in new[] { "first", "second" })
            _metadataService.ExtractMetadataAsync(Local($"Music/{name}.mp3"), folder.Path, true, Arg.Any<MediaFileFinder?>()).Returns(Normalized(new()
            {
                FilePath = Local($"Music/{name}.mp3"),
                FileModifiedDate = timestamp.AddDays(1),
                Title = name,
                Artists = ["Artist"],
                CoverArtUri = newCover
            }));

        (await _library.Folders.RescanFolderForMusicAsync(folder.Id)).Should().BeTrue();

        _fileSystem.Received(1).DeleteFile(orphanedCover);
        _fileSystem.Received(1).DeleteFile(staleAlbumCover);
        _fileSystem.DidNotReceive().DeleteFile(sharedCover);
    }

    [Fact]
    public async Task RescanFolderForMusicAsync_WithChangedArtists_UpdatesRelationshipsAndCleansUpOrphans()
    {
        var folderId = Guid.NewGuid();
        var folder = new Folder { Id = folderId, Path = "C:\\Music\\Scan", Name = "Scan" };

        var mainArtist = new Artist { Name = "Main Artist" };
        var legacyArtist = new Artist { Name = "Legacy Artist" };

        var album = new Album { Title = "Test Album" };
        album.AlbumArtists.Add(new AlbumArtist { Artist = mainArtist, Order = 0 });

        var song = new Song
        {
            Title = "Test Song",
            FilePath = "C:\\Music\\Scan\\song.mp3",
            DirectoryPath = "C:\\Music\\Scan",
            FolderId = folderId,
            Album = album,
            FileModifiedDate = DateTime.UtcNow.AddDays(-1)
        };
        song.SongArtists.Add(new SongArtist { Artist = mainArtist, Order = 0 });
        song.SongArtists.Add(new SongArtist { Artist = legacyArtist, Order = 1 });

        album.SyncDenormalizedFields();
        song.SyncDenormalizedFields();

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Artists.AddRange(mainArtist, legacyArtist);
            context.Albums.Add(album);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([("C:\\Music\\Scan\\song.mp3", DateTime.UtcNow)], []));

        var collaboratorName = "Collaborator";
        _metadataService.ExtractMetadataAsync("C:\\Music\\Scan\\song.mp3", Arg.Any<string?>(), true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new()
            {
                FilePath = "C:\\Music\\Scan\\song.mp3",
                Title = "Test Song",
                Album = "Test Album",
                Artists = new List<string> { "Main Artist", collaboratorName },
                AlbumArtists = new List<string> { "Main Artist", collaboratorName },
                FileModifiedDate = DateTime.UtcNow
            }));

        var result = await _library.Folders.RescanFolderForMusicAsync(folderId);

        result.Should().BeTrue();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var dbAlbum = await context.Albums
                .Include(a => a.AlbumArtists)
                .ThenInclude(aa => aa.Artist)
                .FirstOrDefaultAsync(a => a.Title == "Test Album");

            dbAlbum.Should().NotBeNull();
            dbAlbum!.Id.Should().Be(album.Id);
            dbAlbum.AlbumArtists.Should().HaveCount(2);
            dbAlbum.AlbumArtists.OrderBy(aa => aa.Order).Select(aa => aa.Artist.Name)
                .Should().ContainInOrder("Main Artist", "Collaborator");
            dbAlbum.ArtistName.Should().Be("Main Artist & Collaborator");

            var dbSong = await context.Songs
                .Include(s => s.SongArtists)
                .ThenInclude(sa => sa.Artist)
                .FirstOrDefaultAsync(s => s.FilePath == "C:\\Music\\Scan\\song.mp3");

            dbSong.Should().NotBeNull();
            dbSong.SongArtists.Should().HaveCount(2);
            dbSong.SongArtists.OrderBy(sa => sa.Order).Select(sa => sa.Artist.Name)
                .Should().ContainInOrder("Main Artist", "Collaborator");
            dbSong.ArtistName.Should().Be("Main Artist & Collaborator");

            var legacyArtistFromDb = await context.Artists.FirstOrDefaultAsync(a => a.Name == "Legacy Artist");
            legacyArtistFromDb.Should().BeNull("Legacy Artist should be deleted because it is no longer referenced");

            var collaboratorFromDb = await context.Artists.FirstOrDefaultAsync(a => a.Name == "Collaborator");
            collaboratorFromDb.Should().NotBeNull();
        }
    }

    [Fact]
    public async Task ForceRescanMetadataAsync_PreservesMediaAssetsWhileUpdatingGenres()
    {
        var folder = new Folder { Id = Guid.NewGuid(), Path = "C:\\Music\\Genres", Name = "Genres" };
        var artist = new Artist { Name = "Artist" };
        var existingGenre = new Genre { Name = "Electronic" };
        var oldGenre = new Genre { Name = "Electronic\\Techno" };
        var filePath = "C:\\Music\\Genres\\song.mp3";
        var modified = DateTime.UtcNow.AddDays(-1);
        var song = new Song
        {
            Title = "Song",
            FilePath = filePath,
            DirectoryPath = folder.Path,
            FolderId = folder.Id,
            FileModifiedDate = modified,
            AlbumArtUriFromTrack = "cached-cover.jpg",
            LightSwatchId = "light",
            DarkSwatchId = "dark",
            LrcFilePath = "cached-lyrics.lrc"
        };
        song.SongArtists.Add(new SongArtist { Artist = artist, Order = 0 });
        song.Genres.Add(existingGenre);
        song.Genres.Add(oldGenre);
        song.SyncDenormalizedFields();

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.FileExists("cached-cover.jpg").Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([(filePath, modified), ("cached-lyrics.lrc", modified)], []));
        _metadataService.ExtractMetadataAsync(filePath, folder.Path, false, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new()
            {
                FilePath = filePath,
                FileModifiedDate = modified,
                Title = "Song",
                Artists = ["Artist"],
                AlbumArtists = ["Artist"],
                Genres = ["Electronic", "Techno"]
            }));

        var result = await _library.Folders.ForceRescanMetadataAsync().WaitAsync(TimeSpan.FromSeconds(5));

        result.Should().BeTrue();
        await _metadataService.Received(1).ExtractMetadataAsync(filePath, folder.Path, false, Arg.Any<MediaFileFinder?>());
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        var updated = await assertContext.Songs.Include(s => s.Genres).SingleAsync();
        updated.Genres.Select(g => g.Name).Should().BeEquivalentTo("Electronic", "Techno");
        updated.AlbumArtUriFromTrack.Should().Be("cached-cover.jpg");
        updated.LightSwatchId.Should().Be("light");
        updated.DarkSwatchId.Should().Be("dark");
        updated.LrcFilePath.Should().Be("cached-lyrics.lrc");
    }

    [Fact]
    public async Task ForceRescanMetadataAsync_StoresAddsChangesAndRemovesEmbeddedLyrics()
    {
        var folder = new Folder { Id = Guid.NewGuid(), Path = "C:\\Music\\Lyrics", Name = "Lyrics" };
        var modified = DateTime.UtcNow.AddDays(-1);
        var lyrics = new Dictionary<string, (string? Before, string? After)>
        {
            ["Added"] = (null, "New words"),
            ["Changed"] = ("Old words", "New words"),
            ["Removed"] = ("Old words", null)
        };
        var songs = lyrics.Select(pair => new Song
        {
            Title = pair.Key,
            FilePath = $"{folder.Path}\\{pair.Key}.mp3",
            DirectoryPath = folder.Path,
            FolderId = folder.Id,
            FileModifiedDate = modified,
            EmbeddedLyrics = pair.Value.Before is { } text ? new() { Text = text } : null
        }).ToList();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        var files = songs.Select(song => (song.FilePath, song.Title, Lyrics: lyrics[song.Title].After))
            .Append((FilePath: $"{folder.Path}\\New.mp3", Title: "New", Lyrics: "New words")).ToList();
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing(files.Select(file => (file.FilePath, modified.AddHours(1))).ToArray(), []));
        foreach (var (filePath, title, text) in files)
        {
            _metadataService.ExtractMetadataAsync(filePath, folder.Path, true, Arg.Any<MediaFileFinder?>())
                .Returns(Normalized(new()
                {
                    FilePath = filePath,
                    FileModifiedDate = modified.AddHours(1),
                    Title = title,
                    Artists = ["Artist"],
                    Lyrics = text
                }));
        }

        (await _library.Folders.ForceRescanMetadataAsync().WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        await using var verify = _dbHelper.ContextFactory.CreateDbContext();
        (await verify.Songs.Select(s => new { s.Title, s.EmbeddedLyrics!.Text }).ToDictionaryAsync(s => s.Title, string? (s) => s.Text))
            .Should().Equal(files.ToDictionary(file => file.Title, file => file.Lyrics));
    }

    [Fact]
    public async Task ForceRescanMetadataAsync_ReadsArtForFilesThatChanged()
    {
        var folder = new Folder { Id = Guid.NewGuid(), Path = "C:\\Music\\Changed", Name = "Changed" };
        var filePath = "C:\\Music\\Changed\\song.mp3";
        var modified = DateTime.UtcNow.AddDays(-1);
        var song = new Song
        {
            Title = "Song",
            FilePath = filePath,
            DirectoryPath = folder.Path,
            FolderId = folder.Id,
            FileModifiedDate = modified,
            AlbumArtUriFromTrack = "old-cover.jpg"
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([(filePath, modified.AddHours(1))], []));
        _metadataService.ExtractMetadataAsync(filePath, folder.Path, true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new()
            {
                FilePath = filePath,
                FileModifiedDate = modified.AddHours(1),
                Title = "Song",
                Artists = ["Artist"],
                CoverArtUri = "new-cover.jpg"
            }));

        (await _library.Folders.ForceRescanMetadataAsync().WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Songs.SingleAsync()).AlbumArtUriFromTrack.Should().Be("new-cover.jpg");
    }

    [Fact]
    public async Task ForceRescanMetadataAsync_WhenFolderIsUnavailable_ReportsFailure()
    {
        var folder = new Folder { Id = Guid.NewGuid(), Path = "Z:\\Offline", Name = "Offline" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
        }
        _fileSystem.DirectoryExists(folder.Path).Returns(false);

        var act = () => _library.Folders.ForceRescanMetadataAsync();

        await act.Should().ThrowAsync<DirectoryNotFoundException>();
        await using var assertContext = _dbHelper.ContextFactory.CreateDbContext();
        (await assertContext.Folders.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForceRescanMetadataAsync_WhenLibraryMusicCannotBeListed_ReportsFailure(bool subdirectory)
    {
        var (_, songs) = await _dbHelper.SeedPlaylistAsync(1);
        var song = songs.Single();
        var unlisted = song.DirectoryPath;
        if (subdirectory)
        {
            unlisted = Path.Combine(song.DirectoryPath, "Album");
            await using var context = _dbHelper.ContextFactory.CreateDbContext();
            var track = await context.Songs.SingleAsync();
            track.FilePath = Path.Combine(unlisted, "track.mp3");
            track.DirectoryPath = unlisted;
            await context.SaveChangesAsync();
        }
        _fileSystem.DirectoryExists(song.DirectoryPath).Returns(true);
        _fileSystem.ListFolder(song.DirectoryPath).Returns(new FolderListing([], [unlisted]));

        var act = () => _library.Folders.ForceRescanMetadataAsync();

        await act.Should().ThrowAsync<IOException>();
        await using var after = _dbHelper.ContextFactory.CreateDbContext();
        (await after.PlaylistSongs.SingleAsync()).SongId.Should().Be(song.Id);
    }

    [Fact]
    public async Task ForceRescanMetadataAsync_WhenAccessIsDenied_ReportsFailureAndKeepsThePlaylist()
    {
        var (_, songs) = await _dbHelper.SeedPlaylistAsync(1);
        var song = songs.Single();
        _fileSystem.DirectoryExists(song.DirectoryPath).Returns(true);
        _fileSystem.ListFolder(song.DirectoryPath).Returns(new FolderListing([(song.FilePath, DateTime.UtcNow)], []));
        _metadataService.ExtractMetadataAsync(song.FilePath, song.DirectoryPath, true, Arg.Any<MediaFileFinder?>())
            .Returns(new SongFileMetadata { FilePath = song.FilePath, Failure = ExtractionFailure.AccessDenied });

        var scan = () => _library.Folders.ForceRescanMetadataAsync();

        await scan.Should().ThrowAsync<IOException>();
        await using var after = _dbHelper.ContextFactory.CreateDbContext();
        (await after.PlaylistSongs.SingleAsync()).SongId.Should().Be(song.Id);
    }

    [Fact]
    public async Task Rescan_WhenDeletionFailsAfterImport_AnnouncesSavedSongsAndRecoversOnRetry()
    {
        var (_, songs) = await _dbHelper.SeedPlaylistAsync(1);
        var missing = songs.Single();
        var added = Path.Combine(missing.DirectoryPath, "new.mp3");
        var modified = DateTime.UtcNow;
        _fileSystem.DirectoryExists(missing.DirectoryPath).Returns(true);
        _fileSystem.ListFolder(missing.DirectoryPath).Returns(new FolderListing([(added, modified)], []));
        _metadataService.ExtractMetadataAsync(added, missing.DirectoryPath, true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new() { FilePath = added, FileModifiedDate = modified, Title = "New" }));
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER FailDelete BEFORE DELETE ON Songs BEGIN SELECT RAISE(ABORT, 'disk full'); END;");
        var changes = new List<LibraryChange>();
        _library.Notifier.Changed += (_, change) => changes.Add(change);

        (await _library.Folders.RescanFolderForMusicAsync(missing.FolderId)).Should().BeFalse();

        var saved = await context.Songs.AsNoTracking().SingleAsync(song => song.FilePath == added);
        (await context.PlaylistSongs.SingleAsync()).SongId.Should().Be(missing.Id);
        changes.Should().Equal(new LibraryChange(LibraryChangeKind.FolderRescanned, missing.FolderId));

        await context.Database.ExecuteSqlRawAsync("DROP TRIGGER FailDelete");
        (await _library.Folders.RescanFolderForMusicAsync(missing.FolderId)).Should().BeTrue();
        (await context.Songs.SingleAsync()).Id.Should().Be(saved.Id);
    }

    [Fact]
    public async Task ForceRescanMetadataAsync_WhenSongsCannotBeWritten_ThrowsAndKeepsMissingSongs()
    {
        var folder = new Folder { Path = @"C:\Music", Name = "Music" };
        var missing = new Song { Folder = folder, FilePath = @"C:\Music\missing.mp3", IsLoved = true };
        const string filePath = @"C:\Music\song.mp3";
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.PlaylistSongs.Add(new PlaylistSong { Playlist = new Playlist { Name = "Mix" }, Song = missing, Order = 3 });
            context.ListenHistory.Add(new ListenHistory { Song = missing });
            await context.SaveChangesAsync();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER FailSongs BEFORE INSERT ON Songs BEGIN SELECT RAISE(ABORT, 'disk full'); END;");
        }
        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([(filePath, DateTime.UtcNow)], []));
        _metadataService.ExtractMetadataAsync(filePath, folder.Path, true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new() { FilePath = filePath, Title = "Song", Artists = ["Artist"] }));

        var act = () => _library.Folders.ForceRescanMetadataAsync().WaitAsync(TimeSpan.FromSeconds(5));

        (await act.Should().ThrowAsync<DbUpdateException>()).WithInnerException<SqliteException>().WithMessage("*disk full*");
        await using var after = _dbHelper.ContextFactory.CreateDbContext();
        var remaining = await after.Songs.SingleAsync();
        remaining.Id.Should().Be(missing.Id);
        remaining.IsLoved.Should().BeTrue();
        (await after.PlaylistSongs.SingleAsync()).SongId.Should().Be(missing.Id);
        (await after.ListenHistory.SingleAsync()).SongId.Should().Be(missing.Id);
        (await after.Albums.AnyAsync()).Should().BeFalse();
        (await after.Artists.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task RescanFolderForMusicAsync_WithUntrimmedArtistNames_DoesNotThrow()
    {
        var folderId = Guid.NewGuid();
        var folder = new Folder { Id = folderId, Path = "C:\\Music\\TrimTest", Name = "TrimTest" };

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
        }

        _fileSystem.DirectoryExists(folder.Path).Returns(true);
        _fileSystem.ListFolder(folder.Path)
            .Returns(new FolderListing([("C:\\Music\\TrimTest\\song1.mp3", DateTime.UtcNow), ("C:\\Music\\TrimTest\\song2.mp3", DateTime.UtcNow)], []));

        _metadataService.ExtractMetadataAsync("C:\\Music\\TrimTest\\song1.mp3", Arg.Any<string?>(), true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new()
            {
                FilePath = "C:\\Music\\TrimTest\\song1.mp3",
                Title = "Song 1",
                Artists = new List<string> { " Artist One " },
                AlbumArtists = new List<string> { " Artist One " }
            }));

        _metadataService.ExtractMetadataAsync("C:\\Music\\TrimTest\\song2.mp3", Arg.Any<string?>(), true, Arg.Any<MediaFileFinder?>())
            .Returns(Normalized(new()
            {
                FilePath = "C:\\Music\\TrimTest\\song2.mp3",
                Title = "Song 2",
                Artists = new List<string> { "Artist One" },
                AlbumArtists = new List<string> { "Artist One" }
            }));

        var result = await _library.Folders.RescanFolderForMusicAsync(folderId);

        result.Should().BeTrue();

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var artists = await context.Artists.ToListAsync();
            artists.Should().HaveCount(1);
            artists[0].Name.Should().Be("Artist One");

            var songs = await context.Songs
                .Include(s => s.SongArtists)
                .ThenInclude(sa => sa.Artist)
                .ToListAsync();

            songs.Should().HaveCount(2);
            songs[0].SongArtists.First().Artist.Name.Should().Be("Artist One");
            songs[1].SongArtists.First().Artist.Name.Should().Be("Artist One");
        }
    }
}
