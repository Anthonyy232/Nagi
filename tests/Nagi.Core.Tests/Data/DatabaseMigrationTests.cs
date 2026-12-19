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
    public async Task LibraryAndHistoryIndexes_RoundTripWithoutChangingTheLibrary()
    {
        const string previous = "20261209200000_ClearLastFmAndRecheckUnsourcedBiographies";
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);
        var original = await LibraryIndexesAsync();
        var song = new Song { Title = "Song", FilePath = @"C:\Music\song.mp3", FolderId = await AddFolderAsync(context) };
        context.Songs.Add(song);
        context.ListenHistory.Add(new ListenHistory { Song = song, IsEligibleForScrobbling = true });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        await migrator.MigrateAsync("20261213071442_OptimizeLibraryAndHistoryIndexes");

        var indexes = await LibraryIndexesAsync();
        indexes.Should().Contain(["IX_Songs_FileCreatedDate", "IX_Songs_FileModifiedDate", "IX_Songs_DurationTicks",
            "IX_Songs_LastPlayedDate_PrimaryArtistSortName", "IX_Songs_PlayCount_PrimaryArtistSortName", "IX_Songs_Bpm_PrimaryArtistSortName",
            "IX_Songs_FolderId_DirectoryPath", "IX_Songs_FilePath", "IX_Songs_TitleSearch", "IX_Songs_PlayCount_IsLoved",
            "IX_Songs_Title_PrimaryArtistName_Id_DurationTicks", "IX_Songs_ServerSongs",
            "IX_Songs_PendingFavorites", "IX_ListenHistory_ContextStats", "IX_ListenHistory_SongStats",
            "IX_ListenHistory_PendingListenBrainz", "IX_ListenHistory_PendingServer"]);
        indexes.Should().NotContain(["IX_AlbumArtists_AlbumId_Order", "IX_SongArtists_SongId_Order",
            "IX_ListenHistory_ListenTimestampUtc_SongId", "IX_ListenHistory_SongId"]);
        (await context.Songs.AsNoTracking().SingleAsync()).FilePath.Should().Be(song.FilePath);
        (await context.ListenHistory.AsNoTracking().SingleAsync()).IsEligibleForScrobbling.Should().BeTrue();

        await migrator.MigrateAsync(previous);

        (await LibraryIndexesAsync()).Should().BeEquivalentTo(original);
        (await context.Songs.AsNoTracking().SingleAsync()).Id.Should().Be(song.Id);
        (await context.ListenHistory.AsNoTracking().SingleAsync()).SongId.Should().Be(song.Id);

        Task<List<string>> LibraryIndexesAsync() => context.Database.SqlQueryRaw<string>(
            "SELECT name AS Value FROM sqlite_master WHERE type = 'index' AND tbl_name IN ('Songs', 'SongArtists', 'AlbumArtists', 'ListenHistory')").ToListAsync();
    }

    [Fact]
    public async Task Migrate_FromPreviouslyAppliedOrderRemoval_DoesNotRequireBackupTable()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20260112021339_FoldersTable");
        await context.Database.ExecuteSqlRawAsync("DROP TABLE __NagiPlaylistOrderBackup;");

        await context.Database.MigrateAsync();

        (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await context.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM sqlite_master WHERE name = '__NagiPlaylistOrderBackup'").SingleAsync())
            .Should().Be(0);
    }

    [Fact]
    public async Task DowngradeMultiArtist_PreservesPrimaryArtistAndResolvesMissingAlbumArtist()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.Database.MigrateAsync();
        var primary = new Artist { Name = "Primary" };
        var album = new Album { Title = "Collaboration" };
        album.AlbumArtists.Add(new AlbumArtist { Artist = new Artist { Name = "Guest" }, Order = 1 });
        album.AlbumArtists.Add(new AlbumArtist { Artist = primary, Order = 0 });
        context.Albums.AddRange(album, new Album { Title = "Missing artist" });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        await context.GetService<IMigrator>().MigrateAsync("20260115065116_AddMultiArtistAndAlbumArtist");

        (await context.Database.SqlQueryRaw<Guid>(
            "SELECT ArtistId AS Value FROM Albums WHERE Title = 'Collaboration'").SingleAsync()).Should().Be(primary.Id);
        var fallbackId = await context.Database.SqlQueryRaw<Guid>(
            "SELECT ArtistId AS Value FROM Albums WHERE Title = 'Missing artist'").SingleAsync();
        (await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM Artists WHERE Id = {fallbackId}").SingleAsync())
            .Should().Be(1);

        await context.Database.MigrateAsync();
        (await context.AlbumArtists.Where(a => a.AlbumId == album.Id).SingleAsync()).ArtistId.Should().Be(primary.Id);
    }

    [Fact]
    public async Task Migrate_FromOriginalSchema_PreservesLibraryData()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite(connection).Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20250723185305_InitialCreate");
        var artistId = Guid.NewGuid();
        var albumId = Guid.NewGuid();
        var folderId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();
        var songId = Guid.NewGuid();
        var duration = TimeSpan.FromDays(2) + TimeSpan.FromTicks(123456789);
        var now = DateTime.UtcNow;
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO Artists (Id, Name) VALUES ({artistId}, 'The Artist');
            INSERT INTO Albums (Id, Title, ArtistId) VALUES ({albumId}, 'Album', {artistId});
            INSERT INTO Folders (Id, Name, Path) VALUES ({folderId}, 'Music', 'C:\Music');
            INSERT INTO Playlists (Id, Name, DateCreated, DateModified)
                VALUES ({playlistId}, 'Favorites', {now}, {now});
            INSERT INTO Songs (Id, Title, ArtistId, AlbumId, FolderId, Duration, FilePath, IsLoved, PlayCount, SkipCount)
                VALUES ({songId}, 'Song', {artistId}, {albumId}, {folderId}, {duration}, 'C:\Music\song.mp3', 1, 7, 3);
            INSERT INTO PlaylistSongs (PlaylistId, SongId, "Order") VALUES ({playlistId}, {songId}, 17);
            """);

        await context.Database.MigrateAsync();

        var song = await context.Songs.Include(s => s.SongArtists).SingleAsync();
        song.Duration.Should().Be(duration);
        song.DirectoryPath.Should().Be("C:\\Music");
        song.PlayCount.Should().Be(7);
        song.SkipCount.Should().Be(3);
        song.IsLoved.Should().BeTrue();
        song.SongArtists.Should().ContainSingle().Which.ArtistId.Should().Be(artistId);
        (song.SortTitle, song.PrimaryArtistSortName).Should().Be(("song", "artist"));
        (await context.Artists.SingleAsync()).SortName.Should().Be("artist");
        var album = await context.Albums.SingleAsync();
        (album.SortTitle, album.PrimaryArtistSortName).Should().Be(("album", "artist"));
        (await context.PlaylistSongs.SingleAsync()).Order.Should().Be(17);
        (await context.AlbumArtists.SingleAsync()).ArtistId.Should().Be(artistId);

        context.ChangeTracker.Clear();
        await context.GetService<IMigrator>().MigrateAsync("20250723185305_InitialCreate");
        (await context.Database.SqlQueryRaw<TimeSpan>("SELECT Duration AS Value FROM Songs").SingleAsync())
            .Should().Be(duration);
        (await context.Database.SqlQueryRaw<Guid>("SELECT ArtistId AS Value FROM Albums").SingleAsync())
            .Should().Be(artistId);
        (await context.Database.SqlQueryRaw<int>("SELECT \"Order\" AS Value FROM PlaylistSongs").SingleAsync())
            .Should().Be(17);

        await context.Database.MigrateAsync();
        (await context.Songs.SingleAsync()).Duration.Should().Be(duration);
    }

    [Fact]
    public async Task BackfillSortKeys_FillsEmptyKeysAndLeavesBlankNamesBlank()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20261125071358_AddSongTagsAndPinnedViews");
        var folderId = await AddFolderAsync(context);
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO Artists (Id, Name, SortName) VALUES ({Guid.NewGuid()}, 'The Ärtist', ''), ({Guid.NewGuid()}, '', '');
            INSERT INTO Albums (Id, Title, SortTitle, ArtistName, PrimaryArtistName, PrimaryArtistSortName) VALUES
                ({Guid.NewGuid()}, 'An Étude', '', 'The Ärtist', 'The Ärtist', ''),
                ({Guid.NewGuid()}, '', '', '', '', '');
            """);
        foreach (var (file, title, artistSortName) in new[] { ("a", "The Élan", ""), ("b", "", ""), ("c", "", "Ärtist, The") })
            await context.Database.ExecuteSqlAsync($"""
                INSERT INTO Songs (Id, Title, SortTitle, ArtistName, PrimaryArtistName, PrimaryArtistSortName, FolderId, FilePath,
                    DirectoryPath, DurationTicks, IsLoved, IsLovedSyncPending, PlayCount, SkipCount, TotalListenTimeTicks)
                VALUES ({Guid.NewGuid()}, {title}, '', 'The Ärtist', 'The Ärtist', {artistSortName}, {folderId}, {file}, '', 0, 0, 0, 0, 0, 0);
                """);

        await context.Database.MigrateAsync();

        (await context.Artists.ToDictionaryAsync(a => a.Name, a => a.SortName)).Should().Equal(
            new Dictionary<string, string> { ["The Ärtist"] = "ärtist", [""] = "" });
        (await context.Albums.ToDictionaryAsync(a => a.Title, a => (a.SortTitle, a.PrimaryArtistSortName))).Should().Equal(
            new Dictionary<string, (string, string)> { ["An Étude"] = ("étude", "ärtist"), [""] = ("", "") });
        (await context.Songs.ToDictionaryAsync(s => s.FilePath, s => (s.SortTitle, s.PrimaryArtistSortName))).Should().Equal(
            new Dictionary<string, (string, string)>
            {
                ["a"] = ("élan", "ärtist"),
                ["b"] = ("", "ärtist"),
                ["c"] = ("", "Ärtist, The")
            });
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
    public async Task RecheckIncompleteArtistMetadata_ClearsTheCheckOnlyForArtistsMissingABioOrImage()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20261024222916_AddSongReleaseGroupId");
        var checkedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO Artists (Id, Name, SortName, Biography, LocalImageCachePath, MetadataLastCheckedUtc) VALUES
                ({Guid.NewGuid()}, 'Complete', 'Complete', 'Bio', 'image.jpg', {checkedAt}),
                ({Guid.NewGuid()}, 'No bio', 'No bio', NULL, 'image.jpg', {checkedAt}),
                ({Guid.NewGuid()}, 'No image', 'No image', 'Bio', NULL, {checkedAt});
            """);

        await context.GetService<IMigrator>().MigrateAsync("20261024225010_RecheckIncompleteArtistMetadata");

        (await context.Database.SqlQueryRaw<string>("SELECT Name AS Value FROM Artists WHERE MetadataLastCheckedUtc IS NULL")
            .ToListAsync()).Should().BeEquivalentTo("No bio", "No image");
    }

    [Fact]
    public async Task StripLyricsLanguagePrefix_RemovesOnlyALeadingLanguageCode()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20261101215552_AddServerPlaylists");
        var folderId = await AddFolderAsync(context);
        string[] lyrics = ["eng||Words", "EN||Words", "Words || more", "[00:01.00]eng||Words"];
        for (var i = 0; i < lyrics.Length; i++) await AddSongAsync(context, folderId, $"{i}", lyrics[i]);

        await context.Database.MigrateAsync();

        (await context.Songs.OrderBy(s => s.Title).Select(s => s.EmbeddedLyrics!.Text).ToListAsync())
            .Should().Equal("Words", "Words", "Words || more", "[00:01.00]eng||Words");
    }

    [Fact]
    public async Task MoveEmbeddedLyrics_FinishesOnTheNextLaunchAfterACrashBetweenAnyTwoCommits()
    {
        string[] steps;
        await using (var scriptContext = new MusicDbContext(
                         new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options))
            steps = scriptContext.GetService<IMigrator>()
                .GenerateScript("20261128120000_BackfillSortKeys", "20261202085409_DropSongsLyricsColumn")
                .Split("COMMIT;");

        steps.Length.Should().BeGreaterThan(1, "the migration script must include a commit to simulate a crash");
        for (var committed = 1; committed < steps.Length; committed++)
        {
            await using var context = new MusicDbContext(
                new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
            await context.Database.OpenConnectionAsync();
            await context.GetService<IMigrator>().MigrateAsync("20261128120000_BackfillSortKeys");
            var folderId = await AddFolderAsync(context);
            var songId = await AddSongAsync(context, folderId, "Words", "Words");
            await AddSongAsync(context, folderId, "Empty", "");
            await AddSongAsync(context, folderId, "None");
            var beforeCrash = string.Concat(steps.Take(committed).Select(step => step + "COMMIT;"));
            await context.Database.ExecuteSqlRawAsync(beforeCrash);

            await context.Database.MigrateAsync();

            (await context.Set<EmbeddedLyrics>().ToDictionaryAsync(l => l.SongId, l => l.Text))
                .Should().Equal(new Dictionary<Guid, string> { [songId] = "Words" });
            (await context.Songs.CountAsync()).Should().Be(3);
            (await context.Database.SqlQueryRaw<string>(
                "SELECT name AS Value FROM sqlite_master WHERE tbl_name = 'Songs' AND name = 'IX_Songs_FilePath'").ToListAsync())
                .Should().ContainSingle();
        }
    }

    [Fact]
    public async Task RecordBiographySource_MovesTheWikipediaCreditOutOfStoredBiographiesInAnyLanguage()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20261107031219_StripLyricsLanguagePrefix");
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO Artists (Id, Name, SortName, Biography) VALUES
                ('00000000-0000-0000-0000-000000000001', 'German', 'German',
                 'Eine Band.' || char(10) || char(10) || 'Aus Wikipedia, unter der Lizenz CC BY-SA.'),
                ('00000000-0000-0000-0000-000000000002', 'Turkish', 'Turkish',
                 'Bir grup.' || char(10) || char(10) || 'Vikipedi''den, CC BY-SA lisansı altında.'),
                ('00000000-0000-0000-0000-000000000003', 'Other', 'Other', 'A band, from Wikipedia, under the CC BY-SA license.');
            """);

        await context.Database.MigrateAsync();

        (await context.Artists.OrderBy(a => a.Name).Select(a => new { a.Biography, a.BiographySource }).ToListAsync())
            .Should().Equal(
                new { Biography = (string?)"Eine Band.", BiographySource = (string?)"wikipedia" },
                new { Biography = (string?)"A band, from Wikipedia, under the CC BY-SA license.", BiographySource = (string?)null },
                new { Biography = (string?)"Bir grup.", BiographySource = (string?)"wikipedia" });

        await context.GetService<IMigrator>().MigrateAsync("20261107031219_StripLyricsLanguagePrefix");

        (await context.Database.SqlQueryRaw<string>("SELECT Biography AS Value FROM Artists WHERE Name = 'German'").SingleAsync())
            .Should().Be("Eine Band.\n\nFrom Wikipedia, under the CC BY-SA license.");
    }

    [Fact]
    public async Task ClearLastFmAndRecheckUnsourcedBiographies_ClearsLastFmTextAndRechecksUnsourcedBiographies()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20261209164226_DropListenHistoryIsScrobbled");
        var checkedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO Artists (Id, Name, SortName, Biography, BiographySource, MetadataLastCheckedUtc) VALUES
                ({Guid.NewGuid()}, 'Last.fm', '', 'A band.', 'lastfm', {checkedAt}),
                ({Guid.NewGuid()}, 'Placeholder', '', 'No biography available for this artist.', NULL, {checkedAt}),
                ({Guid.NewGuid()}, 'Link only', '', '<a href="https://www.last.fm/music/X">Read more on Last.fm</a>', NULL, {checkedAt}),
                ({Guid.NewGuid()}, 'Wikipedia', '', 'A band.', 'wikipedia', {checkedAt}),
                ({Guid.NewGuid()}, 'TheAudioDB', '', 'A band.', 'theaudiodb', {checkedAt}),
                ({Guid.NewGuid()}, 'Unsourced', '', 'A band.', NULL, {checkedAt}),
                ({Guid.NewGuid()}, 'No bio', '', NULL, NULL, {checkedAt});
            """);

        await context.Database.MigrateAsync();

        (await context.Artists.ToDictionaryAsync(a => a.Name, a => (a.Biography, a.BiographySource, a.MetadataLastCheckedUtc)))
            .Should().Equal(new Dictionary<string, (string?, string?, DateTime?)>
            {
                ["Last.fm"] = (null, null, null),
                ["Placeholder"] = (null, null, null),
                ["Link only"] = (null, null, null),
                ["Wikipedia"] = ("A band.", "wikipedia", checkedAt),
                ["TheAudioDB"] = ("A band.", "theaudiodb", checkedAt),
                ["Unsourced"] = ("A band.", null, null),
                ["No bio"] = (null, null, checkedAt)
            });
    }

    [Fact]
    public async Task RemapSmartPlaylistSortOrder_KeepsEachPlaylistsSort()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20261107031219_StripLyricsLanguagePrefix");
        var saved = new Dictionary<string, int>
        {
            ["Title"] = 0,
            ["Artist"] = 2,
            ["Album desc"] = 5,
            ["Year"] = 6,
            ["Date added desc"] = 13,
            ["Track number"] = 14,
            ["Duration"] = 16,
            ["Random"] = 22
        };
        foreach (var (name, sortOrder) in saved)
            await context.Database.ExecuteSqlAsync($"""
                INSERT INTO SmartPlaylists (Id, Name, DateCreated, DateModified, MatchAllRules, SortOrder)
                VALUES ({Guid.NewGuid()}, {name}, '2026-01-01', '2026-01-01', 1, {sortOrder})
                """);

        await context.Database.MigrateAsync();

        (await context.SmartPlaylists.ToDictionaryAsync(p => p.Name, p => p.SortOrder)).Should().Equal(
            new Dictionary<string, SongSortOrder>
            {
                ["Title"] = SongSortOrder.TitleAsc,
                ["Artist"] = SongSortOrder.ArtistAsc,
                ["Album desc"] = SongSortOrder.AlbumDesc,
                ["Year"] = SongSortOrder.YearAsc,
                ["Date added desc"] = SongSortOrder.DateAddedDesc,
                ["Track number"] = SongSortOrder.TrackNumberAsc,
                ["Duration"] = SongSortOrder.DurationAsc,
                ["Random"] = SongSortOrder.Random
            });
    }

    [Fact]
    public async Task StoreEnumsByName_KeepsEveryStoredEnumAndGoesBack()
    {
        await using var context = new MusicDbContext(
            new DbContextOptionsBuilder<MusicDbContext>().UseSqlite("Data Source=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.GetService<IMigrator>().MigrateAsync("20261124025217_AddArtistSortTags");
        var folderId = await AddFolderAsync(context);
        var songId = await AddSongAsync(context, folderId, "Song");
        var playlistId = Guid.NewGuid();
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO SmartPlaylists (Id, Name, DateCreated, DateModified, MatchAllRules, SortOrder)
            VALUES ({playlistId}, 'Recent', '2026-01-01', '2026-01-01', 1, 25);
            INSERT INTO SmartPlaylistRules (Id, SmartPlaylistId, Field, Operator, "Order")
            VALUES ({Guid.NewGuid()}, {playlistId}, 22, 13, 0);
            INSERT INTO MusicServers (FolderId, Kind, BaseUrl, UserName, UserId, UsesApiKey)
            VALUES ({folderId}, 1, 'https://jellyfin.example', 'me', 'id', 0);
            INSERT INTO ListenHistory (SongId, ListenTimestampUtc, EndReason, ContextType, ListenDurationTicks,
                IsEligibleForScrobbling, IsScrobbled, IsSubmittedToListenBrainz, IsSubmittedToServer)
            VALUES ({songId}, '2026-01-01', 2, 8, 0, 0, 0, 0, 0);
            """);

        await context.Database.MigrateAsync();

        (await context.SmartPlaylists.SingleAsync()).SortOrder.Should().Be(SongSortOrder.FileModifiedDateDesc);
        var rule = await context.SmartPlaylistRules.SingleAsync();
        (rule.Field, rule.Operator).Should().Be((SmartPlaylistField.FileModifiedDate, SmartPlaylistOperator.IsInTheLast));
        (await context.MusicServers.SingleAsync()).Kind.Should().Be(MusicServerKind.Jellyfin);
        var listen = await context.ListenHistory.SingleAsync();
        (listen.EndReason, listen.ContextType).Should().Be((PlaybackEndReason.PausedAndAbandoned, PlaybackContextType.Transient));

        await context.GetService<IMigrator>().MigrateAsync("20261124025217_AddArtistSortTags");

        (await context.Database.SqlQueryRaw<string>("""
            SELECT SortOrder || ' ' || Field || ' ' || Operator || ' ' || Kind || ' ' || EndReason || ' ' || ContextType AS Value
            FROM SmartPlaylists, SmartPlaylistRules, MusicServers, ListenHistory
            """).SingleAsync()).Should().Be("25 22 13 1 2 8");
    }

    private static async Task<Guid> AddFolderAsync(MusicDbContext context)
    {
        var id = Guid.NewGuid();
        await context.Database.ExecuteSqlAsync($"INSERT INTO Folders (Id, Name, Path) VALUES ({id}, 'Music', 'Music')");
        return id;
    }

    private static async Task<Guid> AddSongAsync(MusicDbContext context, Guid folderId, string title, string? lyrics = null)
    {
        var id = Guid.NewGuid();
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO Songs (Id, Title, SortTitle, ArtistName, PrimaryArtistName, PrimaryArtistSortName, FolderId, FilePath,
                DirectoryPath, DurationTicks, IsLoved, IsLovedSyncPending, PlayCount, SkipCount, TotalListenTimeTicks, Lyrics)
            VALUES ({id}, {title}, {title}, '', '', '', {folderId}, {title}, '', 0, 0, 0, 0, 0, 0, {lyrics});
            """);
        return id;
    }
}
