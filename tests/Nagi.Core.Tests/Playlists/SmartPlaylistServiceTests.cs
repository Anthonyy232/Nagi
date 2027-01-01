using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Model;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Artwork;
using Nagi.Core.Library;
using Nagi.Core.Platform;
using Nagi.Core.Playlists;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Playlists;

public class SmartPlaylistServiceTests : IDisposable
{
    private readonly DbContextFactoryTestHelper _dbHelper;
    private readonly ILogger<SmartPlaylistService> _logger;
    private readonly IFileSystemService _fileSystem;
    private readonly IPathConfiguration _pathConfig;
    private readonly IImageProcessor _imageProcessor;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
    private readonly SmartPlaylistService _service;

    public SmartPlaylistServiceTests()
    {
        _dbHelper = new DbContextFactoryTestHelper();
        _logger = Substitute.For<ILogger<SmartPlaylistService>>();
        _fileSystem = Substitute.For<IFileSystemService>();
        _pathConfig = Substitute.For<IPathConfiguration>();
        _imageProcessor = Substitute.For<IImageProcessor>();

        _pathConfig.PlaylistImageCachePath.Returns("C:\\cache\\playlists");

        _service = new SmartPlaylistService(_dbHelper.ContextFactory, _fileSystem, _pathConfig, _imageProcessor, TestSettings.Create(),
            _logger, _time);

        SeedTestData();
    }

    public void Dispose()
    {
        _dbHelper.Dispose();
    }

    private void SeedTestData()
    {
        using var context = _dbHelper.ContextFactory.CreateDbContext();

        var folder = new Folder { Name = "Music", Path = "C:\\Music" };
        var artist = new Artist { Name = "Test Artist" };
        var genreRock = new Genre { Name = "Rock" };
        var genrePop = new Genre { Name = "Pop" };

        var song1 = new Song
        {
            Title = "Song One",
            SongArtists = new List<SongArtist> { new SongArtist { Artist = artist, Order = 0 } },
            Folder = folder,
            FilePath = "C:\\Music\\song1.mp3",
            PlayCount = 100,
            IsLoved = true
        };
        song1.Genres.Add(genreRock);

        var song2 = new Song
        {
            Title = "Song Two",
            SongArtists = new List<SongArtist> { new SongArtist { Artist = artist, Order = 0 } },
            Folder = folder,
            FilePath = "C:\\Music\\song2.mp3",
            PlayCount = 50,
            IsLoved = false
        };
        song2.Genres.Add(genrePop);

        var song3 = new Song
        {
            Title = "Song Three",
            SongArtists = new List<SongArtist> { new SongArtist { Artist = artist, Order = 0 } },
            Folder = folder,
            FilePath = "C:\\Music\\song3.mp3",
            PlayCount = 200,
            IsLoved = true
        };
        song3.Genres.Add(genreRock);

        song1.SyncDenormalizedFields();
        song2.SyncDenormalizedFields();
        song3.SyncDenormalizedFields();

        context.Genres.AddRange(genreRock, genrePop);
        context.Songs.AddRange(song1, song2, song3);
        context.SaveChanges();
    }

    [Theory]
    [InlineData("My Playlist")]
    [InlineData("MY PLAYLIST")]
    public async Task CreateSmartPlaylistAsync_DuplicateName_ThrowsNameTaken(string name)
    {
        await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "My Playlist" });
        var save = () => _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = name });

        await save.Should().ThrowAsync<PlaylistNameTakenException>();
        (await _service.GetAllSmartPlaylistsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task DeleteSmartPlaylistAsync_RemovesThePlaylistItsRulesAndCover()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist
        {
            Name = "With Rules",
            Rules =
            [
                new SmartPlaylistRule { Field = SmartPlaylistField.Title, Operator = SmartPlaylistOperator.Contains, Value = "test" },
                new SmartPlaylistRule { Field = SmartPlaylistField.PlayCount, Operator = SmartPlaylistOperator.GreaterThan, Value = "10" }
            ]
        });

        var cover = Path.Combine(_pathConfig.PlaylistImageCachePath, $"{playlist.Id}.custom.jpg");
        _fileSystem.DirectoryExists(_pathConfig.PlaylistImageCachePath).Returns(true);
        _fileSystem.FileExists(cover).Returns(true);

        (await _service.DeleteSmartPlaylistAsync(playlist.Id)).Should().BeTrue();

        _fileSystem.Received(1).DeleteFile(cover);
        (await _service.GetSmartPlaylistByIdAsync(playlist.Id)).Should().BeNull();
        using var context = _dbHelper.ContextFactory.CreateDbContext();
        var rules = await context.SmartPlaylistRules
            .Where(r => r.SmartPlaylistId == playlist.Id)
            .ToListAsync();
        rules.Should().BeEmpty();
    }

    [Fact]
    public async Task GetRandomSmartPlaylistIdAsync_ReturnsNullWhenEmptyElseAStoredId()
    {
        (await _service.GetRandomSmartPlaylistIdAsync()).Should().BeNull();

        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Test Smart" });

        (await _service.GetRandomSmartPlaylistIdAsync()).Should().Be(playlist.Id);
    }

    [Fact]
    public async Task UnknownPlaylist_EveryOperationReportsNotFound()
    {
        var id = Guid.NewGuid();

        (await _service.GetSmartPlaylistByIdAsync(id)).Should().BeNull();
        (await _service.DeleteSmartPlaylistAsync(id)).Should().BeFalse();
        (await _service.RenameSmartPlaylistAsync(id, "New Name")).Should().BeFalse();
        (await _service.UpdateSmartPlaylistCoverAsync(id, @"C:\cover.jpg")).Should().BeFalse();
        (await _service.SetSortOrderAsync(id, SongSortOrder.PlayCountDesc)).Should().BeFalse();
        (await _service.UpdateSmartPlaylistAsync(new SmartPlaylist { Id = id, Name = "Missing" })).Should().BeNull();
        (await CountAsync(id)).Should().Be(0);
        (await _service.GetMatchingSongIdsAsync(id)).Should().BeEmpty();
        var page = await _service.GetMatchingSongsPagedAsync(id, 1, 10);
        page.Items.Should().BeEmpty();
        page.TotalCount.Should().Be(0);
        (await _service.GetAllMatchingSongCountsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task SetSortOrderAsync_TellsPlaylistListsAboutTheNewModificationDate()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Sorted" });
        _time.Advance(TimeSpan.FromMinutes(1));
        var changed = false;
        PlaylistUpdatedEventArgs? update = null;
        _service.PlaylistsChanged += (_, _) => changed = true;
        _service.PlaylistUpdated += (_, args) => update = args;

        (await _service.SetSortOrderAsync(playlist.Id, SongSortOrder.PlayCountDesc)).Should().BeTrue();

        changed.Should().BeTrue();
        var stored = await _service.GetSmartPlaylistByIdAsync(playlist.Id);
        stored!.SortOrder.Should().Be(SongSortOrder.PlayCountDesc);
        stored.DateModified.Should().Be(_time.GetUtcNow().UtcDateTime);
        update!.DateModified.Should().Be(stored.DateModified);
    }

    [Fact]
    public async Task GetSmartPlaylistByIdAsync_IncludesRulesOrderedByOrder()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "With Ordered Rules" });
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.SmartPlaylistRules.AddRange(
                new SmartPlaylistRule
                {
                    Id = new Guid("00000000-0000-0000-0000-000000000001"),
                    SmartPlaylistId = playlist.Id,
                    Field = SmartPlaylistField.Title,
                    Operator = SmartPlaylistOperator.Contains,
                    Value = "a",
                    Order = 1
                },
                new SmartPlaylistRule
                {
                    Id = new Guid("00000000-0000-0000-0000-000000000002"),
                    SmartPlaylistId = playlist.Id,
                    Field = SmartPlaylistField.Artist,
                    Operator = SmartPlaylistOperator.Is,
                    Value = "b",
                    Order = 0
                });
            await context.SaveChangesAsync();
        }

        var result = await _service.GetSmartPlaylistByIdAsync(playlist.Id);

        result!.Rules.Select(rule => rule.Field).Should().Equal(SmartPlaylistField.Artist, SmartPlaylistField.Title);
    }

    [Fact]
    public async Task RenameSmartPlaylistAsync_ValidNewName_SavesItTrimmed()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Original Name" });
        PlaylistUpdatedEventArgs? update = null;
        _service.PlaylistUpdated += (_, args) => update = args;
        var result = await _service.RenameSmartPlaylistAsync(playlist!.Id, "  New Name  ");

        result.Should().BeTrue();

        var fetched = await _service.GetSmartPlaylistByIdAsync(playlist.Id);
        fetched!.Name.Should().Be("New Name");
        update.Should().NotBeNull();
        update!.DateModified.Should().Be(fetched.DateModified);
    }

    [Theory]
    [InlineData("My Playlist")]
    [InlineData("MY PLAYLIST")]
    public async Task RenameSmartPlaylistAsync_DuplicateName_ThrowsNameTaken(string name)
    {
        await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "My Playlist" });
        var toRename = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Another Playlist" });

        var rename = () => _service.RenameSmartPlaylistAsync(toRename.Id, name);

        await rename.Should().ThrowAsync<PlaylistNameTakenException>();
    }

    [Fact]
    public async Task CreateOrRename_WithABlankName_ThrowsArgumentException()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Test" });

        await Assert.ThrowsAsync<ArgumentException>(() => _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "   " }));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.RenameSmartPlaylistAsync(playlist.Id, ""));
    }

    [Fact]
    public async Task UpdateSmartPlaylistCoverAsync_ValidPlaylist_UpdatesCover()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Cover Test" });
        const string localPath = "C:\\cover.jpg";
        _fileSystem.ReadAllBytesAsync(localPath).Returns(new byte[] { 1, 2, 3 });
        _imageProcessor.ProcessImageBytesAsync(Arg.Any<byte[]>()).Returns(new byte[] { 4, 5, 6 });
        _fileSystem.FileExists(localPath).Returns(true);
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(true);

        var expectedPath = Path.Combine("C:\\cache\\playlists", $"{playlist!.Id}.custom.jpg");
        _fileSystem.FileExists(expectedPath).Returns(true);

        PlaylistUpdatedEventArgs? update = null;
        _service.PlaylistUpdated += (_, args) => update = args;
        var result = await _service.UpdateSmartPlaylistCoverAsync(playlist.Id, localPath);

        result.Should().BeTrue();

        var fetched = await _service.GetSmartPlaylistByIdAsync(playlist.Id);
        fetched!.CoverImageUri.Should().Be(expectedPath);
        update.Should().NotBeNull();
        update!.CoverImageUri.Should().Be(expectedPath);
        update.DateModified.Should().Be(fetched.DateModified);
        _fileSystem.Received(1).MoveFile(Arg.Is<string>(path => path.EndsWith(".tmp")), expectedPath, true);
    }

    [Fact]
    public async Task GetMatchingSongsPagedAsync_SearchMatchesGenresLikeTheLibrary()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Genre Search" });

        var songs = (await _service.GetMatchingSongsPagedAsync(playlist.Id, 1, 50, "pop")).Items;

        songs.Should().ContainSingle().Which.Title.Should().Be("Song Two");
    }

    [Theory]
    [InlineData(1, "Song One", "Song Three")]
    [InlineData(2, "Song Two")]
    [InlineData(int.MaxValue)]
    public async Task GetMatchingSongsPagedAsync_ReturnsExpectedPage(int page, params string[] expectedTitles)
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Paged Test" });

        var result = await _service.GetMatchingSongsPagedAsync(playlist!.Id, page, 2);

        result.Items.Select(song => song.Title).Should().Equal(expectedTitles);
        result.TotalCount.Should().Be(3);
        result.PageNumber.Should().Be(page);
        result.PageSize.Should().Be(2);
        result.TotalPages.Should().Be(2);
    }

    [Fact]
    public async Task FilteredPages_KeepTheSavedTagOrderAndRespectOverridesAcrossTies()
    {
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var folder = await context.Folders.SingleAsync();
        context.Songs.AddRange(Enumerable.Range(1, 18).Select(i => new Song
        {
            Title = $"Live {i}",
            Folder = folder,
            FilePath = Path.Combine(folder.Path, $"Live {i}.mp3"),
            PlayCount = i % 3,
            Tags = SongTags.Serialize(new Dictionary<string, string> { ["ENERGY"] = (i % 5).ToString(CultureInfo.InvariantCulture) })
        }));
        await context.SaveChangesAsync();
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist
        {
            Name = "Live",
            SortOrder = SongSortOrder.TagAsc,
            SortTag = "ENERGY",
            Rules = [new() { Field = SmartPlaylistField.PlayCount, Operator = SmartPlaylistOperator.GreaterThan, Value = "0" }]
        });

        foreach (var order in new SongSortOrder?[] { null, SongSortOrder.TagDesc, SongSortOrder.PlayCountDesc })
        {
            var ids = await _service.GetMatchingSongIdsAsync(playlist.Id, "Live", order);
            ids.Should().HaveCount(12);
            var page = 1;
            foreach (var expected in ids.Chunk(2))
            {
                var result = await _service.GetMatchingSongsPagedAsync(playlist.Id, page++, 2, "Live", order);
                result.TotalCount.Should().Be(ids.Count);
                result.Items.Select(s => s.Id).Should().Equal(expected);
            }
        }
    }

    [Fact]
    public async Task LargePages_ApplyTheRulesBeforeFindingTheFirstTieInEitherDirection()
    {
        await using var context = _dbHelper.ContextFactory.CreateDbContext();
        var folderId = await context.Folders.Select(f => f.Id).SingleAsync();
        await context.Database.ExecuteSqlAsync($"""
            WITH RECURSIVE tracks(i) AS (VALUES (1) UNION ALL SELECT i + 1 FROM tracks WHERE i < 6000)
            INSERT INTO Songs (Id, Title, SortTitle, ArtistName, PrimaryArtistName, PrimaryArtistSortName, FolderId,
                FilePath, DirectoryPath, DurationTicks, IsLoved, IsLovedSyncPending, PlayCount, SkipCount, TotalListenTimeTicks)
            SELECT printf('00000000-0000-0000-0000-%012d', i), 'Song ' || i, 'Song ' || i, '',
                'Artist ' || (i % 7), 'Artist ' || (i % 7), {folderId}, i || '.mp3', '', i % 11, 0, 0, i % 10, 0, 0
            FROM tracks
            """);
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist
        {
            Name = "Frequent",
            Rules = [new() { Field = SmartPlaylistField.PlayCount, Operator = SmartPlaylistOperator.GreaterThan, Value = "0" }]
        });

        foreach (var order in new[] { SongSortOrder.DurationAsc, SongSortOrder.PlayCountDesc })
        {
            var ids = await _service.GetMatchingSongIdsAsync(playlist.Id, sortOrder: order);
            ids.Should().HaveCount(5403);
            foreach (var page in new[] { 8, 49 })
            {
                var result = await _service.GetMatchingSongsPagedAsync(playlist.Id, page, 97, sortOrder: order);
                result.TotalCount.Should().Be(ids.Count);
                result.Items.Select(s => s.Id).Should().Equal(ids.Skip((page - 1) * 97).Take(97));
            }
        }
    }

    [Fact]
    public async Task RandomOrder_WithASeed_PagesAndIdsAgree()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Shuffled", SortOrder = SongSortOrder.Random });

        var ids = await _service.GetMatchingSongIdsAsync(playlist.Id, shuffleSeed: 42);
        var paged = new List<Guid>();
        for (var page = 1; page <= 3; page++)
            paged.AddRange((await _service.GetMatchingSongsPagedAsync(playlist.Id, page, 1, shuffleSeed: 42)).Items.Select(song => song.Id));

        ids.Should().HaveCount(3);
        paged.Should().Equal(ids);
        (await _service.GetMatchingSongIdsAsync(playlist.Id, shuffleSeed: 42)).Should().Equal(ids);
    }

    [Theory]
    [InlineData(0, -5, 1, 1)]
    [InlineData(1, 100_000, 1, Paging.MaxPageSize)]
    public async Task GetMatchingSongsPagedAsync_InvalidPaging_SanitizesToValidValues(int page, int pageSize,
        int expectedPage, int expectedPageSize)
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Invalid Page Test" });

        var result = await _service.GetMatchingSongsPagedAsync(playlist!.Id, page, pageSize);

        result.PageNumber.Should().Be(expectedPage);
        result.PageSize.Should().Be(expectedPageSize);
    }

    [Fact]
    public async Task GetMatchingSongCountAsync_ReturnsCorrectCount()
    {
        var playlist = new SmartPlaylist
        {
            Name = "Object Test",
            Rules =
            {
                new SmartPlaylistRule
                {
                    Field = SmartPlaylistField.Genre,
                    Operator = SmartPlaylistOperator.Is,
                    Value = "Rock"
                }
            }
        };

        var cancelledCount = () => _service.GetMatchingSongCountAsync(playlist, token: new CancellationToken(true));
        await cancelledCount.Should().ThrowAsync<OperationCanceledException>();

        var count = await _service.GetMatchingSongCountAsync(playlist);

        count.Should().Be(2);
    }

    [Fact]
    public async Task GetAllMatchingSongCountsAsync_ReturnsCountsForAllPlaylists()
    {
        var playlist1 = await _service.CreateSmartPlaylistAsync(new SmartPlaylist
        {
            Name = "All Count 1",
            Rules =
            [
                new SmartPlaylistRule { Field = SmartPlaylistField.IsLoved, Operator = SmartPlaylistOperator.IsTrue, Value = null }
            ]
        });

        var playlist2 = await _service.CreateSmartPlaylistAsync(new SmartPlaylist
        {
            Name = "All Count 2",
            Rules =
            [
                new SmartPlaylistRule { Field = SmartPlaylistField.Genre, Operator = SmartPlaylistOperator.Is, Value = "Pop" }
            ]
        });

        var counts = await _service.GetAllMatchingSongCountsAsync();

        counts.Should().HaveCount(2);
        counts[playlist1.Id].Should().Be(2);
        counts[playlist2.Id].Should().Be(1);
    }

    [Fact]
    public async Task CreateSmartPlaylistAsync_NotifiesAfterSavingCompleteDraft()
    {
        var draft = new SmartPlaylist
        {
            Name = "Configured playlist",
            MatchAllRules = false,
            SortOrder = SongSortOrder.PlayCountDesc,
            Rules =
            [
                new SmartPlaylistRule { Field = SmartPlaylistField.Genre, Operator = SmartPlaylistOperator.Is, Value = " Rock " },
                new SmartPlaylistRule { Field = SmartPlaylistField.PlayCount, Operator = SmartPlaylistOperator.GreaterThan, Value = "150" }
            ]
        };
        var originalRuleId = draft.Rules.First().Id;
        var notifications = 0;
        _service.PlaylistsChanged += (_, _) =>
        {
            notifications++;
            using var context = _dbHelper.ContextFactory.CreateDbContext();
            var stored = context.SmartPlaylists.Include(p => p.Rules).Single();
            stored.MatchAllRules.Should().BeFalse();
            stored.SortOrder.Should().Be(SongSortOrder.PlayCountDesc);
            stored.Rules.Should().HaveCount(2);
        };

        var saved = await _service.CreateSmartPlaylistAsync(draft);

        notifications.Should().Be(1);
        saved.Rules.Select(rule => rule.Order).Should().Equal(0, 1);
        saved.Rules.First().Value.Should().Be("Rock");
        draft.Rules.First().Id.Should().Be(originalRuleId);
        draft.Rules.First().Value.Should().Be(" Rock ");
        (await CountAsync(saved.Id)).Should().Be(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveSmartPlaylistAsync_RuleInsertFails_RollsBackAndDoesNotNotify(bool isNew)
    {
        var draft = new SmartPlaylist
        {
            Name = "Original",
            Rules = [new SmartPlaylistRule { Field = SmartPlaylistField.Title, Operator = SmartPlaylistOperator.Contains, Value = "One" }]
        };
        if (!isNew)
            draft = await _service.CreateSmartPlaylistAsync(draft);
        draft.Name = "Changed";
        draft.MatchAllRules = false;
        draft.Rules.Single().Value = "Two";

        using (var context = _dbHelper.ContextFactory.CreateDbContext())
            await context.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail_rule_insert BEFORE INSERT ON SmartPlaylistRules
                BEGIN SELECT RAISE(ABORT, 'Test rule failure'); END;
                """);
        var notifications = 0;
        _service.PlaylistsChanged += (_, _) => notifications++;
        _service.PlaylistUpdated += (_, _) => notifications++;
        Func<Task> save = async () =>
        {
            if (isNew) await _service.CreateSmartPlaylistAsync(draft);
            else await _service.UpdateSmartPlaylistAsync(draft);
        };

        await save.Should().ThrowAsync<DbUpdateException>();

        notifications.Should().Be(0);
        var playlists = await _service.GetAllSmartPlaylistsAsync();
        if (isNew)
            playlists.Should().BeEmpty();
        else
        {
            var stored = playlists.Should().ContainSingle().Subject;
            stored.Name.Should().Be("Original");
            stored.MatchAllRules.Should().BeTrue();
            stored.Rules.Should().ContainSingle().Which.Value.Should().Be("One");
        }
    }

    [Fact]
    public async Task UpdateSmartPlaylistAsync_SavesDraftAndReplacesRules()
    {
        var created = _time.GetUtcNow().UtcDateTime;
        var draft = await _service.CreateSmartPlaylistAsync(new SmartPlaylist
        {
            Name = "Replace rules",
            Rules = [new SmartPlaylistRule { Field = SmartPlaylistField.IsLoved, Operator = SmartPlaylistOperator.IsTrue }]
        });
        var oldRuleId = draft.Rules.Single().Id;
        _time.Advance(TimeSpan.FromMinutes(1));
        draft.Name = "Updated Name";
        draft.Description = "Updated Description";
        draft.MatchAllRules = false;
        draft.SortOrder = SongSortOrder.TagDesc;
        draft.SortTag = " mood ";
        draft.IsPinned = true;
        draft.Rules =
        [
            new SmartPlaylistRule { Field = SmartPlaylistField.Genre, TagName = "ignored", Operator = SmartPlaylistOperator.Is, Value = "Pop" },
            new SmartPlaylistRule { Field = SmartPlaylistField.Tag, TagName = "My \"Mood\"", Operator = SmartPlaylistOperator.Is, Value = "Calm" }
        ];
        PlaylistUpdatedEventArgs? update = null;
        _service.PlaylistUpdated += (_, args) => update = args;

        var saved = await _service.UpdateSmartPlaylistAsync(draft);

        saved!.Id.Should().Be(draft.Id);
        saved.DateCreated.Should().Be(created);
        saved.DateModified.Should().Be(_time.GetUtcNow().UtcDateTime);
        var fetched = await _service.GetSmartPlaylistByIdAsync(draft.Id);
        fetched!.Rules.Select(rule => (rule.Value, rule.TagName)).Should().Equal(("Pop", null), ("Calm", "MY MOOD"));
        fetched.Name.Should().Be("Updated Name");
        fetched.Description.Should().Be("Updated Description");
        fetched.MatchAllRules.Should().BeFalse();
        fetched.SortOrder.Should().Be(SongSortOrder.TagDesc);
        fetched.SortTag.Should().Be("MOOD");
        (await _service.GetPinnedSmartPlaylistsAsync()).Should().ContainSingle().Which.Id.Should().Be(draft.Id);
        update.Should().NotBeNull();
        update!.DateModified.Should().Be(fetched.DateModified);
        using var context = _dbHelper.ContextFactory.CreateDbContext();
        (await context.SmartPlaylistRules.AnyAsync(rule => rule.Id == oldRuleId)).Should().BeFalse();
        (await CountAsync(saved.Id)).Should().Be(1);
    }

    [Fact]
    public async Task GetMatchingSongCountAsync_DraftCountsWhatTheSavedPlaylistMatches()
    {
        var draft = new SmartPlaylist
        {
            Name = "Draft",
            Rules = [new SmartPlaylistRule { Field = SmartPlaylistField.Title, Operator = SmartPlaylistOperator.Is, Value = "  Song One " }]
        };

        var draftCount = await _service.GetMatchingSongCountAsync(draft);
        var saved = await _service.CreateSmartPlaylistAsync(draft);

        draftCount.Should().Be(1);
        (await _service.GetMatchingSongsPagedAsync(saved.Id, 1, 50)).TotalCount.Should().Be(draftCount);
    }

    [Fact]
    public async Task SaveSmartPlaylistAsync_LocalizedRules_RemainStableAfterCultureChange()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var saved = await _service.CreateSmartPlaylistAsync(new SmartPlaylist
            {
                Name = "Localized rules",
                Rules =
                [
                    new SmartPlaylistRule { Field = SmartPlaylistField.Duration, Operator = SmartPlaylistOperator.LessThan, Value = "180,5" },
                    new SmartPlaylistRule { Field = SmartPlaylistField.DateAdded, Operator = SmartPlaylistOperator.GreaterThan, Value = "01.02.2020" }
                ]
            });

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var reloaded = (await _service.GetSmartPlaylistByIdAsync(saved.Id))!;
            reloaded.Rules.First().Value.Should().Be("180.5");
            SmartPlaylistRuleValue.TryParseDate(reloaded.Rules.Last().Value, out var date).Should().BeTrue();
            date.Should().Be(new DateTime(2020, 2, 1));
            (await CountAsync(saved.Id)).Should().Be(3);

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var display = SmartPlaylistRuleValue.ToDisplayValue(SmartPlaylistField.Duration, SmartPlaylistOperator.LessThan, reloaded.Rules.First().Value);
            display.Should().Be("180,5");
            SmartPlaylistRuleValue.ToDisplayValue(SmartPlaylistField.DateAdded, SmartPlaylistOperator.GreaterThan, reloaded.Rules.Last().Value)
                .Should().Be("01.02.2020");
            SmartPlaylistRuleValue.ToStoredValue(SmartPlaylistField.Duration, SmartPlaylistOperator.LessThan, display)
                .Should().Be("180.5");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public async Task UpdateSmartPlaylistCoverAsync_UnreadableFile_KeepsExistingCover()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Cover failure" });
        const string existingPath = @"C:\cache\playlists\existing.jpg";
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var stored = await context.SmartPlaylists.FindAsync(playlist.Id);
            stored!.CoverImageUri = existingPath;
            await context.SaveChangesAsync();
        }
        const string unreadablePath = @"C:\locked.jpg";
        _fileSystem.FileExists(unreadablePath).Returns(true);
        _fileSystem.ReadAllBytesAsync(unreadablePath).Returns(Task.FromException<byte[]>(new IOException()));
        var update = () => _service.UpdateSmartPlaylistCoverAsync(playlist.Id, unreadablePath);

        await update.Should().ThrowAsync<IOException>();
        (await _service.UpdateSmartPlaylistCoverAsync(playlist.Id, @"C:\missing.jpg")).Should().BeFalse();

        (await _service.GetSmartPlaylistByIdAsync(playlist.Id))!.CoverImageUri.Should().Be(existingPath);
        _fileSystem.DidNotReceive().DeleteFile(Arg.Any<string>());
    }

    [Fact]
    public async Task RenameSmartPlaylistAsync_ToSameName_Succeeds()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Same Name" });

        var result = await _service.RenameSmartPlaylistAsync(playlist!.Id, "Same Name");

        result.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateSmartPlaylistCoverAsync_ClearCover_SetsToNull()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist { Name = "Clear Cover Test" });
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var stored = await context.SmartPlaylists.FindAsync(playlist!.Id);
            stored!.CoverImageUri = "C:\\cache\\playlists\\cover.jpg";
            await context.SaveChangesAsync();
        }

        var result = await _service.UpdateSmartPlaylistCoverAsync(playlist.Id, null);

        result.Should().BeTrue();

        var fetched = await _service.GetSmartPlaylistByIdAsync(playlist.Id);
        fetched!.CoverImageUri.Should().BeNull();
    }

    [Fact]
    public async Task GetMatchingSongsPagedAsync_WithSearchTerm_ListsAndCountsOnlyMatches()
    {
        var playlist = await _service.CreateSmartPlaylistAsync(new SmartPlaylist
        {
            Name = "Search Count Test",
            Rules =
            [
                new SmartPlaylistRule { Field = SmartPlaylistField.Genre, Operator = SmartPlaylistOperator.Is, Value = "Rock" }
            ]
        });

        var searched = await _service.GetMatchingSongsPagedAsync(playlist.Id, 1, 50, "One");
        var countWithoutSearch = await CountAsync(playlist.Id);

        searched.Items.Should().ContainSingle().Which.Title.Should().Be("Song One");
        searched.TotalCount.Should().Be(1);
        countWithoutSearch.Should().Be(2);
    }

    private async Task<int> CountAsync(Guid smartPlaylistId) =>
        (await _service.GetMatchingSongsPagedAsync(smartPlaylistId, 1, 1)).TotalCount;
}
