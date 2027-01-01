using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Artwork;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Playlists;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Library;

public class LibraryReaderTests : IDisposable
{
    private readonly DbContextFactoryTestHelper _dbHelper = new();
    private readonly SettingsService _settingsService = TestSettings.Create();
    private readonly LibraryReader _libraryReader;

    public LibraryReaderTests()
    {
        var fileSystem = Substitute.For<IFileSystemService>();
        fileSystem.NormalizePath(Arg.Any<string>()).Returns(call => PathCanonicalizer.Normalize(call.Arg<string>()));
        _libraryReader = new LibraryReader(_dbHelper.ContextFactory, fileSystem, _settingsService);
    }

    public void Dispose()
    {
        _dbHelper.Dispose();
    }

    [Fact]
    public async Task SongListRows_CarryEveryMappedColumnButTheLongTexts()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var song = new Song { Folder = folder, Album = new Album { Title = "Album" }, FilePath = @"C:\Music\song.flac", DirectoryPath = folder.Path };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            foreach (var property in context.Model.FindEntityType(typeof(Song))!.GetProperties()
                         .Where(p => !p.IsKey() && !p.IsForeignKey() && p.PropertyInfo is { CanWrite: true }))
            {
                var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                object? value = type == typeof(string) ? property.Name
                    : type == typeof(bool) ? true
                    : type == typeof(DateTime) ? new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc)
                    : type.IsPrimitive ? Convert.ChangeType(7, type)
                    : null;
                if (value is not null) property.PropertyInfo!.SetValue(song, value);
            }

            song.FilePath = @"C:\Music\song.flac";
            song.DirectoryPath = folder.Path;
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        var row = (await _libraryReader.GetSongsAsync(SongScope.Library, null, SongSortOrder.TitleAsc, 1, 10)).Items.Single();

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var stored = await context.Songs.SingleAsync();
            foreach (var property in context.Model.FindEntityType(typeof(Song))!.GetProperties())
            {
                var expected = property.Name is nameof(Song.Comment) or nameof(Song.Tags)
                    ? null
                    : property.PropertyInfo!.GetValue(stored);
                property.PropertyInfo!.GetValue(row).Should().Be(expected, $"a list row carries {property.Name}");
            }
        }

        row.Album!.Title.Should().Be("Album");
    }

    [Fact]
    public async Task SongPageByIds_KeepsTheRequestedOrderAndSignalsMissingRows()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var album = new Album { Title = "Record" };
        var songs = Enumerable.Range(1, 3).Select(i => new Song
        {
            Folder = folder,
            Album = album,
            Title = $"Song {i}",
            FilePath = $@"C:\Music\{i}.flac",
            DirectoryPath = folder.Path,
            Comment = "Long text",
            Tags = "Tags"
        }).ToArray();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        Guid[] order = [songs[0].Id, songs[1].Id, songs[2].Id, songs[2].Id, songs[1].Id, songs[2].Id, Guid.NewGuid()];
        var page = await _libraryReader.TryGetSongPageByIdsAsync(order, 2, 3);

        page.Should().NotBeNull();
        page!.TotalCount.Should().Be(7);
        page.Items.Select(song => song.Title).Should().Equal("Song 3", "Song 2", "Song 3");
        page.Items.Should().OnlyContain(song => song.Album!.Title == "Record" && song.Comment == null && song.Tags == null);
        (await _libraryReader.TryGetSongPageByIdsAsync(order, 3, 3)).Should().BeNull();
        (await _libraryReader.TryGetSongPageByIdsAsync(order, 4, 3))!.Items.Should().BeEmpty();

        var batch = Enumerable.Range(0, 501).Select(i => songs[i % 3].Id).ToArray();
        var largePage = await _libraryReader.TryGetSongPageByIdsAsync(batch, 1, Paging.MaxPageSize);
        largePage!.Items.Select(song => song.Id).Should().Equal(batch);
    }

    [Fact]
    public async Task LibraryPages_MatchTheCompleteOrderAcrossTiesMissingValuesAndAPartialLastPage()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var artists = new[] { new Artist { Name = "The Lights" }, new Artist { Name = "Lights" }, new Artist { Name = "A Day" } };
        var albums = new[] { "Orange", "Blue", "orange", "Blue", "The Blue", "Green" }
            .Select(title => new Album { Title = title }).ToArray();
        var date = new DateTime(2026, 1, 15, 12, 34, 56, DateTimeKind.Utc);
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(Enumerable.Range(0, 23).Select(i => new Song
            {
                Folder = folder,
                FilePath = $@"C:\Music\{i}.mp3",
                Title = $"Track {i % 5}",
                Album = i % 7 == 0 ? null : albums[i % albums.Length],
                SongArtists = [new() { Artist = artists[i % 3] }],
                PlayCount = i % 2,
                Bpm = i % 3 == 0 ? 80 + i % 2 : null,
                DurationTicks = TimeSpan.FromSeconds(100 + i % 6).Ticks,
                Year = i % 3 == 0 ? null : 2000 + i % 4,
                LastPlayedDate = i % 2 == 0 ? null : date.AddTicks(i),
                FileCreatedDate = i % 3 == 0 ? null : date.AddSeconds(i % 5),
                FileModifiedDate = i % 4 == 0 ? null : date.AddTicks(i),
                DateAddedToLibrary = i % 5 == 0 ? null : date.AddMinutes(i % 3)
            }));
            await context.SaveChangesAsync();
        }

        foreach (var order in Enum.GetValues<SongSortOrder>().Except([SongSortOrder.Random, SongSortOrder.PlaylistOrder]))
        {
            _settingsService.Set(LibrarySettings.IgnoreLeadingArticlesOnSort, order is not (SongSortOrder.ArtistDesc or SongSortOrder.AlbumAsc));
            var expected = await _libraryReader.GetSongIdsAsync(SongScope.Library, null, order);
            if (order is SongSortOrder.PlayCountAsc or SongSortOrder.PlayCountDesc or SongSortOrder.YearAsc or SongSortOrder.YearDesc
                or SongSortOrder.DateAddedAsc or SongSortOrder.DateAddedDesc)
            {
                var search = await _libraryReader.GetSongIdsAsync(SongScope.Library, "Track 2", order);
                var matches = await _libraryReader.GetSongsAsync(SongScope.Library, "Track 2", order, 1, 50);
                search.Should().NotBeEmpty().And.Equal(matches.Items.Select(song => song.Id), $"search uses {order}");
            }
            var page = 1;
            foreach (var chunk in expected.Chunk(4))
            {
                var result = await _libraryReader.GetSongsAsync(SongScope.Library, null, order, page++, 4);
                result.TotalCount.Should().Be(23);
                result.Items.Select(song => song.Id).Should().Equal(chunk, $"page {page - 1} uses {order}");
            }
        }
    }

    [Fact]
    public async Task BpmPages_KeepMissingAndZeroValuesTiedEvenWithNegativeValues()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            double?[] tempos = [null, 0, 89, -1, null, 0, 140];
            context.Songs.AddRange(tempos.Select((tempo, index) => new Song
            {
                Folder = folder,
                FilePath = $@"C:\Music\{index}.flac",
                Title = $"Track {index}",
                Bpm = tempo
            }));
            await context.SaveChangesAsync();
        }

        var second = await _libraryReader.GetSongsAsync(SongScope.Library, null, SongSortOrder.BpmAsc, 2, 2);
        second.Items.Select(song => song.Title).Should().Equal("Track 1", "Track 4");
        var third = await _libraryReader.GetSongsAsync(SongScope.Library, null, SongSortOrder.BpmDesc, 3, 2);
        third.Items.Select(song => song.Title).Should().Equal("Track 1", "Track 0");
    }

    [Fact]
    public async Task GenrePages_IncludeOnlyLinkedSongsForSingleAndMultiplePages()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var genre = new Genre { Name = "Small" };
        var songs = Enumerable.Range(0, 6).Select(i => new Song
        {
            Folder = folder,
            FilePath = $@"C:\Music\{i}.mp3",
            Title = $"Track {i}",
            Genres = i == 2 ? [] : [genre]
        }).ToList();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        var scope = new SongScope.Genre(genre.Id);
        var all = await _libraryReader.GetSongsAsync(scope, null, SongSortOrder.TitleDesc, 1, 20);
        all.TotalCount.Should().Be(5);
        all.Items.Select(s => s.Id).Should().Equal(songs[5].Id, songs[4].Id, songs[3].Id, songs[1].Id, songs[0].Id);
        var last = await _libraryReader.GetSongsAsync(scope, null, SongSortOrder.TitleDesc, 3, 2);
        last.Items.Should().ContainSingle().Which.Id.Should().Be(songs[0].Id);
    }

    [Fact]
    public async Task GetGenreSummariesAsync_CountsSharedSongsAndIncludesEmptyGenres()
    {
        var jazz = new Genre { Name = "Jazz" };
        var rock = new Genre { Name = "Rock" };
        var empty = new Genre { Name = "Empty" };
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Genres.AddRange(jazz, rock, empty);
            context.Songs.AddRange(
                new Song { Folder = folder, FilePath = @"C:\Music\fusion.mp3", Genres = [jazz, rock] },
                new Song { Folder = folder, FilePath = @"C:\Music\jazz.mp3", Genres = [jazz] });
            await context.SaveChangesAsync();
        }

        var summaries = await _libraryReader.GetGenreSummariesAsync();

        summaries.Should().Equal(
            new GenreSummary(empty.Id, "Empty", 0),
            new GenreSummary(jazz.Id, "Jazz", 2),
            new GenreSummary(rock.Id, "Rock", 1));
    }

    [Fact]
    public async Task GetRootFoldersWithCountsAsync_CountsTheWholeLibraryForASingleFolder()
    {
        var music = new Folder { Name = "Music", Path = @"C:\Music" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(
                new Song { Folder = music, FilePath = @"C:\Music\one.mp3" },
                new Song { Folder = music, FilePath = @"C:\Music\Album\two.mp3" });
            await context.SaveChangesAsync();
        }

        var summaries = await _libraryReader.GetRootFoldersWithCountsAsync();

        summaries.Should().ContainSingle().Which.SongCount.Should().Be(2);
    }

    [Fact]
    public async Task GetRootFoldersWithCountsAsync_IncludesEmptyRootsAndNestedSongs()
    {
        var music = new Folder { Name = "Music", Path = @"C:\Music" };
        var empty = new Folder { Name = "Empty", Path = @"C:\Empty" };
        var other = new Folder { Name = "Other", Path = @"C:\Other" };
        var child = new Folder { Name = "Album", Path = @"C:\Music\Album", ParentFolder = music };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.AddRange(music, empty, other, child);
            context.Songs.AddRange(
                new Song { Folder = music, FilePath = @"C:\Music\one.mp3", DirectoryPath = music.Path },
                new Song { Folder = music, FilePath = @"C:\Music\Album\two.mp3", DirectoryPath = child.Path },
                new Song { Folder = other, FilePath = @"C:\Other\three.mp3", DirectoryPath = other.Path });
            await context.SaveChangesAsync();
        }

        var summaries = (await _libraryReader.GetRootFoldersWithCountsAsync()).ToList();

        summaries.ToDictionary(item => item.Folder.Id, item => item.SongCount)
            .Should().BeEquivalentTo(new Dictionary<Guid, int>
            {
                [music.Id] = 2,
                [empty.Id] = 0,
                [other.Id] = 1
            });
        summaries.Should().OnlyContain(item => item.Folder.Songs.Count == 0);
    }

    [Fact]
    public async Task GetRootFoldersOnDiskAsync_SkipsServersAndSubfolders()
    {
        var music = new Folder { Name = "Music", Path = @"C:\Music" };
        var child = new Folder { Name = "Album", Path = @"C:\Music\Album", ParentFolder = music };
        var server = new Folder { Name = "Server", Path = "nagi-server://server" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.AddRange(music, child, server);
            context.MusicServers.Add(new MusicServer { Folder = server, BaseUrl = "https://music.example.com", UserName = "alex" });
            await context.SaveChangesAsync();
        }

        var roots = await _libraryReader.GetRootFoldersOnDiskAsync();

        roots.Select(folder => folder.Id).Should().Equal(music.Id);
    }

    [Fact]
    public async Task StoredTimes_ReadBackAsUtc()
    {
        var time = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        var folder = new Folder { Name = "Music", Path = @"C:\Music", LastModifiedDate = time };
        var song = new Song
        {
            Folder = folder,
            FilePath = @"C:\Music\song.flac",
            DirectoryPath = folder.Path,
            DateAddedToLibrary = time,
            FileCreatedDate = time,
            FileModifiedDate = time,
            LastPlayedDate = time
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        var stored = (await _libraryReader.GetSongByIdAsync(song.Id))!;

        new[] { stored.DateAddedToLibrary, stored.FileCreatedDate, stored.FileModifiedDate, stored.LastPlayedDate, stored.Folder.LastModifiedDate }
            .Should().AllSatisfy(value => value!.Value.Kind.Should().Be(DateTimeKind.Utc));
    }

    [Fact]
    public async Task DirectoryPages_ListMatchingSubFoldersBeforeSongsAcrossPages()
    {
        var root = new Folder { Name = "Music", Path = @"C:\Music" };
        var rock = new Folder { Name = "Rock", Path = @"C:\Music\Rock", ParentFolder = root };
        var jazz = new Folder { Name = "Jazz", Path = @"C:\Music\Jazz", ParentFolder = root };
        var songs = new[] { "Rocket", "Ballad", "Rockabilly" }.Select(title => new Song
        {
            Folder = root,
            Title = title,
            FilePath = $@"C:\Music\{title}.mp3",
            DirectoryPath = @"C:\Music"
        }).ToArray();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.AddRange(rock, jazz);
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }
        var directory = new SongScope.Directory(root.Id, root.Path);

        var first = await _libraryReader.GetDirectoryPageAsync(directory, null, SongSortOrder.TitleAsc, 1, 3);
        var second = await _libraryReader.GetDirectoryPageAsync(directory, null, SongSortOrder.TitleAsc, 2, 3);
        var search = await _libraryReader.GetDirectoryPageAsync(directory, "Rock", SongSortOrder.TitleAsc, 1, 10);

        first.Folders.Select(folder => folder.Name).Should().Equal("Jazz", "Rock");
        first.Items.Select(song => song.Title).Should().Equal("Ballad");
        second.Folders.Should().BeEmpty();
        second.Items.Select(song => song.Title).Should().Equal("Rockabilly", "Rocket");
        first.TotalCount.Should().Be(5);
        first.TotalPages.Should().Be(2);
        search.Folders.Select(folder => folder.Name).Should().Equal("Rock");
        search.Items.Select(song => song.Title).Should().Equal("Rockabilly", "Rocket");
        search.SongCount.Should().Be(2);
    }

    [Fact]
    public async Task DirectoryPage_OfASubdirectory_ListsItsOwnFoldersAndSongs()
    {
        var root = new Folder { Name = "Music", Path = @"C:\Music" };
        var rock = new Folder { Name = "Rock", Path = @"C:\Music\Rock", ParentFolder = root };
        var live = new Folder { Name = "Live", Path = @"C:\Music\Rock\Live", ParentFolder = rock };
        var jazz = new Folder { Name = "Jazz", Path = @"C:\Music\Jazz", ParentFolder = root };
        Song[] songs =
        [
            new() { Folder = root, Title = "In Rock", FilePath = @"C:\Music\Rock\a.mp3", DirectoryPath = @"C:\Music\Rock" },
            new() { Folder = root, Title = "In Live", FilePath = @"C:\Music\Rock\Live\b.mp3", DirectoryPath = @"C:\Music\Rock\Live" },
            new() { Folder = root, Title = "At the root", FilePath = @"C:\Music\c.mp3", DirectoryPath = @"C:\Music" }
        ];
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.AddRange(live, jazz);
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        var page = await _libraryReader.GetDirectoryPageAsync(new SongScope.Directory(root.Id, @"c:\music\Rock\"), null,
            SongSortOrder.TitleAsc, 1, 10);

        page.Folders.Select(folder => folder.Name).Should().Equal("Live");
        page.Items.Select(song => song.Title).Should().Equal("In Rock");
    }

    [Theory]
    [InlineData("_", "under_score")]
    [InlineData("!", "Bang!")]
    public async Task Search_FindsTheCharactersLikeTreatsSpeciallyAsTyped(string searchTerm, string expected)
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(new[] { "under_score", "Bang!", "Plain" }.Select(title => new Song
            {
                Folder = folder,
                Title = title,
                FilePath = $@"C:\Music\{title}.mp3"
            }));
            await context.SaveChangesAsync();
        }

        var page = await _libraryReader.GetSongsAsync(SongScope.Library, searchTerm, SongSortOrder.TitleAsc, 1, 10);

        page.Items.Select(song => song.Title).Should().Equal(expected);
    }

    [Theory]
    [InlineData("Émile", "émile")]
    [InlineData("αβγ", "ΑΒΓ")]
    [InlineData("\u212Aelvin", "kelvin")]
    [InlineData("\U00010400eseret", "\U00010428eseret")]
    [InlineData("ÉTÉ_50%!", "été_50%!")]
    [InlineData("雪の夜", "の夜")]
    [InlineData("Björk", "JOR")]
    [InlineData("STRAẞE", "raße")]
    [InlineData("Κόσμος", "ΜΟΣ")]
    [InlineData("Soren", "ØRÉ")]
    [InlineData("Smørrebrød", "orre")]
    [InlineData("Cafe\u0301 noir", "FE N")]
    [InlineData("Raphael", "PHAE\u0308L")]
    [InlineData("A=B", "=")]
    public async Task Search_IgnoresCaseAndAccents(string stored, string searchTerm)
    {
        var root = new Folder { Name = "Music", Path = @"C:\Music" };
        var subFolder = new Folder { Name = stored, Path = $@"C:\Music\{stored}", ParentFolder = root };
        var artist = new Artist { Name = stored };
        var album = new Album { Title = stored };
        var matches = new[]
        {
            new Song { Title = stored },
            new Song { SongArtists = [new() { Artist = artist }] },
            new Song { Album = album },
            new Song { Genres = [new Genre { Name = stored }] }
        };
        var songs = matches.Append(new Song { Title = "A≠B" }).ToArray();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            for (var i = 0; i < songs.Length; i++)
            {
                songs[i].Folder = root;
                songs[i].FilePath = $@"C:\Music\{i}.flac";
                songs[i].DirectoryPath = root.Path;
            }
            context.Folders.Add(subFolder);
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        var songPage = await _libraryReader.GetSongsAsync(SongScope.Library, searchTerm, SongSortOrder.TitleAsc, 1, 10);
        var artists = await _libraryReader.GetArtistsAsync(searchTerm, ArtistSortOrder.NameAsc, 1, 10);
        var albums = await _libraryReader.GetAlbumsAsync(searchTerm, AlbumSortOrder.ArtistAsc, 1, 10);
        var directory = await _libraryReader.GetDirectoryPageAsync(new SongScope.Directory(root.Id, root.Path), searchTerm,
            SongSortOrder.TitleAsc, 1, 10);

        songPage.Items.Select(song => song.Id).Should().BeEquivalentTo(matches.Select(song => song.Id));
        artists.Items.Should().ContainSingle().Which.Id.Should().Be(artist.Id);
        albums.Items.Should().ContainSingle().Which.Id.Should().Be(album.Id);
        directory.Folders.Should().ContainSingle().Which.Id.Should().Be(subFolder.Id);
    }

    [Fact]
    public async Task DirectoryQueries_PreserveDriveRootAndIncludeDescendantsOnlyWhenRequested()
    {
        var root = new Folder { Name = "Drive", Path = @"C:\" };
        var direct = new Song { Folder = root, Title = "Song 1", FilePath = @"C:\one.mp3", DirectoryPath = @"C:\" };
        var nested = new Song { Folder = root, Title = "Song 2", FilePath = @"C:\Album\two.mp3", DirectoryPath = @"C:\Album" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(direct, nested);
            await context.SaveChangesAsync();
        }

        var page = await _libraryReader.GetSongsAsync(new SongScope.Directory(root.Id, root.Path), null, SongSortOrder.TitleAsc, 1, 10);
        page.TotalCount.Should().Be(1);
        page.Items.Should().ContainSingle().Which.Id.Should().Be(direct.Id);
        var search = await _libraryReader.GetSongsAsync(new SongScope.Directory(root.Id, root.Path), "Song", SongSortOrder.TitleAsc, 1, 10);
        search.Items.Should().ContainSingle().Which.Id.Should().Be(direct.Id);
        var recursive = await _libraryReader.GetSongIdsAsync(new SongScope.DirectoryTree(root.Id, root.Path), null, SongSortOrder.TitleAsc);
        recursive.Should().Equal(direct.Id, nested.Id);
    }

    [Fact]
    public async Task RecursiveDirectoryQuery_ExcludesSiblingsThatShareANamePrefix()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var rock = new Song { Folder = folder, Title = "1", FilePath = @"C:\Music\Rock\a.mp3", DirectoryPath = @"C:\Music\Rock" };
        var nested = new Song { Folder = folder, Title = "2", FilePath = @"C:\Music\Rock\Live\b.mp3", DirectoryPath = @"C:\Music\Rock\Live" };
        var sibling = new Song { Folder = folder, Title = "3", FilePath = @"C:\Music\Rockabilly\c.mp3", DirectoryPath = @"C:\Music\Rockabilly" };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(rock, nested, sibling);
            await context.SaveChangesAsync();
        }

        var ids = await _libraryReader.GetSongIdsAsync(new SongScope.DirectoryTree(folder.Id, @"C:\Music\Rock\"), null, SongSortOrder.TitleAsc);

        ids.Should().Equal(rock.Id, nested.Id);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5_000)]
    public async Task QueueLookups_IgnoreMissingIdsDuplicatesAndUnselectedSongs(int missing)
    {
        var folder = new Folder { Name = "F", Path = @"C:\Music" };
        var song = new Song { Folder = folder, FilePath = @"C:\Music\song.mp3", Duration = TimeSpan.FromMinutes(2) };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(song,
                new Song { Folder = folder, FilePath = @"C:\Music\other.mp3", Duration = TimeSpan.FromMinutes(3) });
            await context.SaveChangesAsync();
        }

        Guid[] ids = [song.Id, .. Enumerable.Range(0, missing).Select(_ => Guid.NewGuid()), song.Id];
        (await _libraryReader.GetExistingSongIdsAsync(ids)).Should().Equal(song.Id);
        (await _libraryReader.GetSongsDurationAsync(ids)).Should().Be(song.Duration);
    }

    [Fact]
    public async Task QueueQueries_ReturnGenresAndDurationOfEachSongOnce_WithoutHeavyFields()
    {
        var folder = new Folder { Name = "Queue", Path = "C:\\Queue" };
        var genre = new Genre { Name = "Rock" };
        var artists = new[] { new Artist { Name = "Lead" }, new Artist { Name = "Guest" } };
        var songs = Enumerable.Range(0, 3).Select(i => new Song
        {
            Title = $"Queue {i}",
            FilePath = $"C:\\Queue\\{i}.mp3",
            Folder = folder,
            Duration = TimeSpan.FromSeconds(60),
            Genres = i switch { 0 => [genre, new Genre { Name = "Jazz" }], 1 => [genre], _ => [] },
            AlbumArtUriFromTrack = "C:\\cache\\cover.jpg",
            SongArtists = i == 2 ? [] : artists.Select((artist, order) => new SongArtist { Artist = artist, Order = order }).ToList()
        }).ToArray();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }
        var ids = songs.Select(s => s.Id).Append(songs[0].Id).Append(Guid.NewGuid()).ToArray();

        var queue = await _libraryReader.GetQueueSongsAsync(ids);
        queue.Should().HaveCount(3);
        queue[songs[0].Id].Genres.Select(g => g.Name).Should().BeEquivalentTo("Rock", "Jazz");
        queue[songs[1].Id].Genres.Single().Id.Should().Be(genre.Id);
        queue[songs[2].Id].Genres.Should().BeEmpty();
        queue[songs[2].Id].SongArtists.Should().BeEmpty();
        queue[songs[0].Id].Title.Should().Be(songs[0].Title);
        queue[songs[0].Id].ArtistName.Should().Be(songs[0].ArtistName);
        queue[songs[0].Id].Duration.Should().Be(songs[0].Duration);
        queue.Values.Should().OnlyContain(s => s.AlbumArtUriFromTrack == null);
        queue[songs[0].Id].SongArtists.OrderBy(sa => sa.Order).Select(sa => sa.Artist.Id)
            .Should().Equal(artists.Select(a => a.Id));
        queue[songs[0].Id].SongArtists.OrderBy(sa => sa.Order).Select(sa => sa.Artist.Name)
            .Should().Equal("Lead", "Guest");
        (await _libraryReader.GetSongsDurationAsync(ids)).Should().Be(TimeSpan.FromMinutes(3));
        (await _libraryReader.GetSongsDurationAsync([Guid.NewGuid()])).Should().Be(TimeSpan.Zero);

        var rock = new SongScope.Genre(genre.Id);
        (await _libraryReader.GetSongIdsAsync(rock, null, SongSortOrder.TitleDesc)).Should().Equal(songs[1].Id, songs[0].Id);
        (await _libraryReader.GetSongsDurationAsync(rock, null)).Should().Be(TimeSpan.FromMinutes(2));
        (await _libraryReader.GetSongsDurationAsync(rock, "Jazz")).Should().Be(TimeSpan.FromMinutes(1));
        var page = await _libraryReader.GetSongsAsync(rock, "Jazz", SongSortOrder.TitleAsc, 1, 1);
        page.TotalCount.Should().Be(1);
        page.Items.Single().Id.Should().Be(songs[0].Id);
    }

    [Fact]
    public async Task GetArtistsForSongAsync_ReturnsOrderedArtists_WithCorrectProjection()
    {
        var folder = new Folder { Name = "Test Folder", Path = "C:\\Test" };
        var artist1 = new Artist { Name = "Second Artist" };
        var artist2 = new Artist { Name = "First Artist" };

        var song = new Song
        {
            Title = "Collaboration",
            Folder = folder,
            FilePath = "C:\\Test\\collab.mp3"
        };

        song.SongArtists.Add(new SongArtist { Artist = artist2, Order = 1 });
        song.SongArtists.Add(new SongArtist { Artist = artist1, Order = 0 });

        song.SyncDenormalizedFields();

        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(folder);
            context.Artists.AddRange(artist1, artist2);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        var result = (await _libraryReader.GetArtistsForSongAsync(song.Id)).ToList();

        result.Select(artist => (artist.Id, artist.Name)).Should()
            .Equal((artist1.Id, "Second Artist"), (artist2.Id, "First Artist"));
    }

    [Fact]
    public async Task GetArtistsAsync_FiltersByTermAndListsEveryArtistForABlankOne()
    {
        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Artists.AddRange(
                new Artist { Name = "Zeppelin" },
                new Artist { Name = "AC/DC" },
                new Artist { Name = "Radiohead" });
            await ctx.SaveChangesAsync();
        }

        (await _libraryReader.GetArtistsAsync("   ", ArtistSortOrder.NameAsc, 1, 20)).Items.Select(artist => artist.Name)
            .Should().Equal("AC/DC", "Radiohead", "Zeppelin");
        (await _libraryReader.GetArtistsAsync("radio", ArtistSortOrder.NameAsc, 1, 20)).Items.Select(artist => artist.Name)
            .Should().Equal("Radiohead");
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(true, "Collection")]
    [InlineData(false, "")]
    [InlineData(false, "Collection")]
    public async Task GetAlbumsAsync_PreservesArtistsAndHonorsSortSetting(bool ignoreArticles, string term)
    {
        var ants = new Artist { Name = "The Ants" };
        var bees = new Artist { Name = "Bees" };
        var guest = new Artist { Name = "Guest" };
        var apple = new Album { Title = "The Apple Collection", AlbumArtists = [new() { Artist = ants, Order = 0 }, new() { Artist = guest, Order = 1 }] };
        var banana = new Album { Title = "Banana Collection", AlbumArtists = [new() { Artist = ants, Order = 0 }] };
        var beeAlbum = new Album { Title = "Collection", AlbumArtists = [new() { Artist = bees, Order = 0 }] };
        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Albums.AddRange(apple, banana, beeAlbum);
            await ctx.SaveChangesAsync();
        }
        _settingsService.Set(LibrarySettings.IgnoreLeadingArticlesOnSort, ignoreArticles);

        var result = await _libraryReader.GetAlbumsAsync(term, AlbumSortOrder.ArtistAsc, 1, 20);
        var results = result.Items.ToList();

        result.TotalCount.Should().Be(3);
        results.Select(a => a.Id).Should().Equal(ignoreArticles
            ? [apple.Id, banana.Id, beeAlbum.Id] : new[] { beeAlbum.Id, banana.Id, apple.Id });
        results.Single(a => a.Id == apple.Id).AlbumArtists.OrderBy(a => a.Order)
            .Select(a => a.Artist.Name).Should().Equal("The Ants", "Guest");
        var allAlbums = await _libraryReader.GetAlbumsAsync(null, AlbumSortOrder.ArtistAsc, 1, 20);
        allAlbums.Items.Select(a => a.Id).Should().Equal(results.Select(a => a.Id));
    }

    [Theory]
    [InlineData("album")]
    [InlineData("artist")]
    [InlineData("genre")]
    [InlineData("folder")]
    public async Task ScopedSongSearch_PagesAndBulkIdsUseSameEscapedAlbumFilter(string scope)
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var artist = new Artist { Name = "Artist" };
        var genre = new Genre { Name = "Rock" };
        var album = new Album { Title = "Needle% Collection" };
        var songs = Enumerable.Range(0, 3).Select(index => new Song
        {
            Title = $"Song {index}",
            FilePath = $@"C:\Music\{index}.mp3",
            DirectoryPath = folder.Path,
            Folder = folder,
            Album = index < 2 ? album : new Album { Title = "NeedleX Collection" },
            TrackNumber = index + 1,
            DurationTicks = TimeSpan.FromMinutes(1).Ticks,
            SongArtists = [new() { Artist = artist }],
            Genres = [genre]
        }).ToArray();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }
        const string term = "Needle%";
        const SongSortOrder sort = SongSortOrder.TrackNumberAsc;
        var ids = scope switch
        {
            "album" => await _libraryReader.GetSongIdsAsync(new SongScope.Album(album.Id), term, sort),
            "artist" => await _libraryReader.GetSongIdsAsync(new SongScope.Artist(artist.Id), term, sort),
            "genre" => await _libraryReader.GetSongIdsAsync(new SongScope.Genre(genre.Id), term, sort),
            _ => await _libraryReader.GetSongIdsAsync(new SongScope.Directory(folder.Id, folder.Path), term, sort)
        };
        var page = scope switch
        {
            "album" => await _libraryReader.GetSongsAsync(new SongScope.Album(album.Id), term, sort, 2, 1),
            "artist" => await _libraryReader.GetSongsAsync(new SongScope.Artist(artist.Id), term, sort, 2, 1),
            "genre" => await _libraryReader.GetSongsAsync(new SongScope.Genre(genre.Id), term, sort, 2, 1),
            _ => await _libraryReader.GetSongsAsync(new SongScope.Directory(folder.Id, folder.Path), term, sort, 2, 1)
        };

        ids.Should().Equal(songs[0].Id, songs[1].Id);
        page.TotalCount.Should().Be(2);
        page.Items.Should().ContainSingle().Which.Id.Should().Be(songs[1].Id);
        if (scope == "album")
        {
            (await _libraryReader.GetSongsDurationAsync(new SongScope.Album(album.Id), term)).Should().Be(TimeSpan.FromMinutes(2));
            (await _libraryReader.GetSongsDurationAsync(new SongScope.Album(album.Id), "Jazz")).Should().Be(TimeSpan.Zero);
        }
    }

    [Fact]
    public async Task ScopedSongSearch_ListsSongsInTheChosenSortLikeThePlayAllIds()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var album = new Album { Title = "Album" };
        var songs = new[] { "Match A", "Match C", "Match B" }.Select((title, index) => new Song
        {
            Title = title,
            FilePath = $@"C:\Music\{index}.mp3",
            DirectoryPath = folder.Path,
            Folder = folder,
            Album = album,
            TrackNumber = index + 1
        }).ToArray();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }
        var scope = new SongScope.Album(album.Id);

        var page = await _libraryReader.GetSongsAsync(scope, "Match", SongSortOrder.TitleDesc, 1, 10);
        var ids = await _libraryReader.GetSongIdsAsync(scope, "Match", SongSortOrder.TitleDesc);

        page.Items.Select(song => song.Title).Should().Equal("Match C", "Match B", "Match A");
        page.Items.Select(song => song.Id).Should().Equal(ids);
    }

    [Fact]
    public async Task FolderSearch_BulkIdsExcludeMatchingSongsOutsideTheCurrentDirectory()
    {
        var root = new Folder { Name = "Music", Path = @"C:\Music" };
        var paths = new[] { @"C:\Music\Rock", @"C:\Music\Rock", @"C:\Music", @"C:\Music\Jazz", @"C:\Music\Rock\Live" };
        var songs = paths.Select((path, index) => new Song
        {
            Folder = root,
            DirectoryPath = path,
            FilePath = $@"{path}\{index}.mp3",
            Title = $"Match {index}",
            TrackNumber = index + 1
        }).ToArray();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        var rock = new SongScope.Directory(root.Id, @"C:\Music\Rock\");
        var ids = await _libraryReader.GetSongIdsAsync(rock, "Match", SongSortOrder.TrackNumberDesc);
        var page = await _libraryReader.GetSongsAsync(rock, "Match", SongSortOrder.TrackNumberDesc, 1, 50);

        ids.Should().Equal(songs[1].Id, songs[0].Id);
        page.Items.Select(song => song.Id).Should().Equal(ids);
        page.TotalCount.Should().Be(ids.Count);
    }

    [Fact]
    public async Task GetAlbumsAsync_WithMatchingTerm_ReturnsFilteredAlbums()
    {
        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Albums.AddRange(
                new Album { Title = "Back in Black" },
                new Album { Title = "Dark Side of the Moon" });
            await ctx.SaveChangesAsync();
        }

        var results = ((await _libraryReader.GetAlbumsAsync("black", AlbumSortOrder.ArtistAsc, 1, 20)).Items).ToList();

        results.Select(album => album.Title).Should().Equal("Back in Black");
    }

    [Fact]
    public async Task GetSongsAsync_InAlbum_ReturnsSongsOrderedByTrackNumberThenTitle()
    {
        var folder = new Folder { Name = "F", Path = "C:\\Music" };
        var album = new Album { Title = "Dark Side" };
        var song1 = new Song { Title = "Z Title", TrackNumber = 2, Album = album, Folder = folder, FilePath = "C:\\Music\\z.mp3" };
        var song2 = new Song { Title = "A Title", TrackNumber = 2, Album = album, Folder = folder, FilePath = "C:\\Music\\a.mp3" };
        var song3 = new Song { Title = "First", TrackNumber = 1, Album = album, Folder = folder, FilePath = "C:\\Music\\f.mp3" };
        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Folders.Add(folder);
            ctx.Albums.Add(album);
            ctx.Songs.AddRange(song1, song2, song3);
            await ctx.SaveChangesAsync();
        }

        var results = ((await _libraryReader.GetSongsAsync(new SongScope.Album(album.Id), null, SongSortOrder.TrackNumberAsc, 1, 20)).Items).ToList();

        results.Select(song => song.Title).Should().Equal("First", "A Title", "Z Title");
    }

    [Fact]
    public async Task ArtistScope_IncludesSongsWhereTheArtistIsFeatured()
    {
        var folder = new Folder { Name = "F", Path = "C:\\Music" };
        var main = new Artist { Name = "Main" };
        var guest = new Artist { Name = "Guest" };
        var duet = new Song { Title = "Duet", Folder = folder, FilePath = "C:\\Music\\duet.mp3", SongArtists = [new() { Artist = main }, new() { Artist = guest, Order = 1 }] };
        var solo = new Song { Title = "Solo", Folder = folder, FilePath = "C:\\Music\\solo.mp3", SongArtists = [new() { Artist = main }] };
        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Songs.AddRange(duet, solo);
            await ctx.SaveChangesAsync();
        }

        (await _libraryReader.GetSongIdsAsync(new SongScope.Artist(guest.Id), null, SongSortOrder.TitleAsc)).Should().Equal(duet.Id);
        (await _libraryReader.GetSongIdsAsync(new SongScope.Artist(main.Id), null, SongSortOrder.TitleAsc)).Should().Equal(duet.Id, solo.Id);
    }

    [Fact]
    public async Task GetSongsAsync_ByArtist_ReturnsSongsOrderedByAlbumTitleThenTrackNumber()
    {
        var folder = new Folder { Name = "F", Path = "C:\\Music" };
        var artist = new Artist { Name = "AC/DC" };
        var albumB = new Album { Title = "Back in Black" };
        var albumH = new Album { Title = "Highway to Hell" };

        var songB2 = new Song { Title = "Hells Bells", TrackNumber = 2, Album = albumB, Folder = folder, FilePath = "C:\\Music\\b2.mp3" };
        var songB1 = new Song { Title = "Back in Black", TrackNumber = 1, Album = albumB, Folder = folder, FilePath = "C:\\Music\\b1.mp3" };
        var songH1 = new Song { Title = "Highway to Hell", TrackNumber = 1, Album = albumH, Folder = folder, FilePath = "C:\\Music\\h1.mp3" };
        foreach (var s in new[] { songB2, songB1, songH1 })
            s.SongArtists.Add(new SongArtist { Song = s, Artist = artist, Order = 0 });

        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Folders.Add(folder);
            ctx.Artists.Add(artist);
            ctx.Albums.AddRange(albumB, albumH);
            ctx.Songs.AddRange(songB2, songB1, songH1);
            await ctx.SaveChangesAsync();
        }

        var results = ((await _libraryReader.GetSongsAsync(new SongScope.Artist(artist.Id), null, SongSortOrder.AlbumAsc, 1, 20)).Items).ToList();

        results.Select(song => song.Title).Should().Equal("Back in Black", "Hells Bells", "Highway to Hell");
    }

    [Fact]
    public async Task BroadArtistSortedSearch_OnlyReturnsMatchingTracksWithinBoundaryArtists()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var first = new Artist { Name = "Alice" };
        var middle = new Artist { Name = "Mira" };
        var last = new Artist { Name = "Zoe" };
        var songs = Enumerable.Range(0, 5_003).Select(i => new Song
        {
            Folder = folder,
            FilePath = $@"C:\Music\{i}.mp3",
            Title = i is 4 or 4_998 ? "Other" : "Live",
            TrackNumber = i,
            SongArtists = [new() { Artist = i < 5 ? last : i > 4_997 ? first : middle }]
        }).ToArray();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        var start = await _libraryReader.GetSongsAsync(SongScope.Library, "Live", SongSortOrder.ArtistAsc, 1, 4);
        var end = await _libraryReader.GetSongsAsync(SongScope.Library, "Live", SongSortOrder.ArtistAsc, 1_251, 4);

        start.TotalCount.Should().Be(5_001);
        start.Items.Select(song => song.TrackNumber).Should().Equal(4_999, 5_000, 5_001, 5_002);
        end.Items.Select(song => song.TrackNumber).Should().Equal(3);
    }

    [Fact]
    public async Task LibrarySearch_PagesMatchPlayAllThroughTiesAndTheLastPartialPage()
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var album = new Album { Title = "1999" };
        var songs = new[] { "Zebra", "The Song", "Song", "A Song", "Early", "1999", "Apple", "Other" }
            .Select((title, i) => new Song
            {
                Title = title,
                Folder = folder,
                FilePath = $@"C:\Music\{i}.mp3",
                Album = i < 5 ? album : null,
                Year = i == 6 ? 1999 : null
            }).ToArray();
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        foreach (var order in new[]
                 {
                     SongSortOrder.TitleAsc, SongSortOrder.TitleDesc,
                     SongSortOrder.AlbumAsc, SongSortOrder.TrackNumberDesc
                 })
        {
            var ids = await _libraryReader.GetSongIdsAsync(SongScope.Library, "1999", order);
            ids.Should().BeEquivalentTo(songs.Take(7).Select(s => s.Id));
            for (var number = 1; number <= 4; number++)
            {
                var page = await _libraryReader.GetSongsAsync(SongScope.Library, "1999", order, number, 3);
                page.TotalCount.Should().Be(7);
                page.PageNumber.Should().Be(number);
                page.Items.Select(s => s.Id).Should().Equal(ids.Skip((number - 1) * 3).Take(3));
            }
        }
    }

    [Fact]
    public async Task GlobalSongSearch_MatchesMetadataAndTreatsWildcardsLiterally()
    {
        var folder = new Folder { Name = "F", Path = "C:\\Music" };
        var creditedArtist = new Artist { Name = "Needle%" };
        var otherArtist = new Artist { Name = "Other" };
        var matches = new[]
        {
            new Song { Title = "Needle%" },
            new Song { SongArtists = [new() { Artist = otherArtist }, new() { Artist = creditedArtist, Order = 1 },
                new() { Artist = new Artist { Name = "Needle% Guest" }, Order = 2 }] },
            new Song { Album = new Album { Title = "Needle%" } },
            new Song { Album = new Album { AlbumArtists = [new() { Artist = otherArtist }, new() { Artist = creditedArtist, Order = 1 }] } },
            new Song { Genres = [new Genre { Name = "Needle%" }] }
        };
        var yearMatch = new Song { Year = 1999 };
        var songs = matches.Concat([yearMatch, new Song { Title = "NeedleX" }, new Song()]).ToArray();
        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            for (var i = 0; i < songs.Length; i++)
            {
                songs[i].Folder = folder;
                songs[i].FilePath = $@"C:\Music\{i}.flac";
            }
            ctx.Songs.AddRange(songs);
            await ctx.SaveChangesAsync();
        }

        var result = await _libraryReader.GetSongsAsync(SongScope.Library, "needle%", SongSortOrder.TitleAsc, 1, 20);

        result.TotalCount.Should().Be(matches.Length);
        result.Items.Select(song => song.Id).Should().BeEquivalentTo(matches.Select(song => song.Id));
        (await _libraryReader.GetSongIdsAsync(SongScope.Library, "needle%", SongSortOrder.TitleAsc))
            .Should().Equal(result.Items.Select(song => song.Id));
        (await _libraryReader.GetSongsAsync(SongScope.Library, "1999", SongSortOrder.TitleAsc, 1, 20)).Items
            .Should().ContainSingle().Which.Id.Should().Be(yearMatch.Id);
        (await _libraryReader.GetSongsAsync(SongScope.Library, "absent", SongSortOrder.TitleAsc, 1, 20)).TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task GetSongsDurationAsync_InAlbum_WithEmptyTerm_ReturnsTotalAlbumDuration()
    {
        var folder = new Folder { Name = "F", Path = "C:\\Music" };
        var album = new Album { Title = "Test Album" };
        var song1 = new Song { Title = "S1", DurationTicks = TimeSpan.FromMinutes(3).Ticks, Album = album, Folder = folder, FilePath = "C:\\Music\\s1.mp3" };
        var song2 = new Song { Title = "S2", DurationTicks = TimeSpan.FromMinutes(4).Ticks, Album = album, Folder = folder, FilePath = "C:\\Music\\s2.mp3" };
        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Folders.Add(folder);
            ctx.Albums.Add(album);
            ctx.Songs.AddRange(song1, song2);
            await ctx.SaveChangesAsync();
        }

        var duration = await _libraryReader.GetSongsDurationAsync(new SongScope.Album(album.Id), "   ");

        duration.Should().Be(TimeSpan.FromMinutes(7), "empty term falls back to total album duration");
    }

    [Fact]
    public async Task GetAlbumsForArtistAsync_OrdersByPlayCountDescThenSongCount()
    {
        var artist = new Artist { Name = "Test Artist" };
        var albumHigh = new Album { Title = "Popular Album" };
        var albumLow = new Album { Title = "Obscure Album" };
        var albumTied = new Album { Title = "Single Hit" };
        var folder = new Folder { Name = "F", Path = "C:\\Music" };

        var s1 = new Song { Title = "Hit 1", PlayCount = 10, Album = albumHigh, Folder = folder, FilePath = "C:\\Music\\h1.mp3" };
        var s2 = new Song { Title = "Hit 2", PlayCount = 10, Album = albumHigh, Folder = folder, FilePath = "C:\\Music\\h2.mp3" };
        var s3 = new Song { Title = "Deep Cut", PlayCount = 5, Album = albumLow, Folder = folder, FilePath = "C:\\Music\\d1.mp3" };
        var singleHit = new Song { Title = "Hit", PlayCount = 20, Album = albumTied, Folder = folder, FilePath = @"C:\Music\hit.mp3" };

        albumHigh.AlbumArtists.Add(new AlbumArtist { Album = albumHigh, Artist = artist, Order = 0 });
        albumLow.AlbumArtists.Add(new AlbumArtist { Album = albumLow, Artist = artist, Order = 0 });
        albumTied.AlbumArtists.Add(new AlbumArtist { Artist = artist });

        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Folders.Add(folder);
            ctx.Artists.Add(artist);
            ctx.Albums.AddRange(albumHigh, albumLow);
            ctx.Songs.AddRange(s1, s2, s3, singleHit);
            await ctx.SaveChangesAsync();
        }

        var results = (await _libraryReader.GetAlbumsForArtistAsync(artist.Id)).ToList();

        results.Select(album => album.Id).Should().Equal(albumHigh.Id, albumTied.Id, albumLow.Id);
    }

    [Fact]
    public async Task GetAlbumsForArtistAsync_IncludesTrackCreditsWithoutDuplicatingAlbumCredits()
    {
        var artist = new Artist { Name = "Guest Artist" };
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var ownAlbum = new Album { Title = "Own Album", AlbumArtists = [new() { Artist = artist }] };
        var compilation = new Album { Title = "Compilation" };
        var unrelated = new Album { Title = "Other Artist" };
        var songs = new[]
        {
            new Song { FilePath = @"C:\Music\own.flac", Album = ownAlbum, SongArtists = [new() { Artist = artist }] },
            new Song { FilePath = @"C:\Music\guest1.flac", Album = compilation, SongArtists = [new() { Artist = artist }] },
            new Song { FilePath = @"C:\Music\guest2.flac", Album = compilation, SongArtists = [new() { Artist = artist }] },
            new Song { FilePath = @"C:\Music\other.flac", Album = unrelated }
        };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            foreach (var song in songs) song.Folder = folder;
            context.Songs.AddRange(songs);
            await context.SaveChangesAsync();
        }

        var albums = await _libraryReader.GetAlbumsForArtistAsync(artist.Id);

        albums.Select(album => album.Id).Should().BeEquivalentTo(new[] { ownAlbum.Id, compilation.Id });
    }

    [Fact]
    public async Task GetSongIdsByFilePathsAsync_PreservesOrderMissesCaseAndDuplicates()
    {
        var folder = new Folder { Name = "F", Path = "C:\\Music" };
        var song = new Song { Title = "S", Folder = folder, FilePath = "C:\\Music\\unique.mp3" };
        await using (var ctx = _dbHelper.ContextFactory.CreateDbContext())
        {
            ctx.Folders.Add(folder);
            ctx.Songs.Add(song);
            await ctx.SaveChangesAsync();
        }

        var result = await _libraryReader.GetSongIdsByFilePathsAsync(
            [@"C:\Music\missing.mp3", @"C:\MUSIC\UNIQUE.mp3", "   ", song.FilePath, song.FilePath]);

        result.Should().Equal(null, song.Id, null, song.Id, song.Id);
        (await _libraryReader.GetSongIdsByFilePathsAsync([])).Should().BeEmpty();
    }

    [Fact]
    public async Task PlaylistReads_PreserveCustomOrderAcrossExportPagingAndSearch()
    {
        var (playlist, songs) = await _dbHelper.SeedPlaylistAsync(3, 1, 2);
        var expectedIds = new[] { songs[1].Id, songs[2].Id, songs[0].Id };
        await using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            var other = new Song { Title = "Other", FolderId = songs[0].FolderId, FilePath = @"C:\other.mp3" };
            context.PlaylistSongs.Add(new PlaylistSong { PlaylistId = playlist.Id, Song = other, Order = 1.25 });
            await context.SaveChangesAsync();
        }

        var playlists = new PlaylistService(_dbHelper.ContextFactory, Substitute.For<IFileSystemService>(), Substitute.For<IImageProcessor>(),
            Substitute.For<IPathConfiguration>(), Substitute.For<ILibraryNotifier>(), NullLogger<PlaylistService>.Instance);
        var exported = await playlists.GetSongsForExportAsync(playlist.Id);
        exported.Where(s => s.Title.StartsWith("Song", StringComparison.Ordinal)).Select(s => s.FilePath)
            .Should().Equal(songs[1].FilePath, songs[2].FilePath, songs[0].FilePath);

        var page = await _libraryReader.GetSongsAsync(new SongScope.Playlist(playlist.Id), null, SongSortOrder.PlaylistOrder, 3, 1);
        page.TotalCount.Should().Be(4);
        var row = page.Items.Should().ContainSingle().Subject;
        row.Id.Should().Be(songs[2].Id);
        row.Grouping.Should().Be("Group");

        var search = await _libraryReader.GetSongsAsync(new SongScope.Playlist(playlist.Id), "Song", SongSortOrder.PlaylistOrder, 2, 1);
        search.TotalCount.Should().Be(3);
        search.Items.Should().ContainSingle().Which.Id.Should().Be(songs[2].Id);
        var ids = await _libraryReader.GetSongIdsAsync(new SongScope.Playlist(playlist.Id), "Song", SongSortOrder.PlaylistOrder);
        ids.Should().Equal(expectedIds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task GetRandomAlbumIdAsync_ReturnsAnExistingAlbumOrNullForAnEmptyLibrary(int albumCount)
    {
        var albums = Enumerable.Range(0, albumCount).Select(i => new Album { Title = $"Album {i}" }).ToArray();
        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Albums.AddRange(albums);
            await context.SaveChangesAsync();
        }

        var result = await _libraryReader.GetRandomAlbumIdAsync();
        if (albumCount == 0)
            result.Should().BeNull();
        else
        {
            result.Should().NotBeNull();
            albums.Select(a => a.Id).Should().Contain(result.Value);
        }
    }

    [Fact]
    public async Task GetRandomFolderIdAsync_IgnoresFoldersWithoutSongs()
    {
        var emptyFolder = new Folder { Name = "Empty", Path = "C:\\Empty" };

        var musicFolder = new Folder { Name = "Music", Path = "C:\\Music" };
        var song = new Song { Title = "Song", Folder = musicFolder, FilePath = "C:\\Music\\song.mp3", DirectoryPath = "C:\\Music" };

        using (var context = _dbHelper.ContextFactory.CreateDbContext())
        {
            context.Folders.Add(emptyFolder);
            context.Folders.Add(musicFolder);
            context.Songs.Add(song);
            await context.SaveChangesAsync();
        }

        for (int i = 0; i < 5; i++)
        {
            var result = await _libraryReader.GetRandomFolderIdAsync();
            result.Should().Be(musicFolder.Id);
        }
    }
}
