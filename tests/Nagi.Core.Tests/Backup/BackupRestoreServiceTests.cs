using System.IO.Compression;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Nagi.Core.Backup;
using Nagi.Core.Data;
using Nagi.Core.Data.Interceptors;
using Nagi.Core.Platform;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Backup;

public class BackupRestoreServiceTests : IDisposable
{
    private readonly IPathConfiguration _pathConfig;
    private readonly SettingsService _settings = TestSettings.Create();
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private readonly ILibraryReset _libraryReset = Substitute.For<ILibraryReset>();
    private readonly IDispatcherService _dispatcher = Substitute.For<IDispatcherService>();
    private readonly BackupRestoreService _service;

    private readonly List<string> _tempDirs = [];

    public BackupRestoreServiceTests()
    {
        _pathConfig = Substitute.For<IPathConfiguration>();
        _pathConfig.DatabasePath.Returns(_ => Path.Combine(_pathConfig.AppDataRoot, "nagi.db"));
        _pathConfig.PlaybackStateFilePath.Returns(_ => Path.Combine(_pathConfig.AppDataRoot, "playback_state.json"));
        _pathConfig.PlaybackPositionFilePath.Returns(_ => Path.Combine(_pathConfig.AppDataRoot, "playback_position.json"));
        _pathConfig.AlbumArtCachePath.Returns(_ => Path.Combine(_pathConfig.AppDataRoot, "AlbumArt"));
        _pathConfig.ArtistImageCachePath.Returns(_ => Path.Combine(_pathConfig.AppDataRoot, "ArtistImages"));
        _pathConfig.PlaylistImageCachePath.Returns(_ => Path.Combine(_pathConfig.AppDataRoot, "PlaylistImages"));
        _pathConfig.LrcCachePath.Returns(_ => Path.Combine(_pathConfig.AppDataRoot, "LrcCache"));
        _pathConfig.RomanizationPacksPath.Returns(_ => Path.Combine(_pathConfig.AppDataRoot, "RomanizationPacks"));
        _libraryReset.RunWhileQuietAsync(Arg.Any<string>(), Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        _dispatcher.EnqueueAsync(Arg.Any<Func<Task>>()).Returns(call => call.Arg<Func<Task>>()());
        var logger = Substitute.For<ILogger<BackupRestoreService>>();
        _service = new BackupRestoreService(_pathConfig, _settings, _playback, _libraryReset, _dispatcher, logger);
    }

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task ValidateBackupAsync_WhenFileDoesNotExist_ReturnsFalse()
    {
        var result = await _service.ValidateBackupAsync(@"C:\nonexistent\backup.zip");

        result.Should().BeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Nagi4/")]
    public async Task Restore_RejectsOtherProfilesBeforeChangingTheLibraryOrSettings(string profile)
    {
        var path = Path.Combine(CreateTempDir(), "other.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            archive.CreateEntry(profile + "nagi.db");
            using var writer = new StreamWriter(archive.CreateEntry(profile + "settings.json").Open());
            writer.Write(SnapshotWithVolume(0.1));
        }
        _pathConfig.AppDataRoot.Returns(CreateTempDir());
        using (OpenTestDatabase(_pathConfig.DatabasePath, "Current library")) { }
        _settings.Set(PlaybackSettings.Volume, 0.8);

        (await _service.ValidateBackupAsync(path)).Should().BeFalse();
        (await _service.RestoreFromBackupAsync(path)).Success.Should().BeFalse();

        ReadTitle(_pathConfig.DatabasePath).Should().Be("Current library");
        _settings.Get(PlaybackSettings.Volume).Should().Be(0.8);
        await _playback.DidNotReceive().ClearQueueAsync();
    }

    [Theory]
    [InlineData("nagi.db", true)]
    [InlineData("settings.json", true)]
    [InlineData("some_other_file.txt", false)]
    public async Task ValidateBackupAsync_RequiresDatabaseOrSettings(string entryName, bool expected)
    {
        var zipPath = CreateTempZip((entryName, "content"));

        var result = await _service.ValidateBackupAsync(zipPath);

        result.Should().Be(expected);
    }

    [Fact]
    public async Task Restore_WithAnUnrelatedDatabaseInsideTheProfile_RejectsItBeforeClearingPlayback()
    {
        var databasePath = Path.Combine(CreateTempDir(), "other.db");
        using (var database = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString()))
        {
            database.Open();
            using var command = database.CreateCommand();
            command.CommandText = "CREATE TABLE Songs (Title TEXT);";
            command.ExecuteNonQuery();
        }
        var path = CreateTempZip();
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
            archive.CreateEntryFromFile(databasePath, "Nagi3/nagi.db");
        _pathConfig.AppDataRoot.Returns(CreateTempDir());

        (await _service.RestoreFromBackupAsync(path)).Success.Should().BeFalse();

        File.Exists(_pathConfig.DatabasePath).Should().BeFalse();
        await _playback.DidNotReceive().ClearQueueAsync();
    }

    [Fact]
    public async Task ValidateBackupAsync_WithCorruptOrNonZipFile_ReturnsFalse()
    {
        var path = Path.Combine(CreateTempDir(), "corrupt.zip");
        await File.WriteAllBytesAsync(path, [0x00, 0x01, 0x02, 0x03]);

        var result = await _service.ValidateBackupAsync(path);

        result.Should().BeFalse("a corrupt or non-ZIP file must not pass validation");
    }

    [Theory]
    [InlineData("Library")]
    [InlineData("Library;Archive")]
    public async Task CreateBackupAsync_WithActiveReader_IncludesCommittedWalWrites(string directoryName)
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(CreateTempDir(), directoryName)).FullName;
        var destinationDir = CreateTempDir();
        var extractedDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(sourceDir);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(sourceDir, "nagi.db"),
            Pooling = false
        }.ToString();
        using var writer = new SqliteConnection(connectionString);
        writer.Open();
        using var write = writer.CreateCommand();
        write.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE Songs (Title TEXT); INSERT INTO Songs VALUES ('Original'); PRAGMA wal_checkpoint(TRUNCATE);";
        write.ExecuteNonQuery();

        using var reader = new SqliteConnection(connectionString);
        reader.Open();
        using var transaction = reader.BeginTransaction(deferred: true);
        using var read = reader.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT COUNT(*) FROM Songs;";
        read.ExecuteScalar().Should().Be(1L);
        write.CommandText = "INSERT INTO Songs VALUES ('Recent');";
        write.ExecuteNonQuery();

        var result = await _service.CreateBackupAsync(destinationDir);

        result.Success.Should().BeTrue();
        ZipFile.ExtractToDirectory(result.BackupFilePath!, extractedDir);
        using var backup = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(extractedDir, "Nagi3", "nagi.db"),
            Pooling = false
        }.ToString());
        backup.Open();
        using var verify = backup.CreateCommand();
        verify.CommandText = "PRAGMA integrity_check;";
        verify.ExecuteScalar().Should().Be("ok");
        verify.CommandText = "SELECT Title FROM Songs ORDER BY rowid DESC LIMIT 1;";
        verify.ExecuteScalar().Should().Be("Recent", "a backup must include committed writes even when a reader blocks checkpointing");
        read.ExecuteScalar().Should().Be(1L, "the existing reader should retain its original snapshot");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateBackupAsync_WhenDatabaseSnapshotFails_DoesNotPublishArchive(bool directoryAtDatabasePath)
    {
        var sourceDir = CreateTempDir();
        var destinationDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(sourceDir);
        if (directoryAtDatabasePath) Directory.CreateDirectory(_pathConfig.DatabasePath);
        else await File.WriteAllTextAsync(_pathConfig.DatabasePath, "SQLite format 3\0corrupt data");

        var result = await _service.CreateBackupAsync(destinationDir);

        result.Success.Should().BeFalse();
        result.BackupFilePath.Should().BeNull();
        Directory.GetFiles(destinationDir).Should().BeEmpty();
    }

    [Fact]
    public async Task CreateBackupAsync_RepeatedBackups_PreserveEveryArchive()
    {
        var sourceDir = CreateTempDir();
        var destinationDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(sourceDir);
        var paths = new List<string>();
        var snapshots = new List<string>();

        for (var i = 0; i < 4; i++)
        {
            _settings.Set(PlaybackSettings.FadeInDurationMs, i);
            snapshots.Add(_settings.Export());
            var result = await _service.CreateBackupAsync(destinationDir);
            result.Success.Should().BeTrue();
            paths.Add(result.BackupFilePath!);
        }

        paths.Should().OnlyHaveUniqueItems();
        for (var i = 0; i < paths.Count; i++)
        {
            using var archive = ZipFile.OpenRead(paths[i]);
            using var reader = new StreamReader(archive.GetEntry("Nagi3/settings.json")!.Open());
            (await reader.ReadToEndAsync()).Should().Be(snapshots[i]);
        }
        Directory.GetFiles(destinationDir, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task CreateBackupAsync_WritesNestedCacheFilesAndEmptyFoldersWithoutIncludingThePendingArchive()
    {
        var source = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(source);
        var cache = Directory.CreateDirectory(Path.Combine(source, "AlbumArt"));
        var nested = cache.CreateSubdirectory("nested");
        cache.CreateSubdirectory("empty");
        byte[] cover = [0, 1, 2, 255];
        await File.WriteAllBytesAsync(Path.Combine(nested.FullName, "cover.jpg"), cover);

        var result = await _service.CreateBackupAsync(cache.FullName);

        result.Success.Should().BeTrue();
        using var archive = ZipFile.OpenRead(result.BackupFilePath!);
        archive.Entries.Select(entry => entry.FullName).Should().BeEquivalentTo(
            "Nagi3/AlbumArt/nested/cover.jpg", "Nagi3/AlbumArt/empty/", "Nagi3/settings.json");
        using var stream = archive.GetEntry("Nagi3/AlbumArt/nested/cover.jpg")!.Open();
        var restored = new byte[cover.Length];
        await stream.ReadExactlyAsync(restored);
        restored.Should().Equal(cover);
    }

    [Fact]
    public async Task CreateBackupAsync_IncludesOnlyTheAppsOwnData()
    {
        var sourceDir = CreateTempDir();
        var destDir = CreateTempDir();
        using (OpenTestDatabase(Path.Combine(sourceDir, "nagi.db"), "Track")) { }
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "playback_state.json"), "{ }");
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "playback_position.json"), "{ }");
        foreach (var (folder, file) in new[] { ("AlbumArt", "cover.jpg"), ("ArtistImages", "artist.custom.jpg"),
                     ("PlaylistImages", "list.custom.jpg"), ("LrcCache", "song.override.lrc"), ("RomanizationPacks", "pack.json"),
                     ("Logs", "log.txt"), ("EBWebView", "data"), ("crashdumps", "dump.dmp") })
        {
            Directory.CreateDirectory(Path.Combine(sourceDir, folder));
            await File.WriteAllTextAsync(Path.Combine(sourceDir, folder, file), "content");
        }
        foreach (var file in new[] { ".cache-version", "temp.tmp", "data.lock" })
            await File.WriteAllTextAsync(Path.Combine(sourceDir, file), "stray");
        _pathConfig.AppDataRoot.Returns(sourceDir);

        var result = await _service.CreateBackupAsync(destDir);

        result.Success.Should().BeTrue();
        using var archive = ZipFile.OpenRead(result.BackupFilePath!);
        archive.Entries.Select(e => e.FullName).Should().BeEquivalentTo(
            "Nagi3/nagi.db", "Nagi3/AlbumArt/cover.jpg", "Nagi3/ArtistImages/artist.custom.jpg",
            "Nagi3/PlaylistImages/list.custom.jpg", "Nagi3/LrcCache/song.override.lrc", "Nagi3/RomanizationPacks/pack.json",
            "Nagi3/settings.json");
    }

    [Fact]
    public async Task CurrentProfile_RoundTripsPlaylistHistoryAndSettingsWithoutReadingPreviousFiles()
    {
        var local = CreateTempDir();
        var previous = Path.Combine(local, "nagi.db");
        await File.WriteAllTextAsync(previous, "previous database");
        var profile = PathConfiguration.ForLocalFolder(local);
        _pathConfig.AppDataRoot.Returns(profile.AppDataRoot);
        _settings.Set(PlaybackSettings.Volume, 0.35);
        using (var connection = OpenTestDatabase(profile.DatabasePath, "Track"))
        {
            using var context = new MusicDbContext(new DbContextOptionsBuilder<MusicDbContext>().UseSqlite(connection).Options);
            var song = await context.Songs.SingleAsync();
            context.PlaylistSongs.Add(new PlaylistSong { Playlist = new Playlist { Name = "Favorites" }, Song = song });
            context.ListenHistory.Add(new ListenHistory { Song = song, ListenDurationTicks = 123 });
            await context.SaveChangesAsync();
        }

        var backup = await _service.CreateBackupAsync(CreateTempDir());
        backup.Success.Should().BeTrue();
        _settings.ResetToDefaults();
        _pathConfig.AppDataRoot.Returns(PathConfiguration.ForLocalFolder(CreateTempDir()).AppDataRoot);
        (await _service.RestoreFromBackupAsync(backup.BackupFilePath!)).Success.Should().BeTrue();

        var connectionString = new SqliteConnectionStringBuilder { DataSource = _pathConfig.DatabasePath, Pooling = false };
        using var restored = new MusicDbContext(new DbContextOptionsBuilder<MusicDbContext>().UseSqlite(connectionString.ToString()).Options);
        (await restored.PlaylistSongs.Select(entry => entry.Playlist.Name).SingleAsync()).Should().Be("Favorites");
        (await restored.ListenHistory.Select(entry => entry.ListenDurationTicks).SingleAsync()).Should().Be(123);
        _settings.Get(PlaybackSettings.Volume).Should().Be(0.35);
        (await File.ReadAllTextAsync(previous)).Should().Be("previous database");
    }

    [Fact]
    public async Task Restore_OnlyReplacesProfileContentAndLeavesUnrelatedFilesAndLogsAlone()
    {
        var path = CreateTempZip(("settings.json", SnapshotWithVolume(0.3)), ("Logs/old.log", "archive"),
            ("unrelated.txt", "archive"), ("ArtistImages/artist.custom.jpg", "image"),
            ("PlaylistImages/list.custom.jpg", "cover"), ("LrcCache/song.override.lrc", "lyrics"),
            ("RomanizationPacks/pack.json", "pack"));
        var destination = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destination);
        var logs = Directory.CreateDirectory(Path.Combine(destination, "Logs"));
        File.WriteAllText(Path.Combine(logs.FullName, "current.log"), "current");
        File.WriteAllText(Path.Combine(destination, "unrelated.txt"), "live");

        var result = await _service.RestoreFromBackupAsync(path);

        result.Success.Should().BeTrue();
        _settings.Get(PlaybackSettings.Volume).Should().Be(0.3);
        logs.GetFiles().Should().ContainSingle().Which.Name.Should().Be("current.log");
        File.ReadAllText(Path.Combine(destination, "unrelated.txt")).Should().Be("live");
        File.ReadAllText(Path.Combine(destination, "ArtistImages", "artist.custom.jpg")).Should().Be("image");
        File.ReadAllText(Path.Combine(destination, "PlaylistImages", "list.custom.jpg")).Should().Be("cover");
        File.ReadAllText(Path.Combine(destination, "LrcCache", "song.override.lrc")).Should().Be("lyrics");
        File.ReadAllText(Path.Combine(destination, "RomanizationPacks", "pack.json")).Should().Be("pack");
    }

    [Theory]
    [InlineData("ArtistImages")]
    [InlineData("playback_position.json/data")]
    public async Task Restore_RejectsFileDirectoryConflictsBeforeClearingPlayback(string entry)
    {
        var path = CreateTempZip(("settings.json", SnapshotWithVolume(0.3)), (entry, "invalid"));
        _pathConfig.AppDataRoot.Returns(CreateTempDir());
        Directory.CreateDirectory(_pathConfig.ArtistImageCachePath);
        var custom = Path.Combine(_pathConfig.ArtistImageCachePath, "artist.custom.jpg");
        File.WriteAllText(custom, "live");

        var result = await _service.RestoreFromBackupAsync(path);

        result.Success.Should().BeFalse();
        File.ReadAllText(custom).Should().Be("live");
        await _playback.DidNotReceive().ClearQueueAsync();
    }

    [Fact]
    public async Task RestoreFromBackupAsync_WithSubdirectoryInBackup_RestoresDirectory()
    {
        var zipPath = CreateDatabaseBackup("Restored track", ("AlbumArt/cover.jpg", "content"));

        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeTrue();
        Directory.Exists(Path.Combine(destDir, "AlbumArt")).Should().BeTrue("subdirectory should be restored");
        File.Exists(Path.Combine(destDir, "AlbumArt", "cover.jpg")).Should().BeTrue();
    }

    [Fact]
    public async Task RestoreFromBackupAsync_WithInvalidBackupFile_ReturnsFailure()
    {
        var zipPath = CreateTempZip(("unrelated.txt", "data"));
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(Nagi.Core.Resources.Strings.Backup_InvalidFile);
    }

    [Fact]
    public async Task RestoreFromBackupAsync_WithValidBackup_RestoresFilesToAppDataRoot()
    {
        var zipPath = CreateDatabaseBackup("Restored track", ("playback_state.json", "restored state"));
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeTrue();
        File.Exists(Path.Combine(destDir, "nagi.db")).Should().BeTrue("nagi.db should be restored to AppDataRoot");
        File.Exists(Path.Combine(destDir, "playback_state.json")).Should().BeTrue("playback_state.json should be restored to AppDataRoot");
        await _playback.Received(1).ClearQueueAsync();
        using var database = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(destDir, "nagi.db"),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        database.Open();
        using var query = database.CreateCommand();
        query.CommandText = "SELECT Title FROM Songs;";
        query.ExecuteScalar().Should().Be("Restored track");
    }

    [Fact]
    public async Task RestoreFromBackupAsync_ClearsTheQueueAndSwapsTheLibraryOnlyWhileTheLibraryIsQuiet()
    {
        var zipPath = CreateDatabaseBackup("Backup track");
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);
        using (OpenTestDatabase(Path.Combine(destDir, "nagi.db"), "Live library")) { }
        var quiet = false;
        bool? clearedWhileQuiet = null;
        string? titleWhenQuietEnded = null;
        _playback.When(p => p.ClearQueueAsync()).Do(_ => clearedWhileQuiet = quiet);
        _libraryReset.RunWhileQuietAsync(Arg.Any<string>(), Arg.Any<Func<Task>>()).Returns(async call =>
        {
            quiet = true;
            await call.Arg<Func<Task>>()();
            quiet = false;
            titleWhenQuietEnded = ReadTitle(Path.Combine(destDir, "nagi.db"));
        });

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeTrue();
        clearedWhileQuiet.Should().BeTrue();
        titleWhenQuietEnded.Should().Be("Backup track");
    }

    [Fact]
    public async Task RestoreFromBackupAsync_ReusedContextReadsTheReplacementDatabase()
    {
        var zipPath = CreateDatabaseBackup("Restored track");
        _pathConfig.AppDataRoot.Returns(CreateTempDir());
        using (OpenTestDatabase(_pathConfig.DatabasePath, "Old track")) { }
        var connection = new SqliteConnectionStringBuilder { DataSource = _pathConfig.DatabasePath }.ToString();
        using var services = new ServiceCollection().AddMusicDatabase(_ => connection).BuildServiceProvider();
        var factory = services.GetRequiredService<IDbContextFactory<MusicDbContext>>();
        try
        {
            await using (var before = factory.CreateDbContext())
                (await before.Songs.Select(song => song.Title).SingleAsync()).Should().Be("Old track");

            var result = await _service.RestoreFromBackupAsync(zipPath);

            result.Success.Should().BeTrue();
            await using var after = factory.CreateDbContext();
            (await after.Songs.Select(song => song.Title).SingleAsync()).Should().Be("Restored track");
        }
        finally
        {
            using var database = new SqliteConnection(connection);
            SqliteConnection.ClearPool(database);
        }
    }

    [Fact]
    public async Task RestoreFromBackupAsync_WithOldWal_RestoresBackupInsteadOfReplayingOldLibrary()
    {
        var backupDir = CreateTempDir();
        var destDir = CreateTempDir();
        var backupDb = Path.Combine(backupDir, "nagi.db");
        var liveDb = Path.Combine(destDir, "nagi.db");
        byte[] oldWal;
        using (var connection = OpenTestDatabase(backupDb, "Backup library")) { }
        using (var connection = OpenTestDatabase(liveDb, "Current library"))
        {
            using var wal = new FileStream(liveDb + "-wal", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var bytes = new MemoryStream();
            await wal.CopyToAsync(bytes);
            oldWal = bytes.ToArray();
        }
        await File.WriteAllBytesAsync(liveDb + "-wal", oldWal);
        await File.WriteAllTextAsync(liveDb + "-journal", "old rollback journal");
        var zipPath = Path.Combine(CreateTempDir(), "backup.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            archive.CreateEntryFromFile(backupDb, "Nagi3/nagi.db");
        }
        _pathConfig.AppDataRoot.Returns(destDir);

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeTrue();
        using var restored = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = liveDb,
            Pooling = false
        }.ToString());
        restored.Open();
        SqliteConnectionInterceptor.RegisterPathKey(restored);
        using var verify = restored.CreateCommand();
        verify.CommandText = "SELECT Title FROM Songs;";
        verify.ExecuteScalar().Should().Be("Backup library", "journals from the replaced database must never replay into the backup");
        verify.CommandText = "PRAGMA integrity_check;";
        verify.ExecuteScalar().Should().Be("ok");
        File.Exists(liveDb + "-journal").Should().BeFalse();
    }

    [Fact]
    public async Task RestoreFromBackupAsync_WhenRestoreFails_RollsBackDatabaseAndItsJournals()
    {
        var zipPath = CreateDatabaseBackup("Backup track", ("playback_state.json", "backup state"));
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);
        var originalFiles = new[] { "nagi.db", "nagi.db-wal", "nagi.db-shm", "nagi.db-journal", "playback_state.json" };
        foreach (var name in originalFiles)
            await File.WriteAllTextAsync(Path.Combine(destDir, name), $"original {name}");

        RestoreResult result;
        using (File.Open(Path.Combine(destDir, "playback_state.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeFalse();
        foreach (var name in originalFiles)
            (await File.ReadAllTextAsync(Path.Combine(destDir, name))).Should().Be($"original {name}");
    }

    [Fact]
    public async Task RestoreFromBackupAsync_WithActiveDatabaseConnection_PreservesLiveLibrary()
    {
        var zipPath = CreateDatabaseBackup("Backup track");
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);
        using var connection = OpenTestDatabase(Path.Combine(destDir, "nagi.db"), "Live library");

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeFalse();
        using var verify = connection.CreateCommand();
        verify.CommandText = "SELECT Title FROM Songs;";
        verify.ExecuteScalar().Should().Be("Live library");
        verify.CommandText = "UPDATE Songs SET Title = 'Still writable';";
        verify.ExecuteNonQuery().Should().Be(1);
    }

    [Theory]
    [InlineData("-wal")]
    [InlineData("-shm")]
    [InlineData("-journal")]
    public async Task Restore_RejectsDatabaseWithUntrustedSidecarsBeforeClearingPlayback(string suffix)
    {
        var archive = CreateDatabaseBackup("Replacement", ("nagi.db" + suffix, "stale"));
        _pathConfig.AppDataRoot.Returns(CreateTempDir());
        using (OpenTestDatabase(_pathConfig.DatabasePath, "Live")) { }

        var result = await _service.RestoreFromBackupAsync(archive);

        result.Success.Should().BeFalse();
        ReadTitle(_pathConfig.DatabasePath).Should().Be("Live");
        await _playback.DidNotReceive().ClearQueueAsync();
    }

    [Theory]
    [InlineData("nagi.db")]
    [InlineData("nagi.db-wal")]
    [InlineData("nagi.db-shm")]
    [InlineData("nagi.db-journal")]
    public async Task RestoreFromBackupAsync_EmptyDatabaseOrOrphanJournal_PreservesLibrary(string name)
    {
        var zipPath = CreateTempZip(("settings.json", SnapshotWithVolume(0.5)), (name, ""));
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);
        var database = Path.Combine(destDir, "nagi.db");
        using (OpenTestDatabase(database, "Live library")) { }

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeFalse();
        ReadTitle(database).Should().Be("Live library");
        File.Exists(Path.Combine(destDir, "settings.json")).Should().BeFalse();
    }

    [Fact]
    public async Task RestoreFromBackupAsync_WithSettingsOnly_PreservesDatabaseJournals()
    {
        var zipPath = CreateTempZip(("settings.json", SnapshotWithVolume(0.5)));
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);
        var databaseFiles = new[] { "nagi.db", "nagi.db-wal", "nagi.db-shm", "nagi.db-journal" };
        foreach (var name in databaseFiles)
            await File.WriteAllTextAsync(Path.Combine(destDir, name), $"original {name}");

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeTrue();
        foreach (var name in databaseFiles)
            (await File.ReadAllTextAsync(Path.Combine(destDir, name))).Should().Be($"original {name}");
    }

    [Theory]
    [InlineData("nagi.db-wal")]
    [InlineData("nagi.db-shm")]
    [InlineData("nagi.db-journal")]
    public async Task RestoreFromBackupAsync_WithLockedJournal_PreservesLiveDatabase(string lockedFile)
    {
        var zipPath = CreateDatabaseBackup("Backup track");
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);
        var databaseFiles = new[] { "nagi.db", "nagi.db-wal", "nagi.db-shm", "nagi.db-journal" };
        foreach (var name in databaseFiles)
            await File.WriteAllTextAsync(Path.Combine(destDir, name), $"original {name}");

        RestoreResult result;
        using (File.Open(Path.Combine(destDir, lockedFile), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeFalse();
        foreach (var name in databaseFiles)
            (await File.ReadAllTextAsync(Path.Combine(destDir, name))).Should().Be($"original {name}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreFromBackupAsync_DamagedDatabase_DoesNotReplaceAnyLiveFiles(bool truncateDatabase)
    {
        var archivePath = truncateDatabase
            ? CreateDatabaseBackup("Backup track", ("playback_state.json", "new state"))
            : CreateTempZip(("nagi.db", "not a database"), ("playback_state.json", "new state"));
        if (truncateDatabase)
        {
            using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Update);
            var entry = archive.GetEntry("Nagi3/nagi.db")!;
            using var stream = entry.Open();
            stream.SetLength(512);
        }
        var destination = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destination);
        var databasePath = Path.Combine(destination, "nagi.db");
        using (OpenTestDatabase(databasePath, "Live track")) { }
        var originalDatabase = await File.ReadAllBytesAsync(databasePath);
        var statePath = Path.Combine(destination, "playback_state.json");
        await File.WriteAllTextAsync(statePath, "live state");

        var result = await _service.RestoreFromBackupAsync(archivePath);

        result.Success.Should().BeFalse();
        (await File.ReadAllBytesAsync(databasePath)).Should().Equal(originalDatabase);
        (await File.ReadAllTextAsync(statePath)).Should().Be("live state");
        await _playback.DidNotReceive().ClearQueueAsync();
    }

    [Fact]
    public async Task CreateBackupAsync_StoresTheSettingsSnapshotOverAnyLegacySettingsFile()
    {
        var sourceDir = CreateTempDir();
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(sourceDir);
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "settings.json"), "legacy settings");
        _settings.Set(PlaybackSettings.Volume, 0.5);

        var result = await _service.CreateBackupAsync(destDir);

        using var archive = ZipFile.OpenRead(result.BackupFilePath!);
        using var reader = new StreamReader(archive.GetEntry("Nagi3/settings.json")!.Open());
        (await reader.ReadToEndAsync()).Should().Be(_settings.Export());
    }

    [Fact]
    public async Task RestoreFromBackupAsync_ImportsSettingsInsteadOfCopyingTheSnapshot()
    {
        var zipPath = CreateDatabaseBackup("Backup track", ("settings.json", SnapshotWithVolume(0.5)));
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeTrue();
        _settings.Get(PlaybackSettings.Volume).Should().Be(0.5);
        File.Exists(Path.Combine(destDir, "settings.json")).Should().BeFalse();
    }

    [Fact]
    public async Task RestoreFromBackupAsync_WithInvalidSettings_LeavesTheLibraryUntouched()
    {
        var zipPath = CreateDatabaseBackup("Backup track", ("settings.json", "{\"Volume\":0.5}"));
        var destDir = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(destDir);

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeFalse();
        File.Exists(Path.Combine(destDir, "nagi.db")).Should().BeFalse();
    }

    [Fact]
    public async Task RestoreFromBackupAsync_WhenFilesFailToRestore_LeavesSettingsUntouched()
    {
        var zipPath = CreateTempZip(("nagi.db", "not a database"), ("settings.json", SnapshotWithVolume(0.5)));
        _pathConfig.AppDataRoot.Returns(CreateTempDir());

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeFalse();
        _settings.Get(PlaybackSettings.Volume).Should().Be(PlaybackSettings.Volume.Default);
    }

    [Theory]
    [InlineData("DROP TABLE Songs")]
    [InlineData("DROP INDEX IX_Songs_FilePathKey")]
    [InlineData("PRAGMA foreign_keys = OFF; DELETE FROM Folders")]
    [InlineData("ALTER TABLE Songs RENAME COLUMN Title TO MissingTitle")]
    [InlineData("INSERT INTO __EFMigrationsHistory VALUES ('99990101000000_Future', '12.0.0')")]
    [InlineData("DELETE FROM __EFMigrationsHistory WHERE MigrationId = '20261219181136_Nagi3'")]
    public async Task Restore_WithInvalidLibraryDatabase_PreservesLibrary(string sql)
    {
        var path = Path.Combine(CreateTempDir(), "nagi.db");
        using (var database = OpenTestDatabase(path, "Backup"))
        using (var command = database.CreateCommand())
        {
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
        var zipPath = CreateTempZip(("settings.json", SnapshotWithVolume(0.5)));
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update))
            archive.CreateEntryFromFile(path, "Nagi3/nagi.db");
        _pathConfig.AppDataRoot.Returns(CreateTempDir());
        using (OpenTestDatabase(_pathConfig.DatabasePath, "Live")) { }

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeFalse();
        ReadTitle(_pathConfig.DatabasePath).Should().Be("Live");
        _settings.Get(PlaybackSettings.Volume).Should().Be(PlaybackSettings.Volume.Default);
        await _playback.DidNotReceive().ClearQueueAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_WhenSettingsWriteFails_RollsBackFilesAndSettings(bool failRollback)
    {
        var root = CreateTempDir();
        _pathConfig.AppDataRoot.Returns(Directory.CreateDirectory(Path.Combine(root, "profile")).FullName);
        using (OpenTestDatabase(_pathConfig.DatabasePath, "Live")) { }
        var incoming = TestSettings.Create();
        incoming.Set(PlaybackSettings.Volume, 0.5);
        incoming.Set(PlaybackSettings.IsMuted, true);
        var zipPath = CreateDatabaseBackup("Backup", ("settings.json", incoming.Export()), ("AlbumArt/new.jpg", "new"));
        var values = new FailingSettings(failRollback) { ["PlaybackVolume"] = 0.8, ["Unknown"] = 12 };
        var service = new BackupRestoreService(_pathConfig, TestSettings.Create(values), _playback, _libraryReset,
            _dispatcher, Substitute.For<ILogger<BackupRestoreService>>());

        var result = await service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeFalse();
        ReadTitle(_pathConfig.DatabasePath).Should().Be("Live");
        Directory.Exists(_pathConfig.AlbumArtCachePath).Should().BeFalse();
        if (failRollback)
        {
            var recovery = Directory.GetDirectories(root, ".profile.restore-*").Single();
            result.ErrorMessage.Should().Contain(recovery);
            File.ReadAllText(Path.Combine(recovery, "rollback", "settings.json")).Should().Be(SnapshotWithVolume(0.8));
        }
        else
        {
            values.Should().Equal(new Dictionary<string, object> { ["PlaybackVolume"] = 0.8, ["Unknown"] = 12 });
            Directory.GetDirectories(root, ".profile.restore-*").Should().BeEmpty();
        }
    }

    private sealed class FailingSettings(bool failRollback) : Dictionary<string, object>, IDictionary<string, object>
    {
        private int _writes;

        object IDictionary<string, object>.this[string key]
        {
            get => this[key];
            set
            {
                if (++_writes == 2 || (failRollback && _writes > 2)) throw new IOException();
                this[key] = value;
            }
        }
    }

    private static string SnapshotWithVolume(double volume)
    {
        var settings = TestSettings.Create();
        settings.Set(PlaybackSettings.Volume, volume);
        return settings.Export();
    }

    private string CreateTempDir()
    {
        var path = Directory.CreateTempSubdirectory("Nagi.BackupTests_").FullName;
        _tempDirs.Add(path);
        return path;
    }

    private string CreateTempZip(params (string name, string content)[] entries)
    {
        var path = Path.Combine(CreateTempDir(), "backup.zip");

        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry("Nagi3/" + name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }

        return path;
    }

    [Fact]
    public async Task Restore_UpgradesAnEarlierNagi3LibraryWithoutLosingSongs()
    {
        var source = Path.Combine(CreateTempDir(), "nagi.db");
        using (var database = OpenTestDatabase(source, "Original"))
        using (var context = new MusicDbContext(new DbContextOptionsBuilder<MusicDbContext>().UseSqlite(database).Options))
        {
            var song = await context.Songs.SingleAsync();
            context.ListenHistory.Add(new ListenHistory { Song = song, ListenDurationTicks = 123 });
            context.PlaylistSongs.Add(new PlaylistSong { Playlist = new Playlist { Name = "Mix" }, Song = song });
            await context.SaveChangesAsync();
            await context.GetService<IMigrator>().MigrateAsync("20261219181136_Nagi3");
        }

        var zipPath = CreateTempZip();
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update))
            archive.CreateEntryFromFile(source, "Nagi3/nagi.db");
        _pathConfig.AppDataRoot.Returns(CreateTempDir());

        var result = await _service.RestoreFromBackupAsync(zipPath);

        result.Success.Should().BeTrue();
        await using var restored = new MusicDbContext(new DbContextOptionsBuilder<MusicDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = _pathConfig.DatabasePath, Pooling = false }.ToString()).Options);
        var original = await restored.Songs.SingleAsync();
        original.Title.Should().Be("Original");
        (await restored.ListenHistory.SingleAsync()).SongId.Should().Be(original.Id);
        (await restored.PlaylistSongs.SingleAsync()).SongId.Should().Be(original.Id);
    }

    private string CreateDatabaseBackup(string title, params (string name, string content)[] files)
    {
        var databasePath = Path.Combine(CreateTempDir(), "nagi.db");
        using (OpenTestDatabase(databasePath, title)) { }
        var archivePath = CreateTempZip(files);
        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Update);
        archive.CreateEntryFromFile(databasePath, "Nagi3/nagi.db");
        return archivePath;
    }

    private static string? ReadTitle(string databasePath)
    {
        using var database = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        database.Open();
        using var query = database.CreateCommand();
        query.CommandText = "SELECT Title FROM Songs;";
        return query.ExecuteScalar() as string;
    }

    private static SqliteConnection OpenTestDatabase(string path, string title)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        SqliteConnectionInterceptor.RegisterPathKey(connection);
        using var context = new MusicDbContext(new DbContextOptionsBuilder<MusicDbContext>().UseSqlite(connection).Options);
        context.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        context.Database.Migrate();
        context.Songs.Add(new Song { Title = title, FilePath = "Song.mp3", Folder = new Folder { Name = "Music", Path = "Music" } });
        context.SaveChanges();
        return connection;
    }
}
