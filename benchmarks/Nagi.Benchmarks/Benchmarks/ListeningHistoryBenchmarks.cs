using BenchmarkDotNet.Attributes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Benchmarks.Helpers;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using NSubstitute;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class ListeningHistoryBenchmarks : IDisposable
{
    private static readonly TimeRange All = new(null, null);
    private static readonly DateTime Now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private LibraryBenchmarkFixture _fixture = null!;
    private StatisticsService _statistics = null!;
    private MusicServerService _servers = null!;
    private Guid _songId;

    [GlobalSetup]
    public async Task Setup()
    {
        _fixture = new LibraryBenchmarkFixture();
        await _fixture.CreateQueryLibraryAsync(100_000);
        _statistics = new StatisticsService(_fixture.ContextFactory);
        _servers = new MusicServerService(_fixture.ContextFactory, Substitute.For<IServerLibrarySync>(), new LibraryNotifier(),
            _fixture.WriteLock, Substitute.For<ICredentialLockerService>(), Substitute.For<IHttpClientFactory>(),
            Substitute.For<IAppInfoService>(), NullLogger<MusicServerService>.Instance);
        await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
        _songId = await context.Songs.OrderBy(s => s.Title).Select(s => s.Id).FirstAsync();
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TEMP TABLE Tracks (Position INTEGER PRIMARY KEY, Id TEXT);
            INSERT INTO Tracks SELECT row_number() OVER (ORDER BY Title), Id FROM Songs;
            INSERT INTO ListenHistory (SongId, ListenTimestampUtc, IsEligibleForScrobbling, ListenDurationTicks,
                                       EndReason, ContextType, IsSubmittedToListenBrainz, IsSubmittedToServer)
            SELECT song.Id, datetime('2026-12-01', (-play.Position * 900) || ' seconds'), play.Position % 6 != 0,
                   CASE WHEN play.Position % 6 = 0 THEN 160000000 ELSE 1800000000 END,
                   CASE WHEN play.Position % 6 = 0 THEN 'Skipped' ELSE 'Finished' END, 'Library', 0, 0
            FROM Tracks AS play JOIN Tracks AS song ON song.Position = 1 + CASE
                WHEN play.Position % 5 = 0 THEN ((play.Position / 5) * 73) % 100000
                ELSE (play.Position * 127) % 1400 END;
            DROP TABLE Tracks;
            """);
        if (await context.ListenHistory.CountAsync() != 100_000 || (await TopGenres()).TotalCount != 2)
            throw new InvalidOperationException("Unexpected listening history totals.");
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _servers?.Dispose();
        _fixture?.Dispose();
    }

    [GlobalSetup(Target = nameof(CheckPendingPlaysWithMixedLibrary))]
    public async Task SetupMixedLibrary()
    {
        await Setup();
        await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
        var server = new MusicServer
        {
            Folder = new Folder { Path = "nagi-server:benchmark", Name = "Music Server" },
            BaseUrl = "https://example.invalid",
            UserName = "benchmark"
        };
        context.MusicServers.Add(server);
        await context.SaveChangesAsync();
        var moved = await context.Songs.Where(song => song.Title.StartsWith("Track 00")).ExecuteUpdateAsync(update => update
            .SetProperty(song => song.FolderId, server.FolderId)
            .SetProperty(song => song.RemoteId, song => song.Title));
        var reported = await context.ListenHistory.Where(play => play.Song.RemoteId != null)
            .ExecuteUpdateAsync(update => update.SetProperty(play => play.IsSubmittedToServer, true));
        if (moved != 10_000 || reported is 0 or 100_000)
            throw new InvalidOperationException("Expected both local and server listens.");
    }

    [Benchmark]
    public Task CheckPendingPlaysWithoutServers() => _servers.SubmitPendingAsync(CancellationToken.None);

    [Benchmark]
    public Task CheckPendingPlaysWithMixedLibrary() => _servers.SubmitPendingAsync(CancellationToken.None);

    [Benchmark]
    public async Task RecordPlay()
    {
        var session = await _fixture.Listening.StartListenSessionAsync(_songId, new PlaybackContext(PlaybackContextType.Library, null));
        if (session == null || !await _fixture.Listening.MarkListenAsEligibleForScrobblingAsync(session.Value))
            throw new InvalidOperationException("Could not record a play.");
        await _fixture.Listening.FinalizeListenSessionAsync(session.Value, TimeSpan.FromMinutes(3), PlaybackEndReason.Finished);
    }

    [Benchmark]
    public Task<StatisticsPage<GenreStats>> TopGenres() => _statistics.GetTopGenresAsync(All, SortMetric.PlayCount, 0, 10);

    [Benchmark]
    [Arguments(false)]
    [Arguments(true)]
    public async Task<int> LoadInsights(bool allTime)
    {
        var range = new TimeRange(allTime ? null : Now.AddDays(-30), Now);
        var metrics = new RankingMetrics(SortMetric.PlayCount, SortMetric.Duration, SortMetric.PlayCount, SortMetric.PlayCount);
        var overview = await _statistics.GetOverviewAsync(range, metrics, 10);
        if (!allTime && overview.TotalListenTime != TimeSpan.FromSeconds(2_400 * 180 + 480 * 16))
            throw new InvalidOperationException("Unexpected monthly listening duration.");
        var songs = overview.Songs;
        if (songs.TotalCount != (allTime ? 17_597 : 1_587) || songs.Items.Count != 10)
            throw new InvalidOperationException("Unexpected Insights rankings.");
        return songs.TotalCount;
    }
}
