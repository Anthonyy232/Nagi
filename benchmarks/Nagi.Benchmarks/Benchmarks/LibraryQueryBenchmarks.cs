using BenchmarkDotNet.Attributes;
using Microsoft.EntityFrameworkCore;
using Nagi.Benchmarks.Helpers;
using Nagi.Core.Library;
using Nagi.Core.Model;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class LibraryQueryBenchmarks : IDisposable
{
    private const int PageSize = 100;
    private LibraryBenchmarkFixture _fixture = null!;
    private Guid _smartPlaylistId;
    private SongScope.Genre _rock = null!;
    private SongScope.Genre _smallGenre = null!;
    private SongScope.DirectoryTree _artistFolder = null!;

    [Params(10_000, 100_000)]
    public int SongCount;

    [GlobalSetup]
    public async Task Setup()
    {
        _fixture = new LibraryBenchmarkFixture();
        await LoadLibraryAsync();
        VerifyPage(await BrowseFirstPage(), SongCount);
        VerifyPage(await BrowseLastPage(), SongCount);
        VerifyPage(await BrowseByArtist(), SongCount);
        VerifyPage(await BrowseByAlbum(), SongCount);
        VerifyPage(await BrowseByPlayCount(), SongCount);
        VerifyPage(await BrowseByLastPlayed(), SongCount);
        VerifyPage(await BrowseByTempo(), SongCount);
        VerifyPage(await BrowseByDuration(), SongCount);
        VerifyPage(await BrowseByFileDate(), SongCount);
        VerifyPage(await BrowseArtistFolder(), 50);
        VerifyPage(await BrowseLastGenrePage(), SongCount / 2);
        VerifyPage(await SearchGenre(), SongCount / 2);
        VerifyPage(await SearchTrack(), 10);
        VerifyPage(await SearchGuestArtist(), SongCount / 100);
        VerifyPage(await SearchNoMatches(), 0);
        VerifyPage(await SmartPlaylistPage(), SongCount / 20);
    }

    [GlobalSetup(Target = nameof(GetSmallGenreTrackIds))]
    public async Task SetupSmallGenre()
    {
        _fixture = new LibraryBenchmarkFixture();
        await LoadLibraryAsync();
        await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
        var genre = new Genre
        {
            Name = "Chamber Jazz",
            Songs = await context.Songs.Where(song => song.Title.EndsWith("00")).ToListAsync()
        };
        context.Genres.Add(genre);
        await context.SaveChangesAsync();

        _smallGenre = new SongScope.Genre(genre.Id);
        if ((await GetSmallGenreTrackIds()).Count != SongCount / 100)
            throw new InvalidOperationException("Unexpected genre size.");
    }

    [Benchmark]
    public Task<List<Guid>> GetSmallGenreTrackIds() =>
        _fixture.Reader.GetSongIdsAsync(_smallGenre, null, SongSortOrder.ArtistAsc);

    [GlobalSetup(Target = nameof(CountSmartPlaylists))]
    public async Task SetupSmartPlaylists()
    {
        _fixture = new LibraryBenchmarkFixture();
        await LoadLibraryAsync();
        await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
        var guest = new SmartPlaylist
        {
            Name = "Guest credits",
            Rules = [new() { Field = SmartPlaylistField.Artist, Operator = SmartPlaylistOperator.Contains, Value = "Guest artist" }]
        };
        var rock = new SmartPlaylist
        {
            Name = "Rock",
            Rules = [new() { Field = SmartPlaylistField.Genre, Operator = SmartPlaylistOperator.Is, Value = "Rock" }]
        };
        var matches = new SmartPlaylist
        {
            Name = "Album or track",
            MatchAllRules = false,
            Rules =
            [
                new() { Field = SmartPlaylistField.Album, Operator = SmartPlaylistOperator.StartsWith, Value = "Album 0001" },
                new() { Field = SmartPlaylistField.Title, Operator = SmartPlaylistOperator.EndsWith, Value = "333", Order = 1 }
            ]
        };
        context.AddRange(guest, rock, matches);
        await context.SaveChangesAsync();

        var counts = await CountSmartPlaylists();
        if (counts.Count != 4 || counts[_smartPlaylistId] != SongCount / 20 || counts[guest.Id] != SongCount / 100 ||
            counts[rock.Id] != SongCount / 2 || counts[matches.Id] != 100 + SongCount / 1000)
            throw new InvalidOperationException("Unexpected smart playlist counts.");
    }

    [Benchmark]
    public Task<Dictionary<Guid, int>> CountSmartPlaylists() => _fixture.SmartPlaylists.GetAllMatchingSongCountsAsync();

    [GlobalCleanup]
    public void Dispose() => _fixture.Dispose();

    [Benchmark]
    public Task<PagedResult<Song>> BrowseFirstPage() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.TitleAsc, 1, PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseLastPage() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.TitleAsc, SongCount / PageSize, PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseByArtist() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.ArtistAsc, SongCount / (2 * PageSize), PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseByAlbum() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.AlbumAsc, SongCount / (2 * PageSize), PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseByPlayCount() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.PlayCountDesc, SongCount / (2 * PageSize), PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseByLastPlayed() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.LastPlayedDesc, SongCount / (2 * PageSize), PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseByTempo() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.BpmDesc, SongCount / (2 * PageSize), PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseByDuration() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.DurationAsc, SongCount / (2 * PageSize), PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseByFileDate() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, null, SongSortOrder.FileModifiedDateDesc, SongCount / (2 * PageSize), PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseArtistFolder() =>
        _fixture.Reader.GetSongsAsync(_artistFolder, null, SongSortOrder.TitleAsc, 1, PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> BrowseLastGenrePage() =>
        _fixture.Reader.GetSongsAsync(_rock, null, SongSortOrder.TitleAsc, SongCount / (2 * PageSize), PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> SearchTrack() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, "Track 00987", SongSortOrder.TitleAsc, 1, PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> SearchGenre() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, "Jazz", SongSortOrder.TitleAsc, SongCount / (2 * PageSize), PageSize);

    [Benchmark]
    public Task<PagedResult<Song>> SearchGuestArtist() =>
        _fixture.Reader.GetSongsAsync(SongScope.Library, LibraryBenchmarkFixture.GuestArtistName, SongSortOrder.TitleAsc, 1, PageSize);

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
        await _fixture.CreateQueryLibraryAsync(SongCount);
        await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
        _smartPlaylistId = context.SmartPlaylists.Select(playlist => playlist.Id).Single();
        _rock = new SongScope.Genre(context.Genres.Single(genre => genre.Name == "Rock").Id);
        var root = context.Folders.Single();
        _artistFolder = new SongScope.DirectoryTree(root.Id, Path.Combine(root.Path, "Artist 0001"));
    }
}
