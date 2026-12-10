using BenchmarkDotNet.Attributes;
using Microsoft.Data.Sqlite;
using Nagi.Benchmarks.Helpers;
using Nagi.Core.Library;
using Nagi.Core.Model;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class LibraryQueryBenchmarks : IDisposable
{
    private const int PageSize = 100;
    private const string GuestArtistName = "Guest Artist Needle";
    private LibraryBenchmarkFixture _fixture = null!;
    private Guid _smartPlaylistId;

    [Params(10_000, 100_000)]
    public int SongCount;

    [GlobalSetup]
    public async Task Setup()
    {
        _fixture = new LibraryBenchmarkFixture();
        await LoadLibraryAsync();
        VerifyPage(await BrowseFirstPage(), SongCount);
        VerifyPage(await BrowseLastPage(), SongCount);
        VerifyPage(await SearchGuestArtist(), SongCount / 100);
        VerifyPage(await SearchNoMatches(), 0);
        VerifyPage(await SmartPlaylistPage(), SongCount / 20);
    }

    [GlobalCleanup]
    public void Dispose() => _fixture.Dispose();

    [Benchmark]
    public Task<PagedResult<Song>> BrowseFirstPage() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.TitleAsc, 1, PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseLastPage() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.TitleAsc, SongCount / PageSize, PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> SearchGuestArtist() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, GuestArtistName, SongSortOrder.TitleAsc, 1, PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> SearchNoMatches() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, "Missing Artist Needle", SongSortOrder.TitleAsc, 1, PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> SmartPlaylistPage() =>
        _fixture.SmartPlaylists.GetMatchingSongsPagedAsync(_smartPlaylistId, 1, PageSize);

    private static void VerifyPage(PagedResult<Song> page, int expectedCount)
    {
        if (page.TotalCount != expectedCount || page.Items.Count() != Math.Min(PageSize, expectedCount))
            throw new InvalidOperationException($"Expected {expectedCount} matches, got {page.TotalCount} with {page.Items.Count()} rows.");
    }

    private async Task LoadLibraryAsync()
    {
        var seed = Path.Combine(Path.GetTempPath(),
            $"NagiBenchmarks-{SongCount}-{typeof(LibraryQueryBenchmarks).Assembly.ManifestModule.ModuleVersionId:N}-{typeof(Song).Assembly.ManifestModule.ModuleVersionId:N}.db");
        if (File.Exists(seed))
        {
            Copy(seed, _fixture.DatabasePath);
        }
        else
        {
            await SeedLibraryAsync();
            Copy(_fixture.DatabasePath, seed + ".tmp");
            File.Move(seed + ".tmp", seed, overwrite: true);
        }

        await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
        _smartPlaylistId = context.SmartPlaylists.Select(playlist => playlist.Id).Single();
    }

    private static void Copy(string source, string destination)
    {
        using var from = new SqliteConnection($"Data Source={source};Mode=ReadOnly;Pooling=False");
        using var to = new SqliteConnection($"Data Source={destination};Pooling=False");
        from.Open();
        to.Open();
        from.BackupDatabase(to);
    }

    private async Task SeedLibraryAsync()
    {
        var folder = new Folder { Name = "Benchmark Library", Path = _fixture.RootPath };
        var artists = Enumerable.Range(0, SongCount / 50)
            .Select(index => new Artist { Name = $"Artist {index:D4}" }).ToArray();
        var guest = new Artist { Name = GuestArtistName };
        var genres = new[] { new Genre { Name = "Rock" }, new Genre { Name = "Jazz" } };
        var playlist = new SmartPlaylist
        {
            Name = "Played favorites",
            MatchAllRules = true,
            Rules =
            [
                new() { Field = SmartPlaylistField.IsLoved, Operator = SmartPlaylistOperator.IsTrue },
                new() { Field = SmartPlaylistField.PlayCount, Operator = SmartPlaylistOperator.GreaterThan, Value = "5", Order = 1 }
            ]
        };

        await using (var context = await _fixture.ContextFactory.CreateDbContextAsync())
        {
            context.AddRange(folder, guest, playlist);
            context.Artists.AddRange(artists);
            context.Genres.AddRange(genres);
            await context.SaveChangesAsync();
        }

        var lyrics = new string('l', 4096);
        const int batchSize = 1000;
        for (var start = 0; start < SongCount; start += batchSize)
        {
            await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
            var batchArtists = artists.Skip(start / 50).Take(batchSize / 50)
                .Select(artist => new Artist { Id = artist.Id, Name = artist.Name }).ToArray();
            var batchGuest = new Artist { Id = guest.Id, Name = guest.Name };
            var batchGenres = genres.Select(genre => new Genre { Id = genre.Id, Name = genre.Name }).ToArray();
            context.AttachRange(batchArtists);
            context.Attach(batchGuest);
            context.AttachRange(batchGenres);
            var albums = Enumerable.Range(start / 10, batchSize / 10).Select(index => new Album
            {
                Title = $"Album {index:D5}",
                AlbumArtists = [new() { Artist = batchArtists[(index - start / 10) / 5], Order = 0 }]
            }).ToArray();
            context.Albums.AddRange(albums);

            for (var index = start; index < start + batchSize; index++)
            {
                var song = new Song
                {
                    Title = $"Track {index:D6}",
                    FolderId = folder.Id,
                    Album = albums[(index - start) / 10],
                    FilePath = Path.Combine(_fixture.RootPath, $"Track {index:D6}.mp3"),
                    DirectoryPath = _fixture.RootPath,
                    Duration = TimeSpan.FromMinutes(3),
                    Year = 1980 + index % 40,
                    TrackNumber = index % 10 + 1,
                    PlayCount = index % 20,
                    IsLoved = index % 10 == 0,
                    EmbeddedLyrics = index % 5 == 0 ? new() { Text = lyrics } : null,
                    Genres = [batchGenres[index % 2]],
                    SongArtists = [new() { Artist = batchArtists[(index - start) / 50], Order = 0 }]
                };
                if (index % 100 == 0)
                    song.SongArtists.Add(new SongArtist { Artist = batchGuest, Order = 1 });
                context.Songs.Add(song);
            }
            await context.SaveChangesAsync();
        }
    }
}
