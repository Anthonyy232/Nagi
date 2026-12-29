using System.Net;
using BenchmarkDotNet.Attributes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Benchmarks.Helpers;
using Nagi.Core.OnlineProviders;
using Nagi.Core.OnlineProviders.Pipelines;
using Nagi.Core.Platform;
using Nagi.Core.Scrobbling;
using NSubstitute;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class ScrobblingBenchmarks : IDisposable
{
    private readonly LibraryBenchmarkFixture _fixture = new();
    private readonly SubmissionHandler _handler = new();
    private readonly ProviderPipelineProvider _pipelines = new(
        [new ProviderPolicy
        {
            ProviderId = ServiceProviderIds.ListenBrainz,
            Channel = new ChannelPolicy { PermitsPerWindow = 1000, MaxConcurrent = 1, MaxRetries = 0 }
        }], NullLogger<ProviderPipelineProvider>.Instance);
    private HttpClient _client = null!;
    private ListenBrainzScrobblerService _service = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        await _fixture.CreateQueryLibraryAsync(10_000);
        _fixture.Settings.Set(ScrobblingSettings.ListenBrainzScrobbling, true);
        _fixture.Settings.Set(ScrobblingSettings.ListenBrainzEnabledSinceUtc, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var account = Substitute.For<IListenBrainzAccount>();
        account.Connection.Returns(new ListenBrainzConnection("https://example.test", "benchmark", DateTime.UnixEpoch));
        _client = new HttpClient(_handler, disposeHandler: false);
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_client);
        _service = new ListenBrainzScrobblerService(factory, _pipelines, _fixture.ContextFactory, _fixture.Settings,
            account, Substitute.For<IAppInfoService>(), NullLogger<ListenBrainzScrobblerService>.Instance);
        await using var context = await _fixture.ContextFactory.CreateDbContextAsync();
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO ListenHistory (SongId, ListenTimestampUtc, IsEligibleForScrobbling, ListenDurationTicks,
                                       EndReason, ContextType, IsSubmittedToListenBrainz, IsSubmittedToServer)
            SELECT Id, datetime('2026-12-01', (-rowid * 180) || ' seconds'), 1, DurationTicks, 'Finished', 'Library', 0, 0
            FROM Songs ORDER BY rowid LIMIT 1000
            """);
    }

    [IterationSetup]
    public void Reset()
    {
        using var context = _fixture.ContextFactory.CreateDbContext();
        context.ListenHistory.ExecuteUpdate(setters => setters.SetProperty(l => l.IsSubmittedToListenBrainz, false));
        _handler.Batches = 0;
    }

    [Benchmark]
    public Task SubmitOfflinePlays() => _service.SubmitPendingAsync(CancellationToken.None);

    [IterationCleanup]
    public void Verify()
    {
        using var context = _fixture.ContextFactory.CreateDbContext();
        if (_handler.Batches != 10 || context.ListenHistory.Count(l => l.IsSubmittedToListenBrainz) != 1000)
            throw new InvalidOperationException("Expected ten batches of 100 plays.");
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _client?.Dispose();
        _handler.Dispose();
        _pipelines.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _fixture.Dispose();
    }

    private sealed class SubmissionHandler : HttpMessageHandler
    {
        public int Batches { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await request.Content!.CopyToAsync(Stream.Null, cancellationToken);
            Batches++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
