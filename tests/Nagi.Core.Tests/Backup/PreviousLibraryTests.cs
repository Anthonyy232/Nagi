using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Nagi.Core.Backup;
using Nagi.Core.Platform;
using Xunit;

namespace Nagi.Core.Tests.Backup;

public class PreviousLibraryTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Nagi-RecoveryTests-");
    private readonly PathConfiguration _paths;
    private readonly string _database;

    public PreviousLibraryTests()
    {
        var local = _root.CreateSubdirectory("LocalState").FullName;
        _paths = PathConfiguration.ForLocalFolder(local);
        _database = Path.Combine(local, "nagi.db");
    }

    public void Dispose() => _root.Delete(true);

    [Fact]
    public async Task Export_RecoversOrderedLocalPlaylistsAndRecordsWithoutOpeningEitherProfileForWriting()
    {
        CreateLibrary();
        var before = File.ReadAllBytes(_database);
        var output = await PreviousLibrary.Find(_paths)!.ExportAsync(_root.FullName);

        File.ReadAllBytes(_database).Should().Equal(before);
        Directory.GetFiles(Path.GetDirectoryName(_database)!).Should().Equal(_database);
        File.Exists(_paths.DatabasePath).Should().BeFalse();
        Directory.GetFiles(output, "*.m3u8").Select(Path.GetFileName).Should()
            .BeEquivalentTo("Favorites.m3u8", "Favorites (2).m3u8", "_NUL.mix.m3u8");
        File.ReadAllLines(Path.Combine(output, "Favorites.m3u8")).Should().Equal("#EXTM3U", @"C:\Music\A.mp3");
        File.ReadAllLines(Path.Combine(output, "Favorites (2).m3u8")).Should()
            .Equal("#EXTM3U", @"D:\B.flac", @"C:\Music\A.mp3");
        File.ReadAllLines(Path.Combine(output, "Folders.txt")).Should().Equal(@"C:\Music", @"D:\");
        using var plays = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "Play counts.jsonl")));
        plays.RootElement.GetProperty("plays").GetInt32().Should().Be(7);
        using var history = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "Listening history.jsonl")));
        history.RootElement.GetProperty("file").GetString().Should().Be(@"C:\Music\A.mp3");
        history.RootElement.GetProperty("playedAtUtc").GetString().Should().Be("2026-01-01 08:00:00");
    }

    [Fact]
    public async Task Export_IncludesCommittedChangesFromAnUncheckpointedWalAndLeavesItIntact()
    {
        var source = Path.Combine(_root.FullName, "source.db");
        using (var connection = Open(source))
        {
            using var command = connection.CreateCommand();
            command.CommandText = Schema;
            command.ExecuteNonQuery();
            File.Copy(source, _database);
            File.Copy(source + "-wal", _database + "-wal");
        }
        var before = File.ReadAllBytes(_database + "-wal");

        var output = await PreviousLibrary.Find(_paths)!.ExportAsync(_root.FullName);

        File.ReadAllLines(Path.Combine(output, "Favorites.m3u8")).Should().Contain(@"C:\Music\A.mp3");
        File.ReadAllBytes(_database + "-wal").Should().Equal(before);
        File.Exists(_database + "-shm").Should().BeFalse();
    }

    [Fact]
    public async Task Export_RefusesADestinationInsideTheAppProfile()
    {
        CreateLibrary();
        var recovery = PreviousLibrary.Find(_paths)!;

        await Assert.ThrowsAsync<IOException>(() => recovery.ExportAsync(_paths.AppDataRoot));
    }

    [Fact]
    public async Task Export_RejectsAnIncompatibleDatabaseWithoutLeavingAPartialExport()
    {
        File.WriteAllText(_database, "broken");
        var destination = _root.CreateSubdirectory("Exports");
        var recovery = PreviousLibrary.Find(_paths)!;

        await Assert.ThrowsAsync<SqliteException>(() => recovery.ExportAsync(destination.FullName));

        destination.GetFileSystemInfos().Should().BeEmpty();
        File.ReadAllText(_database).Should().Be("broken");
    }

    private void CreateLibrary()
    {
        using var connection = Open(_database);
        using var command = connection.CreateCommand();
        command.CommandText = Schema;
        command.ExecuteNonQuery();
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        return connection;
    }

    private const string Schema = """
        PRAGMA journal_mode=WAL;
        CREATE TABLE Folders(Path TEXT, ParentFolderId TEXT);
        CREATE TABLE Songs(Id TEXT, FilePath TEXT, RemoteId TEXT, IsLoved INTEGER, PlayCount INTEGER, SkipCount INTEGER);
        CREATE TABLE Playlists(Id TEXT, Name TEXT, ServerFolderId TEXT);
        CREATE TABLE PlaylistSongs(PlaylistId TEXT, SongId TEXT, "Order" REAL);
        CREATE TABLE ListenHistory(SongId TEXT, ListenTimestampUtc TEXT, ListenDurationTicks INTEGER);
        INSERT INTO Folders VALUES ('C:\Music', NULL), ('D:\', NULL), ('C:\Music\Album', 'root'), ('nagi-server:server', NULL);
        INSERT INTO Songs VALUES
            ('a', 'C:\Music\A.mp3', NULL, 1, 7, 1),
            ('b', 'D:\B.flac', NULL, 0, 0, 0),
            ('c', '\\host\share\C.mp3', NULL, 1, 2, 0),
            ('d', 'nagi-server:server\D.mp3', 'remote', 1, 1, 0),
            ('e', 'C:\Music\' || char(10) || 'https://invalid', NULL, 1, 1, 0);
        INSERT INTO Playlists VALUES ('p', 'Favorites', NULL), ('s', 'Remote', 'server'), ('n', 'NUL.mix', NULL);
        INSERT INTO PlaylistSongs VALUES ('p', 'a', 1), ('p', 'b', 0.5), ('p', 'd', 2), ('s', 'b', 1), ('n', 'a', 1);
        INSERT INTO ListenHistory VALUES ('a', '2026-01-01 08:00:00', 540000000), ('d', '2026-01-01 08:01:00', 1);
        """;
}
