using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Nagi.Core.Data;
using Nagi.Core.Model;
using Xunit;

namespace Nagi.Core.Tests.Data;

public class DatabaseMigrationTests
{
    [Fact]
    public async Task ReopeningTheProfile_PreservesLibraryAndHistoryIndexes()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.Database.MigrateAsync();
        var song = new Song { Title = "Song", FilePath = @"C:\Music\song.mp3", FolderId = await AddFolderAsync(context) };
        context.Songs.Add(song);
        context.ListenHistory.Add(new ListenHistory { Song = song, IsEligibleForScrobbling = true });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        await context.Database.MigrateAsync();

        var indexes = await LibraryIndexesAsync();
        indexes.Should().Contain(["IX_Songs_FileCreatedDate", "IX_Songs_FileModifiedDate", "IX_Songs_DurationTicks",
            "IX_Songs_LastPlayedDate_PrimaryArtistSortName", "IX_Songs_PlayCount_PrimaryArtistSortName", "IX_Songs_Bpm_PrimaryArtistSortName",
            "IX_Songs_FolderId_DirectoryPathKey", "IX_Songs_FilePathKey", "IX_Songs_TitleSearch", "IX_Songs_PlayCount_IsLoved",
            "IX_Songs_Title_PrimaryArtistName_Id_DurationTicks", "IX_Songs_ServerSongs",
            "IX_Songs_PendingFavorites", "IX_ListenHistory_ContextStats", "IX_ListenHistory_SongStats",
            "IX_ListenHistory_PendingLastFm", "IX_ListenHistory_PendingListenBrainz", "IX_ListenHistory_PendingServer"]);
        indexes.Should().NotContain(["IX_AlbumArtists_AlbumId_Order", "IX_SongArtists_SongId_Order",
            "IX_ListenHistory_ListenTimestampUtc_SongId", "IX_ListenHistory_SongId"]);
        (await context.Songs.AsNoTracking().SingleAsync()).FilePath.Should().Be(song.FilePath);
        (await context.ListenHistory.AsNoTracking().SingleAsync()).IsEligibleForScrobbling.Should().BeTrue();

        Task<List<string>> LibraryIndexesAsync() => context.Database.SqlQueryRaw<string>(
            "SELECT name AS Value FROM sqlite_master WHERE type = 'index' AND tbl_name IN ('Songs', 'SongArtists', 'AlbumArtists', 'ListenHistory')").ToListAsync();
    }

    [Fact]
    public async Task ApplyPendingMigrations_OnAnUpToDateDatabase_DoesNotTakeTheMigrationLock()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = $"nagi-tests-{Guid.NewGuid():N}",
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        var log = new List<string>();
        await using var services = new ServiceCollection()
            .AddDbContextFactory<MusicDbContext>(options => options.UseSqlite(connectionString).LogTo(log.Add))
            .BuildServiceProvider();
        var contextFactory = services.GetRequiredService<IDbContextFactory<MusicDbContext>>();
        await MusicDbContext.ApplyPendingMigrationsAsync(contextFactory);
        log.Should().Contain(line => line.Contains("__EFMigrationsLock"));
        log.Clear();

        await MusicDbContext.ApplyPendingMigrationsAsync(contextFactory);

        log.Should().NotContain(line => line.Contains("__EFMigrationsLock"));
    }

    [Fact]
    public async Task AddingLastFm_PreservesHistoryAndExistingSubmissionState()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20270101184057_LibraryPathKeys");
        var song = new Song { Title = "Song", FilePath = @"C:\Music\song.mp3", FolderId = await AddFolderAsync(context) };
        context.Songs.Add(song);
        await context.SaveChangesAsync();
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO ListenHistory (SongId, ListenTimestampUtc, ContextType, EndReason, ListenDurationTicks,
                                       IsEligibleForScrobbling, IsSubmittedToListenBrainz, IsSubmittedToServer)
            VALUES ({song.Id}, {DateTime.UnixEpoch}, 'Library', 'Finished', 123, 1, 1, 0)
            """);

        await context.Database.MigrateAsync();

        var listen = await context.ListenHistory.SingleAsync();
        listen.SongId.Should().Be(song.Id);
        listen.IsSubmittedToListenBrainz.Should().BeTrue();
        listen.IsSubmittedToServer.Should().BeFalse();
        listen.IsSubmittedToLastFm.Should().BeFalse();
    }

    [Fact]
    public async Task Migrate_FromEmptyDatabase_CreatesTheCurrentSchema()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        var options = new DbContextOptionsBuilder<MusicDbContext>().UseSqlite(connection).Options;
        await using var context = new MusicDbContext(options);

        await context.Database.OpenConnectionAsync();
        context.Database.HasPendingModelChanges().Should().BeFalse();
        await context.Database.MigrateAsync();
        (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();

        var model = context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var sql = context.GetService<ISqlGenerationHelper>();
        foreach (var table in model.Tables)
        {
            await using var command = connection.CreateCommand();
            var tableName = sql.DelimitIdentifier(table.Name);
            var columns = string.Join(", ", table.Columns.Select(c => $"{tableName}.{sql.DelimitIdentifier(c.Name)}"));
            command.CommandText = $"SELECT {columns} FROM {tableName} LIMIT 0";
            await using var reader = await command.ExecuteReaderAsync();
        }
    }

    [Fact]
    public async Task Upgrade_WithCollidingWindowsPaths_RollsBackAndPreservesBothTracks()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20270101180251_LocalFileId");
        var folder = await AddFolderAsync(context);
        var paths = new[] { "C:\\Music\\Café.mp3", "C:\\Music\\CAFÉ.mp3" };
        foreach (var path in paths)
            await context.Database.ExecuteSqlAsync($"""
                INSERT INTO Songs (Id, Title, SortTitle, ArtistName, PrimaryArtistName, PrimaryArtistSortName, FolderId,
                    FilePath, DirectoryPath, DurationTicks, IsLoved, IsLovedSyncPending, PlayCount, SkipCount, TotalListenTimeTicks)
                VALUES ({Guid.NewGuid()}, 'Song', 'Song', '', '', '', {folder}, {path}, 'C:\Music', 0, 1, 0, 12, 0, 0)
                """);

        var error = await Assert.ThrowsAsync<SqliteException>(() => context.Database.MigrateAsync());

        error.SqliteExtendedErrorCode.Should().Be(2067);
        (await context.Songs.Where(s => s.IsLoved && s.PlayCount == 12).Select(s => s.FilePath).ToListAsync())
            .Should().BeEquivalentTo(paths);
        (await context.Database.GetPendingMigrationsAsync()).Should().NotBeEmpty();
    }

    private static async Task<Guid> AddFolderAsync(MusicDbContext context)
    {
        var id = Guid.NewGuid();
        await context.Database.ExecuteSqlAsync($"INSERT INTO Folders (Id, Name, Path) VALUES ({id}, 'Music', 'Music')");
        return id;
    }
}
