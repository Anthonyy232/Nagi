using BenchmarkDotNet.Attributes;
using Microsoft.EntityFrameworkCore;
using Nagi.Benchmarks.Helpers;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using NSubstitute;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class ServerLibraryBenchmarks : IDisposable
{
    private const int SongCount = 10_000;
    private LibraryBenchmarkFixture _fixture = null!;
    private ServerLibrarySync _sync = null!;
    private IMusicServerClient _client = null!;
    private Guid _folderId;

    [GlobalSetup]
    public async Task Setup()
    {
        _fixture = new LibraryBenchmarkFixture();
        _fixture.CreateDatabase();
        _sync = _fixture.CreateServerSync();
        _folderId = (await _sync.AddAsync(new MusicServer
        {
            FolderId = Guid.NewGuid(),
            Kind = MusicServerKind.OpenSubsonic,
            BaseUrl = "https://music.example.com",
            UserName = "listener"
        }, "Server")).Id;
        _client = Substitute.For<IMusicServerClient>();
        _client.GetSongsAsync(Arg.Any<CancellationToken>()).Returns(_ => Pages());
        _client.GetPlaylistsAsync(Arg.Any<CancellationToken>(), Arg.Any<Action<int, int>?>()).Returns(
            [new ServerPlaylist("p", "Road trip", null, Enumerable.Range(0, 100).Select(i => $"s{i:D7}").ToArray())]);
        await InitialImport();
        await Refresh();
        await VerifyLibrary();
    }

    [IterationSetup(Target = nameof(InitialImport))]
    public void ResetLibrary()
    {
        using var context = _fixture.ContextFactory.CreateDbContext();
        context.Playlists.ExecuteDelete();
        context.Songs.ExecuteDelete();
        context.Albums.ExecuteDelete();
        context.Artists.ExecuteDelete();
        context.Genres.ExecuteDelete();
    }

    [IterationCleanup(Target = nameof(InitialImport))]
    public async Task VerifyLibrary()
    {
        await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
        if (await context.Songs.CountAsync(song => song.RemoteHash != null) != SongCount ||
            await context.PlaylistSongs.CountAsync() != 100)
            throw new InvalidOperationException("The server library or its playlist was not fully imported.");
    }

    [Benchmark]
    public Task InitialImport() => _sync.SyncAsync(_folderId, _client);

    [Benchmark]
    public Task Refresh() => _sync.SyncAsync(_folderId, _client);

    private static async IAsyncEnumerable<IReadOnlyList<ServerSongMetadata>> Pages()
    {
        for (var start = 0; start < SongCount; start += MusicServerHttp.PageSize)
        {
            yield return Enumerable.Range(start, MusicServerHttp.PageSize).Select(index => new ServerSongMetadata
            {
                RemoteId = $"s{index:D7}",
                Title = $"Track {index:D7}",
                Album = $"Album {index / 10:D5}",
                Artists = [$"Artist {index / 50:D3}"],
                Genres = ["Rock"],
                FileExtension = "flac",
                Year = 1985 + index % 40,
                TrackNumber = index % 10 + 1,
                Duration = TimeSpan.FromSeconds(183),
                PlayCount = index % 30
            }).ToArray();
            await Task.Yield();
        }
    }

    [GlobalCleanup]
    public void Dispose() => _fixture.Dispose();
}
